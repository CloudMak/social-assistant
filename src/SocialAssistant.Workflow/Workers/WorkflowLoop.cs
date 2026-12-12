using SocialAssistant.Workflow.Services;

namespace SocialAssistant.Workflow.Workers;

/// <summary>Основной цикл: каждые N секунд (случайно между min и max) проходит по отслеживаемым чатам.</summary>
public sealed class WorkflowLoop(
    IServiceScopeFactory scopes, LoopSignal signal, ExtensionClient ext, Notifier notifier, ILogger<WorkflowLoop> logger)
    : BackgroundService
{
    private string? _lastError;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            int min, max;
            using (var scope = scopes.CreateScope())
            {
                var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
                (min, max) = await settings.GetIntervalAsync(ct);
                // Без расширения цикл не запускаем: при подключении оно разбудит цикл (ExtEventHandler).
                if (!ext.IsConnected) logger.LogInformation("Extension not connected, waiting");
                else if (!await settings.IsPausedAsync(ct)) await RunOnceAsync(scope.ServiceProvider, ct);
            }
            var delay = TimeSpan.FromSeconds(Random.Shared.Next(min, Math.Max(min, max) + 1));
            logger.LogDebug("Next cycle in {Delay}", delay);
            await signal.WaitAsync(delay, ct);
        }
    }

    private async Task RunOnceAsync(IServiceProvider sp, CancellationToken ct)
    {
        var tracking = sp.GetRequiredService<TrackingService>();
        var chatService = sp.GetRequiredService<ChatService>();
        foreach (var chat in await tracking.ActiveAsync(ct))
        {
            try
            {
                await chatService.ProcessAsync(chat, ct);
                _lastError = null;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Chat {Thread} failed", chat.ThreadId);
                // Не засыпаем Telegram одинаковыми ошибками каждый цикл.
                if (_lastError != e.Message)
                {
                    _lastError = e.Message;
                    await notifier.SendAsync($"⚠️ Ошибка в чате {Notifier.ChatLink(chat.ThreadId, chat.Title)}: {Notifier.Esc(e.Message)}", ct);
                }
                if (e is ExtensionException) return; // расширение недоступно — остальные чаты тоже не пройдут
            }
        }
    }
}
