using System.Text.Json.Serialization;

namespace MtaBridgeMcp;

/// <summary>
/// Configuracion del cliente de juego (MTA: San Andreas). Es global: el
/// cliente es uno solo en la maquina, asi que no se repite en cada perfil de
/// servidor. Un perfil puede sobrescribirla si lo necesita.
/// </summary>
public sealed class GameSettings
{
    /// <summary>Resolucion que se escribe en coreconfig.xml. Ej: 1366x768x32</summary>
    public string Resolution { get; set; } = "1366x768x32";

    /// <summary>true = el cliente se abre en ventana; false = fullscreen.</summary>
    public bool Windowed { get; set; } = true;

    /// <summary>Desactiva el dialogo de seleccion de dispositivo/pantalla de MTA.</summary>
    public bool DisableDeviceSelection { get; set; } = true;

    /// <summary>Ruta opcional a coreconfig.xml. Vacio = detectar desde el instalador de MTA.</summary>
    public string CoreConfigPath { get; set; } = "";

    /// <summary>Ruta opcional a la carpeta de capturas del cliente. Vacio = detectar.</summary>
    public string ScreenshotsPath { get; set; } = "";
}

/// <summary>
/// Configuracion de la consulta a la wiki oficial de MTA:SA.
/// </summary>
public sealed class WikiSettings
{
    /// <summary>Si es false, las herramientas wiki_* responden con un aviso.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Base de la wiki que se consulta.</summary>
    public string BaseUrl { get; set; } = "https://wiki.multitheftauto.com/wiki/";

    /// <summary>Peticiones simultaneas contra la wiki.</summary>
    public int MaxConcurrentRequests { get; set; } = 3;

    /// <summary>Segundos de espera maximos por peticion.</summary>
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>
/// Lo que se lee del archivo mta-bridge.json para un servidor. Los campos
/// opcionales en null se heredan del bloque global "game".
/// </summary>
public sealed class ServerProfileSettings
{
    /// <summary>URL HTTP del resource aiBridge. Ej: http://127.0.0.1:22005</summary>
    public string? BaseAddress { get; set; }

    /// <summary>Alias de BaseAddress, mas intuitivo al editar el archivo a mano.</summary>
    public string? Url { get; set; }

    /// <summary>Valor de la cabecera api-key del resource aiBridge.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Carpeta local de resources para descubrir tests. Vacio = tests deshabilitados.</summary>
    public string? ResourcesRoot { get; set; }

    /// <summary>host:puerto del servidor de juego para el deep link mtasa://</summary>
    public string? GameAddress { get; set; }

    /// <summary>Si es true, el MCP puede arrancar/parar el proceso del servidor.</summary>
    public bool? ManageProcess { get; set; }

    /// <summary>Ruta al ejecutable del servidor. Solo para perfiles locales gestionados.</summary>
    public string? ServerExecutable { get; set; }

    /// <summary>Directorio de trabajo del servidor. Si esta vacio se usa el del ejecutable.</summary>
    public string? ServerWorkingDirectory { get; set; }

    /// <summary>Argumentos opcionales para el ejecutable del servidor.</summary>
    public string[]? ServerArguments { get; set; }

    /// <summary>Segundos de espera a que el puente HTTP responda tras arrancar.</summary>
    public int? StartupTimeoutSeconds { get; set; }

    /// <summary>Segundos de espera para un cierre ordenado antes de forzar el proceso.</summary>
    public int? ShutdownTimeoutSeconds { get; set; }

    /// <summary>Permitir proxy del sistema al conectar con un servidor hosteado.</summary>
    public bool? UseProxy { get; set; }

    // Ajustes del cliente heredables (si se omiten, se usa el bloque global "game").

    public string? GameResolution { get; set; }
    public bool? GameWindowed { get; set; }
    public bool? DisableDeviceSelection { get; set; }
    public string? GameConfigPath { get; set; }
    public string? GameScreenshotsPath { get; set; }
}

/// <summary>
/// Contenido completo del archivo mta-bridge.json.
/// </summary>
public sealed class MtaBridgeConfig
{
    /// <summary>Nombre del perfil activo.</summary>
    public string ActiveServer { get; set; } = "";

    /// <summary>Perfiles de servidores, indexados por nombre.</summary>
    public Dictionary<string, ServerProfileSettings> Servers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ajustes globales del cliente de juego.</summary>
    public GameSettings Game { get; set; } = new();

    /// <summary>Ajustes de la consulta a la wiki.</summary>
    public WikiSettings Wiki { get; set; } = new();
}

/// <summary>
/// Perfil de un servidor MTA ya resuelto, listo para usar. Permite tener varios
/// servidores locales o hosteados y cambiar entre ellos sin tocar el codigo.
/// </summary>
public sealed class ServerProfile
{
    /// <summary>URL HTTP del resource aiBridge. Ej: http://127.0.0.1:22005</summary>
    public string BaseAddress { get; set; } = "http://127.0.0.1:22005";

