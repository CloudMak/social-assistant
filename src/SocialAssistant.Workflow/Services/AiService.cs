#pragma warning disable OPENAI001 // Responses API (веб-поиск) в SDK помечен как preview
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OpenAI.Chat;
using OpenAI.Responses;
using SocialAssistant.Workflow.Data;

namespace SocialAssistant.Workflow.Services;

public sealed record IncomingAnalysis(bool IsQuestion, bool IsPersonal, List<string> Facts);

/// <summary>Все обращения к OpenAI. Промпты держим здесь; персона, стиль и длина — из настроек.</summary>
public sealed class AiService(
    IOptions<OpenAIOptions> options, IOptions<WorkflowOptions> wf, IServiceScopeFactory scopes, ILogger<AiService> logger)
{
    /// <summary>Минимум сообщений переписки в каждом запросе к ИИ.</summary>
    public const int MinContext = 10;
    /// <summary>Сообщений в одном запросе при анализе всей истории.</summary>
    private const int FactsChunk = 150;

    private ResponsesClient? _responses;
    private ResponsesClient Responses => _responses ??= string.IsNullOrEmpty(options.Value.Endpoint)
        ? new ResponsesClient(options.Value.ApiKey)
        : new ResponsesClient(new System.ClientModel.ApiKeyCredential(options.Value.ApiKey),
            new ResponsesClientOptions { Endpoint = new Uri(options.Value.Endpoint) });

    private ChatClient? _client;
    private ChatClient Client => _client ??= string.IsNullOrEmpty(options.Value.Endpoint)
        ? new ChatClient(options.Value.Model, options.Value.ApiKey)
        : new ChatClient(options.Value.Model, new System.ClientModel.ApiKeyCredential(options.Value.ApiKey),
            new OpenAI.OpenAIClientOptions { Endpoint = new Uri(options.Value.Endpoint) });

    public async Task<IncomingAnalysis> AnalyzeAsync(IReadOnlyList<StoredMessage> history, CancellationToken ct)
    {
        var prompt =
            "Проанализируй последние входящие сообщения собеседника (помечены «Собеседник») в переписке ниже. " +
            "Верни JSON: {\"isQuestion\": bool — последнее входящее содержит вопрос ко мне, " +
            "\"isPersonal\": bool — вопрос касается моей личной информации (адрес, работа, доход, отношения, семья, номер телефона, планы встретиться и т.п.), " +
            "\"facts\": [string] — новые факты о собеседнике из его последних сообщений (кратко, по-русски, пустой массив если нет)}.\n\n" +
            Format(Last(history, MinContext));
        var text = await CompleteAsync([new UserChatMessage(prompt)], json: true, ct);
        try
        {
            using var doc = JsonDocument.Parse(text);
            var r = doc.RootElement;
            return new IncomingAnalysis(
                r.TryGetProperty("isQuestion", out var q) && q.GetBoolean(),
                r.TryGetProperty("isPersonal", out var p) && p.GetBoolean(),
                Strings(r, "facts"));
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Bad analysis JSON: {Text}", text);
            return new IncomingAnalysis(false, false, []);
        }
    }

    /// <summary>Факты о собеседнике из всей переписки, кроме уже известных. История идёт частями.</summary>
    public async Task<List<string>> ExtractFactsAsync(IReadOnlyList<StoredMessage> history, IReadOnlyList<string> known, CancellationToken ct)
    {
        var all = new List<string>(known);
        var added = new List<string>();
        for (var i = 0; i < history.Count; i += FactsChunk)
        {
            var chunk = history.Skip(i).Take(FactsChunk).ToList();
            var prompt =
                "Ниже часть моей переписки с собеседником. Выпиши факты о собеседнике (не обо мне): кто он, чем занимается, " +
                "где живёт и бывал, интересы, планы, предпочтения, важные даты, люди в его жизни. Кратко, по-русски, каждый факт отдельной строкой. " +
                "Не повторяй уже известные факты и не выдумывай. " +
                "Верни JSON: {\"facts\": [string]}.\n\n" +
                (all.Count > 0 ? "Уже известно:\n- " + string.Join("\n- ", all) + "\n\n" : "") +
                "Переписка (старые сверху):\n" + Format(chunk);
            var text = await CompleteAsync([new UserChatMessage(prompt)], json: true, ct);
            try
            {
                using var doc = JsonDocument.Parse(text);
                foreach (var f in Strings(doc.RootElement, "facts"))
                {
                    if (all.Any(k => string.Equals(k, f, StringComparison.OrdinalIgnoreCase))) continue;
                    all.Add(f);
                    added.Add(f);
                }
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Bad facts JSON: {Text}", text);
            }
        }
        return added;
    }

    public Task<string> AnswerAsync(IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct) =>
        GenerateAsync("Ответь на последний вопрос собеседника.", Last(history, 20), facts, ct);

    public Task<string> EvadeAsync(IReadOnlyList<StoredMessage> history, CancellationToken ct) =>
        GenerateAsync(
            "Собеседник задал личный вопрос. Мягко и дружелюбно уйди от ответа, не раскрывая информации, " +
            "и переведи разговор на собеседника встречным вопросом.",
            Last(history, MinContext), [], ct);

    public Task<string> CommentAsync(IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct) =>
        GenerateAsync("Напиши короткий живой комментарий к последним сообщениям, без вопроса.", Last(history, MinContext), facts, ct);

    public Task<string> ContextQuestionAsync(IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct) =>
        GenerateAsync("Задай один интересный вопрос, продолжающий тему разговора или раскрывающий собеседника.", Last(history, 20), facts, ct);

    public Task<string> EventQuestionAsync(
        IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, string? news, CancellationToken ct)
    {
        var now = LocalNow();
        var task = $"Сегодня {now:dd.MM.yyyy, dddd}. Задай один вопрос, связанный с жизнью в городе {wf.Value.City}: сезон, погода, праздники, " +
            "места, события этого времени года — или с личностью собеседника по известным фактам. Не повторяй темы из переписки.";
        if (!string.IsNullOrWhiteSpace(news)) task += "\n\nМожно опереться на одно из свежих событий:\n" + news;
        return GenerateAsync(task, Last(history, MinContext), facts, ct);
    }

    /// <summary>Замечание «я заметил…» по одной новости из подборки, подходящей этому собеседнику.</summary>
    public Task<string> RemarkAsync(IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, string news, CancellationToken ct) =>
        GenerateAsync(
            "Переписка затихла. Напиши короткое замечание в духе «я заметил…» / «кстати, видел…» про одну новость, событие " +
            "или интересный факт из подборки ниже — выбери то, что ближе этому собеседнику по фактам и переписке. " +
            "Перескажи своими словами, не копируй. Не бери темы, которые уже были в переписке.\n\nПодборка:\n" + news,
            Last(history, MinContext), facts, ct);

    /// <summary>
    /// Подборка свежих новостей и событий через веб-поиск OpenAI. Дорого — вызывается с лимитом в день,
    /// результат переиспользуется для других контактов (NewsService).
    /// </summary>
    public async Task<string> SearchNewsAsync(CancellationToken ct)
    {
        var now = LocalNow();
        var prompt =
            $"Сегодня {now:dd.MM.yyyy}. Найди в интернете 6–8 свежих (за последние дни) новостей и событий, о которых интересно " +
            $"упомянуть в переписке с новым знакомым в городе {wf.Value.City}: события, фестивали, открытия мест, выставки, " +
            "нетворкинги и встречи (в том числе для экспатов и предпринимателей), заметные новости мира и интересные факты. " +
            "Без политики, катастроф и криминала. Каждый пункт — с новой строки, начиная с «- », 1–2 предложения по-русски, " +
            "с датой или сроком, если есть. Без ссылок и без вступления.";
        var opts = new CreateResponseOptions(options.Value.Model, [ResponseItem.CreateUserMessageItem(prompt)]);
        opts.Tools.Add(ResponseTool.CreateWebSearchTool());
        ResponseResult r = await Responses.CreateResponseAsync(opts, ct);
        return r.GetOutputText().Trim();
    }

    public Task<string> RephraseTemplateAsync(string template, IReadOnlyList<StoredMessage> history, CancellationToken ct) =>
        GenerateAsync($"Задай этот вопрос своими словами, естественно вписав в разговор: «{template}».", Last(history, MinContext), [], ct);

    public Task<string> BroadcastAsync(string intent, IReadOnlyList<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct) =>
        GenerateAsync(
            $"Мне нужно донести до собеседника следующее (вопрос или информация): «{intent}». " +
            "Сформулируй уникальное сообщение под этого конкретного человека и контекст переписки.",
            Last(history, MinContext), facts, ct);

    private static IEnumerable<StoredMessage> Last(IReadOnlyList<StoredMessage> history, int n) => history.TakeLast(Math.Max(n, MinContext));

    private async Task<string> SystemPromptAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var s = await scope.ServiceProvider.GetRequiredService<SettingsStore>().GetAllAsync(ct);
        var sb = new StringBuilder(s.Persona.Trim());
        if (!string.IsNullOrWhiteSpace(s.Style)) sb.Append("\n\nСтиль: ").Append(s.Style.Trim());
        sb.Append($"\n\nДлина сообщения: от {s.WordsMin} до {s.WordsMax} слов.");
        sb.Append("\nВерни только текст сообщения.");
        return sb.ToString();
    }

    private async Task<string> GenerateAsync(string task, IEnumerable<StoredMessage> history, IReadOnlyList<ContactFact> facts, CancellationToken ct)
    {
        var sb = new StringBuilder();
        if (facts.Count > 0) sb.AppendLine("Что известно о собеседнике:\n- " + string.Join("\n- ", facts.Select(f => f.Fact))).AppendLine();
        sb.AppendLine("Переписка (старые сверху):").AppendLine(Format(history)).AppendLine().Append("Задача: ").Append(task);
        var text = await CompleteAsync([new SystemChatMessage(await SystemPromptAsync(ct)), new UserChatMessage(sb.ToString())], json: false, ct);
        return text.Trim().Trim('"', '«', '»');
    }

    /// <summary>Проверка ключа и модели: короткий запрос без контекста.</summary>
    public Task<string> PingAsync(CancellationToken ct) =>
        CompleteAsync([new UserChatMessage("Ответь одним словом: ок")], json: false, ct);

    private async Task<string> CompleteAsync(IEnumerable<ChatMessage> messages, bool json, CancellationToken ct)
    {
        var opts = new ChatCompletionOptions();
        if (json) opts.ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat();
        ChatCompletion c = await Client.CompleteChatAsync(messages, opts, ct);
        return c.Content.Count > 0 ? c.Content[0].Text : "";
    }

    private static List<string> Strings(JsonElement root, string name) =>
        root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(x => x.GetString()?.Trim() ?? "").Where(x => x.Length > 0).ToList()
            : [];

    private static string Format(IEnumerable<StoredMessage> history) =>
        string.Join("\n", history.Select(m => $"{(m.FromMe ? "Я" : "Собеседник")}: {m.Text}"));

    public DateTime LocalNow() => ToLocal(DateTimeOffset.UtcNow);

    public DateTime ToLocal(DateTimeOffset t) =>
        TimeZoneInfo.ConvertTime(t, TimeZoneInfo.FindSystemTimeZoneById(wf.Value.TimeZone)).DateTime;
}
