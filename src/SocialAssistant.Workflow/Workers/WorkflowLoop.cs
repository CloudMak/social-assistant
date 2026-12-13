using SocialAssistant.Workflow.Services;

namespace SocialAssistant.Workflow.Workers;

/// <summary>Основной цикл: каждые N секунд (случайно между min и max) проходит по отслеживаемым чатам.</summary>
public sealed class WorkflowLoop(
    IServiceScopeFactory scopes, LoopSignal signal, ExtensionClient ext, WorkflowRunner runner, ILogger<WorkflowLoop> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var run = true;
        var cycleEnd = DateTimeOffset.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            int min, max;
            bool paused;
            using (var scope = scopes.CreateScope())
            {
                var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
                (min, max) = await settings.GetIntervalAsync(ct);
                paused = await settings.IsPausedAsync(ct);
            }
            if (run)
            {
                // Без браузера цикл не запускаем: при подключении он разбудит цикл (ExtEventHandler).
                if (!ext.IsConnected) logger.LogInformation("Extension not connected, waiting");
                else if (!paused) await runner.RunAsync(null, RunMode.Loop, notifyErrors: true, ct);
                cycleEnd = DateTimeOffset.UtcNow;
            }
            // Интервал считается от конца прошлого прохода; новые настройки только пересчитывают ожидание.
            var delay = cycleEnd + TimeSpan.FromSeconds(Random.Shared.Next(min, Math.Max(min, max) + 1)) - DateTimeOffset.UtcNow;
            if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
            logger.LogInformation("Next cycle in {Delay:mm\\:ss} (interval {Min}–{Max} s)", delay, min, max);
            run = await signal.WaitAsync(delay, ct);
        }
    }
}
