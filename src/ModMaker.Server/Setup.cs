using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ModMaker;

/// <summary>A copy of the game found on this computer, and where the hint came from (Steam, GOG, a usual folder).</summary>
public record FoundGame(string Path, string Source, bool ScriptExtender);

public record FoundBlender(string Path, string Name);

public class BrowseEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>"drive", "folder", "file" or "place" (a shortcut such as Documents).</summary>
    public string Kind { get; set; } = "folder";
    /// <summary>The folder is a Baldur's Gate 3 install.</summary>
    public bool IsGame { get; set; }
}

public class BrowseResult
{
    /// <summary>Empty at the top (the list of drives).</summary>
    public string Path { get; set; } = "";
    public string? Parent { get; set; }
    public bool IsGame { get; set; }
    public string? Error { get; set; }
    public List<BrowseEntry> Entries { get; set; } = new();
}

/// <summary>
/// What the app finds out about the computer it runs on, so that nothing about one PC is assumed: where the
/// game is (asked of Steam and GOG, then the usual folders), where Blender is, and a look around its folders
/// for the page's own folder picker (the page may be open on another computer, so the browser cannot do that).
/// </summary>
[SupportedOSPlatform("windows")]
public static class Machine
{
    public const string SteamAppId = "1086940";

    public static string Name => Environment.MachineName;

    /// <summary>
    /// The folder of the game from something close to it: the folder itself, its bin or Data folder, the exe,
    /// or the folder that holds "Baldurs Gate 3". Null when none of them is the game.
    /// </summary>
    public static string? NormalizeGamePath(string? given)
    {
        if (string.IsNullOrWhiteSpace(given)) return null;
        var p = given.Trim().Trim('"').TrimEnd('\\', '/');
        if (p.Length == 2 && p[1] == ':') p += "\\";
        try
        {
            if (File.Exists(p)) p = System.IO.Path.GetDirectoryName(p) ?? p;
            var tries = new List<string?> { p, System.IO.Path.GetDirectoryName(p), System.IO.Path.Combine(p, "Baldurs Gate 3") };
            return tries.FirstOrDefault(SettingsStore.IsValidGamePath);
        }
        catch { return null; }
    }

