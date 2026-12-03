using System.Text.Json;

namespace MtaBridgeMcp;

/// <summary>
/// Comandos de consola para usar el puente sin IA: listar perfiles, cambiar de
/// servidor, arrancar/parar, hacer ping y aplicar la configuración gráfica.
/// </summary>
public sealed class MtaBridgeCli(
    ServerProfileStore profiles,
    MtaBridgeClient bridge,
    ServerProcessManager processes,
    GameScreenshotService screenshots)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintHelp();
            return 0;
        }

        var selected = ReadOption(args, "--server", "-s");
        var command = args[0].ToLowerInvariant();

        switch (command)
        {
            case "--help":
            case "-h":
            case "help":
                PrintHelp();
                return 0;

            case "--list-servers":
            case "list-servers":
            case "list":
                PrintServers();
                return 0;

            case "--use-server":
            case "use-server":
            {
                var name = FirstPositional(args, 1);
                if (string.IsNullOrWhiteSpace(name))
                {
                    Console.Error.WriteLine("Uso: MtaBridgeMcp.exe --use-server <nombre>");
                    return 1;
                }

                try
                {
                    profiles.SetActive(name);
                    var (activeName, profile) = profiles.GetActive();
                    Console.WriteLine($"Servidor activo: {activeName}");
                    Console.WriteLine(profile.BaseAddress);
                    return 0;
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine(exception.Message);
                    return 1;
                }
            }

            case "--config-path":
            case "config-path":
            {
                Console.WriteLine(profiles.ConfigPath);
                Console.WriteLine(profiles.ConfigExists ? "(existe)" : "(aun no existe)");
                return 0;
            }

            case "--create-config":
            case "create-config":
            {
                profiles.EnsureConfigFile();
                Console.WriteLine(profiles.ConfigPath);
                return 0;
            }

            case "--set":
            case "set":
            {
                var key = ReadOption(args, "--set", "-k");
                var value = ReadValueAfter(args, "--set", "-k");

                if (string.IsNullOrWhiteSpace(key) || value is null)
                {
                    Console.Error.WriteLine("Uso: MtaBridgeMcp.exe --set <clave> <valor>");
                    Console.Error.WriteLine("Claves: activeServer | game.<campo> | wiki.<campo> | <perfil>.<campo>");
                    return 1;
                }

                try
                {
                    profiles.SetValue(key, value);
                    Console.WriteLine($"Configurado: {key} = {value}");
                    return 0;
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine(exception.Message);
                    return 1;
                }
            }

            case "--add-server":
            case "add-server":
            {
                var name = FirstPositional(args, 1);
                if (string.IsNullOrWhiteSpace(name))
                {
                    Console.Error.WriteLine("Uso: MtaBridgeMcp.exe --add-server <nombre>");
                    return 1;
                }

                try
                {
                    profiles.AddServer(name);
                    Console.WriteLine($"Servidor '{name}' anadido.");
                    return 0;
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine(exception.Message);
                    return 1;
                }
            }

            case "--remove-server":
            case "remove-server":
            {
                var name = FirstPositional(args, 1);
                if (string.IsNullOrWhiteSpace(name))
                {
                    Console.Error.WriteLine("Uso: MtaBridgeMcp.exe --remove-server <nombre>");
                    return 1;
                }

                try
                {
                    profiles.RemoveServer(name);
                    Console.WriteLine($"Servidor '{name}' eliminado.");
                    return 0;
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine(exception.Message);
                    return 1;
                }
            }

            case "--show-server":
            case "show-server":
            case "show":
            {
                var resolved = ResolveProfile(selected);
                if (resolved.Profile is null)
                    return Fail(resolved.Error!);

                PrintProfile(resolved.Name!, resolved.Profile);
                return 0;
            }

            case "--ping":
            case "ping":
            {
                var resolved = ResolveProfile(selected);
                if (resolved.Profile is null)
                    return Fail(resolved.Error!);

                var result = await bridge.PingAsync(resolved.Profile);
                return PrintResult(result);
            }

            case "--status":
            case "status":
            {
                var resolved = ResolveProfile(selected);
                if (resolved.Profile is null)
                    return Fail(resolved.Error!);

                var result = await processes.GetStatusAsync(resolved.Profile, resolved.Name!);
                return PrintResult(result);
            }

            case "--start-server":
            case "start-server":
            case "start":
            {
                var resolved = ResolveProfile(selected);
                if (resolved.Profile is null)
                    return Fail(resolved.Error!);

                var result = await processes.StartAsync(resolved.Profile, resolved.Name!);
                return PrintResult(result);
            }

            case "--stop-server":
            case "stop-server":
            case "stop":
            {
                var resolved = ResolveProfile(selected);
                if (resolved.Profile is null)
                    return Fail(resolved.Error!);

                var result = await processes.StopAsync(resolved.Profile, resolved.Name!);
                return PrintResult(result);
            }

            case "--game-settings":
            case "game-settings":
            {
                var resolved = ResolveProfile(selected);
                if (resolved.Profile is null)
                    return Fail(resolved.Error!);

                var result = bridge.InspectGameConfig(resolved.Profile);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = result.Ok,
                    server = resolved.Name,
                    configPath = result.ConfigPath,
                    resolution = result.Resolution,
                    windowed = result.Windowed,
                    deviceSelectionDisabled = result.DeviceSelectionDisabled,
                    message = result.Message,
                    requestedResolution = resolved.Profile.GameResolution,
                    requestedWindowed = resolved.Profile.GameWindowed,
                }, Json));
                return result.Ok ? 0 : 1;
            }

            case "--apply-game-settings":
            case "apply-game-settings":
            {
                var resolved = ResolveProfile(selected);
                if (resolved.Profile is null)
                    return Fail(resolved.Error!);

                var result = bridge.ApplyGameConfig(resolved.Profile);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = result.Ok,
                    server = resolved.Name,
                    applied = result.Applied,
                    skipped = result.Skipped,
                    configPath = result.ConfigPath,
                    resolution = result.Resolution,
                    windowed = result.Windowed,
                    deviceSelectionDisabled = result.DeviceSelectionDisabled,
                    message = result.Message,
                }, Json));
                return result.Ok ? 0 : 1;
            }

            case "--screenshot-game":
            case "screenshot-game":
            {
                var resolved = ResolveProfile(selected);
                if (resolved.Profile is null)
                    return Fail(resolved.Error!);

                var timeoutText = ReadOption(args, "--timeout", "-t");
                var timeout = int.TryParse(timeoutText, out var parsedTimeout) ? parsedTimeout : 10;
                var result = await screenshots.CaptureAsync(resolved.Profile, resolved.Name!, timeout);
                return PrintResult(result);
            }

            default:
                Console.Error.WriteLine($"Comando desconocido: {command}");
                PrintHelp();
                return 1;
        }
    }

    private (string? Name, ServerProfile? Profile, string? Error) ResolveProfile(string? selected)
    {
        if (string.IsNullOrWhiteSpace(selected))
        {
            var (name, profile) = profiles.GetActive();
            return (name, profile, null);
        }

        var named = profiles.GetNamed(selected);
        return named is null
            ? (null, null, $"No existe el perfil '{selected}'. Usa --list-servers para ver los disponibles.")
            : (named.Value.Name, named.Value.Profile, null);
    }

    private void PrintServers()
    {
        var active = profiles.GetActive().Name;
        Console.WriteLine($"Servidor activo: {active}");
        Console.WriteLine();

        foreach (var (name, profile) in profiles.List())
        {
            Console.WriteLine($"{(string.Equals(name, active, StringComparison.OrdinalIgnoreCase) ? "*" : " ")} {name}");
            Console.WriteLine($"    baseAddress:      {profile.BaseAddress}");
            Console.WriteLine($"    apiKey:           {MaskKey(profile.ApiKey)}");
            Console.WriteLine($"    resourcesRoot:    {(string.IsNullOrWhiteSpace(profile.ResourcesRoot) ? "(no configurado)" : profile.ResourcesRoot)}");
            Console.WriteLine($"    gameAddress:      {profile.GameAddress}");
            Console.WriteLine($"    gameResolution:   {profile.GameResolution} ({(profile.GameWindowed ? "ventana" : "fullscreen")})");
            Console.WriteLine($"    disableDeviceSel: {profile.DisableDeviceSelection}");
            Console.WriteLine($"    manageProcess:    {profile.ManageProcess}");
            if (profile.ManageProcess)
                Console.WriteLine($"    serverExecutable: {profile.ServerExecutable}");
            Console.WriteLine();
        }
    }

    private void PrintProfile(string name, ServerProfile profile)
    {
        var config = bridge.InspectGameConfig(profile);
        Console.WriteLine($"Servidor: {name}");
        Console.WriteLine($"  baseAddress:      {profile.BaseAddress}");
        Console.WriteLine($"  apiKey:           {MaskKey(profile.ApiKey)}");
        Console.WriteLine($"  resourcesRoot:    {(string.IsNullOrWhiteSpace(profile.ResourcesRoot) ? "(no configurado)" : profile.ResourcesRoot)}");
        Console.WriteLine($"  gameAddress:      {profile.GameAddress}");
        Console.WriteLine($"  gameResolution:   {profile.GameResolution} ({(profile.GameWindowed ? "ventana" : "fullscreen")})");
        Console.WriteLine($"  disableDeviceSel: {profile.DisableDeviceSelection}");
        Console.WriteLine($"  gameConfigPath:   {config.ConfigPath}");
        Console.WriteLine($"  currentResolution:{config.Resolution}");
        Console.WriteLine($"  currentWindowed:  {config.Windowed}");
        Console.WriteLine($"  deviceSelDisabled:{config.DeviceSelectionDisabled}");
        Console.WriteLine($"  manageProcess:    {profile.ManageProcess}");
        if (profile.ManageProcess)
        {
            Console.WriteLine($"  serverExecutable: {profile.ServerExecutable}");
            Console.WriteLine($"  serverWorkingDir: {profile.ServerWorkingDirectory}");
        }
    }

    private static string? ReadOption(string[] args, params string[] names)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (names.Contains(args[i], StringComparer.OrdinalIgnoreCase))
                return args[i + 1];
        }

        return null;
    }

    /// <summary>
    /// Valor que sigue a una clave con dos argumentos, como
    /// "--set &lt;clave&gt; &lt;valor&gt;". Devuelve null si falta.
    /// </summary>
    private static string? ReadValueAfter(string[] args, params string[] names)
    {
        for (var i = 0; i < args.Length - 2; i++)
        {
            if (!names.Contains(args[i], StringComparer.OrdinalIgnoreCase))
                continue;

            var value = args[i + 2];
            return value.StartsWith("--", StringComparison.Ordinal) ? null : value;
        }

        return null;
    }

    private static string? FirstPositional(string[] args, int startIndex)    {
        for (var i = startIndex; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
                return args[i];
        }

        return null;
    }

    private static int PrintResult(string json)
    {
        Console.WriteLine(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("ok", out var ok)
                && ok.ValueKind == JsonValueKind.False
                ? 1
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static string MaskKey(string key)
    {
        if (string.IsNullOrEmpty(key))
            return "(vacía)";
        if (key.Length <= 4)
            return "***";
        return key[..2] + "***" + key[^2..];
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
MtaBridgeMcp — puente MTA para agentes de IA

Uso:
  MtaBridgeMcp.exe                          Inicia el servidor MCP por stdio (lo usa el cliente de escritorio)
  MtaBridgeMcp.exe --use-server <nombre>    Cambia el servidor activo sin IA
  MtaBridgeMcp.exe --list-servers           Lista perfiles y marca el activo
  MtaBridgeMcp.exe --config-path            Muestra la ruta del archivo de configuracion
  MtaBridgeMcp.exe --create-config          Crea mta-bridge.json si no existe
  MtaBridgeMcp.exe --set <clave> <valor>    Cambia un valor de la configuracion
  MtaBridgeMcp.exe --add-server <nombre>    Anade un perfil de servidor
  MtaBridgeMcp.exe --remove-server <nombre> Elimina un perfil de servidor
  MtaBridgeMcp.exe --show-server [--server <nombre>]
  MtaBridgeMcp.exe --ping [--server <nombre>]
  MtaBridgeMcp.exe --status [--server <nombre>]
  MtaBridgeMcp.exe --start-server [--server <nombre>]
  MtaBridgeMcp.exe --stop-server [--server <nombre>]
  MtaBridgeMcp.exe --game-settings [--server <nombre>]
  MtaBridgeMcp.exe --apply-game-settings [--server <nombre>]
  MtaBridgeMcp.exe --screenshot-game [--server <nombre>] [--timeout <segundos>]
  MtaBridgeMcp.exe --help

Configuracion:
  mta-bridge.json      Todo en un solo archivo: perfiles de servidor (servers),
                       ajustes del cliente (game) y de la wiki (wiki).
                       Se edita a mano o con los comandos --set / --add-server.

  El archivo se busca en este orden:
    1. --config <ruta>
    2. variable de entorno MTA_BRIDGE_CONFIG
    3. mta-bridge.json junto al ejecutable
    4. mta-bridge.json en el directorio actual

  Ejemplos:
    MtaBridgeMcp.exe --set activeServer hosted
    MtaBridgeMcp.exe --set hosted.baseAddress http://192.168.1.10:22005
    MtaBridgeMcp.exe --set game.resolution 1920x1080x32
    MtaBridgeMcp.exe --add-server hosted
    MtaBridgeMcp.exe --use-server hosted
""");
    }
}