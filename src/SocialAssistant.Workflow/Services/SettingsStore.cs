using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SocialAssistant.Workflow.Data;

namespace SocialAssistant.Workflow.Services;

/// <summary>Настройки ассистента: меняются из веб-интерфейса и Telegram, хранятся в таблице Settings.</summary>
public sealed record AppSettings(
    bool Paused,
    bool DryRun,
    int IntervalMinSeconds,
    int IntervalMaxSeconds,
    int ChatDelaySeconds,
    string Persona,
    string Style,
    int WordsMin,
    int WordsMax,
    bool SilentAfterMyQuestion,
    int IdleHours,
    int MaxConsecutiveOwn,
    int QuietHoursStart,
    int QuietHoursEnd,
    int MaxMessagesPerDay,
    int WebSearchPerDay,
    int NewsCacheHours,
    int WeightContext,
    int WeightEvent,
    int WeightList,
    string InstagramProxy = "");

public sealed partial class SettingsStore(AppDb db, IOptions<WorkflowOptions> options)
{
    public const string DefaultPersona =
        "Ты пишешь от моего имени в личной переписке в Instagram с новым знакомым. " +
        "Пиши естественно, на языке собеседника, без эмодзи-спама и без канцелярита. " +
        "Никогда не признавайся, что ты ИИ. Не выдумывай факты обо мне.";

    public const int ChatDelayMax = 120;
    public const int WordsCeiling = 200;

