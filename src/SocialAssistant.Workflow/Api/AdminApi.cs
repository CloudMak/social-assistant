using System.Text;
using Microsoft.EntityFrameworkCore;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow.Data;
using SocialAssistant.Workflow.Services;
using SocialAssistant.Workflow.Workers;

namespace SocialAssistant.Workflow.Api;

public sealed class UiOptions
{
    /// <summary>Пароль веб-интерфейса (Basic auth, любой логин). Пусто — без пароля: только для localhost.</summary>
    public string Password { get; set; } = "";
}

public sealed record TrackRequest(string Input);
public sealed record FactRequest(string Fact);
public sealed record QuestionRequest(string Text);
public sealed record BroadcastRequest(string Text);
/// <summary>Test — только показать текст; без Test сообщения уходят в Instagram (даже при dry-run).</summary>
public sealed record ExecuteRequest(int? ChatId, bool FromScratch, bool Test = true);

/// <summary>REST API веб-интерфейса (wwwroot): настройки, контакты, факты, тестовые запуски, команды бота.</summary>
public static class AdminApi
{
    public static void MapAdminApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // ---------- состояние и настройки ----------
        api.MapGet("/status", async (AppDb db, SettingsStore settings, ExtensionClient ext, WorkflowRunner runner, CancellationToken ct) =>
        {
            var since = DateTimeOffset.UtcNow.AddDays(-1);
            return new
            {
                settings = await settings.GetAllAsync(ct),
                browserConnected = ext.IsConnected,
                busy = runner.IsBusy,
                trackedChats = await db.Chats.CountAsync(c => c.IsActive, ct),
                sentToday = await db.SentLog.CountAsync(s => s.SentAt >= since && !s.DryRun, ct),
                draftsToday = await db.SentLog.CountAsync(s => s.SentAt >= since && s.DryRun, ct),
            };
        });

        api.MapGet("/settings", (SettingsStore settings, CancellationToken ct) => settings.GetAllAsync(ct));

        api.MapPut("/settings", async (AppSettings body, SettingsStore settings, LoopSignal signal, ExtensionClient ext, CancellationToken ct) =>
        {
            var error = await settings.SaveAllAsync(body, ct);
            if (error is not null) return Results.BadRequest(new { error });
            signal.Reschedule(); // новый интервал применяется сразу, без внепланового прохода
            var saved = await settings.GetAllAsync(ct);
            await ext.FireAsync(ExtCommandTypes.SetProxy, new SetProxyArgs(saved.InstagramProxy), ct); // браузер перезапустится, только если прокси изменился
            return Results.Ok(saved);
        });

        // ---------- контакты ----------
        api.MapGet("/chats", async (AppDb db, bool? all, CancellationToken ct) =>
            await db.Chats.Where(c => all == true || c.IsActive).OrderBy(c => c.Id).Select(c => new
            {
                c.Id,
                c.ThreadId,
                c.Title,
                c.IsActive,
                c.LastCheckedAt,
                LastActionAt = c.LastActionAt > DateTimeOffset.UnixEpoch ? c.LastActionAt : (DateTimeOffset?)null,
                Messages = db.Messages.Count(m => m.ChatId == c.Id),
                Facts = db.Facts.Count(f => f.ChatId == c.Id),
                LastMessage = db.Messages.Where(m => m.ChatId == c.Id).OrderByDescending(m => m.Seq)
                    .Select(m => new { m.FromMe, m.Text }).FirstOrDefault(),
            }).ToListAsync(ct));

        api.MapPost("/chats/track", async (TrackRequest body, TrackingService tracking, CancellationToken ct) =>
        {
            var id = TrackingService.ParseThreadId(body.Input ?? "");
            if (id is null) return Results.BadRequest(new { error = "Нужна ссылка на чат instagram.com/direct/t/… или его id." });
            var chat = await tracking.TrackAsync(id, "", ct);
            return Results.Ok(new { chat.Id, chat.ThreadId, chat.Title });
        });

