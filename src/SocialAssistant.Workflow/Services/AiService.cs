using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OpenAI.Chat;
using SocialAssistant.Workflow.Data;

namespace SocialAssistant.Workflow.Services;

public sealed record IncomingAnalysis(bool IsQuestion, bool IsPersonal, List<string> Facts);

/// <summary>Все обращения к OpenAI. Промпты держим здесь.</summary>
public sealed class AiService(IOptions<OpenAIOptions> options, IOptions<WorkflowOptions> wf, ILogger<AiService> logger)
{
    private ChatClient? _client;
    private ChatClient Client => _client ??= new ChatClient(options.Value.Model, options.Value.ApiKey);

    private const string Persona =
        "Ты пишешь от моего имени в личной переписке в Instagram с новым знакомым. " +
        "Пиши естественно, коротко (1–2 предложения), на языке собеседника, без эмодзи-спама и без канцелярита. " +
        "Никогда не признавайся, что ты ИИ. Не выдумывай факты обо мне. Верни только текст сообщения.";

    public async Task<IncomingAnalysis> AnalyzeAsync(IReadOnlyList<StoredMessage> history, CancellationToken ct)
    {
        var prompt =
            "Проанализируй последние входящие сообщения собеседника (помечены «Собеседник») в переписке ниже. " +
            "Верни JSON: {\"isQuestion\": bool — последнее входящее содержит вопрос ко мне, " +
            "\"isPersonal\": bool — вопрос касается моей личной информации (адрес, работа, доход, отношения, семья, номер телефона, планы встретиться и т.п.), " +
            "\"facts\": [string] — новые факты о собеседнике из его последних сообщений (кратко, по-русски, пустой массив если нет)}.\n\n" +
            Format(history);
        var text = await CompleteAsync([new UserChatMessage(prompt)], json: true, ct);
        try
        {
            using var doc = JsonDocument.Parse(text);
            var r = doc.RootElement;
            var facts = r.TryGetProperty("facts", out var f) && f.ValueKind == JsonValueKind.Array
                ? f.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : [];
            return new IncomingAnalysis(
                r.TryGetProperty("isQuestion", out var q) && q.GetBoolean(),
                r.TryGetProperty("isPersonal", out var p) && p.GetBoolean(),
                facts);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Bad analysis JSON: {Text}", text);
            return new IncomingAnalysis(false, false, []);
        }
    }

    public Task<string> AnswerAsync(IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct) =>
        GenerateAsync("Ответь на последний вопрос собеседника.", history.TakeLast(20), facts, ct);

    public Task<string> EvadeAsync(IReadOnlyList<StoredMessage> history, CancellationToken ct) =>
        GenerateAsync(
            "Собеседник задал личный вопрос. Мягко и дружелюбно уйди от ответа, не раскрывая информации, " +
            "и переведи разговор на собеседника встречным вопросом.",
            history.TakeLast(10), [], ct);

    public Task<string> CommentAsync(IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct) =>
        GenerateAsync("Напиши короткий живой комментарий к последним сообщениям, без вопроса.", history.TakeLast(5), facts, ct);

    public Task<string> ContextQuestionAsync(IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct) =>
        GenerateAsync("Задай один интересный вопрос, продолжающий тему разговора или раскрывающий собеседника.", history.TakeLast(20), facts, ct);

    public Task<string> EventQuestionAsync(IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct)
    {
        var now = LocalNow();
        return GenerateAsync(
            $"Сегодня {now:dd.MM.yyyy, dddd}. Задай один вопрос, связанный с жизнью в городе {wf.Value.City}: сезон, погода, праздники, " +
            "места, события этого времени года — или с личностью собеседника по известным фактам. Не повторяй темы из переписки.",
            history.TakeLast(10), facts, ct);
    }

    public Task<string> RephraseTemplateAsync(string template, IReadOnlyList<StoredMessage> history, CancellationToken ct) =>
        GenerateAsync($"Задай этот вопрос своими словами, естественно вписав в разговор: «{template}».", history.TakeLast(5), [], ct);

    public Task<string> BroadcastAsync(string intent, IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct) =>
        GenerateAsync(
            $"Мне нужно донести до собеседника следующее (вопрос или информация): «{intent}». " +
            "Сформулируй уникальное сообщение под этого конкретного человека и контекст переписки.",
            history.TakeLast(10), facts, ct);

    private async Task<string> GenerateAsync(string task, IEnumerable<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct)
    {
        var sb = new StringBuilder();
        if (facts.Count > 0) sb.AppendLine("Что известно о собеседнике:\n- " + string.Join("\n- ", facts.Select(f => f.Fact))).AppendLine();
        sb.AppendLine("Переписка (старые сверху):").AppendLine(Format(history)).AppendLine().Append("Задача: ").Append(task);
        var text = await CompleteAsync([new SystemChatMessage(Persona), new UserChatMessage(sb.ToString())], json: false, ct);
        return text.Trim().Trim('"', '«', '»');
    }

    private async Task<string> CompleteAsync(IEnumerable<ChatMessage> messages, bool json, CancellationToken ct)
    {
        var opts = new ChatCompletionOptions();
        if (json) opts.ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat();
        ChatCompletion c = await Client.CompleteChatAsync(messages, opts, ct);
        return c.Content.Count > 0 ? c.Content[0].Text : "";
    }

    private static string Format(IEnumerable<StoredMessage> history) =>
        string.Join("\n", history.Select(m => $"{(m.FromMe ? "Я" : "Собеседник")}: {m.Text}"));

    public DateTime LocalNow() =>
        TimeZoneInfo.ConvertTime(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(wf.Value.TimeZone));
}
