using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow.Services;

namespace SocialAssistant.Workflow.Hubs;

/// <summary>
/// Единственная точка входа Chrome-расширения. Расширение не ходит в RabbitMQ:
/// сервер шлёт ему "Command", расширение отвечает и сообщает о событиях через "Event".
/// </summary>
public sealed class ExtensionHub(
    ExtensionClient ext, ExtEventHandler handler, IOptions<ExtensionOptions> options, ILogger<ExtensionHub> logger) : Hub
{
    public const string Path = "/hubs/extension";
    public const string CommandMethod = "Command";

    public override async Task OnConnectedAsync()
    {
        var token = Context.GetHttpContext()?.Request.Query["access_token"].ToString();
        if (string.IsNullOrEmpty(options.Value.Token) || token != options.Value.Token)
        {
            logger.LogWarning("Extension connection rejected: bad token");
            Context.Abort();
            return;
        }
        ext.Attach(Context.ConnectionId);
        logger.LogInformation("Extension connected ({Id})", Context.ConnectionId);
        await handler.OnExtensionConnectedAsync(Context.ConnectionAborted);
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        ext.Detach(Context.ConnectionId);
        logger.LogInformation("Extension disconnected ({Id})", Context.ConnectionId);
        return Task.CompletedTask;
    }

    /// <summary>Вызывается расширением: результат команды или событие.</summary>
    public Task Event(ExtEvent e)
    {
        if (!ext.IsCurrent(Context.ConnectionId)) return Task.CompletedTask;
        return handler.HandleAsync(e, Context.ConnectionAborted);
    }
}

public sealed class ExtensionOptions
{
    /// <summary>Общий секрет расширения (EXT_TOKEN в .env).</summary>
    public string Token { get; set; } = "";
}