        api.MapPost("/chats/{id:int}/untrack", async (int id, AppDb db, TrackingService tracking, CancellationToken ct) =>
            await db.Chats.FindAsync([id], ct) is { } chat
                ? Results.Ok(await tracking.UntrackAsync(chat.ThreadId, ct) is not null)
                : Results.NotFound());

        // Тест: забыть, что ИИ уже действовал в чате (следующий проход сработает как в первый раз).
        api.MapPost("/chats/{id:int}/reset", async (int id, AppDb db, CancellationToken ct) =>
        {
            if (await db.Chats.FindAsync([id], ct) is not { } chat) return Results.NotFound();
            chat.LastActionAt = DateTimeOffset.UnixEpoch;
            chat.LastHandledSignature = null;
            await db.SaveChangesAsync(ct);
            return Results.Ok();
        });

        api.MapGet("/chats/{id:int}/messages", async (int id, int? take, ChatService chats, CancellationToken ct) =>
            (await chats.HistoryAsync(id, Math.Clamp(take ?? 100, 1, 5000), ct)).Select(m => new { m.Seq, m.FromMe, m.Text, m.SentAt }));

        api.MapGet("/chats/{id:int}/sent", async (int id, AppDb db, CancellationToken ct) =>
            await db.SentLog.Where(s => s.ChatId == id).OrderByDescending(s => s.Id).Take(50)
                .Select(s => new { s.Id, s.Kind, s.Text, s.DryRun, s.Branch, s.SentAt }).ToListAsync(ct));

        // Кнопка «Проанализировать контакт»: вся история + факты через ИИ.
        api.MapPost("/chats/{id:int}/analyze", async (int id, WorkflowRunner runner, CancellationToken ct) =>
        {
            try
            {
                var result = await runner.ExclusiveAsync(async sp =>
                {
                    var db = sp.GetRequiredService<AppDb>();
                    var chat = await db.Chats.FindAsync([id], ct) ?? throw new KeyNotFoundException("Контакт не найден");
                    return await sp.GetRequiredService<ChatService>().AnalyzeContactAsync(chat, ct);
                }, ct);
                return Results.Ok(new { messages = result.Messages, facts = result.Facts });
            }
            catch (Exception e) when (e is ExtensionException or KeyNotFoundException or InvalidOperationException
                                          or System.ClientModel.ClientResultException)
            {
                return Results.BadRequest(new { error = e.Message });
            }
        });

        // ---------- факты ----------
        api.MapGet("/chats/{id:int}/facts", async (int id, AppDb db, CancellationToken ct) =>
            await db.Facts.Where(f => f.ChatId == id).OrderBy(f => f.Id).Select(f => new { f.Id, f.Fact, f.CreatedAt }).ToListAsync(ct));

