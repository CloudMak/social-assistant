using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow.Data;

namespace SocialAssistant.Workflow.Services;

/// <summary>Как запущен проход по чату.</summary>
/// <param name="IgnoreRules">
/// Execute from scratch: как будто бот раньше ничего не писал — без проверок «уже ответил», тишины N часов,
/// предела моих сообщений подряд, тихих часов и дневного лимита. Решения схемы (вопрос/ответ/замечание) остаются.
/// </param>
/// <param name="Preview">Test: только показать текст — ничего не отправляется, в Telegram не пишется, состояние не меняется.</param>
/// <param name="ForceSend">Отправить в Instagram даже при включённом dry-run (Execute без Test).</param>
public sealed record RunMode(bool IgnoreRules = false, bool Preview = false, bool ForceSend = false)
{
    /// <summary>Обычный цикл: все правила, dry-run по настройке.</summary>
    public static readonly RunMode Loop = new();
}

/// <summary>Итог прохода по чату для веб-интерфейса. Branch — какая ветка схемы сработала и почему.</summary>
public sealed record ChatRunResult(
    int ChatId, string Title, string Outcome, string? Kind = null, string? Text = null, string? Reason = null, string? Branch = null)
{
    public static ChatRunResult Skip(TrackedChat c, string reason) => new(c.Id, c.Title, "skipped", Reason: reason);
}

