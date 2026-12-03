using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace MtaBridgeMcp;

/// <summary>
/// Escribe la resolución y el modo de ventana en coreconfig.xml antes de lanzar
/// el cliente MTA, y desactiva el diálogo de selección de dispositivo. Así se
/// evita que el cliente se quede esperando una selección manual.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MtaClientConfigurator
{
    private const string DeviceSelectionKeyWow =
        @"Software\WOW6432Node\Multi Theft Auto: San Andreas All\1.6\Settings\general";

    private const string DeviceSelectionKey32 =
        @"Software\Multi Theft Auto: San Andreas All\1.6\Settings\general";

    private const string DeviceSelectionValue = "device-selection-disabled";

    private static readonly Regex ResolutionPattern = new(
        @"^(?<w>\d{3,5})x(?<h>\d{3,5})(?:x(?<bpp>16|32))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public GameConfigResult Inspect(ServerProfile profile)
    {
        var path = ResolveConfigPath(profile);
        if (!File.Exists(path))
        {
            return new GameConfigResult
            {
                Ok = false,
                ConfigPath = path,
                Resolution = profile.GameResolution,
                Windowed = profile.GameWindowed,
                DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                Message = "No se encontró coreconfig.xml. Configura gameConfigPath en el perfil.",
            };
        }

        try
        {
            var document = XDocument.Load(path, LoadOptions.PreserveWhitespace);
            var settings = document.Root?.Element("settings");
            if (settings is null)
            {
                return new GameConfigResult
                {
                    Ok = false,
                    ConfigPath = path,
                    Resolution = profile.GameResolution,
                    Windowed = profile.GameWindowed,
                    DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                    Message = "coreconfig.xml no contiene <settings>.",
                };
            }

            return new GameConfigResult
            {
                Ok = true,
                Applied = false,
                ConfigPath = path,
                Resolution = Value(settings, "display_resolution"),
                Windowed = Value(settings, "display_windowed") == "1",
                DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                Message = "Configuración actual del cliente.",
            };
        }
        catch (Exception exception)
        {
            return new GameConfigResult
            {
                Ok = false,
                ConfigPath = path,
                Resolution = profile.GameResolution,
                Windowed = profile.GameWindowed,
                DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                Message = $"No se pudo leer coreconfig.xml: {exception.Message}",
            };
        }
    }

    public GameConfigResult Apply(ServerProfile profile)
    {
        var path = ResolveConfigPath(profile);
        if (!File.Exists(path))
        {
            return new GameConfigResult
            {
                Ok = false,
                ConfigPath = path,
                Resolution = profile.GameResolution,
                Windowed = profile.GameWindowed,
                DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                Message = "No se encontró coreconfig.xml. Configura gameConfigPath en el perfil.",
            };
        }

        if (IsClientRunning())
        {
            return new GameConfigResult
            {
                Ok = true,
                Applied = false,
                Skipped = true,
                ConfigPath = path,
                Resolution = profile.GameResolution,
                Windowed = profile.GameWindowed,
                DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                Message = "El cliente MTA está en ejecución; no se modifica su configuración para no interferir.",
            };
        }

        var requestedResolution = NormalizeResolution(profile.GameResolution);
        if (requestedResolution is null)
        {
            return new GameConfigResult
            {
                Ok = false,
                ConfigPath = path,
                Resolution = profile.GameResolution,
                Windowed = profile.GameWindowed,
                DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                Message = "gameResolution debe tener el formato 1366x768 o 1366x768x32.",
            };
        }

        var deviceSelectionError = "";
        var deviceSelectionChanged = false;

        if (profile.DisableDeviceSelection)
        {
            try
            {
                deviceSelectionChanged = SetDeviceSelectionDisabled(true);
            }
            catch (Exception exception)
            {
                deviceSelectionError = $"No se pudo desactivar el diálogo de dispositivo: {exception.Message}";
            }
        }

        try
        {
            var document = XDocument.Load(path, LoadOptions.PreserveWhitespace);
            var settings = document.Root?.Element("settings");
            if (settings is null)
            {
                return new GameConfigResult
                {
                    Ok = false,
                    ConfigPath = path,
                    Resolution = requestedResolution,
                    Windowed = profile.GameWindowed,
                    DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                    Message = "coreconfig.xml no contiene <settings>.",
                };
            }

            var currentResolution = Value(settings, "display_resolution");
            var currentWindowed = Value(settings, "display_windowed");
            var desiredWindowed = profile.GameWindowed ? "1" : "0";

            var xmlChanged = !string.Equals(currentResolution, requestedResolution, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(currentWindowed, desiredWindowed, StringComparison.Ordinal);

            if (!xmlChanged)
            {
                var currentDeviceSelection = ReadDeviceSelectionDisabled();
                var message = deviceSelectionError.Length > 0
                    ? deviceSelectionError
                    : deviceSelectionChanged
                        ? "Se desactivó el diálogo de selección de dispositivo."
                        : "La configuración del cliente ya era la solicitada.";

                return new GameConfigResult
                {
                    Ok = deviceSelectionError.Length == 0,
                    Applied = deviceSelectionChanged,
                    ConfigPath = path,
                    Resolution = requestedResolution,
                    Windowed = profile.GameWindowed,
                    DeviceSelectionDisabled = currentDeviceSelection,
                    Message = message,
                };
            }

            var backup = path + ".mcp-backup";
            if (!File.Exists(backup))
                File.Copy(path, backup, overwrite: false);

            Set(settings, "display_resolution", requestedResolution);
            Set(settings, "display_windowed", desiredWindowed);
            Set(settings, "show_unsafe_resolutions", "0");

            var temporary = path + ".mcp-tmp";
            document.Save(temporary, SaveOptions.DisableFormatting);
            File.Move(temporary, path, overwrite: true);

            var finalMessage = $"Resolución aplicada: {requestedResolution} ({(profile.GameWindowed ? "ventana" : "fullscreen")}).";
            if (deviceSelectionError.Length > 0)
                finalMessage += " " + deviceSelectionError;

            return new GameConfigResult
            {
                Ok = deviceSelectionError.Length == 0,
                Applied = true,
                ConfigPath = path,
                Resolution = requestedResolution,
                Windowed = profile.GameWindowed,
                DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                Message = finalMessage,
            };
        }
        catch (UnauthorizedAccessException exception)
        {
            return new GameConfigResult
            {
                Ok = false,
                ConfigPath = path,
                Resolution = requestedResolution,
                Windowed = profile.GameWindowed,
                DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                Message = $"Sin permisos para escribir coreconfig.xml: {exception.Message}",
            };
        }
        catch (Exception exception)
        {
            return new GameConfigResult
            {
                Ok = false,
                ConfigPath = path,
                Resolution = requestedResolution,
                Windowed = profile.GameWindowed,
                DeviceSelectionDisabled = ReadDeviceSelectionDisabled(),
                Message = $"No se pudo aplicar la configuración del cliente: {exception.Message}",
            };
        }
    }

    public string ResolveConfigPath(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.GameConfigPath))
            return ServerProfileStore.ResolvePath(profile.GameConfigPath);

        var installDirectory = DetectInstallDirectory();
        if (!string.IsNullOrWhiteSpace(installDirectory))
            return Path.Combine(installDirectory, "MTA", "config", "coreconfig.xml");

        return @"C:\Program Files (x86)\MTA San Andreas 1.6\MTA\config\coreconfig.xml";
    }

    public string ResolveInstallDirectory(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.GameConfigPath))
        {
            var configPath = ResolveConfigPath(profile);
            var configDirectory = Path.GetDirectoryName(configPath);
            var mtaDirectory = configDirectory is null ? null : Path.GetDirectoryName(configDirectory);
            var installDirectory = mtaDirectory is null ? null : Path.GetDirectoryName(mtaDirectory);
            if (!string.IsNullOrWhiteSpace(installDirectory))
                return installDirectory;
        }

        return DetectInstallDirectory()
            ?? @"C:\Program Files (x86)\MTA San Andreas 1.6";
    }

    public static bool IsClientRunning()
    {
        foreach (var name in new[] { "gta_sa", "Multi Theft Auto" })
        {
            try
            {
                if (Process.GetProcessesByName(name).Length > 0)
                    return true;
            }
            catch
            {
                // Ignorar errores de enumeración de procesos.
            }
        }

        return false;
    }

    public static bool? ReadDeviceSelectionDisabled()
    {
        try
        {
            using var key = OpenSettingsKey(writable: false);
            var value = key?.GetValue(DeviceSelectionValue) as string;
            return value is "1" or "true";
        }
        catch
        {
            return null;
        }
    }

    private static bool SetDeviceSelectionDisabled(bool disabled)
    {
        using var key = OpenSettingsKey(writable: true)
            ?? throw new InvalidOperationException("No se encontró la clave de configuración de MTA en el registro.");

        var desired = disabled ? "1" : "0";
        var current = key.GetValue(DeviceSelectionValue) as string;
        if (current == desired)
            return false;

        key.SetValue(DeviceSelectionValue, desired, RegistryValueKind.String);
        return true;
    }

    private static RegistryKey? OpenSettingsKey(bool writable)
    {
        foreach (var path in new[] { DeviceSelectionKeyWow, DeviceSelectionKey32 })
        {
            try
            {
                var key = Registry.LocalMachine.OpenSubKey(path, writable);
                if (key is not null)
                    return key;
            }
            catch
            {
                // Probar la siguiente ruta.
            }
        }

        return null;
    }

    private static string? DetectInstallDirectory()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(@"mtasa\shell\open\command");
            var command = key?.GetValue(null) as string;
            if (string.IsNullOrWhiteSpace(command))
                return null;

            var executable = ExtractExecutable(command);
            return string.IsNullOrWhiteSpace(executable) ? null : Path.GetDirectoryName(executable);
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractExecutable(string command)
    {
        command = command.Trim();

        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end > 1)
                return command[1..end];
        }

        var space = command.IndexOf(' ');
        return space > 0 ? command[..space] : command;
    }

    private static string Value(XElement settings, string name)
        => settings.Element(name)?.Value ?? "";

    private static void Set(XElement settings, string name, string value)
    {
        var element = settings.Element(name);
        if (element is null)
            settings.Add(new XElement(name, value));
        else
            element.Value = value;
    }

    private static string? NormalizeResolution(string resolution)
    {
        var match = ResolutionPattern.Match((resolution ?? "").Trim());
        if (!match.Success)
            return null;

        var width = int.Parse(match.Groups["w"].Value);
        var height = int.Parse(match.Groups["h"].Value);
        var bpp = match.Groups["bpp"].Success ? match.Groups["bpp"].Value : "32";

        if (width < 320 || height < 240 || width > 7680 || height > 4320)
            return null;

        return $"{width}x{height}x{bpp}";
    }
}