using Microsoft.EntityFrameworkCore;
using SocialAssistant.Contracts;
using SocialAssistant.Workflow;
using SocialAssistant.Workflow.Data;
using SocialAssistant.Workflow.Services;
using SocialAssistant.Workflow.Workers;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<RabbitOptions>(builder.Configuration.GetSection("Rabbit"));
builder.Services.Configure<WorkflowOptions>(builder.Configuration.GetSection("Workflow"));
builder.Services.Configure<OpenAIOptions>(builder.Configuration.GetSection("OpenAI"));

builder.Services.AddDbContext<AppDb>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));

builder.Services.AddSingleton<RabbitBus>();
builder.Services.AddSingleton<ExtensionClient>();
builder.Services.AddSingleton<Notifier>();
builder.Services.AddSingleton<LoopSignal>();
builder.Services.AddSingleton<AiService>();
builder.Services.AddScoped<SettingsStore>();
builder.Services.AddScoped<TrackingService>();
builder.Services.AddScoped<ChatService>();

builder.Services.AddHostedService<ExtEventsConsumer>();
builder.Services.AddHostedService<BotCommandsConsumer>();
builder.Services.AddHostedService<WorkflowLoop>();

var host = builder.Build();

// MVP: схема создаётся при старте. Когда схема устоится — перейти на EF-миграции.
using (var scope = host.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<AppDb>().Database.EnsureCreatedAsync();

await host.RunAsync();
