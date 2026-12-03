using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MtaBridgeMcp;

/// <summary>Un archivo de pruebas leído del disco y listo para enviarse al puente.</summary>
public sealed record TestSource(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("code")] string Code);

/// <summary>
/// Cliente HTTP contra el resource aiBridge. Cada llamada resuelve el perfil
/// activo, de modo que cambiar de servidor no requiere reiniciar el MCP.
/// </summary>
public sealed class MtaBridgeClient(ServerProfileStore profiles, MtaClientConfigurator gameConfig)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ServerProfileStore _profiles = profiles;
    private readonly MtaClientConfigurator _gameConfig = gameConfig;
    private readonly ConcurrentDictionary<string, HttpClient> _clients = new();

    public (string Name, ServerProfile Profile) GetActive()
        => _profiles.GetActive();

    public GameConfigResult InspectGameConfig(ServerProfile profile)
        => _gameConfig.Inspect(profile);

    public GameConfigResult ApplyGameConfig(ServerProfile profile)
        => _gameConfig.Apply(profile);

    /// <summary>
    /// MTA devuelve los valores de retorno de un export HTTP como un array JSON,
    /// y el propio valor puede volver a ser un string con un array dentro.
    /// Desenvolvemos hasta quedarnos con el objeto JSON real.
    /// </summary>
    internal static string Unwrap(string body)
    {
        var current = body.Trim();

        for (var depth = 0; depth < 3; depth++)
        {
            if (current.Length == 0 || current[0] != '[')
                break;

            try
            {
                using var doc = JsonDocument.Parse(current);

                if (doc.RootElement.ValueKind != JsonValueKind.Array
                    || doc.RootElement.GetArrayLength() != 1)
                {
                    break;
                }

                var element = doc.RootElement[0];

                current = element.ValueKind == JsonValueKind.String
                    ? element.GetString()?.Trim() ?? current
                    : element.GetRawText().Trim();
            }
            catch (JsonException)
            {
                break;
            }
        }

        return current;
    }

    private HttpClient ClientFor(ServerProfile profile)
    {
        var key = $"{profile.BaseAddress}|{profile.UseProxy}";
        return _clients.GetOrAdd(key, _ => new HttpClient(new HttpClientHandler
        {
            UseProxy = profile.UseProxy,
        })
        {
            Timeout = TimeSpan.FromSeconds(120),
        });
    }

    private async Task<string> CallAsync(
        ServerProfile profile,
        string export,
        object?[] args,
        CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(args, Json);
        var baseAddress = profile.BaseAddress.TrimEnd('/');
        var uri = new Uri($"{baseAddress}/aiBridge/call/{export}");

        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };

        request.Headers.TryAddWithoutValidation("api-key", profile.ApiKey);

        try
        {
            using var response = await ClientFor(profile).SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                return JsonSerializer.Serialize(new
                {
                    ok = false,
                    error = $"HTTP {(int)response.StatusCode} from {export}",
                    body,
                });
            }

            return Unwrap(body);
        }
        catch (HttpRequestException exception)
        {
            var detail = exception.InnerException is { } inner
                ? $"{exception.Message} ({inner.GetType().Name}: {inner.Message})"
                : exception.Message;

            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = $"no se pudo conectar con el servidor MTA en {profile.BaseAddress}: {detail}",
                hint = "Comprueba que el servidor MTA está arrancado y el resource aiBridge iniciado (`start aiBridge`).",
            });
        }
        catch (TaskCanceledException)
        {
            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = $"tiempo agotado esperando respuesta de {export}",
                hint = "El servidor MTA está lento o el resource aiBridge no responde.",
            });
        }
    }

    public Task<string> PingAsync(CancellationToken ct = default)
        => PingAsync(GetActive().Profile, 120, ct);

    public async Task<string> PingAsync(ServerProfile profile, int timeoutSeconds = 120, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 120)));
        return await CallAsync(profile, "httpPing", [], timeout.Token);
    }

    public Task<string> ExecAsync(string code, CancellationToken ct = default)
        => CallAsync(GetActive().Profile, "httpExec", [code], ct);

    public Task<string> StartResourceAsync(string name, CancellationToken ct = default)
        => CallAsync(GetActive().Profile, "httpStartResource", [name], ct);

    public Task<string> RestartResourceAsync(string name, CancellationToken ct = default)
        => CallAsync(GetActive().Profile, "httpRestartResource", [name], ct);

    public Task<string> StopResourceAsync(string name, CancellationToken ct = default)
        => CallAsync(GetActive().Profile, "httpStopResource", [name], ct);

    public Task<string> GetResourceStateAsync(string name, CancellationToken ct = default)
        => CallAsync(GetActive().Profile, "httpGetResourceState", [name], ct);

    public Task<string> GetLogsAsync(int? since, CancellationToken ct = default)
        => CallAsync(GetActive().Profile, "httpGetLogs", [since ?? 0], ct);

    public Task<string> GetStateAsync(CancellationToken ct = default)
        => CallAsync(GetActive().Profile, "httpGetState", [], ct);

    // ---------------------------------------------------------------
    // Pruebas
    // ---------------------------------------------------------------

    public string ResourcesRoot()
        => GetActive().Profile.ResourcesRoot;

    /// <summary>Lee &lt;resourcesRoot&gt;/&lt;resource&gt;/tests/&lt;side&gt;/**/*.lua</summary>
    public IReadOnlyList<TestSource> LoadTests(string resource, string side)
    {
        var root = ResourcesRoot();
        if (string.IsNullOrWhiteSpace(root))
            return [];

        var dir = Path.Combine(root, resource, "tests", side);
        if (!Directory.Exists(dir))
            return [];

        try
        {
            return Directory
                .EnumerateFiles(dir, "*.lua", SearchOption.AllDirectories)
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .Select(file => new TestSource(
                    Path.GetRelativePath(dir, file).Replace('\\', '/'),
                    File.ReadAllText(file, Encoding.UTF8)))
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Ejecuta las suites server-side y devuelve el JSON del puente.</summary>
    public async Task<string> RunServerTestsAsync(
        string resource,
        string? filter,
        IReadOnlyList<TestSource> sources,
        CancellationToken ct = default)
    {
        var profile = GetActive().Profile;
        var payload = JsonSerializer.Serialize(new { suites = sources }, Json);
        return await CallAsync(profile, "httpRunServerTests", [payload, filter ?? ""], ct);
    }

    /// <summary>
    /// Envía las suites al cliente conectado, espera el resultado y devuelve el JSON del puente.
    /// </summary>
    public async Task<string> RunClientTestsAsync(
        string? player,
        IReadOnlyList<TestSource> sources,
        int timeoutSeconds,
        CancellationToken ct = default)
    {
        var profile = GetActive().Profile;
        var payload = JsonSerializer.Serialize(new { suites = sources }, Json);

        var startJson = await CallAsync(profile, "httpStartClientTests", [payload, player ?? ""], ct);

        using var startDoc = JsonDocument.Parse(startJson);

        if (!startDoc.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            return startJson;

        var token = startDoc.RootElement.GetProperty("token").GetString();
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);

        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(400, ct);
            var pollJson = await CallAsync(profile, "httpPollClientTests", [token], ct);

            using var pollDoc = JsonDocument.Parse(pollJson);
            if (!pollDoc.RootElement.TryGetProperty("status", out var statusElement))
                continue;

            var status = statusElement.GetString();

            if (status == "done")
            {
                var raw = pollDoc.RootElement.TryGetProperty("result", out var result)
                    ? result.GetString()
                    : null;

                return raw is null ? pollJson : Unwrap(raw);
            }

            if (status is "timeout" or "error")
                return pollJson;
        }

        return JsonSerializer.Serialize(new
        {
            ok = false,
            error = $"el cliente no respondió en {timeoutSeconds}s",
            token,
        });
    }

    /// <summary>
    /// Ejecuta Lua arbitrario en el cliente conectado. Solo devuelve valores
    /// síncronos; timers/eventos no se esperan.
    /// </summary>
    public async Task<string> ExecClientAsync(
        string code,
        string? player,
        int timeoutSeconds,
        CancellationToken ct = default)
    {
        var profile = GetActive().Profile;
        var startJson = await CallAsync(profile, "httpStartClientExec", [code, player ?? ""], ct);

        try
        {
            using var startDoc = JsonDocument.Parse(startJson);

            if (!startDoc.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                return startJson;

            var token = startDoc.RootElement.GetProperty("token").GetString();
            var deadline = DateTime.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 3, 120));

            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(250, ct);
                var pollJson = await CallAsync(profile, "httpPollClientExec", [token], ct);

                using var pollDoc = JsonDocument.Parse(pollJson);
                if (!pollDoc.RootElement.TryGetProperty("status", out var statusElement))
                    continue;

                var status = statusElement.GetString();

                if (status == "done")
                {
                    var raw = pollDoc.RootElement.TryGetProperty("result", out var result)
                        ? result.GetString()
                        : null;

                    return raw is null ? pollJson : Unwrap(raw);
                }

                if (status is "timeout" or "error")
                    return pollJson;
            }

            return JsonSerializer.Serialize(new
            {
                ok = false,
                error = $"el cliente no respondió en {timeoutSeconds}s",
                token,
            });
        }
        catch (JsonException)
        {
            return startJson;
        }
    }

    /// <summary>
    /// Asegura que hay un cliente conectado. Antes de lanzarlo, aplica la
    /// resolución configurada en coreconfig.xml para evitar el diálogo gráfico.
    /// </summary>
    public async Task<string> EnsurePlayerAsync(
        string? playerName,
        int timeoutSeconds,
        CancellationToken ct = default)
    {
        var (_, profile) = GetActive();
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var launched = false;
        var config = _gameConfig.Apply(profile);

        while (DateTime.UtcNow < deadline)
        {
            var stateJson = await GetStateAsync(ct);

            if (TryFindPlayer(stateJson, playerName, out var matchedName, out var playerCount))
            {
                // Confirmar que el jugador sigue conectado; evita falsos positivos
                // cuando el cliente acaba de desconectarse y el servidor aún no lo procesó.
                await Task.Delay(1200, ct);
                var confirmJson = await GetStateAsync(ct);

                if (TryFindPlayer(confirmJson, matchedName, out _, out var confirmedCount))
                {
                    return JsonSerializer.Serialize(new
                    {
                        ok = true,
                        player = matchedName,
                        players = confirmedCount,
                        launched,
                        gameConfig = config,
                    });
                }

                continue;
            }

            if (!launched && !string.IsNullOrWhiteSpace(profile.GameAddress))
            {
                try
                {
                    Process.Start(new ProcessStartInfo($"mtasa://{profile.GameAddress}")
                    {
                        UseShellExecute = true,
                    });

                    launched = true;
                }
                catch (Exception exception)
                {
                    return JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = $"no se pudo lanzar el cliente con mtasa://{profile.GameAddress}: {exception.Message}",
                        gameConfig = config,
                    });
                }
            }

            await Task.Delay(1500, ct);
        }

        return JsonSerializer.Serialize(new
        {
            ok = false,
            error = $"ningún cliente se conectó en {timeoutSeconds}s",
            launched,
            gameConfig = config,
            hint = "Comprueba que el servidor acepta conexiones y que el deep link mtasa:// funciona.",
        });
    }

    private static bool TryFindPlayer(string stateJson, string? playerName, out string? matchedName, out int playerCount)
    {
        matchedName = null;
        playerCount = 0;

        try
        {
            using var doc = JsonDocument.Parse(stateJson);

            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("players", out var players)
                || players.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            playerCount = players.GetArrayLength();

            foreach (var player in players.EnumerateArray())
            {
                var name = player.GetProperty("name").GetString();

                if (string.IsNullOrEmpty(playerName) || name == playerName)
                {
                    matchedName = name;
                    return true;
                }
            }
        }
        catch (JsonException)
        {
            // La respuesta no es un estado válido; se trata como "sin jugador".
        }

        return false;
    }

    /// <summary>Espera a que haya un jugador conectado (o a uno con ese nombre).</summary>
    public async Task<string> WaitForPlayerAsync(
        string? playerName,
        int timeoutSeconds,
        CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);

        while (DateTime.UtcNow < deadline)
        {
            var stateJson = await GetStateAsync(ct);

            try
            {
                using var doc = JsonDocument.Parse(stateJson);

                if (doc.RootElement.TryGetProperty("players", out var players)
                    && players.ValueKind == JsonValueKind.Array)
                {
                    foreach (var player in players.EnumerateArray())
                    {
                        var name = player.GetProperty("name").GetString();

                        if (string.IsNullOrEmpty(playerName) || name == playerName)
                        {
                            return JsonSerializer.Serialize(new
                            {
                                ok = true,
                                player = name,
                                players = players.GetArrayLength(),
                            });
                        }
                    }
                }
            }
            catch (JsonException)
            {
                return stateJson;
            }

            await Task.Delay(1000, ct);
        }

        return JsonSerializer.Serialize(new
        {
            ok = false,
            error = $"ningún jugador conectado en {timeoutSeconds}s",
        });
    }
}