using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModMaker;

public class AppSettings
{
    public string GamePath { get; set; } = "";
    public string BlenderPath { get; set; } = "";
    public string ProjectsDir { get; set; } = "";
    /// <summary>
    /// Where the game is read from: "local" (this computer's disk), "browser" (the computer of whoever has the
    /// page open, through the page), or empty: this computer when the game is on it, else the browser.
    /// </summary>
    public string GameSource { get; set; } = "";
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}

public class SettingsStore
{
    private readonly string _path;
    private readonly object _lock = new();
    public AppSettings Current { get; private set; }

    /// <summary>BG3MM_DATA puts the app's own data elsewhere (a second copy for testing).</summary>
    public static string AppDataDir =>
        Environment.GetEnvironmentVariable("BG3MM_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BG3ModMaker");

    /// <summary>Extracted/converted game assets (GLB bodies, skeletons, animations) are cached here.</summary>
    public static string CacheDir => Path.Combine(AppDataDir, "cache");

    public SettingsStore()
    {
        Directory.CreateDirectory(AppDataDir);
        _path = Path.Combine(AppDataDir, "settings.json");
        Current = Load();
    }

    private AppSettings Load()
    {
        AppSettings s = new();
        if (File.Exists(_path))
        {
            try { s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json.Options) ?? new(); }
            catch { s = new(); }
        }

        if (!IsValidGamePath(s.GamePath)) s.GamePath = DetectGamePath() ?? s.GamePath;
        if (!File.Exists(s.BlenderPath)) s.BlenderPath = DetectBlenderPath() ?? s.BlenderPath;
        // Settings brought over from another computer can name a drive this one does not have.
        if (!string.IsNullOrWhiteSpace(s.ProjectsDir) && !RootExists(s.ProjectsDir)) s.ProjectsDir = "";
        if (string.IsNullOrWhiteSpace(s.ProjectsDir))
        {
            s.ProjectsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BG3 Mod Maker");
        }
        return s;
    }

    public void Save(AppSettings s)
    {
        lock (_lock)
        {
            Current = s;
            File.WriteAllText(_path, JsonSerializer.Serialize(s, Json.Options));
        }
    }

    private static bool RootExists(string path)
    {
        try { return Directory.Exists(Path.GetPathRoot(Path.GetFullPath(path)) ?? ""); }
        catch { return false; }
    }

    public static bool IsValidGamePath(string? p) =>
        !string.IsNullOrWhiteSpace(p) && File.Exists(Path.Combine(p, "Data", "Gustav.pak"));

    public static string? DetectGamePath() => Machine.FindGames().FirstOrDefault()?.Path;

    public static string? DetectBlenderPath() => Machine.FindBlenders().FirstOrDefault()?.Path;

    /// <summary>The game's per-user folder (Mods, PlayerProfiles). BG3MM_USERDATA overrides it for testing.</summary>
    public static string UserDataDir =>
        Environment.GetEnvironmentVariable("BG3MM_USERDATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Larian Studios", "Baldur's Gate 3");
}
