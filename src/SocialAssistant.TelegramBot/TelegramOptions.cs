namespace SocialAssistant.TelegramBot;

public sealed class TelegramOptions
{
    public string BotToken { get; set; } = "";
    /// <summary>Единственный, кому бот отвечает и кому шлёт уведомления.</summary>
    public long? OwnerChatId { get; set; }  // nullable: пустое значение из .env не ломает запуск
}