/// <summary>
/// Один проход по одному чату: прочитать, сохранить новое, решить по схеме (страница Workflow в Notion), написать.
/// Собеседник написал: вопрос ко мне → ответ (личный → уход от ответа); иначе → комментарий.
/// Последнее сообщение моё: мой вопрос → молчим (настройка); дальше, если в чате тишина N часов:
/// 3+ моих подряд → вопрос (по контексту / по событиям или личности / из списка), иначе → замечание по новостям.
/// </summary>
public sealed class ChatService(
    AppDb db,
    ExtensionClient ext,
    AiService ai,
    NewsService news,
    Notifier notifier,
    SettingsStore settings,
    IOptions<WorkflowOptions> options,
    ILogger<ChatService> logger)
{
    /// <summary>С этого числа моих сообщений подряд вместо замечания всегда вопрос.</summary>
    public const int QuestionAfterOwn = 3;

    private readonly WorkflowOptions _o = options.Value;

    public async Task<ChatRunResult> ProcessAsync(TrackedChat chat, RunMode mode, CancellationToken ct)
    {
        var read = await ext.SendAsync<ReadMessagesResult>(
            ExtCommandTypes.ReadMessages, new ReadMessagesArgs(chat.ThreadId, _o.ReadLimit), ct);
        if (!string.IsNullOrWhiteSpace(read.Title)) chat.Title = read.Title;
        chat.LastCheckedAt = DateTimeOffset.UtcNow;
        await SyncMessagesAsync(chat, read.Messages, ct);
        await db.SaveChangesAsync(ct);

        var history = await HistoryAsync(chat.Id, 30, ct);
        if (history.Count == 0) return ChatRunResult.Skip(chat, "в чате нет сообщений");
        var s = await settings.GetAllAsync(ct);
        var last = history[^1];
        var run = new Run(chat, mode);

        if (!last.FromMe)
        {
            var signature = Signature(history);
            if (!mode.IgnoreRules && signature == chat.LastHandledSignature) return ChatRunResult.Skip(chat, "на последнее сообщение собеседника уже ответили");
            if (!mode.IgnoreRules && await LimitReasonAsync(s, mode, ct) is { } why) return ChatRunResult.Skip(chat, why);
            await ReplyToIncomingAsync(run, history, ct);
            if (!mode.Preview) chat.LastHandledSignature = signature;
        }
        else
        {
            var ownInRow = history.AsEnumerable().Reverse().TakeWhile(m => m.FromMe).Count();
            if (s.SilentAfterMyQuestion && IsQuestion(last.Text))
                return ChatRunResult.Skip(chat, "последнее сообщение — мой вопрос, ждём ответа");
            if (!mode.IgnoreRules)
            {
                if (ownInRow >= s.MaxConsecutiveOwn) return ChatRunResult.Skip(chat, $"уже {ownInRow} моих сообщений подряд без ответа (предел {s.MaxConsecutiveOwn})");
                // Последнее сообщение — по дате из Instagram (если её не видно — когда бот его увидел);
                // действие ИИ (в том числе черновик) тоже считается активностью, чтобы не писать каждый цикл.
                var lastMessageAt = last.SentAt ?? last.SeenAt;
                var byBot = chat.LastActionAt > lastMessageAt;
                var lastActivity = byBot ? chat.LastActionAt : lastMessageAt;
                var idle = DateTimeOffset.UtcNow - lastActivity;
                if (idle < TimeSpan.FromHours(s.IdleHours))
                {
                    var what = byBot ? "последнее действие ИИ" : last.SentAt is null ? "сообщение замечено ботом" : "последнее сообщение";
                    return ChatRunResult.Skip(chat, $"тишина в чате {idle.TotalHours:0.#} ч из {s.IdleHours} ч ({what} {ai.ToLocal(lastActivity):dd.MM HH:mm})");
                }
                if (await LimitReasonAsync(s, mode, ct) is { } why) return ChatRunResult.Skip(chat, why);
            }
            var silence = mode.IgnoreRules ? "from scratch" : $"тишина ≥ {s.IdleHours} ч";
            if (ownInRow >= QuestionAfterOwn)
                await AskQuestionAsync(run, history, s, $"{silence}, моих сообщений подряд: {ownInRow} → вопрос", ct);
            else
                await RemarkAsync(run, history, $"{silence} → замечание", ct);
        }
        if (!mode.Preview) await db.SaveChangesAsync(ct);
        return run.Result ?? ChatRunResult.Skip(chat, "ИИ вернул пустой текст");
    }

    /// <summary>Вопрос ли это (для моих сообщений): по знаку вопроса.</summary>
    internal static bool IsQuestion(string text) => text.Contains('?') || text.Contains('？');

    /// <summary>Состояние одного прохода: режим и что получилось.</summary>
    private sealed class Run(TrackedChat chat, RunMode mode)
    {
        public TrackedChat Chat { get; } = chat;
        public RunMode Mode { get; } = mode;
        public ChatRunResult? Result { get; set; }
    }

    private async Task ReplyToIncomingAsync(Run run, List<StoredMessage> history, CancellationToken ct)
    {
        var chat = run.Chat;
        var analysis = await ai.AnalyzeAsync(history, ct);
        if (!run.Mode.Preview)
        {
            foreach (var f in analysis.Facts) db.Facts.Add(new ContactFact { ChatId = chat.Id, Fact = f });
            await db.SaveChangesAsync(ct);
        }
        var facts = await FactsAsync(chat.Id, ct);

        if (analysis.IsQuestion && analysis.IsPersonal)
        {
            var text = await ai.EvadeAsync(history, ct);
            if (!run.Mode.Preview)
                await notifier.SendAsync(
                    $"❗ Личный вопрос в чате {Notifier.ChatLink(chat.ThreadId, chat.Title)}:\n<i>{Notifier.Esc(history[^1].Text)}</i>\n\nОтвет-уход: {Notifier.Esc(text)}", ct);
            await SendAsync(run, "evade", text, null, "вопрос ко мне, личный → уход от ответа", ct);
        }
        else if (analysis.IsQuestion)
        {
            await SendAsync(run, "answer", await ai.AnswerAsync(history, facts, ct), null, "вопрос ко мне → ответ", ct);
        }
        else
        {
            // Моё сообщение перед репликами собеседника — вопрос? Тогда это ответ на него.
            var myPrev = history.AsEnumerable().Reverse().SkipWhile(m => !m.FromMe).FirstOrDefault();
            var branch = myPrev is not null && IsQuestion(myPrev.Text) ? "ответ на мой вопрос → комментарий" : "сообщение собеседника → комментарий";
            await SendAsync(run, "comment", await ai.CommentAsync(history, facts, ct), null, branch, ct);
        }
    }

    /// <summary>Замечание «я заметил…» по новостям; если новостей нет — комментарий по контексту.</summary>
    private async Task RemarkAsync(Run run, List<StoredMessage> history, string branch, CancellationToken ct)
    {
        var facts = await FactsAsync(run.Chat.Id, ct);
        var digest = await news.GetAsync(ct);
        if (digest is null)
            await SendAsync(run, "comment", await ai.CommentAsync(history, facts, ct), null, $"{branch} (новостей нет — комментарий по контексту)", ct);
        else
            await SendAsync(run, "remark", await ai.RemarkAsync(history, facts, digest.Text, ct), null, $"{branch} ({digest.Source})", ct);
    }

    /// <summary>Вопрос: по контексту (20 сообщений), по событиям/личности или из списка — по весам из настроек.</summary>
    private async Task AskQuestionAsync(Run run, List<StoredMessage> history, AppSettings s, string branch, CancellationToken ct)
    {
        var facts = await FactsAsync(run.Chat.Id, ct);
        var template = await UnusedTemplateAsync(run.Chat.Id, ct);
        var wList = template is null ? 0 : s.WeightList;
        var total = s.WeightContext + s.WeightEvent + wList;
        var pick = total == 0 ? 0 : Random.Shared.Next(total);
        if (total == 0 || pick < s.WeightContext)
        {
            await SendAsync(run, "question_context", await ai.ContextQuestionAsync(history, facts, ct), null, $"{branch} по контексту", ct);
        }
        else if (pick < s.WeightContext + s.WeightEvent)
        {
            var cached = await news.CachedAsync(ct);
            await SendAsync(run, "question_event", await ai.EventQuestionAsync(history, facts, cached, ct), null,
                $"{branch} по событиям/личности{(cached is null ? "" : " (с новостями из кэша)")}", ct);
        }
        else
        {
            await SendAsync(run, "question_list", await ai.RephraseTemplateAsync(template!.Text, history, ct), template.Id,
                $"{branch} из списка: «{template.Text}»", ct);
        }
    }

    private async Task SendAsync(Run run, string kind, string text, int? templateId, string branch, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var chat = run.Chat;
        if (run.Mode.Preview)
        {
            run.Result = new ChatRunResult(chat.Id, chat.Title, "preview", kind, text, Branch: branch);
            logger.LogInformation("PREVIEW {Kind} → {Chat} [{Branch}]: {Text}", kind, chat.Title, branch, text);
            return;
        }
        var dryRun = await SendAsync(chat, kind, text, templateId, branch, run.Mode.ForceSend, ct);
        run.Result = new ChatRunResult(chat.Id, chat.Title, dryRun ? "draft" : "sent", kind, text, Branch: branch);
    }

    /// <summary>Черновик в Telegram (dry-run) или отправка в Instagram. Возвращает true для черновика.</summary>
    public async Task<bool> SendAsync(
        TrackedChat chat, string kind, string text, int? templateId, string? branch, bool forceSend, CancellationToken ct)
    {
        var dryRun = !forceSend && await settings.IsDryRunAsync(ct);
        if (dryRun)
        {
            var why = branch is null ? "" : $"\n<i>{Notifier.Esc(branch)}</i>";
            await notifier.SendAsync($"📝 Черновик ({kind}) для {Notifier.ChatLink(chat.ThreadId, chat.Title)}:{why}\n{Notifier.Esc(text)}", ct);
        }
        else
        {
            await ext.SendRawAsync(ExtCommandTypes.SendMessage, new SendMessageArgs(chat.ThreadId, text), ct);
            var seq = await db.Messages.Where(m => m.ChatId == chat.Id).MaxAsync(m => (long?)m.Seq, ct) ?? 0;
            db.Messages.Add(new StoredMessage { ChatId = chat.Id, Seq = seq + 1, FromMe = true, Text = text });
        }
        db.SentLog.Add(new SentLog { ChatId = chat.Id, Kind = kind, Text = text, QuestionTemplateId = templateId, DryRun = dryRun, Branch = branch });
        chat.LastActionAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("{Mode} {Kind} → {Chat} [{Branch}]: {Text}", dryRun ? "DRAFT" : "SENT", kind, chat.Title, branch, text);
        return dryRun;
    }

    /// <summary>Тихие часы и лимит в сутки (настройки). Черновики (dry-run) идут в Telegram всегда. Null — можно.</summary>
    private async Task<string?> LimitReasonAsync(AppSettings s, RunMode mode, CancellationToken ct)
    {
        if (!mode.ForceSend && s.DryRun) return null;
        var hour = ai.LocalNow().Hour;
        var quiet = s.QuietHoursStart > s.QuietHoursEnd
            ? hour >= s.QuietHoursStart || hour < s.QuietHoursEnd
            : hour >= s.QuietHoursStart && hour < s.QuietHoursEnd;
        if (quiet) return $"тихие часы {s.QuietHoursStart}:00–{s.QuietHoursEnd}:00";
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        var sent = await db.SentLog.CountAsync(x => x.SentAt >= since && !x.DryRun, ct);
        return sent >= s.MaxMessagesPerDay ? $"дневной лимит {s.MaxMessagesPerDay} сообщений исчерпан" : null;
    }

    /// <summary>
    /// «Проанализировать контакт»: вся история чата (лента прокручивается до начала) заменяет сохранённую,
    /// ИИ выделяет новые факты о собеседнике, они сохраняются. Возвращает число сообщений и новые факты.
    /// </summary>
    public async Task<(int Messages, List<string> Facts)> AnalyzeContactAsync(TrackedChat chat, CancellationToken ct)
    {
        var read = await ext.SendAsync<ReadMessagesResult>(
            ExtCommandTypes.ReadAllMessages, new ReadAllMessagesArgs(chat.ThreadId, _o.AnalyzeMaxMessages), ct,
            timeout: TimeSpan.FromMinutes(10));
        if (!string.IsNullOrWhiteSpace(read.Title)) chat.Title = read.Title;
        chat.LastCheckedAt = DateTimeOffset.UtcNow;

        // Полная история надёжнее накопленной по кусочкам: заменяем её целиком.
        await db.Messages.Where(m => m.ChatId == chat.Id).ExecuteDeleteAsync(ct);
        var seq = 0L;
        foreach (var m in read.Messages)
            db.Messages.Add(new StoredMessage { ChatId = chat.Id, Seq = ++seq, FromMe = m.FromMe, Text = m.Text, SentAt = m.SentAt });
        await db.SaveChangesAsync(ct);

        var history = await HistoryAsync(chat.Id, int.MaxValue, ct);
        var known = await db.Facts.Where(f => f.ChatId == chat.Id).Select(f => f.Fact).ToListAsync(ct);
        var added = await ai.ExtractFactsAsync(history, known, ct);
        foreach (var f in added) db.Facts.Add(new ContactFact { ChatId = chat.Id, Fact = f });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Analyzed {Chat}: {Messages} messages, {Facts} new facts", chat.Title, history.Count, added.Count);
        return (history.Count, added);
    }

    /// <summary>
    /// Расширение отдаёт последние N сообщений без id. Ищем, где хвост сохранённой истории
    /// совпадает с началом прочитанного, и дописываем только то, что после совпадения.
    /// </summary>
    private async Task SyncMessagesAsync(TrackedChat chat, List<ChatMessageDto> incoming, CancellationToken ct)
    {
        if (incoming.Count == 0) return;
        var stored = await HistoryAsync(chat.Id, 50, ct);
        var start = NewMessagesStart(stored, incoming);
        var seq = stored.Count > 0 ? stored[^1].Seq : 0;
        foreach (var m in incoming.Skip(start))
            db.Messages.Add(new StoredMessage { ChatId = chat.Id, Seq = ++seq, FromMe = m.FromMe, Text = m.Text, SentAt = m.SentAt });
        // Уже сохранённым (до появления дат) проставляем время, если теперь оно видно.
        if (start > 0)
            for (int i = start - 1, k = stored.Count - 1; i >= 0 && k >= 0 && stored[k].FromMe == incoming[i].FromMe && stored[k].Text == incoming[i].Text; i--, k--)
                if (stored[k].SentAt is null && incoming[i].SentAt is { } at) stored[k].SentAt = at;
    }

    internal static int NewMessagesStart(IReadOnlyList<StoredMessage> stored, IReadOnlyList<ChatMessageDto> incoming)
    {
        if (stored.Count == 0) return 0;
        // Самая длинная позиция j: incoming[..j] заканчивается так же, как stored (сравниваем до 3 сообщений).
        for (var j = incoming.Count; j >= 1; j--)
        {
            var window = Math.Min(3, Math.Min(j, stored.Count));
            var match = true;
            for (var k = 1; k <= window && match; k++)
            {
                var a = incoming[j - k];
                var b = stored[^k];
                match = a.FromMe == b.FromMe && a.Text == b.Text;
            }
            if (match) return j;
        }
        return 0; // пересечения нет: всё новое
    }

    public Task<List<StoredMessage>> HistoryAsync(int chatId, int take, CancellationToken ct) =>
        db.Messages.Where(m => m.ChatId == chatId).OrderByDescending(m => m.Seq).Take(take)
            .OrderBy(m => m.Seq).ToListAsync(ct);

    public Task<List<StoredMessage>> RecentAsync(int chatId, CancellationToken ct) => HistoryAsync(chatId, 20, ct);

    public Task<List<ContactFact>> FactsAsync(int chatId, CancellationToken ct) =>
        db.Facts.Where(f => f.ChatId == chatId).OrderByDescending(f => f.Id).Take(30).ToListAsync(ct);

    private async Task<QuestionTemplate?> UnusedTemplateAsync(int chatId, CancellationToken ct)
    {
        var used = db.SentLog.Where(s => s.ChatId == chatId && s.QuestionTemplateId != null).Select(s => s.QuestionTemplateId);
        var candidates = await db.Questions.Where(q => !used.Contains(q.Id)).ToListAsync(ct);
        return candidates.Count == 0 ? null : candidates[Random.Shared.Next(candidates.Count)];
    }

    private static string Signature(List<StoredMessage> history) => history[^1].Seq.ToString();
}
