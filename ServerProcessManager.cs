using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace MtaBridgeMcp;

/// <summary>
/// Arranca y detiene el proceso del servidor MTA de un perfil local.
/// Para perfiles hosteados (manageProcess=false) solo informa.
/// </summary>
public sealed class ServerProcessManager(ServerProfileStore profiles, MtaBridgeClient client)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly ServerProfileStore _profiles = profiles;
    private readonly MtaBridgeClient _client = client;

    public async Task<string> StartAsync(ServerProfile profile, string name)
    {
        if (!profile.ManageProcess)
            return Error("Este perfil no permite gestionar el proceso (manageProcess=false).");

        var uri = new Uri(profile.BaseAddress);
        if (!uri.IsLoopback)
            return Error("start_server solo puede gestionar procesos locales (baseAddress debe ser 127.0.0.1 o localhost).");

        var ping = await _client.PingAsync(profile, 2);
        if (JsonOk(ping))
            return Success(new { server = name, alreadyRunning = true, pid = FindPid(name, uri.Port), ping = ParseJson(ping) });

        if (IsPortListening(uri.Port))
            return Error($"El puerto {uri.Port} ya está en uso, pero el puente aiBridge no responde. Revisa el otro proceso/servidor.");

        var executable = ServerProfileStore.ResolvePath(profile.ServerExecutable);
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            return Error($"No existe serverExecutable: '{profile.ServerExecutable}'. Configura la ruta en el perfil.");

        var workingDirectory = string.IsNullOrWhiteSpace(profile.ServerWorkingDirectory)
            ? Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory
            : ServerProfileStore.ResolvePath(profile.ServerWorkingDirectory);

        if (!Directory.Exists(workingDirectory))
            return Error($"No existe serverWorkingDirectory: '{workingDirectory}'.");

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Normal,
        };

        foreach (var argument in profile.ServerArguments)
            startInfo.ArgumentList.Add(argument);

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception exception)
        {
            return Error($"No se pudo iniciar el servidor: {exception.Message}");
        }

        if (process is null)
            return Error("Process.Start devolvió null.");

        WritePid(name, process.Id, executable);

        var deadline = DateTime.UtcNow.AddSeconds(profile.StartupTimeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(1000);

            if (process.HasExited)
            {
                DeletePid(name);
                return Error($"El servidor terminó durante el arranque (exit code {process.ExitCode}). Revisa su consola/log.");
            }

            var health = await _client.PingAsync(profile, 2);
            if (JsonOk(health))
            {
                return Success(new
                {
                    server = name,
                    started = true,
                    pid = process.Id,
                    executable,
                    workingDirectory,
                    ping = ParseJson(health),
                });
            }
        }

        return Error($"El servidor arrancó (PID {process.Id}) pero aiBridge no respondió en {profile.StartupTimeoutSeconds}s. Revisa los logs del servidor y el puerto {uri.Port}.");
    }

    public async Task<string> StopAsync(ServerProfile profile, string name)
    {
        if (!profile.ManageProcess)
            return Error("Este perfil no permite gestionar el proceso (manageProcess=false).");

        var uri = new Uri(profile.BaseAddress);
        if (!uri.IsLoopback)
            return Error("stop_server solo puede gestionar procesos locales.");

        var pid = FindPid(name, uri.Port);
        if (pid is null)
        {
            if (!IsPortListening(uri.Port))
                return Success(new { server = name, alreadyStopped = true });

            return Error($"El puerto {uri.Port} está en uso, pero no se encontró el PID. No se detuvo nada.");
        }

        Process process;
        try
        {
            process = Process.GetProcessById(pid.Value);
        }
        catch
        {
            DeletePid(name);
            return Success(new { server = name, alreadyStopped = true, pid = pid.Value });
        }

        var expected = ServerProfileStore.ResolvePath(profile.ServerExecutable);
        if (!string.IsNullOrWhiteSpace(expected))
        {
            try
            {
                var actual = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(actual)
                    && !string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
                {
                    return Error($"El PID {pid} no corresponde a '{expected}'. No se detuvo nada.");
                }
            }
            catch
            {
                // Si no se puede leer MainModule, continuar con la comprobación de puerto/PID.
            }
        }

        try
        {
            process.CloseMainWindow();
            if (!process.WaitForExit(profile.ShutdownTimeoutSeconds * 1000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception exception)
        {
            return Error($"No se pudo detener el PID {pid}: {exception.Message}");
        }
        finally
        {
            DeletePid(name);
        }

        for (var i = 0; i < 10 && IsPortListening(uri.Port); i++)
            await Task.Delay(500);

        return Success(new
        {
            server = name,
            stopped = true,
            pid = pid.Value,
            portStillListening = IsPortListening(uri.Port),
        });
    }

    public async Task<string> GetStatusAsync(ServerProfile profile, string name)
    {
        var uri = new Uri(profile.BaseAddress);
        var ping = await _client.PingAsync(profile, 5);
        var pid = FindPid(name, uri.Port);
        string? processPath = null;

        if (pid is not null)
        {
            try
            {
                processPath = Process.GetProcessById(pid.Value).MainModule?.FileName;
            }
            catch
            {
                // Sin acceso al proceso.
            }
        }

        return Success(new
        {
            server = name,
            manageProcess = profile.ManageProcess,
            baseAddress = profile.BaseAddress,
            resourcesRoot = profile.ResourcesRoot,
            gameAddress = profile.GameAddress,
            gameResolution = profile.GameResolution,
            gameWindowed = profile.GameWindowed,
            gameConfigPath = new MtaClientConfigurator().ResolveConfigPath(profile),
            bridgeOk = JsonOk(ping),
            portListening = uri.IsLoopback ? (bool?)IsPortListening(uri.Port) : null,
            pid,
            processPath,
            ping = ParseJson(ping),
        });
    }

    public int? FindPid(string name, int port)
    {
        var stored = ReadPid(name);
        if (stored is not null && ProcessExists(stored.Value))
            return stored;

        return TryFindPidByPort(port);
    }

    private static bool ProcessExists(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPortListening(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Any(endpoint => endpoint.Port == port);
        }
        catch
        {
            return false;
        }
    }

    private static int? TryFindPidByPort(int port)
    {
        try
        {
            var startInfo = new ProcessStartInfo("netstat", "-ano -p tcp")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };

            using var process = Process.Start(startInfo);
            if (process is null)
                return null;

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);

            foreach (var rawLine in output.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || !line.Contains("LISTENING", StringComparison.OrdinalIgnoreCase))
                    continue;

                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 5)
                    continue;

                var local = parts[1];
                var colon = local.LastIndexOf(':');
                if (colon < 0 || !int.TryParse(local[(colon + 1)..], out var localPort) || localPort != port)
                    continue;

                if (int.TryParse(parts[^1], out var pid))
                    return pid;
            }
        }
        catch
        {
            // netstat no disponible o salida inesperada.
        }

        return null;
    }

    private static string PidPath(string name)
        => Path.Combine(AppContext.BaseDirectory, "runtime", Sanitize(name) + ".pid");

    private static void WritePid(string name, int pid, string executable)
    {
        var path = PidPath(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, pid.ToString());
        var metaPath = path + ".json";
        File.WriteAllText(metaPath, JsonSerializer.Serialize(new
        {
            pid,
            executable,
            startedAt = DateTimeOffset.UtcNow,
        }, Json));
    }

    private static int? ReadPid(string name)
    {
        var path = PidPath(name);
        if (!File.Exists(path))
            return null;

        return int.TryParse(File.ReadAllText(path).Trim(), out var pid) ? pid : null;
    }

    private static void DeletePid(string name)
    {
        foreach (var path in new[] { PidPath(name), PidPath(name) + ".json" })
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignorar.
            }
        }
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static bool JsonOk(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("ok", out var ok)
                && ok.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    private static object? ParseJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<JsonElement>(json);
        }
        catch
        {
            return json;
        }
    }

    private static string Success(object value) => JsonSerializer.Serialize(new { ok = true, result = value }, Json);

    private static string Error(string message) => JsonSerializer.Serialize(new { ok = false, error = message }, Json);
}