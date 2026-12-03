using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

namespace MtaBridgeMcp;

/// <summary>
/// Captura la pantalla del cliente MTA usando el atajo F12 del cliente, que
/// guarda un PNG en la carpeta screenshots de la instalación. Si el mensaje a
/// la ventana no funciona, enfoca el cliente y simula F12.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GameScreenshotService(MtaClientConfigurator config)
{
    private const int VkF12 = 0x7B;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint KeyEventKeyUp = 0x0002;
    private const int SwRestore = 9;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly MtaClientConfigurator _config = config;

    public async Task<string> CaptureAsync(ServerProfile profile, string serverName, int timeoutSeconds)
    {
        var screenshotsDirectory = ResolveScreenshotsDirectory(profile);
        if (string.IsNullOrWhiteSpace(screenshotsDirectory))
            return Error("No se pudo resolver la carpeta screenshots del cliente.");

        Directory.CreateDirectory(screenshotsDirectory);

        var process = FindGameProcess();
        if (process is null)
            return Error("No hay un cliente MTA/gta_sa en ejecución con ventana.");

        var before = new HashSet<string>(
            Directory.GetFiles(screenshotsDirectory, "*.png", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFullPath),
            StringComparer.OrdinalIgnoreCase);

        var deadline = DateTime.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 3, 30));
        var method = "postmessage";

        SendF12ToWindow(process.MainWindowHandle);

        var file = await WaitForNewPngAsync(screenshotsDirectory, before, deadline);
        if (file is null)
        {
            method = "keybd_event";

            if (!BringToForeground(process.MainWindowHandle))
            {
                return Error("No se pudo enfocar la ventana del cliente para simular F12.");
            }

            keybd_event(VkF12, 0, 0, UIntPtr.Zero);
            keybd_event(VkF12, 0, KeyEventKeyUp, UIntPtr.Zero);

            file = await WaitForNewPngAsync(screenshotsDirectory, before, deadline);
        }

        if (file is null)
        {
            return Error(
                $"No apareció ninguna captura nueva en '{screenshotsDirectory}'. " +
                "Comprueba que F12 sigue vinculado a 'screenshot' en coreconfig.xml.");
        }

        var info = new FileInfo(file);
        return JsonSerializer.Serialize(new
        {
            ok = true,
            result = new
            {
                server = serverName,
                screenshotPath = info.FullName,
                screenshotsDirectory,
                sizeBytes = info.Length,
                timestampUtc = info.LastWriteTimeUtc,
                processId = process.Id,
                windowTitle = process.MainWindowTitle,
                method,
                hint = "Usa la herramienta de lectura de imágenes sobre screenshotPath para visualizarla.",
            },
        }, Json);
    }

    public string ResolveScreenshotsDirectory(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.GameScreenshotsPath))
            return ServerProfileStore.ResolvePath(profile.GameScreenshotsPath);

        var installDirectory = _config.ResolveInstallDirectory(profile);
        return Path.Combine(installDirectory, "screenshots");
    }

    private static Process? FindGameProcess()
        => Process.GetProcessesByName("gta_sa")
            .FirstOrDefault(process => process.MainWindowHandle != IntPtr.Zero)
           ?? Process.GetProcessesByName("Multi Theft Auto")
               .FirstOrDefault(process => process.MainWindowHandle != IntPtr.Zero);

    private static async Task<string?> WaitForNewPngAsync(
        string directory,
        HashSet<string> before,
        DateTime deadline)
    {
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(250);

            var candidates = Directory.GetFiles(directory, "*.png", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFullPath)
                .Where(path => !before.Contains(path))
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .ToList();

            if (candidates.Count > 0)
            {
                // Esperar a que el archivo termine de escribirse.
                await Task.Delay(150);
                return candidates[0].FullName;
            }
        }

        return null;
    }

    private static void SendF12ToWindow(IntPtr window)
    {
        PostMessage(window, WmKeyDown, (IntPtr)VkF12, (IntPtr)0x00000001);
        PostMessage(window, WmKeyUp, (IntPtr)VkF12, unchecked((IntPtr)0xC0000001));
    }

    private static bool BringToForeground(IntPtr window)
    {
        ShowWindow(window, SwRestore);
        SetForegroundWindow(window);
        return GetForegroundWindow() == window;
    }

    private static string Error(string message)
        => JsonSerializer.Serialize(new { ok = false, error = message }, Json);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}