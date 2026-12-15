using System.Diagnostics;
using System.Xml.Linq;

namespace ModMaker;

public class InstallResult
{
    public string InstalledPak { get; set; } = "";
    public bool ModSettingsUpdated { get; set; }
    public List<string> Notes { get; set; } = new();
}

/// <summary>Installs a built pak into the game's user Mods folder, enables it in modsettings.lsx and starts the game.</summary>
public class GameLauncher
{
    private readonly SettingsStore _settings;
    private readonly ProjectStore _projects;
    private readonly GameData _game;

    public GameLauncher(SettingsStore settings, ProjectStore projects, GameData game)
    {
        _settings = settings;
        _projects = projects;
        _game = game;
    }

    public static string ModsDir => Path.Combine(SettingsStore.UserDataDir, "Mods");
    public static string ModSettingsPath => Path.Combine(SettingsStore.UserDataDir, "PlayerProfiles", "Public", "modsettings.lsx");

    public static long Version64(int[] v) =>
        ((long)(v[0] & 0x7f) << 55) | ((long)(v[1] & 0xff) << 47) | ((long)(v[2] & 0xffff) << 31) | (long)(v[3] & 0x7fffffff);

    public InstallResult Install(ModProject project)
    {
        if (project.LastBuiltPak == null || !File.Exists(project.LastBuiltPak))
            throw new UserError("Build the mod first.");
        if (IsGameRunning())
            throw new UserError("Baldur's Gate 3 is running. Close it before installing a new build of the mod.");

        var result = new InstallResult();
        Directory.CreateDirectory(ModsDir);
        var target = Path.Combine(ModsDir, Path.GetFileName(project.LastBuiltPak));
        // The app keeps installed mod paks open to read modded races from them; let go before overwriting.
        _game.Reset();
        try
        {
            File.Copy(project.LastBuiltPak, target, overwrite: true);
        }
        catch (IOException e)
        {
            throw new UserError($"Could not replace {Path.GetFileName(target)} in the game's Mods folder because another program has it open ({e.Message}). Close the game or mod manager and try again.");
        }
        result.InstalledPak = target;
        // loose files of the build before would win over the new pak
        if (LiveFitting.AfterInstall(_projects.ProjectDir(project)) is { } live) result.Notes.Add(live);

        // After a crash with mods the game leaves this folder behind and keeps mods switched off while it exists.
        var sanity = Path.Combine(SettingsStore.UserDataDir, "ModCrashSanityCheck");
        if (Directory.Exists(sanity))
        {
            try
            {
                Directory.Delete(sanity, true);
                result.Notes.Add("Removed the game's ModCrashSanityCheck folder (left by an earlier crash) so mods load again.");
            }
            catch (Exception e)
            {
                result.Notes.Add($"Could not remove ModCrashSanityCheck ({e.Message}); the game may start with mods disabled.");
            }
        }

        // An adopted mod is already in the game's mod list under its own id; only its file is replaced.
        if (project.Adopted != null) result.Notes.Add("The mod keeps its place in the game's mod list; only its file was replaced. “Put the original back” on the mod's page under Existing mods undoes this.");
        else result.ModSettingsUpdated = EnableInModSettings(project, result.Notes);
        return result;
    }

    /// <summary>Adds (or refreshes) the mod's ModuleShortDesc entry. The original file is backed up once.</summary>
    private static bool EnableInModSettings(ModProject project, List<string> notes)
    {
        var path = ModSettingsPath;
        if (!File.Exists(path))
        {
            notes.Add("modsettings.lsx was not found. Start the game once, then enable the mod from the in-game Mod Manager.");
            return false;
        }

        XDocument doc;
        try { doc = XDocument.Load(path); }
        catch (Exception e)
        {
            notes.Add($"modsettings.lsx could not be read ({e.Message}). Enable the mod from the in-game Mod Manager.");
            return false;
        }

        var mods = doc.Descendants("node").FirstOrDefault(n => (string?)n.Attribute("id") == "Mods");
        if (mods == null)
        {
            notes.Add("modsettings.lsx has an unexpected layout. Enable the mod from the in-game Mod Manager.");
            return false;
        }
        var children = mods.Element("children");
        if (children == null)
        {
            children = new XElement("children");
            mods.Add(children);
        }

        var backup = path + ".modmaker.bak";
        if (!File.Exists(backup)) File.Copy(path, backup);

        var existing = children.Elements("node").FirstOrDefault(n =>
            n.Elements("attribute").Any(a => (string?)a.Attribute("id") == "UUID" &&
                string.Equals((string?)a.Attribute("value"), project.Id, StringComparison.OrdinalIgnoreCase)));
        existing?.Remove();

        XElement Attr(string id, string type, string value) =>
            new("attribute", new XAttribute("id", id), new XAttribute("type", type), new XAttribute("value", value));

        children.Add(new XElement("node", new XAttribute("id", "ModuleShortDesc"),
            Attr("Folder", "LSString", project.Folder),
            Attr("MD5", "LSString", ""),
            Attr("Name", "LSString", project.Name),
            Attr("PublishHandle", "uint64", "0"),
            Attr("UUID", "guid", project.Id),
            Attr("Version64", "int64", Version64(project.Version).ToString())));

        var settings = new System.Xml.XmlWriterSettings { Indent = true, IndentChars = "    ", Encoding = new System.Text.UTF8Encoding(false) };
        using (var writer = System.Xml.XmlWriter.Create(path, settings)) doc.Save(writer);

        notes.Add("Enabled in modsettings.lsx (the original was backed up next to it as modsettings.lsx.modmaker.bak).");
        notes.Add("If the mod is not active in game, open Mod Manager from the main menu and tick it there.");
        return true;
    }

    public static bool IsGameRunning() =>
        Process.GetProcessesByName("bg3").Length > 0 || Process.GetProcessesByName("bg3_dx11").Length > 0;

    public void Launch()
    {
        var game = _settings.Current.GamePath;
        // The DirectX 11 build when the game has it: the Script Extender cannot set shape keys on the
        // Vulkan one (seen 2026-11-18, v33), so a mod's blink script only works there.
        var exe = Path.Combine(game, "bin", "bg3_dx11.exe");
        if (!File.Exists(exe)) exe = Path.Combine(game, "bin", "bg3.exe");
        if (!File.Exists(exe)) throw new UserError($"The game executable was not found at {exe}.");
        if (IsGameRunning()) throw new UserError("Baldur's Gate 3 is already running.");

        // Starting the executable directly skips the Larian launcher. The Steam build then needs
        // steam_appid.txt next to it (and Steam running), otherwise Steam restarts it through the launcher.
        var appId = Path.Combine(Path.GetDirectoryName(exe)!, "steam_appid.txt");
        if (!File.Exists(appId) && File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "steam_api64.dll")))
        {
            try { File.WriteAllText(appId, "1086940"); }
            catch { /* not writable: the game still starts, just via the launcher */ }
        }

        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false
        };
        Process.Start(psi);
    }
}
