using System.Text;
using Microsoft.Extensions.Options;

namespace SocialAssistant.Workflow.Services;

/// <summary>Рассылка всем отслеживаемым: уникальный текст каждому, паузы между отправками. Из Telegram и веб-интерфейса.</summary>
public sealed class BroadcastService(WorkflowRunner runner, Notifier notifier, IOptions<WorkflowOptions> options, ILogger<BroadcastService> logger)
{
    /// <summary>Запускает рассылку в фоне; отчёт приходит в Telegram.</summary>
    public void Start(string intent, CancellationToken ct) => _ = Task.Run(() => RunAsync(intent, ct), ct);

    private async Task RunAsync(string intent, CancellationToken ct)
    {
        try
        {
            var (ok, total, report) = await runner.ExclusiveAsync(async sp =>
            {
                var tracking = sp.GetRequiredService<TrackingService>();
                var chatService = sp.GetRequiredService<ChatService>();
                var ai = sp.GetRequiredService<AiService>();
                var o = options.Value;
                var chats = await tracking.ActiveAsync(ct);
                var sent = 0;
                var sb = new StringBuilder();
                foreach (var chat in chats)
                {
                    try
                    {
                        var text = await ai.BroadcastAsync(intent, await chatService.RecentAsync(chat.Id, ct), await chatService.FactsAsync(chat.Id, ct), ct);
                        await chatService.SendAsync(chat, "broadcast", text, null, $"рассылка: {intent}", forceSend: false, ct);
                        sent++;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        logger.LogError(e, "Broadcast to {Thread} failed", chat.ThreadId);
                        sb.AppendLine($"✗ {Notifier.ChatLink(chat.ThreadId, chat.Title)}: {Notifier.Esc(e.Message)}");
                    }
                    await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(o.BroadcastMinDelaySeconds, o.BroadcastMaxDelaySeconds)), ct);
                }
                return (sent, chats.Count, sb.ToString());
            }, ct);
            await notifier.SendAsync($"📣 Рассылка завершена: {ok}/{total}\n{report}", ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Broadcast failed");
            await notifier.SendAsync($"⚠️ Рассылка упала: {Notifier.Esc(e.Message)}", ct);
        }
    }
}
