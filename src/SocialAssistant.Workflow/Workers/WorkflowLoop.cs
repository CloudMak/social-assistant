using SocialAssistant.Workflow.Services;

namespace SocialAssistant.Workflow.Workers;

/// <summary>Основной цикл: каждые N секунд (случайно между min и max) проходит по отслеживаемым чатам.</summary>
public sealed class WorkflowLoop(
    IServiceScopeFactory scopes, LoopSignal signal, ExtensionClient ext, WorkflowRunner runner, ILogger<WorkflowLoop> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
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
            // Без браузера цикл не запускаем: при подключении он разбудит цикл (ExtEventHandler).
            if (!ext.IsConnected) logger.LogInformation("Extension not connected, waiting");
            else if (!paused) await runner.RunAsync(null, RunMode.Normal, notifyErrors: true, ct);
            var delay = TimeSpan.FromSeconds(Random.Shared.Next(min, Math.Max(min, max) + 1));
            logger.LogDebug("Next cycle in {Delay}", delay);
            await signal.WaitAsync(delay, ct);
        }
    }
}
