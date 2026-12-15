using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace ModMaker;

/// <summary>What the page shows about live fitting for one mod.</summary>
public class LiveStatus
{
    public bool On { get; set; }
    public bool Busy { get; set; }
    public bool GameRunning { get; set; }
    /// <summary>
    /// The game was already running when this mod's models and textures were put into its folder. It only
    /// re-reads files that were there when it started, so it has to be closed and started once.
    /// </summary>
    public bool StartGameAgain { get; set; }
    /// <summary>The game's folder for loose files, where changed models and textures are put.</summary>
    public string DataDir { get; set; } = "";
    public DateTime? LastPushAt { get; set; }
    public double Seconds { get; set; }
    /// <summary>Put into the game's folder by the last push.</summary>
    public List<string> Copied { get; set; } = new();
    /// <summary>Changed, but the game had the file open: it goes in with the next push.</summary>
    public List<string> Waiting { get; set; } = new();
    /// <summary>Changed files the game only reads when it starts (definitions): these need Install and a restart.</summary>
    public List<string> NeedsRestart { get; set; } = new();
    /// <summary>All files of this mod that are in the game's folder now.</summary>
    public List<string> InGame { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public string? Error { get; set; }
}

/// <summary>
/// Live fitting: while the game runs, the models and textures of a mod that changed since it was installed are
/// put into the game's Data folder as loose files (these win over the mod's pak), so the game reads the new
/// one the next time it loads that model: after taking the armour off and on, or after loading the save.
/// Definitions (items, races, stats, which materials a model has) are only read when the game starts, so a
/// change there still needs Install and a restart; a push says so.
/// </summary>
public class LiveFitting
{
    private class Manifest
    {
        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public string DataDir { get; set; } = "";
        /// <summary>Every file of the build the game is running with, and a hash of its contents.</summary>
        public Dictionary<string, string> Baseline { get; set; } = new();
        public List<string> InGame { get; set; } = new();
        /// <summary>When the mod's models and textures were put into the game's folder as a whole.</summary>
        public DateTime? PlacedAt { get; set; }
        public LiveStatus? Last { get; set; }
    }

    private readonly SettingsStore _settings;
    private readonly ProjectStore _projects;
    private readonly ModBuilder _builder;
    private readonly EventHub _events;
    private readonly SemaphoreSlim _one = new(1, 1);
    private volatile string? _busy;

    public LiveFitting(SettingsStore settings, ProjectStore projects, ModBuilder builder, EventHub events)
    {
        _settings = settings;
        _projects = projects;
        _builder = builder;
        _events = events;
        // A fit that comes back from Blender goes straight into the game.
        events.Published += (type, data) =>
        {
            if (type != "mesh-received") return;
            var id = JsonSerializer.SerializeToElement(data, Json.Options).GetProperty("projectId").GetString();
            var project = id == null ? null : _projects.Get(id);
            if (project == null || !File.Exists(ManifestPath(_projects.ProjectDir(project)))) return;
            Task.Run(() =>
            {
                try { Push(project.Id); }
                catch (Exception e) { Remember(project, e.Message); }
                _events.Publish("live-pushed", new { projectId = project.Id });
            });
        };
    }

    private static string ManifestPath(string projectDir) => Path.Combine(projectDir, "live.json");

