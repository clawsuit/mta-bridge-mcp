using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MtaBridgeMcp;

/// <summary>
/// Lee y escribe la configuracion del MCP en un unico archivo:
/// mta-bridge.json.
///
/// El archivo contiene los perfiles de servidores MTA, los ajustes globales
/// del cliente de juego y los ajustes de la wiki. Todo se configura desde
/// ahi, y se puede editar a mano o con los comandos de consola
/// (--use-server, --set, --add-server).
///
/// Busqueda del archivo, en este orden:
///   1. El valor de --config <ruta>.
///   2. La variable de entorno MTA_BRIDGE_CONFIG.
///   3. mta-bridge.json junto al ejecutable.
///   4. mta-bridge.json en el directorio actual.
/// </summary>
public sealed class ServerProfileStore
{
    public const string DefaultConfigFileName = "mta-bridge.json";
    public const string ConfigEnvironmentVariable = "MTA_BRIDGE_CONFIG";

    private static readonly JsonSerializerOptions ReadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _configPath;

    public ServerProfileStore(string? configPath = null)
    {
        _configPath = ResolveConfigPath(configPath);
    }

    /// <summary>Ruta absoluta del archivo de configuracion en uso.</summary>
    public string ConfigPath => _configPath;

    /// <summary>True si el archivo de configuracion existe en disco.</summary>
    public bool ConfigExists => File.Exists(_configPath);

    // ------------------------------------------------------------------
    // Lectura
    // ------------------------------------------------------------------

