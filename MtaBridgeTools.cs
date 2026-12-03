using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace MtaBridgeMcp;

[McpServerToolType]
public sealed class MtaBridgeTools(
    MtaBridgeClient bridge,
    ServerProfileStore profiles,
    ServerProcessManager processes,
    GameScreenshotService screenshots)
{
    [McpServerTool]
    [Description("Comprueba que el resource aiBridge está vivo en el servidor MTA activo y devuelve su estado, jugadores conectados y cursor de logs.")]
    public Task<string> ping() => bridge.PingAsync();

    [McpServerTool]
    [Description("Ejecuta Lua arbitrario en el servidor MTA activo y devuelve el resultado. Para devolver datos usa `return <valor>`; las tablas se serializan a JSON automáticamente.")]
    public Task<string> exec(
        [Description("Código Lua a ejecutar en el servidor.")] string code)
        => bridge.ExecAsync(code);

    [McpServerTool]
    [Description("Ejecuta Lua arbitrario en el cliente MTA conectado y devuelve los valores de retorno. Solo operaciones síncronas; timers/eventos no se esperan. Requiere un jugador conectado.")]
    public Task<string> exec_client(
        [Description("Código Lua a ejecutar en el cliente.")] string code,
        [Description("Nombre exacto del jugador. Vacío = primer jugador conectado.")] string? player = null,
        [Description("Segundos máximos de espera.")] int timeoutSeconds = 30)
        => bridge.ExecClientAsync(code, player, timeoutSeconds);

    [McpServerTool]
    [Description("Arranca un resource del servidor MTA activo.")]
    public Task<string> start_resource(
        [Description("Nombre del resource, por ejemplo aiBridgeDemo.")] string name)
        => AfterAction(bridge.StartResourceAsync(name), name, 500);

    [McpServerTool]
    [Description("Reinicia un resource del servidor MTA activo. Úsalo después de editar sus archivos.")]
    public Task<string> restart_resource(
        [Description("Nombre del resource.")] string name)
        => AfterAction(bridge.RestartResourceAsync(name), name, 900);

    [McpServerTool]
    [Description("Detiene un resource del servidor MTA activo.")]
    public Task<string> stop_resource(
        [Description("Nombre del resource.")] string name)
        => AfterAction(bridge.StopResourceAsync(name), name, 500);

    [McpServerTool]
    [Description("Lista los perfiles de servidor configurados, indica el activo y muestra su URL, resourcesRoot y si permite gestionar el proceso.")]
    public string list_servers()
    {
        var active = profiles.GetActive().Name;
        var builder = new StringBuilder();
        builder.AppendLine($"Servidor activo: {active}");
        builder.AppendLine();

        foreach (var (name, profile) in profiles.List())
        {
            builder.AppendLine($"{(string.Equals(name, active, StringComparison.OrdinalIgnoreCase) ? "*" : " ")} {name}");
            builder.AppendLine($"    baseAddress:      {profile.BaseAddress}");
            builder.AppendLine($"    apiKey:           {MaskKey(profile.ApiKey)}");
            builder.AppendLine($"    resourcesRoot:    {(string.IsNullOrWhiteSpace(profile.ResourcesRoot) ? "(no configurado)" : profile.ResourcesRoot)}");
            builder.AppendLine($"    gameAddress:      {profile.GameAddress}");
            builder.AppendLine($"    gameResolution:   {profile.GameResolution} ({(profile.GameWindowed ? "ventana" : "fullscreen")})");
            builder.AppendLine($"    disableDeviceSel: {profile.DisableDeviceSelection}");
            builder.AppendLine($"    manageProcess:    {profile.ManageProcess}");
            if (profile.ManageProcess)
                builder.AppendLine($"    serverExecutable: {profile.ServerExecutable}");
        }

        return builder.ToString();
    }

    [McpServerTool]
    [Description("Cambia el servidor activo por el nombre de un perfil configurado. El cambio se guarda en mta-bridge.json y aplica al instante.")]
    public string use_server(
        [Description("Nombre del perfil, por ejemplo local-test o hosted.")] string name)
    {
        try
        {
            profiles.SetActive(name);
            var (activeName, profile) = profiles.GetActive();
            return $"Servidor activo: {activeName}\n{profile.BaseAddress}\nresourcesRoot: {profile.ResourcesRoot}";
        }
        catch (Exception exception)
        {
            return $"ERROR: {exception.Message}";
        }
    }

    [McpServerTool]
    [Description("Muestra el estado del servidor activo o del perfil indicado: puente HTTP, proceso, PID, rutas y configuración del cliente.")]
    public async Task<string> server_info(
        [Description("Perfil opcional. Vacío = servidor activo.")] string? name = null)
    {
        var resolved = ResolveProfile(name);
        if (resolved.Error is not null)
            return resolved.Error;

        return await processes.GetStatusAsync(resolved.Profile!, resolved.Name!);
    }

    [McpServerTool]
    [Description("Arranca el proceso del servidor MTA del perfil activo o indicado. Solo funciona si manageProcess=true y el perfil es local.")]
    public async Task<string> start_server(
        [Description("Perfil opcional. Vacío = servidor activo.")] string? name = null)
    {
        var resolved = ResolveProfile(name);
        if (resolved.Error is not null)
            return resolved.Error;

        return await processes.StartAsync(resolved.Profile!, resolved.Name!);
    }

    [McpServerTool]
    [Description("Detiene el proceso del servidor MTA del perfil activo o indicado. Solo funciona si manageProcess=true y el perfil es local.")]
    public async Task<string> stop_server(
        [Description("Perfil opcional. Vacío = servidor activo.")] string? name = null)
    {
        var resolved = ResolveProfile(name);
        if (resolved.Error is not null)
            return resolved.Error;

        return await processes.StopAsync(resolved.Profile!, resolved.Name!);
    }

    [McpServerTool]
    [Description("Muestra la resolución y el modo de ventana configurados para el cliente MTA, y el coreconfig.xml que se usaría.")]
    public string game_settings(
        [Description("Perfil opcional. Vacío = servidor activo.")] string? name = null)
    {
        var resolved = ResolveProfile(name);
        if (resolved.Error is not null)
            return resolved.Error;

        var result = bridge.InspectGameConfig(resolved.Profile!);
        return JsonSerializer.Serialize(new
        {
            ok = result.Ok,
            server = resolved.Name,
            configPath = result.ConfigPath,
            resolution = result.Resolution,
            windowed = result.Windowed,
            deviceSelectionDisabled = result.DeviceSelectionDisabled,
            message = result.Message,
            requestedResolution = resolved.Profile!.GameResolution,
            requestedWindowed = resolved.Profile.GameWindowed,
        }, JsonOptions());
    }

    [McpServerTool]
    [Description("Aplica la resolución y el modo de ventana del perfil activo en coreconfig.xml antes de lanzar el cliente. Cierra el cliente MTA antes de usarlo para que no sobrescriba el archivo.")]
    public string apply_game_settings(
        [Description("Perfil opcional. Vacío = servidor activo.")] string? name = null)
    {
        var resolved = ResolveProfile(name);
        if (resolved.Error is not null)
            return resolved.Error;

        var result = bridge.ApplyGameConfig(resolved.Profile!);
        return JsonSerializer.Serialize(new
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
        }, JsonOptions());
    }

    [McpServerTool]
    [Description("Toma una captura del cliente MTA/gta_sa en ejecución usando F12 y devuelve la ruta del PNG. Usa la herramienta de lectura de imágenes para verla. Puede enfocar la ventana del cliente.")]
    public async Task<string> screenshot_game(
        [Description("Perfil opcional. Vacío = servidor activo.")] string? name = null,
        [Description("Segundos máximos para esperar el archivo de captura.")] int timeoutSeconds = 10)
    {
        var resolved = ResolveProfile(name);
        if (resolved.Error is not null)
            return resolved.Error;

        return await screenshots.CaptureAsync(resolved.Profile!, resolved.Name!, timeoutSeconds);
    }

    [McpServerTool]
    [Description("Devuelve mensajes de debug del servidor activo (errores, warnings, outputDebugString). Usa `since` con el cursor devuelto por ping/get_state para recibir sólo lo nuevo.")]
    public Task<string> get_logs(
        [Description("Cursor: devuelve sólo entradas con seq mayor que este valor. 0 = todo el buffer.")] int since = 0)
        => bridge.GetLogsAsync(since);

    [McpServerTool]
    [Description("Estado del servidor activo: jugadores conectados, resources y su estado, número de elementos en el árbol.")]
    public Task<string> get_state() => bridge.GetStateAsync();

    [McpServerTool]
    [Description("Lista los jugadores conectados ahora mismo al servidor MTA activo.")]
    public async Task<string> list_players()
    {
        var state = await bridge.GetStateAsync();

        using var doc = JsonDocument.Parse(state);

        if (!doc.RootElement.TryGetProperty("players", out var players))
            return state;

        var builder = new StringBuilder();
        var count = players.GetArrayLength();
        builder.AppendLine(count == 0 ? "No hay jugadores conectados." : $"{count} jugador(es) conectado(s):");

        foreach (var player in players.EnumerateArray())
        {
            builder.AppendLine(
                $"- {player.GetProperty("name").GetString()} | dimension {player.GetProperty("dimension").GetInt32()} | vida {player.GetProperty("health").GetInt32()}");
        }

        return builder.ToString();
    }

    [McpServerTool]
    [Description("Lista los archivos de pruebas del servidor activo: <resourcesRoot>/<resource>/tests/server/*.lua y .../client/*.lua.")]
    public string list_tests(
        [Description("Nombre del resource.")] string resource)
    {
        var root = bridge.ResourcesRoot();
        if (string.IsNullOrWhiteSpace(root))
            return "resourcesRoot no está configurado en el perfil activo.";

        var builder = new StringBuilder();

        foreach (var side in new[] { "server", "client" })
        {
            var tests = bridge.LoadTests(resource, side);
            builder.AppendLine($"== {side} ({tests.Count} archivo(s)) ==");

            if (tests.Count == 0)
                builder.AppendLine("  (sin pruebas)");

            foreach (var test in tests)
                builder.AppendLine($"  - {test.Name}");
        }

        return builder.ToString();
    }

    [McpServerTool]
    [Description("Ejecuta las pruebas de un resource. Lee los archivos desde <resourcesRoot>/<resource>/tests/<side>/, los envía al servidor MTA y devuelve el resultado caso por caso.")]
    public async Task<string> run_tests(
        [Description("Nombre del resource bajo prueba.")] string resource,
        [Description("server, client o both.")] string side = "server",
        [Description("Filtro opcional: sólo casos cuyo nombre contenga este texto.")] string? filter = null,
        [Description("Nombre del jugador en cuyo cliente correr las pruebas client-side. Vacío = primer jugador conectado.")] string? player = null,
        [Description("Segundos de espera para pruebas client-side.")] int timeoutSeconds = 60)
    {
        var sides = side.ToLowerInvariant() switch
        {
            "both" => new[] { "server", "client" },
            "client" => new[] { "client" },
            _ => new[] { "server" },
        };

        var builder = new StringBuilder();

        try
        {
            foreach (var currentSide in sides)
            {
                var sources = bridge.LoadTests(resource, currentSide);

                if (sources.Count == 0)
                {
                    builder.AppendLine($"[{currentSide}] sin archivos de prueba en {resource}/tests/{currentSide}/");
                    continue;
                }

                string json = currentSide == "server"
                    ? await bridge.RunServerTestsAsync(resource, filter, sources)
                    : await bridge.RunClientTestsAsync(player, sources, timeoutSeconds);

                builder.AppendLine(Format(currentSide, json));
            }
        }
        catch (Exception exception)
        {
            builder.AppendLine($"ERROR interno en run_tests: {exception.GetType().Name}: {exception.Message}");
        }

        return builder.ToString();
    }

    [McpServerTool]
    [Description("Asegura que hay un cliente MTA conectado. Antes de lanzarlo aplica gameResolution/gameWindowed en coreconfig.xml para evitar el diálogo de pantalla/resolución. Si no hay jugador, lanza el juego con mtasa://host:puerto y espera.")]
    public Task<string> ensure_player(
        [Description("Nombre exacto del jugador esperado. Vacío = cualquiera.")] string? name = null,
        [Description("Segundos máximos de espera mientras arranca y conecta el cliente.")] int timeoutSeconds = 120)
        => bridge.EnsurePlayerAsync(name, timeoutSeconds);

    [McpServerTool]
    [Description("Espera hasta que haya un jugador conectado al servidor MTA activo (o uno con ese nombre). Útil antes de correr pruebas client-side.")]
    public Task<string> wait_for_player(
        [Description("Nombre exacto del jugador. Vacío = cualquier jugador.")] string? name = null,
        [Description("Segundos máximos de espera.")] int timeoutSeconds = 180)
        => bridge.WaitForPlayerAsync(name, timeoutSeconds);

    private (string? Name, ServerProfile? Profile, string? Error) ResolveProfile(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            var (activeName, activeProfile) = profiles.GetActive();
            return (activeName, activeProfile, null);
        }

        var named = profiles.GetNamed(name);
        return named is null
            ? (null, null, $"No existe el perfil '{name}'. Usa list_servers para ver los disponibles.")
            : (named.Value.Name, named.Value.Profile, null);
    }

    private async Task<string> AfterAction(Task<string> action, string name, int delayMs)
    {
        var result = await action;
        await Task.Delay(delayMs);

        try
        {
            var state = await bridge.GetResourceStateAsync(name);
            return state.Contains("\"ok\":false", StringComparison.Ordinal) ? result : state;
        }
        catch
        {
            return result;
        }
    }

    private static string MaskKey(string key)
    {
        if (string.IsNullOrEmpty(key))
            return "(vacía)";
        if (key.Length <= 4)
            return "***";
        return key[..2] + "***" + key[^2..];
    }

    private static JsonSerializerOptions JsonOptions() => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static string Format(string side, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(MtaBridgeClient.Unwrap(json));
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return $"[{side}] respuesta inesperada: {json}";

            if (!root.TryGetProperty("ok", out var okElement))
                return $"[{side}] respuesta inesperada: {json}";

            var builder = new StringBuilder();

            if (!okElement.GetBoolean())
            {
                if (root.TryGetProperty("error", out var errorElement)
                    && errorElement.ValueKind == JsonValueKind.String
                    && errorElement.GetString() is { Length: > 0 } message)
                {
                    builder.AppendLine($"[{side}] ERROR: {message}");
                    return builder.ToString();
                }
            }

            var passed = root.TryGetProperty("passed", out var passedElement) ? passedElement.GetInt32() : 0;
            var failed = root.TryGetProperty("failed", out var failedElement) ? failedElement.GetInt32() : 0;
            var total = root.TryGetProperty("total", out var totalElement) ? totalElement.GetInt32() : passed + failed;
            var duration = root.TryGetProperty("durationMs", out var durationElement) ? durationElement.GetInt32() : 0;

            var status = failed == 0 ? "OK" : "FALLOS";
            builder.AppendLine($"[{side}] {status}: {passed}/{total} pasaron, {failed} fallaron en {duration}ms");

            if (!root.TryGetProperty("suites", out var suites))
                return builder.ToString();

            foreach (var suite in suites.EnumerateArray())
            {
                var name = suite.TryGetProperty("name", out var n) ? n.GetString() : "?";
                builder.AppendLine($"  {name}");

                if (suite.TryGetProperty("error", out var suiteError)
                    && suiteError.ValueKind == JsonValueKind.String
                    && suiteError.GetString() is { Length: > 0 } message)
                {
                    builder.AppendLine($"    !! {message}");
                    continue;
                }

                if (!suite.TryGetProperty("results", out var results))
                    continue;

                foreach (var result in results.EnumerateArray())
                {
                    var caseName = result.GetProperty("name").GetString();
                    var caseOk = result.GetProperty("ok").GetBoolean();
                    var caseDuration = result.TryGetProperty("durationMs", out var d) ? d.GetInt32() : 0;

                    if (caseOk)
                        builder.AppendLine($"    + {caseName} ({caseDuration}ms)");
                    else
                    {
                        var error = result.TryGetProperty("error", out var e) ? e.GetString() : "error";
                        builder.AppendLine($"    X {caseName} ({caseDuration}ms)");
                        builder.AppendLine($"      {error}");
                    }
                }
            }

            return builder.ToString();
        }
        catch (JsonException)
        {
            return $"[{side}] {json}";
        }
    }
}