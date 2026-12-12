using SocialAssistant.Contracts;
using SocialAssistant.TelegramBot;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<RabbitOptions>(builder.Configuration.GetSection("Rabbit"));
builder.Services.Configure<TelegramOptions>(builder.Configuration.GetSection("Telegram"));
builder.Services.AddSingleton<RabbitBus>();
builder.Services.AddHostedService<BotWorker>();
await builder.Build().RunAsync();
