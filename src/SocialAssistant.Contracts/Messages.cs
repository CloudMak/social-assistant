using System.Text.Json;
using System.Text.Json.Serialization;

namespace SocialAssistant.Contracts;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

// ---------- Workflow ↔ Chrome extension, SignalR /hubs/extension (формат совпадает с extension/src/protocol.ts) ----------

/// <summary>Команда расширению: ping, read_chats, read_messages, send_message.</summary>
public sealed record ExtCommand(string Type, string CorrelationId, object? Payload = null);

/// <summary>Событие расширения: result (ответ на команду), selector_broken, extension_started.</summary>
public sealed record ExtEvent(string Type, string? CorrelationId, bool? Ok, string? Error, JsonElement? Payload);

public static class ExtCommandTypes
{
    public const string Ping = "ping";
    public const string ReadChats = "read_chats";
    public const string ReadMessages = "read_messages";
    /// <summary>Вся история чата: расширение прокручивает ленту вверх до начала.</summary>
    public const string ReadAllMessages = "read_all_messages";
    public const string SendMessage = "send_message";
    public const string SetTracked = "set_tracked";
    /// <summary>Прокси для Instagram: браузер перезапускается, если значение изменилось.</summary>
    public const string SetProxy = "set_proxy";
}

public static class ExtEventTypes
{
    public const string Result = "result";
    public const string SelectorBroken = "selector_broken";
    public const string TrackToggle = "track_toggle";
    public const string Log = "log";
}

public sealed record ReadMessagesArgs(string ThreadId, int Limit);
public sealed record ReadAllMessagesArgs(string ThreadId, int Max);
public sealed record SendMessageArgs(string ThreadId, string Text);
public sealed record ChatInfo(string ThreadId, string Title);
/// <summary>SentAt — время из разделителя с датой в ленте Instagram (начало группы сообщений), если найден.</summary>
public sealed record ChatMessageDto(bool FromMe, string Text, DateTimeOffset? SentAt = null);
public sealed record ReadMessagesResult(string ThreadId, string Title, List<ChatMessageDto> Messages);

// ---------- Telegram-бот ↔ Workflow ----------

/// <summary>Команда владельца из Telegram. Name без слеша: chats, track, untrack, broadcast, pause, resume, dryrun, status.</summary>
public sealed record BotCommand(string Name, string Args);

/// <summary>Уведомление владельцу в Telegram. Text — HTML-разметка Telegram.</summary>
public sealed record BotNotification(string Text);

/// <summary>Полный список отслеживаемых тредов для кнопок в расширении.</summary>
public sealed record SetTrackedArgs(List<string> ThreadIds);

/// <summary>Прокси браузера для Instagram: http://[user:pass@]host:port или socks5://host:port; пусто — без прокси.</summary>
public sealed record SetProxyArgs(string Proxy);

/// <summary>Нажатие кнопки «отслеживать» у чата в расширении.</summary>
public sealed record TrackToggle(string ThreadId, string Title, bool Track);

/// <summary>Строка лога расширения (background или content script).</summary>
public sealed record ExtLogEntry(string Level, string Source, string Message);
