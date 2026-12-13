using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow.Data;

namespace SocialAssistant.Workflow.Services;

/// <summary>Как запущен проход по чату.</summary>
public enum RunMode
{
    /// <summary>Обычный цикл (и кнопка Execute): все правила, dry-run по настройке.</summary>
    Normal,
    /// <summary>
    /// Execute from scratch (тест): как будто бот раньше ничего не писал — без проверок «уже ответил»,
    /// 24 ч, лимитов и тихих часов. Только черновик: ничего не отправляется и состояние чата не меняется.
    /// </summary>
    FromScratch,
}

/// <summary>Итог прохода по чату для веб-интерфейса.</summary>
public sealed record ChatRunResult(int ChatId, string Title, string Outcome, string? Kind = null, string? Text = null, string? Reason = null)
{
    public static ChatRunResult Skip(TrackedChat c, string reason) => new(c.Id, c.Title, "skipped", Reason: reason);
}

/// <summary>Один проход по одному чату: прочитать, сохранить новое, решить, написать.</summary>
public sealed class ChatService(
    AppDb db,
    ExtensionClient ext,
    AiService ai,
    Notifier notifier,
    SettingsStore settings,
    IOptions<WorkflowOptions> options,
    ILogger<ChatService> logger)
{
    private readonly WorkflowOptions _o = options.Value;

    public async Task<ChatRunResult> ProcessAsync(TrackedChat chat, CancellationToken ct, RunMode mode = RunMode.Normal)
    {
        var read = await ext.SendAsync<ReadMessagesResult>(
            ExtCommandTypes.ReadMessages, new ReadMessagesArgs(chat.ThreadId, _o.ReadLimit), ct);
        if (!string.IsNullOrWhiteSpace(read.Title)) chat.Title = read.Title;
        chat.LastCheckedAt = DateTimeOffset.UtcNow;
        await SyncMessagesAsync(chat, read.Messages, ct);
        await db.SaveChangesAsync(ct);

        var history = await HistoryAsync(chat.Id, 30, ct);
        if (history.Count == 0) return ChatRunResult.Skip(chat, "в чате нет сообщений");
        var last = history[^1];
        var scratch = mode == RunMode.FromScratch;
        var run = new Run(chat, mode);

        if (!last.FromMe)
        {
            var signature = Signature(history);
            if (!scratch && signature == chat.LastHandledSignature) return ChatRunResult.Skip(chat, "на последнее сообщение собеседника уже ответили");
            if (!scratch && !await CanSendAsync(ct)) return ChatRunResult.Skip(chat, "тихие часы или дневной лимит");
            await ReplyToIncomingAsync(run, history, ct);
            if (!scratch) chat.LastHandledSignature = signature;
        }
        else
        {
            var ownInRow = history.AsEnumerable().Reverse().TakeWhile(m => m.FromMe).Count();
            if (!scratch)
            {
                if (DateTimeOffset.UtcNow - chat.LastActionAt < TimeSpan.FromHours(_o.FollowUpHours))
                    return ChatRunResult.Skip(chat, $"последнее сообщение моё, писать снова через {_o.FollowUpHours} ч после прошлого действия ИИ ({ai.ToLocal(chat.LastActionAt):dd.MM HH:mm})");
                if (ownInRow >= _o.MaxConsecutiveOwn) return ChatRunResult.Skip(chat, $"уже {ownInRow} моих сообщений подряд без ответа");
                if (!await CanSendAsync(ct)) return ChatRunResult.Skip(chat, "тихие часы или дневной лимит");
            }
            // Правило из требований: если 3 последних сообщения мои — всегда вопрос.
            if (ownInRow >= 3) await AskQuestionAsync(run, history, ct);
            else await CommentOrQuestionAsync(run, history, ct);
        }
        if (!scratch) await db.SaveChangesAsync(ct);
        return run.Result ?? ChatRunResult.Skip(chat, "ИИ вернул пустой текст");
    }

    /// <summary>Состояние одного прохода: режим и что получилось.</summary>
    private sealed class Run(TrackedChat chat, RunMode mode)
    {
        public TrackedChat Chat { get; } = chat;
        public bool Scratch { get; } = mode == RunMode.FromScratch;
        public ChatRunResult? Result { get; set; }
    }

    private async Task ReplyToIncomingAsync(Run run, List<StoredMessage> history, CancellationToken ct)
    {
        var chat = run.Chat;
        var analysis = await ai.AnalyzeAsync(history, ct);
        if (!run.Scratch)
        {
            foreach (var f in analysis.Facts) db.Facts.Add(new ContactFact { ChatId = chat.Id, Fact = f });
            await db.SaveChangesAsync(ct);
        }
        var facts = await FactsAsync(chat.Id, ct);

        if (analysis.IsQuestion && analysis.IsPersonal)
        {
            var text = await ai.EvadeAsync(history, ct);
            if (!run.Scratch)
                await notifier.SendAsync(
                    $"❗ Личный вопрос в чате {Notifier.ChatLink(chat.ThreadId, chat.Title)}:\n<i>{Notifier.Esc(history[^1].Text)}</i>\n\nОтвет-уход: {Notifier.Esc(text)}", ct);
            await SendAsync(run, "evade", text, null, ct);
        }
        else if (analysis.IsQuestion)
        {
            await SendAsync(run, "answer", await ai.AnswerAsync(history, facts, ct), null, ct);
        }
        else
        {
            await CommentOrQuestionAsync(run, history, ct);
        }
    }

    private async Task CommentOrQuestionAsync(Run run, List<StoredMessage> history, CancellationToken ct)
    {
        if (Random.Shared.Next(2) == 0)
            await SendAsync(run, "comment", await ai.CommentAsync(history, await FactsAsync(run.Chat.Id, ct), ct), null, ct);
        else
            await AskQuestionAsync(run, history, ct);
    }

    /// <summary>Вопрос: по контексту (20 сообщений), по событиям/личности или из списка.</summary>
    private async Task AskQuestionAsync(Run run, List<StoredMessage> history, CancellationToken ct)
    {
        var facts = await FactsAsync(run.Chat.Id, ct);
        var template = await UnusedTemplateAsync(run.Chat.Id, ct);
        var variant = Random.Shared.Next(template is null ? 2 : 3);
        switch (variant)
        {
            case 0:
                await SendAsync(run, "question_context", await ai.ContextQuestionAsync(history, facts, ct), null, ct);
                break;
            case 1:
                await SendAsync(run, "question_event", await ai.EventQuestionAsync(history, facts, ct), null, ct);
                break;
            default:
                await SendAsync(run, "question_list", await ai.RephraseTemplateAsync(template!.Text, history, ct), template.Id, ct);
                break;
        }
    }

    private async Task SendAsync(Run run, string kind, string text, int? templateId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var chat = run.Chat;
        if (run.Scratch)
        {
            run.Result = new ChatRunResult(chat.Id, chat.Title, "preview", kind, text);
            logger.LogInformation("PREVIEW {Kind} → {Chat}: {Text}", kind, chat.Title, text);
            return;
        }
        var dryRun = await SendAsync(chat, kind, text, templateId, ct);
        run.Result = new ChatRunResult(chat.Id, chat.Title, dryRun ? "draft" : "sent", kind, text);
    }

    /// <summary>Черновик в Telegram (dry-run) или отправка в Instagram. Возвращает true для черновика.</summary>
    public async Task<bool> SendAsync(TrackedChat chat, string kind, string text, int? templateId, CancellationToken ct)
    {
        var dryRun = await settings.IsDryRunAsync(ct);
        if (dryRun)
        {
            await notifier.SendAsync($"📝 Черновик ({kind}) для {Notifier.ChatLink(chat.ThreadId, chat.Title)}:\n{Notifier.Esc(text)}", ct);
        }
        else
        {
            await ext.SendRawAsync(ExtCommandTypes.SendMessage, new SendMessageArgs(chat.ThreadId, text), ct);
            var seq = await db.Messages.Where(m => m.ChatId == chat.Id).MaxAsync(m => (long?)m.Seq, ct) ?? 0;
            db.Messages.Add(new StoredMessage { ChatId = chat.Id, Seq = seq + 1, FromMe = true, Text = text });
        }
        db.SentLog.Add(new SentLog { ChatId = chat.Id, Kind = kind, Text = text, QuestionTemplateId = templateId, DryRun = dryRun });
        chat.LastActionAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("{Mode} {Kind} → {Chat}: {Text}", dryRun ? "DRAFT" : "SENT", kind, chat.Title, text);
        return dryRun;
    }

    /// <summary>Лимит в сутки и тихие часы. В dry-run черновики идут в Telegram всегда.</summary>
    public async Task<bool> CanSendAsync(CancellationToken ct)
    {
        if (await settings.IsDryRunAsync(ct)) return true;
        var hour = ai.LocalNow().Hour;
        var quiet = _o.QuietHoursStart > _o.QuietHoursEnd
            ? hour >= _o.QuietHoursStart || hour < _o.QuietHoursEnd
            : hour >= _o.QuietHoursStart && hour < _o.QuietHoursEnd;
        if (quiet) return false;
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        return await db.SentLog.CountAsync(x => x.SentAt >= since && !x.DryRun, ct) < _o.MaxMessagesPerDay;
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
            db.Messages.Add(new StoredMessage { ChatId = chat.Id, Seq = ++seq, FromMe = m.FromMe, Text = m.Text });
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
            db.Messages.Add(new StoredMessage { ChatId = chat.Id, Seq = ++seq, FromMe = m.FromMe, Text = m.Text });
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