    /// <summary>Contenido completo del archivo de configuracion.</summary>
    public MtaBridgeConfig ReadConfig()
    {
        if (!File.Exists(_configPath))
            return new MtaBridgeConfig();

        try
        {
            var text = File.ReadAllText(_configPath);
            if (string.IsNullOrWhiteSpace(text))
                return new MtaBridgeConfig();

            var config = JsonSerializer.Deserialize<MtaBridgeConfig>(text, ReadJsonOptions) ?? new MtaBridgeConfig();
            config.Servers ??= new Dictionary<string, ServerProfileSettings>(StringComparer.OrdinalIgnoreCase);
            config.Game ??= new GameSettings();
            config.Wiki ??= new WikiSettings();
            return config;
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"El archivo de configuracion '{_configPath}' no es un JSON valido: {exception.Message}", exception);
        }
    }

    /// <summary>Perfiles ya resueltos (con los ajustes globales de cliente aplicados).</summary>
    public Dictionary<string, ServerProfile> ReadProfiles()
    {
        var config = ReadConfig();
        var profiles = new Dictionary<string, ServerProfile>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, settings) in config.Servers)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;

            var trimmed = name.Trim();
            profiles[trimmed] = ServerProfile.FromSettings(trimmed, settings, config.Game);
        }

        if (profiles.Count == 0)
        {
            var fallback = ServerProfile.FromSettings("default", new ServerProfileSettings(), config.Game);
            profiles["default"] = fallback;
        }

        return profiles;
    }

    /// <summary>Nombre del servidor activo segun el archivo de configuracion.</summary>
    public string ReadActiveServerName()
    {
        var config = ReadConfig();
        var profiles = ReadProfiles();

        var active = (config.ActiveServer ?? "").Trim();
        if (string.IsNullOrWhiteSpace(active) || !profiles.ContainsKey(active))
            active = profiles.Keys.First();

        return active;
    }

    public (string Name, ServerProfile Profile) GetActive()
    {
        var profiles = ReadProfiles();
        var name = ReadActiveServerName();

        if (!profiles.TryGetValue(name, out var profile))
        {
            name = profiles.Keys.First();
            profile = profiles[name];
        }

        profile.Name = name;
        return (name, profile);
    }

    public (string Name, ServerProfile Profile)? GetNamed(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var profiles = ReadProfiles();
        if (!profiles.TryGetValue(name.Trim(), out var profile))
            return null;

        profile.Name = name.Trim();
        return (profile.Name, profile);
    }

    public IReadOnlyList<(string Name, ServerProfile Profile)> List()
    {
        return ReadProfiles()
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair =>
            {
                pair.Value.Name = pair.Key;
                return (pair.Key, pair.Value);
            })
            .ToList();
    }

    // ------------------------------------------------------------------
    // Escritura
    // ------------------------------------------------------------------

    /// <summary>Cambia el servidor activo y guarda el archivo.</summary>
    public void SetActive(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("El nombre del servidor no puede estar vacio.", nameof(name));

        var trimmed = name.Trim();
        var profiles = ReadProfiles();
        if (!profiles.ContainsKey(trimmed))
            throw new InvalidOperationException($"No existe el servidor '{trimmed}'. Disponibles: {string.Join(", ", profiles.Keys)}");

        var node = LoadNode();
        node["activeServer"] = trimmed;
        SaveNode(node);
    }

    /// <summary>
    /// Escribe un valor de la configuracion. La clave admite notacion de
    /// punto: "activeServer", "game.resolution", "wiki.enabled" o
    /// "&lt;perfil&gt;.&lt;campo&gt;" (por ejemplo "hosted.baseAddress").
    /// </summary>
    public void SetValue(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("La clave no puede estar vacia.", nameof(key));

        var parts = key.Split('.', 2);
        var node = LoadNode();

        if (parts.Length == 1)
        {
            if (!parts[0].Equals("activeServer", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Clave desconocida: '{key}'. Usa activeServer, game.<campo>, wiki.<campo> o <perfil>.<campo>.");

            node["activeServer"] = value;
            SaveNode(node);
            return;
        }

        var section = parts[0];
        var field = parts[1];

        if (section.Equals("game", StringComparison.OrdinalIgnoreCase))
        {
            var game = GetOrCreateObject(node, "game");
            ApplyValue(game, field, value);
            SaveNode(node);
            return;
        }

        if (section.Equals("wiki", StringComparison.OrdinalIgnoreCase))
        {
            var wiki = GetOrCreateObject(node, "wiki");
            ApplyValue(wiki, field, value);
            SaveNode(node);
            return;
        }

        // "<perfil>.<campo>": crea el perfil si no existe.
        var servers = GetOrCreateObject(node, "servers");
        if (!servers.TryGetPropertyValue(section, out var profileNode) || profileNode is not JsonObject)
        {
            profileNode = new JsonObject();
            servers[section] = profileNode;
        }

        ApplyValue((JsonObject)profileNode, field, value);
        SaveNode(node);
    }

    /// <summary>Anade un perfil de servidor vacio (con valores por defecto).</summary>
    public void AddServer(string name, string? baseAddress = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("El nombre del servidor no puede estar vacio.", nameof(name));

        var trimmed = name.Trim();
        var node = LoadNode();
        var servers = GetOrCreateObject(node, "servers");

        if (servers.TryGetPropertyValue(trimmed, out _))
            throw new InvalidOperationException($"El servidor '{trimmed}' ya existe.");

        servers[trimmed] = new JsonObject
        {
            ["baseAddress"] = baseAddress ?? "http://127.0.0.1:22005",
            ["apiKey"] = "default",
            ["gameAddress"] = "127.0.0.1:22003",
            ["resourcesRoot"] = "",
            ["manageProcess"] = false,
        };

        SaveNode(node);
    }

    /// <summary>Elimina un perfil. Si era el activo, elige el primero que quede.</summary>
    public void RemoveServer(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("El nombre del servidor no puede estar vacio.", nameof(name));

        var trimmed = name.Trim();
        var node = LoadNode();
        var servers = GetOrCreateObject(node, "servers");

        if (!servers.TryGetPropertyValue(trimmed, out _))
            throw new InvalidOperationException($"No existe el servidor '{trimmed}'.");

        servers.Remove(trimmed);

        var active = node["activeServer"]?.GetValue<string>();
        if (string.Equals(active, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            var remaining = servers.AsObject().Select(pair => pair.Key).ToList();
            node["activeServer"] = remaining.FirstOrDefault() ?? "";
        }

        SaveNode(node);
    }

    /// <summary>
    /// Crea el archivo de configuracion si no existe, con los valores por
    /// defecto y los datos detectados.
    /// </summary>
    public void EnsureConfigFile(string? baseAddress = null, string? resourcesRoot = null, string? serverExecutable = null, string? serverWorkingDirectory = null)
    {
        if (File.Exists(_configPath))
            return;

        var profile = new JsonObject
        {
            ["baseAddress"] = baseAddress ?? "http://127.0.0.1:22005",
            ["apiKey"] = "default",
            ["gameAddress"] = "127.0.0.1:22003",
            ["resourcesRoot"] = resourcesRoot ?? "",
            ["manageProcess"] = !string.IsNullOrWhiteSpace(serverExecutable),
        };

        if (!string.IsNullOrWhiteSpace(serverExecutable))
        {
            profile["serverExecutable"] = serverExecutable;
            profile["serverWorkingDirectory"] = serverWorkingDirectory ?? "";
        }

        var node = new JsonObject
        {
            ["activeServer"] = "local-test",
            ["servers"] = new JsonObject { ["local-test"] = profile },
            ["game"] = new JsonObject
            {
                ["resolution"] = "1366x768x32",
                ["windowed"] = true,
                ["disableDeviceSelection"] = true,
                ["coreConfigPath"] = "",
                ["screenshotsPath"] = "",
            },
            ["wiki"] = new JsonObject
            {
                ["enabled"] = true,
                ["baseUrl"] = "https://wiki.multitheftauto.com/wiki/",
                ["maxConcurrentRequests"] = 3,
            },
        };

        SaveNode(node);
    }

    // ------------------------------------------------------------------
    // Utilidades
    // ------------------------------------------------------------------

    /// <summary>Resuelve la ruta del archivo de configuracion.</summary>
    public static string ResolveConfigPath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return Path.GetFullPath(explicitPath.Trim());

        var fromEnvironment = Environment.GetEnvironmentVariable(ConfigEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return Path.GetFullPath(fromEnvironment.Trim());

        var nextToExecutable = Path.Combine(AppContext.BaseDirectory, DefaultConfigFileName);
        if (File.Exists(nextToExecutable))
            return nextToExecutable;

        var inWorkingDirectory = Path.Combine(Directory.GetCurrentDirectory(), DefaultConfigFileName);
        if (File.Exists(inWorkingDirectory))
            return inWorkingDirectory;

        return nextToExecutable;
    }

    public static string ResolvePath(string path, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);

        var root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        return Path.GetFullPath(Path.Combine(root, path));
    }

    private JsonNode LoadNode()
    {
        if (!File.Exists(_configPath))
            return new JsonObject();

        try
        {
            var text = File.ReadAllText(_configPath);
            if (string.IsNullOrWhiteSpace(text))
                return new JsonObject();

            return JsonNode.Parse(text, documentOptions: DocumentOptions) ?? new JsonObject();
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"El archivo de configuracion '{_configPath}' no es un JSON valido: {exception.Message}", exception);
        }
    }

    private void SaveNode(JsonNode node)
    {
        var directory = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(_configPath, node.ToJsonString(WriteJsonOptions) + Environment.NewLine);
    }

    private static JsonObject GetOrCreateObject(JsonNode root, string name)
    {
        if (root is not JsonObject rootObject)
            throw new InvalidOperationException("El archivo de configuracion debe tener un objeto JSON en la raiz.");

        if (!rootObject.TryGetPropertyValue(name, out var existing) || existing is not JsonObject existingObject)
        {
            existingObject = new JsonObject();
            rootObject[name] = existingObject;
        }

        return existingObject;
    }

    private static void ApplyValue(JsonObject target, string field, string value)
    {
        if (string.IsNullOrWhiteSpace(field))
            throw new ArgumentException("El campo no puede estar vacio.", nameof(field));

        var trimmedField = field.Trim();

        if (IsBooleanField(trimmedField))
        {
            target[trimmedField] = ParseBoolean(value, trimmedField);
            return;
        }

        if (IsIntegerField(trimmedField))
        {
            target[trimmedField] = ParseInteger(value, trimmedField);
            return;
        }

        target[trimmedField] = value;
    }

    private static bool IsBooleanField(string field) =>
        field is "windowed" or "disableDeviceSelection" or "enabled" or "manageProcess" or "useProxy";

    private static bool IsIntegerField(string field) =>
        field is "maxConcurrentRequests" or "startupTimeoutSeconds" or "shutdownTimeoutSeconds";

    private static bool ParseBoolean(string value, string field)
    {
        if (bool.TryParse(value.Trim(), out var parsed))
            return parsed;

        if (value.Trim() is "1" or "si" or "yes" or "on")
            return true;

        if (value.Trim() is "0" or "no" or "off")
            return false;

        throw new ArgumentException($"El valor '{value}' no es booleano para '{field}'. Usa true o false.");
    }

    private static int ParseInteger(string value, string field)
    {
        if (int.TryParse(value.Trim(), out var parsed))
            return parsed;

        throw new ArgumentException($"El valor '{value}' no es un numero entero para '{field}'.");
    }
}