    private async Task<string?> GetAsync(string key, CancellationToken ct) =>
        (await db.Settings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == key, ct))?.Value;

    private async Task SetAsync(string key, string value, CancellationToken ct)
    {
        var s = await db.Settings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (s is null) db.Settings.Add(new Setting { Key = key, Value = value });
        else s.Value = value;
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> GetBoolAsync(string key, bool fallback, CancellationToken ct) =>
        await GetAsync(key, ct) is { } v ? bool.Parse(v) : fallback;

    public Task SetBoolAsync(string key, bool value, CancellationToken ct) => SetAsync(key, value.ToString(), ct);

    public async Task<int> GetIntAsync(string key, int fallback, CancellationToken ct) =>
        await GetAsync(key, ct) is { } v ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;

    public Task SetIntAsync(string key, int value, CancellationToken ct) =>
        SetAsync(key, value.ToString(CultureInfo.InvariantCulture), ct);

    public async Task<string> GetStringAsync(string key, string fallback, CancellationToken ct) =>
        await GetAsync(key, ct) ?? fallback;

    public async Task<(int Min, int Max)> GetIntervalAsync(CancellationToken ct) =>
        (await GetIntAsync("interval_min", options.Value.MinIntervalSeconds, ct),
         await GetIntAsync("interval_max", options.Value.MaxIntervalSeconds, ct));

    public async Task SetIntervalAsync(int min, int max, CancellationToken ct)
    {
        await SetIntAsync("interval_min", min, ct);
        await SetIntAsync("interval_max", max, ct);
    }

    public Task<bool> IsPausedAsync(CancellationToken ct) => GetBoolAsync("paused", false, ct);
    public Task<bool> IsDryRunAsync(CancellationToken ct) => GetBoolAsync("dryrun", options.Value.DryRun, ct);
    public Task<int> GetChatDelayAsync(CancellationToken ct) => GetIntAsync("chat_delay", options.Value.ChatDelaySeconds, ct);

    public Task<string> GetProxyAsync(CancellationToken ct) => GetStringAsync("instagram_proxy", "", ct);

    /// <summary>Проверяет адрес прокси. Пусто — без прокси. Возвращает текст ошибки или null.</summary>
    public static string? ValidateProxy(string? proxy)
    {
        if (string.IsNullOrWhiteSpace(proxy)) return null;
        var m = ProxyFormat().Match(proxy.Trim());
        if (!m.Success) return "Прокси: http://[логин:пароль@]хост:порт, https://… или socks5://хост:порт.";
        if (m.Groups["scheme"].Value == "socks5" && m.Groups["auth"].Success) return "Прокси: Chromium не поддерживает логин и пароль для socks5, используй http-прокси.";
        return null;
    }

    [GeneratedRegex(@"^(?<scheme>https?|socks5)://(?<auth>[^@/\s]+@)?[^:/@\s]+:\d{1,5}/?$")]
    private static partial Regex ProxyFormat();

    public async Task<AppSettings> GetAllAsync(CancellationToken ct)
    {
        var (min, max) = await GetIntervalAsync(ct);
        return new AppSettings(
            await IsPausedAsync(ct),
            await IsDryRunAsync(ct),
            min,
            max,
            await GetChatDelayAsync(ct),
            await GetStringAsync("persona", DefaultPersona, ct),
            await GetStringAsync("style", "", ct),
            await GetIntAsync("words_min", 3, ct),
            await GetIntAsync("words_max", 25, ct),
            await GetBoolAsync("silent_after_question", true, ct),
            await GetIntAsync("idle_hours", 24, ct),
            await GetIntAsync("max_own", 5, ct),
            await GetIntAsync("quiet_start", 23, ct),
            await GetIntAsync("quiet_end", 9, ct),
            await GetIntAsync("daily_limit", 50, ct),
            await GetIntAsync("web_search_per_day", 2, ct),
            await GetIntAsync("news_cache_hours", 12, ct),
            await GetIntAsync("weight_context", 50, ct),
            await GetIntAsync("weight_event", 30, ct),
            await GetIntAsync("weight_list", 20, ct),
            await GetProxyAsync(ct));
    }

    public Task<string> GetRawAsync(string key, CancellationToken ct) => GetStringAsync(key, "", ct);
    public Task SetRawAsync(string key, string value, CancellationToken ct) => SetAsync(key, value, ct);

    /// <summary>Проверяет и сохраняет все настройки. Возвращает текст ошибки или null.</summary>
    public async Task<string?> SaveAllAsync(AppSettings s, CancellationToken ct)
    {
        if (s.IntervalMinSeconds < WorkflowOptions.IntervalFloorSeconds || s.IntervalMaxSeconds > WorkflowOptions.IntervalCeilingSeconds
            || s.IntervalMinSeconds > s.IntervalMaxSeconds)
            return $"Интервал: от {WorkflowOptions.IntervalFloorSeconds} до {WorkflowOptions.IntervalCeilingSeconds} с, «от» не больше «до».";
        if (s.ChatDelaySeconds < 0 || s.ChatDelaySeconds > ChatDelayMax)
            return $"Пауза между чатами: от 0 до {ChatDelayMax} с.";
        if (s.WordsMin < 1 || s.WordsMax > WordsCeiling || s.WordsMin > s.WordsMax)
            return $"Длина сообщения: от 1 до {WordsCeiling} слов, «от» не больше «до».";
        if (string.IsNullOrWhiteSpace(s.Persona)) return "Персона не может быть пустой.";
        if (s.IdleHours is < 1 or > 720) return "Тишина в чате: от 1 до 720 ч.";
        if (s.MaxConsecutiveOwn is < 1 or > 50) return "Моих сообщений подряд: от 1 до 50.";
        if (s.QuietHoursStart is < 0 or > 23 || s.QuietHoursEnd is < 0 or > 23) return "Тихие часы: от 0 до 23.";
        if (s.MaxMessagesPerDay is < 0 or > 1000) return "Лимит сообщений в сутки: от 0 до 1000.";
        if (s.WebSearchPerDay is < 0 or > 50) return "Веб-поисков в день: от 0 до 50.";
        if (s.NewsCacheHours is < 1 or > 168) return "Новости переиспользуются: от 1 до 168 ч.";
        if (s.WeightContext < 0 || s.WeightEvent < 0 || s.WeightList < 0 || s.WeightContext + s.WeightEvent + s.WeightList == 0)
            return "Веса вопросов: не меньше 0, хотя бы один больше 0.";
        if (ValidateProxy(s.InstagramProxy) is { } proxyError) return proxyError;

        await SetBoolAsync("paused", s.Paused, ct);
        await SetBoolAsync("dryrun", s.DryRun, ct);
        await SetIntervalAsync(s.IntervalMinSeconds, s.IntervalMaxSeconds, ct);
        await SetIntAsync("chat_delay", s.ChatDelaySeconds, ct);
        await SetAsync("persona", s.Persona.Trim(), ct);
        await SetAsync("style", (s.Style ?? "").Trim(), ct);
        await SetIntAsync("words_min", s.WordsMin, ct);
        await SetIntAsync("words_max", s.WordsMax, ct);
        await SetBoolAsync("silent_after_question", s.SilentAfterMyQuestion, ct);
        await SetIntAsync("idle_hours", s.IdleHours, ct);
        await SetIntAsync("max_own", s.MaxConsecutiveOwn, ct);
        await SetIntAsync("quiet_start", s.QuietHoursStart, ct);
        await SetIntAsync("quiet_end", s.QuietHoursEnd, ct);
        await SetIntAsync("daily_limit", s.MaxMessagesPerDay, ct);
        await SetIntAsync("web_search_per_day", s.WebSearchPerDay, ct);
        await SetIntAsync("news_cache_hours", s.NewsCacheHours, ct);
        await SetIntAsync("weight_context", s.WeightContext, ct);
        await SetIntAsync("weight_event", s.WeightEvent, ct);
        await SetIntAsync("weight_list", s.WeightList, ct);
        await SetAsync("instagram_proxy", (s.InstagramProxy ?? "").Trim(), ct);
        return null;
    }
}
