using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow.Data;
using SocialAssistant.Workflow.Services;

namespace SocialAssistant.Workflow.Workers;

/// <summary>Команды владельца из Telegram (очередь bot.commands).</summary>
public sealed partial class BotCommandsConsumer(
    RabbitBus bus, IServiceScopeFactory scopes, Notifier notifier, LoopSignal signal, ILogger<BotCommandsConsumer> logger)
    : BackgroundService
{
    public const string Help =
        "/status — состояние\n" +
        "/chats — отслеживаемые чаты\n" +
        "/track &lt;ссылка или id&gt; — добавить чат\n" +
        "/untrack &lt;ссылка, id или номер из /chats&gt; — убрать чат\n" +
        "/broadcast &lt;текст&gt; — уникальная рассылка всем отслеживаемым\n" +
        "/interval 10s 10m — период цикла (10 с – 10 мин); /interval 30s — фиксированный\n" +
        "/pause, /resume — остановить/продолжить\n" +
        "/dryrun on|off — черновики в Telegram вместо отправки\n" +
        "/addq &lt;вопрос&gt; — добавить вопрос в список\n" +
        "/questions — список вопросов";

    protected override Task ExecuteAsync(CancellationToken ct) =>
        bus.SubscribeAsync<BotCommand>(Queues.BotCommands, HandleAsync, ct);

    private async Task HandleAsync(BotCommand cmd, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDb>();
        var settings = sp.GetRequiredService<SettingsStore>();
        var tracking = sp.GetRequiredService<TrackingService>();
        var args = cmd.Args.Trim();

        string reply;
        switch (cmd.Name)
        {
            case "start":
            case "help":
                reply = Help;
                break;

            case "status":
            {
                var (min, max) = await settings.GetIntervalAsync(ct);
                var since = DateTimeOffset.UtcNow.AddDays(-1);
                reply =
                    $"Пауза: {(await settings.IsPausedAsync(ct) ? "да" : "нет")}\n" +
                    $"Dry-run: {(await settings.IsDryRunAsync(ct) ? "да" : "нет")}\n" +
                    $"Период: {FormatSeconds(min)} – {FormatSeconds(max)}\n" +
                    $"Отслеживается чатов: {await db.Chats.CountAsync(c => c.IsActive, ct)}\n" +
                    $"Отправлено за сутки: {await db.SentLog.CountAsync(s => s.SentAt >= since && !s.DryRun, ct)}";
                break;
            }

            case "chats":
            {
                var chats = await tracking.ActiveAsync(ct);
                reply = chats.Count == 0
                    ? "Нет отслеживаемых чатов. Нажми «+ ИИ» у чата в Instagram или /track."
                    : string.Join("\n", chats.Select((c, i) => $"{i + 1}. {Notifier.ChatLink(c.ThreadId, c.Title)}"));
                break;
            }

            case "track":
            {
                var id = TrackingService.ParseThreadId(args);
                if (id is null) { reply = "Укажи ссылку на чат или его id."; break; }
                var chat = await tracking.TrackAsync(id, "", ct);
                reply = $"➕ Отслеживается: {Notifier.ChatLink(chat.ThreadId, chat.Title)}";
                break;
            }

            case "untrack":
            {
                string? id = null;
                if (int.TryParse(args, out var n))
                {
                    var chats = await tracking.ActiveAsync(ct);
                    if (n >= 1 && n <= chats.Count) id = chats[n - 1].ThreadId;
                }
                id ??= TrackingService.ParseThreadId(args);
                var chat = id is null ? null : await tracking.UntrackAsync(id, ct);
                reply = chat is null ? "Чат не найден." : $"➖ Больше не отслеживается: {Notifier.ChatLink(chat.ThreadId, chat.Title)}";
                break;
            }

            case "broadcast":
                if (args.Length == 0) { reply = "Напиши текст: /broadcast &lt;вопрос или информация&gt;"; break; }
                _ = Task.Run(() => BroadcastAsync(args, ct), ct);
                reply = "📣 Рассылка запущена, пришлю отчёт.";
                break;

            case "interval":
            {
                var parsed = ParseInterval(args);
                if (parsed is null)
                {
                    reply = "Формат: /interval 10s 10m или /interval 30s. Диапазон 10 с – 10 мин.";
                    break;
                }
                await settings.SetIntervalAsync(parsed.Value.Min, parsed.Value.Max, ct);
                signal.Wake();
                reply = $"⏱ Период: {FormatSeconds(parsed.Value.Min)} – {FormatSeconds(parsed.Value.Max)}";
                break;
            }

            case "pause":
                await settings.SetBoolAsync("paused", true, ct);
                reply = "⏸ Пауза";
                break;

            case "resume":
                await settings.SetBoolAsync("paused", false, ct);
                signal.Wake();
                reply = "▶️ Работаю";
                break;

            case "dryrun":
            {
                var on = args.ToLowerInvariant() switch { "on" => true, "off" => false, _ => (bool?)null };
                if (on is null) { reply = "Формат: /dryrun on или /dryrun off"; break; }
                await settings.SetBoolAsync("dryrun", on.Value, ct);
                reply = on.Value ? "📝 Dry-run включён: только черновики" : "✉️ Dry-run выключен: сообщения отправляются";
                break;
            }

            case "addq":
                if (args.Length == 0) { reply = "Напиши вопрос: /addq &lt;текст&gt;"; break; }
                db.Questions.Add(new QuestionTemplate { Text = args });
                await db.SaveChangesAsync(ct);
                reply = "Вопрос добавлен.";
                break;

            case "questions":
            {
                var qs = await db.Questions.OrderBy(q => q.Id).ToListAsync(ct);
                reply = qs.Count == 0 ? "Список пуст. /addq &lt;вопрос&gt;" : string.Join("\n", qs.Select(q => $"• {Notifier.Esc(q.Text)}"));
                break;
            }

            default:
                reply = "Неизвестная команда.\n\n" + Help;
                break;
        }
        await notifier.SendAsync(reply, ct);
    }

    private async Task BroadcastAsync(string intent, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var sp = scope.ServiceProvider;
            var tracking = sp.GetRequiredService<TrackingService>();
            var chatService = sp.GetRequiredService<ChatService>();
            var ai = sp.GetRequiredService<AiService>();
            var o = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<WorkflowOptions>>().Value;

            var chats = await tracking.ActiveAsync(ct);
            var ok = 0;
            var report = new StringBuilder();
            foreach (var chat in chats)
            {
                try
                {
                    var text = await ai.BroadcastAsync(intent, await chatService.RecentAsync(chat.Id, ct), await chatService.FactsAsync(chat.Id, ct), ct);
                    await chatService.SendAsync(chat, "broadcast", text, null, ct);
                    ok++;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogError(e, "Broadcast to {Thread} failed", chat.ThreadId);
                    report.AppendLine($"✗ {Notifier.ChatLink(chat.ThreadId, chat.Title)}: {Notifier.Esc(e.Message)}");
                }
                await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(o.BroadcastMinDelaySeconds, o.BroadcastMaxDelaySeconds)), ct);
            }
            await notifier.SendAsync($"📣 Рассылка завершена: {ok}/{chats.Count}\n{report}", ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Broadcast failed");
            await notifier.SendAsync($"⚠️ Рассылка упала: {Notifier.Esc(e.Message)}", ct);
        }
    }

    [GeneratedRegex(@"^\s*(\d+)\s*([sm]?)\s*(?:[-–\s]\s*(\d+)\s*([sm]?))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex IntervalRegex();

    /// <summary>"10s 10m", "30s", "1m-5m", "45" (секунды). Диапазон 10 с – 10 мин.</summary>
    internal static (int Min, int Max)? ParseInterval(string s)
    {
        var m = IntervalRegex().Match(s);
        if (!m.Success) return null;
        static int Sec(string n, string unit) => int.Parse(n) * (unit.Equals("m", StringComparison.OrdinalIgnoreCase) ? 60 : 1);
        var min = Sec(m.Groups[1].Value, m.Groups[2].Value);
        var max = m.Groups[3].Success ? Sec(m.Groups[3].Value, m.Groups[4].Value) : min;
        if (min > max) (min, max) = (max, min);
        if (min < WorkflowOptions.IntervalFloorSeconds || max > WorkflowOptions.IntervalCeilingSeconds) return null;
        return (min, max);
    }

    private static string FormatSeconds(int s) => s % 60 == 0 ? $"{s / 60} мин" : s >= 60 ? $"{s / 60} мин {s % 60} с" : $"{s} с";
}
