using System.Globalization;

namespace SocialAssistant.Workflow.Services;

/// <summary>Подборка новостей для замечаний и откуда она взята.</summary>
public sealed record NewsDigest(string Text, string Source);

/// <summary>
/// Новости для замечаний «я заметил…». Веб-поиск — не больше N раз в сутки (по местному времени);
/// найденное T часов переиспользуется для всех контактов, ИИ каждому пересказывает по-своему.
/// Хранится в таблице Settings: news_text, news_at, news_day, news_count.
/// </summary>
public sealed class NewsService(SettingsStore settings, AiService ai, ILogger<NewsService> logger)
{
    /// <summary>Свежая подборка из кэша, без поиска (для вопросов «по событиям»).</summary>
    public async Task<string?> CachedAsync(CancellationToken ct)
    {
        var s = await settings.GetAllAsync(ct);
        var (text, at) = await ReadAsync(ct);
        return text is not null && DateTimeOffset.UtcNow - at < TimeSpan.FromHours(s.NewsCacheHours) ? text : null;
    }

    /// <summary>Подборка для замечания: кэш, иначе поиск (если лимит позволяет), иначе устаревший кэш. Null — новостей нет.</summary>
    public async Task<NewsDigest?> GetAsync(CancellationToken ct)
    {
        var s = await settings.GetAllAsync(ct);
        var (text, at) = await ReadAsync(ct);
        if (text is not null && DateTimeOffset.UtcNow - at < TimeSpan.FromHours(s.NewsCacheHours))
            return new NewsDigest(text, $"новости из кэша от {ai.ToLocal(at):dd.MM HH:mm}");

        var today = ai.LocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var count = await settings.GetRawAsync("news_day", ct) == today ? await settings.GetIntAsync("news_count", 0, ct) : 0;
        if (count < s.WebSearchPerDay)
        {
            // Попытку считаем до вызова: при постоянной ошибке не жжём деньги каждый цикл.
            await settings.SetRawAsync("news_day", today, ct);
            await settings.SetIntAsync("news_count", count + 1, ct);
            try
            {
                var found = await ai.SearchNewsAsync(ct);
                if (!string.IsNullOrWhiteSpace(found))
                {
                    await settings.SetRawAsync("news_text", found, ct);
                    await settings.SetRawAsync("news_at", DateTimeOffset.UtcNow.ToString("O"), ct);
                    logger.LogInformation("News web search {N}/{Max} today:\n{Text}", count + 1, s.WebSearchPerDay, found);
                    return new NewsDigest(found, $"новый веб-поиск, {count + 1} из {s.WebSearchPerDay} за сегодня");
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "News web search failed");
            }
        }
        return text is null ? null : new NewsDigest(text, $"лимит поисков исчерпан, старые новости от {ai.ToLocal(at):dd.MM HH:mm}");
    }

    private async Task<(string? Text, DateTimeOffset At)> ReadAsync(CancellationToken ct)
    {
        var text = await settings.GetRawAsync("news_text", ct);
        var at = DateTimeOffset.TryParse(await settings.GetRawAsync("news_at", ct), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t : DateTimeOffset.MinValue;
        return (string.IsNullOrWhiteSpace(text) ? null : text, at);
    }
}
