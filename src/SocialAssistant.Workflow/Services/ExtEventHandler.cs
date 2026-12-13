using System.Text.Json;
using SocialAssistant.Contracts;

namespace SocialAssistant.Workflow.Services;

/// <summary>События от расширения: ответы на команды, кнопка «+ ИИ», сломанные селекторы.</summary>
public sealed class ExtEventHandler(
    ExtensionClient ext, IServiceScopeFactory scopes, LoopSignal signal, Notifier notifier, ILogger<ExtEventHandler> logger)
{
    public async Task OnExtensionConnectedAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var proxy = await scope.ServiceProvider.GetRequiredService<SettingsStore>().GetProxyAsync(ct);
        await ext.FireAsync(ExtCommandTypes.SetProxy, new SetProxyArgs(proxy), ct);
        await scope.ServiceProvider.GetRequiredService<TrackingService>().PushToExtensionAsync(ct);
        signal.Wake(); // сразу пройти чаты, не дожидаясь следующего интервала
    }

    public async Task HandleAsync(ExtEvent e, CancellationToken ct)
    {
        switch (e.Type)
        {
            case ExtEventTypes.Result:
                ext.Complete(e);
                break;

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

            case ExtEventTypes.Log when e.Payload is { } p:
            {
                var l = p.Deserialize<ExtLogEntry>(Json.Options)!;
                var level = l.Level switch { "error" => LogLevel.Error, "warn" => LogLevel.Warning, _ => LogLevel.Information };
                logger.Log(level, "[ext:{Source}] {Message}", l.Source, l.Message);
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
