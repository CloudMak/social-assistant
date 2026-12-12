namespace SocialAssistant.Contracts;

/// <summary>Имена очередей. Создаются infra/rabbitmq/init.sh и при старте сервисов.</summary>
public static class Queues
{
    /// <summary>workflow → расширение.</summary>
    public const string ExtCommands = "ext.commands";
    /// <summary>расширение → workflow.</summary>
    public const string ExtEvents = "ext.events";
    /// <summary>Telegram-бот → workflow.</summary>
    public const string BotCommands = "bot.commands";
    /// <summary>workflow → Telegram-бот.</summary>
    public const string BotNotifications = "bot.notifications";

    public static readonly string[] All = [ExtCommands, ExtEvents, BotCommands, BotNotifications];
}
