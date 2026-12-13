using Microsoft.EntityFrameworkCore;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow;
using SocialAssistant.Workflow.Api;
using SocialAssistant.Workflow.Data;
using SocialAssistant.Workflow.Hubs;
using SocialAssistant.Workflow.Services;
using SocialAssistant.Workflow.Workers;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<RabbitOptions>(builder.Configuration.GetSection("Rabbit"));
builder.Services.Configure<WorkflowOptions>(builder.Configuration.GetSection("Workflow"));
builder.Services.Configure<OpenAIOptions>(builder.Configuration.GetSection("OpenAI"));
builder.Services.Configure<ExtensionOptions>(builder.Configuration.GetSection("Extension"));
builder.Services.Configure<UiOptions>(builder.Configuration.GetSection("Ui"));

builder.Services.AddDbContext<AppDb>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));

// Chrome-расширение подключается сюда по SignalR (WebSocket). RabbitMQ — только между ботом и workflow.
builder.Services.AddSignalR(o =>
{
    o.KeepAliveInterval = TimeSpan.FromSeconds(15); // держит service worker расширения живым
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(60);
    o.MaximumReceiveMessageSize = 1024 * 1024;
});

builder.Services.AddSingleton<RabbitBus>();
builder.Services.AddSingleton<ExtensionClient>();
builder.Services.AddSingleton<ExtEventHandler>();
builder.Services.AddSingleton<Notifier>();
builder.Services.AddSingleton<LoopSignal>();
builder.Services.AddSingleton<AiService>();
builder.Services.AddSingleton<WorkflowRunner>();
builder.Services.AddSingleton<BroadcastService>();
builder.Services.AddScoped<SettingsStore>();
builder.Services.AddScoped<TrackingService>();
builder.Services.AddScoped<ChatService>();
builder.Services.AddScoped<NewsService>();

builder.Services.AddHostedService<BotCommandsConsumer>();
builder.Services.AddHostedService<WorkflowLoop>();

var app = builder.Build();

// MVP: схема создаётся при старте. Когда схема устоится — перейти на EF-миграции.
// База может подняться позже сервиса (VPS, ручной запуск): ждём до минуты.
for (var attempt = 1; ; attempt++)
{
    try
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDb>();
        await db.Database.EnsureCreatedAsync();
        // Миграций нет (EnsureCreated): новые колонки в существующей базе добавляем сами.
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"SentLog\" ADD COLUMN IF NOT EXISTS \"Branch\" text NULL");
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Messages\" ADD COLUMN IF NOT EXISTS \"SentAt\" timestamp with time zone NULL");
        break;
    }
    catch (Exception e) when (attempt < 30)
    {
        app.Logger.LogWarning("PostgreSQL not reachable ({Message}), retry {Attempt}", e.Message, attempt);
        await Task.Delay(TimeSpan.FromSeconds(2));
    }
}

app.UseUiPassword(builder.Configuration["Ui:Password"] ?? "");
app.UseWebSockets();
app.UseDefaultFiles();
app.UseStaticFiles(); // веб-интерфейс: wwwroot/index.html
app.MapHub<ExtensionHub>(ExtensionHub.Path);
app.MapAdminApi();
app.MapGet("/health", (ExtensionClient ext) => Results.Ok(new { status = "ok", extensionConnected = ext.IsConnected }));

await app.RunAsync();
