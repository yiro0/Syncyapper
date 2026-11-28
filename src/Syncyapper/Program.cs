using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Syncyapper;
using Syncyapper.Bot;
using Syncyapper.Data;
using Syncyapper.Services;

var builder = Host.CreateApplicationBuilder(args);

// appsettings.json -> appsettings.Local.json (git-ignored) -> user-secrets -> env vars (SYNCY_Bot__Token etc.)
builder.Configuration
    .AddJsonFile("appsettings.Local.json", optional: true)
    .AddUserSecrets<Program>(optional: true)
    .AddEnvironmentVariables("SYNCY_");

builder.Services.AddSerilog(cfg => cfg.ReadFrom.Configuration(builder.Configuration));

builder.Services.Configure<BotOptions>(builder.Configuration.GetSection("Bot"));
builder.Services.Configure<SanctuaryOptions>(builder.Configuration.GetSection("Sanctuary"));
builder.Services.Configure<AuditLogOptions>(builder.Configuration.GetSection("AuditLog"));
builder.Services.Configure<ProfileOptions>(builder.Configuration.GetSection("Profile"));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<AuditLog>();
builder.Services.AddScoped<MemberService>();
builder.Services.Configure<EventOptions>(builder.Configuration.GetSection("Events"));
builder.Services.AddScoped<EventService>();
builder.Services.AddScoped<EventBoard>();
builder.Services.AddScoped<PartyService>();

builder.Services.AddDbContext<BotDbContext>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("Default")));

builder.Services.AddSingleton(new DiscordSocketClient(new DiscordSocketConfig
{
    GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMembers,
    AlwaysDownloadUsers = false,
    LogLevel = LogSeverity.Info
}));
builder.Services.AddSingleton(sp => new InteractionService(
    sp.GetRequiredService<DiscordSocketClient>(),
    new InteractionServiceConfig { UseCompiledLambda = true, LogLevel = LogSeverity.Info }));

builder.Services.AddHostedService<BotService>();

var host = builder.Build();

using (var scope = host.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BotDbContext>();
    await db.Database.MigrateAsync();
}

await host.RunAsync();
