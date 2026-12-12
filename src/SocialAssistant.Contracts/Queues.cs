namespace SocialAssistant.Contracts;

/// <summary>Очереди RabbitMQ (только Telegram-бот ↔ workflow). Расширение подключается к workflow по SignalR.</summary>
public static class Queues
{
    /// <summary>Telegram-бот → workflow.</summary>
    public const string BotCommands = "bot.commands";
    /// <summary>workflow → Telegram-бот.</summary>
    public const string BotNotifications = "bot.notifications";

    public static readonly string[] All = [BotCommands, BotNotifications];
}
