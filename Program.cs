using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MtaBridgeMcp;

var commandArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();

// --config <ruta> permite usar otro archivo de configuracion (por defecto
// mta-bridge.json junto al ejecutable, o el que indique MTA_BRIDGE_CONFIG).
var configPath = ReadConfigPath(commandArgs);
var profiles = new ServerProfileStore(configPath);
var config = profiles.ReadConfig();

if (commandArgs.Length > 0
    && !commandArgs[0].Equals("--mcp", StringComparison.OrdinalIgnoreCase))
{
    // Modo CLI: no arranca el servidor MCP, solo ejecuta un comando y termina.
    var cliGameConfig = new MtaClientConfigurator();
    var cliClient = new MtaBridgeClient(profiles, cliGameConfig);
    var cliProcesses = new ServerProcessManager(profiles, cliClient);
    var cliScreenshots = new GameScreenshotService(cliGameConfig);
    var cli = new MtaBridgeCli(profiles, cliClient, cliProcesses, cliScreenshots);

    Environment.ExitCode = await cli.RunAsync(commandArgs);
    return;
}

var builder = Host.CreateApplicationBuilder(args);

// En stdio el stdout es el canal del protocolo: los logs deben ir a stderr.
builder.Logging.AddConsole(consoleLogOptions =>
{
    consoleLogOptions.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services.AddSingleton(profiles);
builder.Services.AddSingleton(config.Game);
builder.Services.AddSingleton(config.Wiki);
builder.Services.AddSingleton<MtaClientConfigurator>();
builder.Services.AddSingleton<MtaBridgeClient>();
builder.Services.AddSingleton<ServerProcessManager>();
builder.Services.AddSingleton<GameScreenshotService>();

// Consulta de la wiki de MTA:SA (funciones, eventos y modelos).
builder.Services.AddSingleton<GameDataProvider>();
builder.Services.AddHttpClient<WikiClient>(client =>
{
    var baseUrl = string.IsNullOrWhiteSpace(config.Wiki.BaseUrl)
        ? new WikiSettings().BaseUrl
        : config.Wiki.BaseUrl.Trim();

    client.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(config.Wiki.TimeoutSeconds, 5, 120));
});

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();

// Devuelve la ruta de configuracion indicada con --config <ruta>.
static string ReadConfigPath(string[] args)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (args[i].Equals("--config", StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }

    return ServerProfileStore.ResolveConfigPath();
}
