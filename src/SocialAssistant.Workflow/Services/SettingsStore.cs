using System.Globalization;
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
    int WordsMax);

public sealed class SettingsStore(AppDb db, IOptions<WorkflowOptions> options)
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
            await GetIntAsync("words_max", 25, ct));
    }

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

        await SetBoolAsync("paused", s.Paused, ct);
        await SetBoolAsync("dryrun", s.DryRun, ct);
        await SetIntervalAsync(s.IntervalMinSeconds, s.IntervalMaxSeconds, ct);
        await SetIntAsync("chat_delay", s.ChatDelaySeconds, ct);
        await SetAsync("persona", s.Persona.Trim(), ct);
        await SetAsync("style", (s.Style ?? "").Trim(), ct);
        await SetIntAsync("words_min", s.WordsMin, ct);
        await SetIntAsync("words_max", s.WordsMax, ct);
        return null;
    }
}
