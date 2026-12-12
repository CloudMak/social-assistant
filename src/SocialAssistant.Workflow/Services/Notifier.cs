using System.Net;
using SocialAssistant.Contracts;

namespace SocialAssistant.Workflow.Services;

public sealed class Notifier(RabbitBus bus)
{
    public Task SendAsync(string html, CancellationToken ct = default) =>
        bus.PublishAsync(Queues.BotNotifications, new BotNotification(html), ct);

    public static string Esc(string s) => WebUtility.HtmlEncode(s);

    public static string ChatLink(string threadId, string title) =>
        $"<a href=\"https://www.instagram.com/direct/t/{Esc(threadId)}/\">{Esc(string.IsNullOrEmpty(title) ? threadId : title)}</a>";
}
