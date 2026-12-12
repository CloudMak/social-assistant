using System.Text.Json;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow.Services;

namespace SocialAssistant.Workflow.Workers;

/// <summary>Читает ext.events: ответы на команды и события расширения.</summary>
public sealed class ExtEventsConsumer(
    RabbitBus bus, ExtensionClient ext, IServiceScopeFactory scopes, Notifier notifier, ILogger<ExtEventsConsumer> logger)
    : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct) =>
        bus.SubscribeAsync<ExtEvent>(Queues.ExtEvents, HandleAsync, ct);

    private async Task HandleAsync(ExtEvent e, CancellationToken ct)
    {
        switch (e.Type)
        {
            case ExtEventTypes.Result:
                ext.Complete(e);
                break;

            case ExtEventTypes.ExtensionStarted:
            {
                logger.LogInformation("Extension connected");
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<TrackingService>().PushToExtensionAsync(ct);
                break;
            }

            case ExtEventTypes.TrackToggle when e.Payload is { } p:
            {
                var t = p.Deserialize<TrackToggle>(Json.Options)!;
                using var scope = scopes.CreateScope();
                var tracking = scope.ServiceProvider.GetRequiredService<TrackingService>();
                if (t.Track)
                {
                    var chat = await tracking.TrackAsync(t.ThreadId, t.Title, ct);
                    await notifier.SendAsync($"➕ Отслеживается: {Notifier.ChatLink(chat.ThreadId, chat.Title)}", ct);
                }
                else
                {
                    var chat = await tracking.UntrackAsync(t.ThreadId, ct);
                    await notifier.SendAsync($"➖ Больше не отслеживается: {Notifier.ChatLink(t.ThreadId, chat?.Title ?? t.Title)}", ct);
                }
                break;
            }

            case ExtEventTypes.SelectorBroken:
                await notifier.SendAsync($"🛠 Сломался селектор Instagram: <code>{Notifier.Esc(e.Payload?.ToString() ?? "")}</code>\nНужно поправить extension/src/selectors.ts", ct);
                break;

            default:
                logger.LogWarning("Unknown extension event {Type}", e.Type);
                break;
        }
    }
}