    public static List<FoundGame> FindGames()
    {
        var found = new List<FoundGame>();
        void Add(string? path, string source)
        {
            try
            {
                var game = NormalizeGamePath(path);
                if (game == null) return;
                game = TrueCase(System.IO.Path.GetFullPath(game));
                if (found.Any(f => string.Equals(f.Path, game, StringComparison.OrdinalIgnoreCase))) return;
                found.Add(new FoundGame(game, source, File.Exists(System.IO.Path.Combine(game, "bin", "DWrite.dll"))));
            }
            catch { /* a folder that cannot be read is not a game we can use */ }
        }

        foreach (var library in SteamLibraries())
        {
            var apps = System.IO.Path.Combine(library, "steamapps");
            var folder = "Baldurs Gate 3";
            try
            {
                var manifest = System.IO.Path.Combine(apps, $"appmanifest_{SteamAppId}.acf");
                if (File.Exists(manifest) && Regex.Match(File.ReadAllText(manifest), "\"installdir\"\\s+\"([^\"]+)\"") is { Success: true } m)
                    folder = m.Groups[1].Value;
            }
            catch { }
            Add(System.IO.Path.Combine(apps, "common", folder), "Steam");
        }

        // GOG keeps one key per installed game, with its folder.
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var games = hklm.OpenSubKey(@"SOFTWARE\GOG.com\Games");
                foreach (var id in games?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    using var game = games!.OpenSubKey(id);
                    Add(game?.GetValue("path") as string, "GOG");
                }
            }
            catch { }
        }

        // The usual folders on every drive, for a copy neither launcher knows about.
        foreach (var drive in ReadyDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            var root = drive.RootDirectory.FullName;
            foreach (var rel in new[]
                     {
                         @"Program Files (x86)\Steam\steamapps\common\Baldurs Gate 3", @"Program Files\Steam\steamapps\common\Baldurs Gate 3",
                         @"SteamLibrary\steamapps\common\Baldurs Gate 3", @"Steam\steamapps\common\Baldurs Gate 3",
                         @"Games\Steam\steamapps\common\Baldurs Gate 3", @"Games\SteamLibrary\steamapps\common\Baldurs Gate 3",
                         @"GOG Games\Baldurs Gate 3", @"Games\Baldurs Gate 3", @"Program Files (x86)\GOG Galaxy\Games\Baldurs Gate 3",
                         @"Baldurs Gate 3"
                     })
                Add(System.IO.Path.Combine(root, rel), "found on " + root.TrimEnd('\\'));
        }
        return found;
    }

    /// <summary>The path as the disk spells it (Steam hands out its folder in lower case).</summary>
    private static string TrueCase(string path)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            if (dir.Parent == null) return dir.FullName.ToUpperInvariant();
            var real = dir.Parent.GetFileSystemInfos(dir.Name).FirstOrDefault()?.Name ?? dir.Name;
            return System.IO.Path.Combine(TrueCase(dir.Parent.FullName), real);
        }
        catch { return path; }
    }

    /// <summary>Every Steam library on this computer: Steam's own folder and the ones added on other drives.</summary>
    private static List<string> SteamLibraries()
    {
        var steam = new List<string?>();
        try { steam.Add(Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string); } catch { }
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                steam.Add(hklm.OpenSubKey(@"SOFTWARE\Valve\Steam")?.GetValue("InstallPath") as string);
            }
            catch { }
        }
        steam.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));

        var libraries = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            dir = dir.Replace('/', '\\').TrimEnd('\\');
            if (!libraries.Contains(dir, StringComparer.OrdinalIgnoreCase)) libraries.Add(dir);
        }
        foreach (var dir in steam.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            Add(dir);
            foreach (var list in new[] { @"steamapps\libraryfolders.vdf", @"config\libraryfolders.vdf" })
            {
                try
                {
                    var file = System.IO.Path.Combine(dir!.Replace('/', '\\'), list);
                    if (!File.Exists(file)) continue;
                    foreach (Match m in Regex.Matches(File.ReadAllText(file), "\"path\"\\s+\"([^\"]+)\""))
                        Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                }
                catch { }
            }
        }
        return libraries;
    }

    public static List<FoundBlender> FindBlenders()
    {
        var found = new List<string>();
        void Add(string exe)
        {
            try { if (File.Exists(exe) && !found.Contains(exe, StringComparer.OrdinalIgnoreCase)) found.Add(exe); } catch { }
        }
        var roots = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };
        foreach (var drive in ReadyDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            roots.Add(System.IO.Path.Combine(drive.RootDirectory.FullName, "Program Files"));
            roots.Add(drive.RootDirectory.FullName);
        }
        foreach (var root in roots.Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var foundation = System.IO.Path.Combine(root, "Blender Foundation");
                if (Directory.Exists(foundation))
                    foreach (var dir in Directory.GetDirectories(foundation)) Add(System.IO.Path.Combine(dir, "blender.exe"));
            }
            catch { }
        }
        foreach (var library in SteamLibraries()) Add(System.IO.Path.Combine(library, "steamapps", "common", "Blender", "blender.exe"));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { Add(System.IO.Path.Combine(dir.Trim().Trim('"'), "blender.exe")); } catch { }
        }
        // Highest version folder name first ("Blender 5.2" before "Blender 4.3").
        return found
            .Select(p => new FoundBlender(p, System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(p)) ?? "Blender"))
            .OrderByDescending(b => VersionOf(b.Name)).ThenByDescending(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Version VersionOf(string name) =>
        Regex.Match(name, @"\d+(\.\d+)+") is { Success: true } m && Version.TryParse(m.Value, out var v) ? v : new Version(0, 0);

    private static IEnumerable<DriveInfo> ReadyDrives()
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); } catch { yield break; }
        foreach (var d in drives)
        {
            bool ready;
            try { ready = d.IsReady; } catch { ready = false; }
            if (ready) yield return d;
        }
    }

    /// <summary>
    /// The folders inside a folder of this computer (the drives when no folder is given). With an extension
    /// ("exe"), the files of that kind too, for picking a program.
    /// </summary>
    public static BrowseResult Browse(string? path, string? extension)
    {
        var result = new BrowseResult();
        if (string.IsNullOrWhiteSpace(path))
        {
            foreach (var d in ReadyDrives())
            {
                var label = "";
                try { label = d.VolumeLabel; } catch { }
                var root = d.RootDirectory.FullName;
                result.Entries.Add(new BrowseEntry { Name = label.Length > 0 ? $"{root.TrimEnd('\\')}  {label}" : root.TrimEnd('\\'), Path = root, Kind = "drive" });
            }
            foreach (var (name, folder) in new[]
                     {
                         ("Documents", Environment.SpecialFolder.MyDocuments), ("Desktop", Environment.SpecialFolder.DesktopDirectory),
                         ("Program Files", Environment.SpecialFolder.ProgramFiles), ("Program Files (x86)", Environment.SpecialFolder.ProgramFilesX86)
                     })
            {
                var dir = Environment.GetFolderPath(folder);
                if (dir.Length > 0 && Directory.Exists(dir)) result.Entries.Add(new BrowseEntry { Name = name, Path = dir, Kind = "place" });
            }
            return result;
        }

        string full;
        try { full = System.IO.Path.GetFullPath(path.Trim().Trim('"')); }
        catch { result.Error = "That is not a folder path."; return result; }
        if (File.Exists(full)) full = System.IO.Path.GetDirectoryName(full) ?? full;
        result.Path = full;
        result.Parent = System.IO.Path.GetDirectoryName(full) ?? "";
        result.IsGame = SettingsStore.IsValidGamePath(full);
        if (!Directory.Exists(full)) { result.Error = "That folder does not exist on this computer."; return result; }
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(full).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var info = new DirectoryInfo(dir);
                    if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    result.Entries.Add(new BrowseEntry { Name = info.Name, Path = dir, Kind = "folder", IsGame = SettingsStore.IsValidGamePath(dir) });
                }
                catch { }
            }
            if (!string.IsNullOrWhiteSpace(extension))
            {
                var ext = "." + extension.Trim().TrimStart('.');
                foreach (var file in Directory.EnumerateFiles(full, "*" + ext).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    result.Entries.Add(new BrowseEntry { Name = System.IO.Path.GetFileName(file), Path = file, Kind = "file" });
            }
        }
        catch (UnauthorizedAccessException) { result.Error = "Windows does not let the mod maker look inside this folder."; }
        catch (IOException e) { result.Error = e.Message; }
        return result;
    }
}