        api.MapPost("/chats/{id:int}/facts", async (int id, FactRequest body, AppDb db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Fact)) return Results.BadRequest(new { error = "Пустой факт." });
            if (!await db.Chats.AnyAsync(c => c.Id == id, ct)) return Results.NotFound();
            var f = new ContactFact { ChatId = id, Fact = body.Fact.Trim() };
            db.Facts.Add(f);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { f.Id, f.Fact, f.CreatedAt });
        });

        api.MapPut("/facts/{id:long}", async (long id, FactRequest body, AppDb db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Fact)) return Results.BadRequest(new { error = "Пустой факт." });
            if (await db.Facts.FindAsync([id], ct) is not { } f) return Results.NotFound();
            f.Fact = body.Fact.Trim();
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { f.Id, f.Fact, f.CreatedAt });
        });

        api.MapDelete("/facts/{id:long}", async (long id, AppDb db, CancellationToken ct) =>
            await db.Facts.Where(f => f.Id == id).ExecuteDeleteAsync(ct) > 0 ? Results.Ok() : Results.NotFound());

        // ---------- запуск ----------
        // Execute: проход сейчас (все чаты или один). FromScratch: как будто бот ещё ничего не писал. Test: только предпросмотр.
        api.MapPost("/execute", async (ExecuteRequest body, WorkflowRunner runner, ExtensionClient ext, CancellationToken ct) =>
        {
            if (!ext.IsConnected) return Results.BadRequest(new { error = "Браузер не подключён к workflow." });
            var mode = new RunMode(IgnoreRules: body.FromScratch, Preview: body.Test, ForceSend: !body.Test);
            return Results.Ok(await runner.RunAsync(body.ChatId, mode, notifyErrors: false, ct));
        });

        api.MapPost("/ai-check", async (AiService ai, Microsoft.Extensions.Options.IOptions<OpenAIOptions> o, CancellationToken ct) =>
        {
            var started = DateTime.UtcNow;
            try
            {
                var answer = await ai.PingAsync(ct);
                return Results.Ok(new { model = o.Value.Model, answer, ms = (int)(DateTime.UtcNow - started).TotalMilliseconds });
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return Results.BadRequest(new { error = $"{o.Value.Model}: {e.Message}" });
            }
        });

        api.MapPost("/ping", async (ExtensionClient ext, CancellationToken ct) =>
        {
            var started = DateTime.UtcNow;
            try
            {
                await ext.SendRawAsync(ExtCommandTypes.Ping, null, ct, TimeSpan.FromSeconds(10));
                return Results.Ok(new { ms = (int)(DateTime.UtcNow - started).TotalMilliseconds });
            }
            catch (ExtensionException e)
            {
                return Results.BadRequest(new { error = e.Message });
            }
        });

        // ---------- команды бота ----------
        api.MapPost("/broadcast", (BroadcastRequest body, BroadcastService broadcast, IHostApplicationLifetime life) =>
        {
            if (string.IsNullOrWhiteSpace(body.Text)) return Results.BadRequest(new { error = "Пустой текст." });
            broadcast.Start(body.Text.Trim(), life.ApplicationStopping);
            return Results.Ok(new { started = true });
        });

        api.MapGet("/questions", async (AppDb db, CancellationToken ct) =>
            await db.Questions.OrderBy(q => q.Id).Select(q => new { q.Id, q.Text }).ToListAsync(ct));

        api.MapPost("/questions", async (QuestionRequest body, AppDb db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Text)) return Results.BadRequest(new { error = "Пустой вопрос." });
            var q = new QuestionTemplate { Text = body.Text.Trim() };
            db.Questions.Add(q);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { q.Id, q.Text });
        });

        api.MapDelete("/questions/{id:int}", async (int id, AppDb db, CancellationToken ct) =>
            await db.Questions.Where(q => q.Id == id).ExecuteDeleteAsync(ct) > 0 ? Results.Ok() : Results.NotFound());

        api.MapGet("/sent", async (AppDb db, CancellationToken ct) =>
            await db.SentLog.OrderByDescending(s => s.Id).Take(100)
                .Join(db.Chats, s => s.ChatId, c => c.Id, (s, c) => new { s.Id, ChatId = c.Id, c.Title, s.Kind, s.Text, s.DryRun, s.Branch, s.SentAt })
                .ToListAsync(ct));
    }

    /// <summary>Basic auth для веб-интерфейса и API, если задан Ui:Password. Хаб браузера и /health не трогаем.</summary>
    public static void UseUiPassword(this WebApplication app, string password)
    {
        if (string.IsNullOrEmpty(password)) return;
        var expected = "Basic ";
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (path.StartsWithSegments(Hubs.ExtensionHub.Path) || path.StartsWithSegments("/health")) { await next(); return; }
            var header = ctx.Request.Headers.Authorization.ToString();
            var ok = false;
            if (header.StartsWith(expected, StringComparison.Ordinal))
            {
                try
                {
                    var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[expected.Length..]));
                    var pass = decoded[(decoded.IndexOf(':') + 1)..];
                    ok = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                        Encoding.UTF8.GetBytes(pass), Encoding.UTF8.GetBytes(password));
                }
                catch (FormatException) { }
            }
            if (ok) { await next(); return; }
            ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"SocialAssistant\", charset=\"UTF-8\"";
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        });
    }
}
