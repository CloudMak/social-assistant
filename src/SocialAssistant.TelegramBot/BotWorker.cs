using Microsoft.Extensions.Options;
using SocialAssistant.Contracts;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using TgCommand = Telegram.Bot.Types.BotCommand;

namespace SocialAssistant.TelegramBot;

/// <summary>
/// Telegram ↔ RabbitMQ: команды владельца → bot.commands, bot.notifications → сообщения владельцу.
/// Логики здесь нет, вся она в workflow-сервисе.
/// </summary>
public sealed class BotWorker(IOptions<TelegramOptions> options, RabbitBus bus, ILogger<BotWorker> logger) : BackgroundService
{
    private const int TelegramLimit = 4000;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.BotToken))
        {
            // Не падаем, иначе контейнер уходит в цикл перезапусков. Ждём, пока заполнят .env.
            logger.LogWarning("TELEGRAM_BOT_TOKEN is empty: bot is idle. Fill .env and run docker compose up -d telegrambot");
            await Task.Delay(Timeout.Infinite, ct);
            return;
        }
        if (o.OwnerChatId is null)
            logger.LogWarning("TELEGRAM_OWNER_CHAT_ID is empty: write /start to the bot, your chat id will appear in this log");

        var bot = new TelegramBotClient(o.BotToken);
        await bot.SetMyCommands(
        [
            new TgCommand { Command = "status", Description = "Состояние" },
            new TgCommand { Command = "chats", Description = "Отслеживаемые чаты" },
            new TgCommand { Command = "track", Description = "Добавить чат" },
            new TgCommand { Command = "untrack", Description = "Убрать чат" },
            new TgCommand { Command = "broadcast", Description = "Рассылка всем" },
            new TgCommand { Command = "interval", Description = "Период цикла (10s–10m)" },
            new TgCommand { Command = "pause", Description = "Пауза" },
            new TgCommand { Command = "resume", Description = "Продолжить" },
            new TgCommand { Command = "dryrun", Description = "Черновики вместо отправки" },
            new TgCommand { Command = "addq", Description = "Добавить вопрос в список" },
            new TgCommand { Command = "questions", Description = "Список вопросов" },
            new TgCommand { Command = "help", Description = "Справка" },
        ], cancellationToken: ct);

        await bus.SubscribeAsync<BotNotification>(Queues.BotNotifications, async (n, token) =>
        {
            if (o.OwnerChatId is not { } owner) return;
            foreach (var chunk in Chunk(n.Text))
                await bot.SendMessage(owner, chunk, ParseMode.Html,
                    linkPreviewOptions: new LinkPreviewOptions { IsDisabled = true }, cancellationToken: token);
        }, ct);

        bot.StartReceiving(
            async (_, update, token) => await OnUpdateAsync(update, token),
            (_, e, _) => { logger.LogWarning(e, "Telegram polling error"); return Task.CompletedTask; },
            new ReceiverOptions { AllowedUpdates = [UpdateType.Message], DropPendingUpdates = true },
            ct);

        logger.LogInformation("Telegram bot started");
        await Task.Delay(Timeout.Infinite, ct);
    }

    private async Task OnUpdateAsync(Update update, CancellationToken ct)
    {
        if (update.Message is not { Text: { } text } msg) return;
        if (msg.Chat.Id != options.Value.OwnerChatId)
        {
            logger.LogWarning("Ignored message from chat {ChatId} (not owner). If this is you, set TELEGRAM_OWNER_CHAT_ID={ChatId}", msg.Chat.Id, msg.Chat.Id);
            return;
        }
        if (!text.StartsWith('/')) return;

        var space = text.IndexOf(' ');
        var name = (space < 0 ? text[1..] : text[1..space]).Split('@')[0].ToLowerInvariant();
        var args = space < 0 ? "" : text[(space + 1)..];
        await bus.PublishAsync(Queues.BotCommands, new SocialAssistant.Contracts.BotCommand(name, args), ct);
    }

    private static IEnumerable<string> Chunk(string text)
    {
        for (var i = 0; i < text.Length; i += TelegramLimit)
            yield return text.Substring(i, Math.Min(TelegramLimit, text.Length - i));
    }
}