    /// <summary>Valor de la cabecera api-key del resource aiBridge.</summary>
    public string ApiKey { get; set; } = "default";

    /// <summary>Carpeta local de resources para descubrir tests. Vacio = tests deshabilitados.</summary>
    public string ResourcesRoot { get; set; } = "";

    /// <summary>host:puerto del servidor de juego para el deep link mtasa://</summary>
    public string GameAddress { get; set; } = "127.0.0.1:22003";

    /// <summary>Si es true, el MCP puede arrancar/parar el proceso del servidor.</summary>
    public bool ManageProcess { get; set; }

    /// <summary>Ruta al ejecutable del servidor. Solo para perfiles locales gestionados.</summary>
    public string ServerExecutable { get; set; } = "";

    /// <summary>Directorio de trabajo del servidor. Si esta vacio se usa el del ejecutable.</summary>
    public string ServerWorkingDirectory { get; set; } = "";

    /// <summary>Argumentos opcionales para el ejecutable del servidor.</summary>
    public string[] ServerArguments { get; set; } = [];

    /// <summary>Segundos de espera a que el puente HTTP responda tras arrancar.</summary>
    public int StartupTimeoutSeconds { get; set; } = 60;

    /// <summary>Segundos de espera para un cierre ordenado antes de forzar el proceso.</summary>
    public int ShutdownTimeoutSeconds { get; set; } = 15;

    /// <summary>Permitir proxy del sistema al conectar con un servidor hosteado.</summary>
    public bool UseProxy { get; set; }

    /// <summary>Resolucion que se escribe en coreconfig.xml antes de lanzar el cliente.</summary>
    public string GameResolution { get; set; } = "1366x768x32";

    /// <summary>Si es true, el cliente se abre en ventana. Si no, se usa el modo fullscreen configurado.</summary>
    public bool GameWindowed { get; set; } = true;

    /// <summary>Ruta opcional a coreconfig.xml. Si esta vacia se detecta desde el instalador de MTA.</summary>
    public string GameConfigPath { get; set; } = "";

    /// <summary>Ruta opcional a la carpeta screenshots del cliente. Vacio = detectar.</summary>
    public string GameScreenshotsPath { get; set; } = "";

    /// <summary>Desactiva el dialogo de seleccion de dispositivo/pantalla de MTA.</summary>
    public bool DisableDeviceSelection { get; set; } = true;

    [JsonIgnore]
    public string Name { get; set; } = "";

    /// <summary>
    /// Construye el perfil resuelto a partir de lo que hay en el archivo y de los
    /// ajustes globales de cliente.
    /// </summary>
    public static ServerProfile FromSettings(string name, ServerProfileSettings settings, GameSettings game)
    {
        var item = settings ?? new ServerProfileSettings();

        var baseAddress = FirstNonEmpty(item.BaseAddress, item.Url, "http://127.0.0.1:22005").Trim();
        if (!baseAddress.Contains("://", StringComparison.Ordinal))
            baseAddress = "http://" + baseAddress;

        var profile = new ServerProfile
        {
            Name = name,
            BaseAddress = baseAddress,
            ApiKey = FirstNonEmpty(item.ApiKey, "default"),
            ResourcesRoot = (item.ResourcesRoot ?? "").Trim(),
            GameAddress = FirstNonEmpty(item.GameAddress, "127.0.0.1:22003").Trim(),
            ManageProcess = item.ManageProcess ?? false,
            ServerExecutable = (item.ServerExecutable ?? "").Trim(),
            ServerWorkingDirectory = (item.ServerWorkingDirectory ?? "").Trim(),
            ServerArguments = item.ServerArguments ?? [],
            StartupTimeoutSeconds = Math.Clamp(item.StartupTimeoutSeconds ?? 60, 5, 600),
            ShutdownTimeoutSeconds = Math.Clamp(item.ShutdownTimeoutSeconds ?? 15, 2, 120),
            UseProxy = item.UseProxy ?? false,
            GameResolution = FirstNonEmpty(item.GameResolution, game.Resolution, "1366x768x32"),
            GameWindowed = item.GameWindowed ?? game.Windowed,
            DisableDeviceSelection = item.DisableDeviceSelection ?? game.DisableDeviceSelection,
            GameConfigPath = FirstNonEmpty(item.GameConfigPath, game.CoreConfigPath).Trim(),
            GameScreenshotsPath = FirstNonEmpty(item.GameScreenshotsPath, game.ScreenshotsPath).Trim(),
        };

        return profile;
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return "";
    }
}

public sealed class GameConfigResult
{
    public bool Ok { get; init; }
    public bool Applied { get; init; }
    public bool Skipped { get; init; }
    public string ConfigPath { get; init; } = "";
    public string Resolution { get; init; } = "";
    public bool Windowed { get; init; }
    public bool? DeviceSelectionDisabled { get; init; }
    public string Message { get; init; } = "";
}
