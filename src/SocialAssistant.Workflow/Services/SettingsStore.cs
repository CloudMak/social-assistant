using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SocialAssistant.Workflow.Data;

namespace SocialAssistant.Workflow.Services;

/// <summary>Переключатели, которые меняются из Telegram: pause, dry-run.</summary>
public sealed class SettingsStore(AppDb db, IOptions<WorkflowOptions> options)
{
    public async Task<bool> GetBoolAsync(string key, bool fallback, CancellationToken ct)
    {
        var s = await db.Settings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == key, ct);
        return s is null ? fallback : bool.Parse(s.Value);
    }

    public async Task SetBoolAsync(string key, bool value, CancellationToken ct)
    {
        var s = await db.Settings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (s is null) db.Settings.Add(new Setting { Key = key, Value = value.ToString() });
        else s.Value = value.ToString();
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> GetIntAsync(string key, int fallback, CancellationToken ct)
    {
        var s = await db.Settings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == key, ct);
        return s is null ? fallback : int.Parse(s.Value);
    }

    public async Task SetIntAsync(string key, int value, CancellationToken ct)
    {
        var s = await db.Settings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (s is null) db.Settings.Add(new Setting { Key = key, Value = value.ToString() });
        else s.Value = value.ToString();
        await db.SaveChangesAsync(ct);
    }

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
}
