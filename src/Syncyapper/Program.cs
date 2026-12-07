using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Serilog;
using Syncyapper;
using Syncyapper.Bot;
using Syncyapper.Data;
using Syncyapper.Services;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.Configuration.AddBotSources();

var storage = Storage.FolderFor(AppContext.BaseDirectory, builder.Configuration["Storage:Folder"] ?? "");
Directory.CreateDirectory(storage);
Directory.SetCurrentDirectory(storage);

builder.Services.AddSerilog(cfg => cfg.ReadFrom.Configuration(builder.Configuration));

builder.Services.Configure<BotOptions>(builder.Configuration.GetSection("Bot"));
builder.Services.Configure<SanctuaryOptions>(builder.Configuration.GetSection("Sanctuary"));
builder.Services.Configure<AuditLogOptions>(builder.Configuration.GetSection("AuditLog"));
builder.Services.Configure<ProfileOptions>(builder.Configuration.GetSection("Profile"));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<AuditLog>();
builder.Services.AddScoped<GuildSettingsService>();
builder.Services.AddScoped<MemberService>();
builder.Services.Configure<EventOptions>(builder.Configuration.GetSection("Events"));
builder.Services.AddScoped<EventService>();
builder.Services.AddSingleton<StalePosts>();
builder.Services.Configure<PostOptions>(builder.Configuration.GetSection("Posts"));
builder.Services.AddHttpClient();
builder.Services.AddSingleton<BackupFiles>();
builder.Services.AddScoped<EventBoard>();
builder.Services.AddScoped<ManagePanel>();
builder.Services.AddScoped<ReminderPanel>();
builder.Services.AddSingleton<PeoplePicks>();
builder.Services.AddSingleton<MemberList>();
builder.Services.AddScoped<EventPosts>();
builder.Services.AddScoped<EventBackupService>();
builder.Services.AddScoped<PostSync>();
builder.Services.AddScoped<PartyService>();
builder.Services.Configure<List<GameServer>>(builder.Configuration.GetSection("GameServers"));
builder.Services.AddSingleton<GameServers>();
builder.Services.AddSingleton<ClassIcons>();
builder.Services.Configure<List<HelpLine>>(builder.Configuration.GetSection("Help"));

var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("ConnectionStrings:Default is missing (appsettings.json not loaded?). Without it SQLite would use a throw-away database.");
var dataSource = new SqliteConnectionStringBuilder(connectionString).DataSource;
var moved = !Path.IsPathRooted(dataSource) && Storage.MoveDatabase(Path.Combine(AppContext.BaseDirectory, dataSource), Path.Combine(storage, dataSource));
Storage.MoveLogs(Path.Combine(AppContext.BaseDirectory, "logs"), Path.Combine(storage, "logs"));
builder.Services.AddDbContext<BotDbContext>(o => o.UseSqlite(connectionString));

builder.Services.AddSingleton(new DiscordSocketClient(new DiscordSocketConfig
{
    GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMembers | GatewayIntents.GuildVoiceStates,
    AlwaysDownloadUsers = true,
    UseInteractionSnowflakeDate = false,
    LogLevel = LogSeverity.Info
}));
builder.Services.AddSingleton(sp => new InteractionService(
    sp.GetRequiredService<DiscordSocketClient>(),
    new InteractionServiceConfig { UseCompiledLambda = true, LogLevel = LogSeverity.Info }));

builder.Services.Configure<ReminderOptions>(builder.Configuration.GetSection("Reminders"));
builder.Services.AddSingleton<INotifier, DiscordNotifier>();
builder.Services.AddScoped<ReminderService>();
builder.Services.AddScoped<ReminderSettingsService>();
builder.Services.AddHostedService<BotService>();
builder.Services.AddHostedService<ReminderWorker>();

var host = builder.Build();

using (var scope = host.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BotDbContext>();
    await db.Database.MigrateAsync();
    await LegacyImport.RunAsync(db,
        scope.ServiceProvider.GetRequiredService<IOptions<BotOptions>>().Value,
        scope.ServiceProvider.GetRequiredService<IOptions<AuditLogOptions>>().Value);
    var log = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    log.LogInformation("Config folder: {Folder}", builder.Environment.ContentRootPath);
    log.LogInformation("Database and logs folder: {Folder}", storage);
    if (moved) log.LogInformation("The database was moved here from {Folder}", AppContext.BaseDirectory);
    log.LogInformation("Bot token comes from: {Source}", BotConfig.SourceOf(builder.Configuration, "Bot:Token"));
    log.LogInformation("Database: {Path}", Path.GetFullPath(db.Database.GetDbConnection().DataSource));
}

await host.RunAsync();