    private static Manifest? Read(string projectDir)
    {
        try
        {
            var path = ManifestPath(projectDir);
            return File.Exists(path) ? JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path), Json.Options) : null;
        }
        catch (JsonException) { return null; }
    }

    private static void Write(string projectDir, Manifest m) =>
        File.WriteAllText(ManifestPath(projectDir), JsonSerializer.Serialize(m, Json.Options));

    private void Remember(ModProject project, string error)
    {
        var dir = _projects.ProjectDir(project);
        if (Read(dir) is not { } m) return;
        m.Last = new LiveStatus { LastPushAt = DateTime.UtcNow, Error = error };
        Write(dir, m);
    }

    /// <summary>The game's folder for loose files (a test can point it somewhere else).</summary>
    private string DataDir()
    {
        if (Environment.GetEnvironmentVariable("BG3MM_LIVEDIR") is { Length: > 0 } test) return test;
        var game = _settings.Current.GamePath;
        if (!SettingsStore.IsValidGamePath(game)) throw new UserError("Live fitting needs the game on this computer. Set the game folder in Settings first.");
        return Path.Combine(game, "Data");
    }

    /// <summary>A model or texture the game loads when something wearing it appears.</summary>
    private static bool IsLive(string rel) =>
        rel.StartsWith("Generated/", StringComparison.OrdinalIgnoreCase) &&
        (rel.EndsWith(".gr2", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".dds", StringComparison.OrdinalIgnoreCase));

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA1.HashData(stream));
    }

    private static Dictionary<string, string> HashTree(string buildDir)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(buildDir, "*", SearchOption.AllDirectories))
            result[Path.GetRelativePath(buildDir, file).Replace('\\', '/')] = Hash(file);
        return result;
    }

    public LiveStatus Status(ModProject project)
    {
        var m = Read(_projects.ProjectDir(project));
        var status = m?.Last ?? new LiveStatus();
        status.On = m != null;
        status.Busy = _busy == project.Id;
        status.GameRunning = GameLauncher.IsGameRunning();
        status.StartGameAgain = m?.PlacedAt is { } placed && GameStartedAt() is { } started && started < placed;
        status.DataDir = m?.DataDir ?? "";
        status.InGame = m?.InGame ?? new();
        return status;
    }

    public LiveStatus TurnOn(ModProject project)
    {
        var dir = _projects.ProjectDir(project);
        var buildDir = Path.Combine(dir, "build");
        var data = DataDir();
        const string first = "Build and install this mod first (“Launch Test Game” does both), then switch live fitting on. It can be switched on while the game is running.";
        if (project.LastBuiltPak == null || !File.Exists(project.LastBuiltPak) || !Directory.Exists(buildDir)) throw new UserError(first);
        var installed = new FileInfo(Path.Combine(GameLauncher.ModsDir, Path.GetFileName(project.LastBuiltPak)));
        var built = new FileInfo(project.LastBuiltPak);
        // the game must be running with exactly the build the changes are measured against
        if (!installed.Exists || installed.Length != built.Length || Math.Abs((installed.LastWriteTimeUtc - built.LastWriteTimeUtc).TotalSeconds) > 2)
            throw new UserError("The mod in the game's Mods folder is not the last build. " + first);

        _one.Wait();
        try
        {
            if (Read(dir) is { } old) RemoveLoose(old);
            var m = new Manifest { DataDir = data, Baseline = HashTree(buildDir) };
            PlaceAll(m, buildDir);
            Write(dir, m);
        }
        finally { _one.Release(); }
        return Status(project);
    }

    public LiveStatus TurnOff(ModProject project)
    {
        var dir = _projects.ProjectDir(project);
        _one.Wait();
        try
        {
            if (Read(dir) is { } m)
            {
                var left = RemoveLoose(m);
                if (left.Count > 0)
                {
                    // still held by the running game: keep the note of them, so a later try can take them out
                    m.InGame = left;
                    m.Last = new LiveStatus { Error = $"{left.Count} file(s) could not be taken out of the game's folder because the game has them open. Close the game (or take the item off) and switch live fitting off again." };
                    Write(dir, m);
                }
                else File.Delete(ManifestPath(dir));
            }
        }
        finally { _one.Release(); }
        return Status(project);
    }

    /// <summary>
    /// After a new build was installed the game's folder must not hold older loose files (they would win over
    /// the new pak). Live fitting stays on, measured against the new build.
    /// </summary>
    public static string? AfterInstall(string projectDir)
    {
        if (Read(projectDir) is not { } m) return null;
        var left = RemoveLoose(m);
        var buildDir = Path.Combine(projectDir, "build");
        var next = new Manifest { DataDir = m.DataDir, Baseline = Directory.Exists(buildDir) ? HashTree(buildDir) : new(), InGame = left };
        var missed = PlaceAll(next, buildDir);
        Write(projectDir, next);
        return left.Count + missed == 0
            ? $"Live fitting: this build's {next.InGame.Count} models and textures are in the game's folder, ready to be replaced while the game runs."
            : $"Live fitting: {left.Count + missed} file(s) in the game's folder could not be replaced with this build's.";
    }

    /// <summary>
    /// Puts every model and texture of the build into the game's folder. The game was seen to keep showing the
    /// old model when a file first appeared there while it was running, so the files have to be there from
    /// the start; a later change then replaces a file the game already reads from that folder.
    /// </summary>
    private static int PlaceAll(Manifest m, string buildDir)
    {
        var missed = 0;
        var inGame = new HashSet<string>(m.InGame, StringComparer.OrdinalIgnoreCase);
        foreach (var (rel, hash) in m.Baseline.Where(x => IsLive(x.Key)))
        {
            var target = Path.Combine(m.DataDir, rel.Replace('/', Path.DirectorySeparatorChar));
            if (Holds(target, hash) || TryCopy(Path.Combine(buildDir, rel), target, tries: 1)) inGame.Add(rel);
            else missed++;
        }
        m.InGame = inGame.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        m.PlacedAt = DateTime.UtcNow;
        return missed;
    }

    private static DateTime? GameStartedAt()
    {
        DateTime? first = null;
        foreach (var name in new[] { "bg3", "bg3_dx11" })
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    var at = process.StartTime.ToUniversalTime();
                    if (first == null || at < first) first = at;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        return first;
    }

    /// <summary>Takes this mod's loose files out of the game's folder; returns the ones that could not go.</summary>
    private static List<string> RemoveLoose(Manifest m)
    {
        var left = new List<string>();
        foreach (var rel in m.InGame)
        {
            var path = Path.Combine(m.DataDir, rel.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (File.Exists(path)) File.Delete(path);
                // folders that are empty now go too, up to the game's own
                for (var d = Path.GetDirectoryName(path); d != null && d.Length > m.DataDir.Length && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any(); d = Path.GetDirectoryName(d))
                    Directory.Delete(d);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add(rel); }
        }
        return left;
    }

    /// <summary>Builds the mod and puts every model and texture that differs from the installed build into the game's folder.</summary>
    public LiveStatus Push(string projectId)
    {
        _one.Wait();
        _busy = projectId;
        try
        {
            var project = _projects.Get(projectId) ?? throw new UserError("That mod project no longer exists.");
            var dir = _projects.ProjectDir(project);
            var m = Read(dir) ?? throw new UserError("Live fitting is switched off for this mod.");
            var watch = Stopwatch.StartNew();
            var build = _builder.Build(project);
            var buildDir = Path.Combine(dir, "build");
            var now = HashTree(buildDir);

            var status = new LiveStatus { LastPushAt = DateTime.UtcNow, Warnings = build.Warnings };
            var inGame = new HashSet<string>(m.InGame, StringComparer.OrdinalIgnoreCase);
            foreach (var (rel, hash) in now.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                var same = m.Baseline.TryGetValue(rel, out var before) && before == hash;
                var target = Path.Combine(m.DataDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!IsLive(rel))
                {
                    if (!same && !AlwaysDiffers(rel)) status.NeedsRestart.Add(rel);
                    continue;
                }
                if (same)
                {
                    // back to what the pak has: the loose copy of an earlier push must not stay in front of it
                    if (!inGame.Contains(rel) || Holds(target, hash)) continue;
                    if (TryCopy(Path.Combine(buildDir, rel), target)) status.Copied.Add(rel);
                    else status.Waiting.Add(rel);
                    continue;
                }
                if (Holds(target, hash)) { inGame.Add(rel); continue; }
                if (TryCopy(Path.Combine(buildDir, rel), target))
                {
                    status.Copied.Add(rel);
                    inGame.Add(rel);
                }
                else status.Waiting.Add(rel);
            }
            // a file the installed build has and this one does not: the game still expects it
            foreach (var rel in m.Baseline.Keys.Where(k => !now.ContainsKey(k) && !AlwaysDiffers(k))) status.NeedsRestart.Add(rel + " (gone)");

            status.Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
            m.InGame = inGame.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            m.Last = status;
            Write(dir, m);
            return Status(project);
        }
        finally
        {
            _busy = null;
            _one.Release();
        }
    }

    /// <summary>Whether the file in the game's folder already is this one (a file the game holds open counts as not).</summary>
    private static bool Holds(string target, string hash)
    {
        try { return File.Exists(target) && Hash(target) == hash; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Files that are written anew with every build without meaning a change.</summary>
    private static bool AlwaysDiffers(string rel) => false;

    /// <summary>Copies over a file the game may have open; a few tries, then it is left for the next push.</summary>
    private static bool TryCopy(string from, string to, int tries = 6)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        for (var i = 0; i < tries; i++)
        {
            try
            {
                File.Copy(from, to, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (i + 1 < tries) Thread.Sleep(250);
            }
        }
        return false;
    }
}
