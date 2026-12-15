using System.Text;
using System.Text.Json;
using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

// Mods already in the game's Mods folder: unpack one, read its files decoded (the game's binary
// resource and text files shown as readable text), change them, and pack it again.
//
// A mod is worked on in a folder of its own, next to the projects:
//   <projects>/Installed Mods/<pak name>/files/...     everything from the pak, as it is in the pak
//   <projects>/Installed Mods/<pak name>/original.pak  the pak as it was, to go back to
//   <projects>/Installed Mods/<pak name>/workspace.json

public class InstalledMod
{
    public string Pak { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Description { get; set; } = "";
    public long Size { get; set; }
    public DateTime Modified { get; set; }
    public int FileCount { get; set; }
    /// <summary>Built by this app from one of its projects: edit the project instead.</summary>
    public bool OwnProject { get; set; }
    public bool Unpacked { get; set; }
    /// <summary>The project made from this mod, when it was opened in the mod maker.</summary>
    public string? ProjectId { get; set; }
    public int Edited { get; set; }
    public string? Error { get; set; }
}

public class WorkspaceState
{
    public string Pak { get; set; } = "";
    public DateTime UnpackedAt { get; set; } = DateTime.UtcNow;
    public List<string> Edited { get; set; } = new();
    public DateTime? PackedAt { get; set; }
    public DateTime? InstalledAt { get; set; }
}

public record WorkspaceFile(string Path, long Size, string Kind, bool Edited);

public class FileView
{
    public string Path { get; set; } = "";
    /// <summary>text | resource (binary resource shown as LSX) | loca (shown as XML) | image | model | other.</summary>
    public string Kind { get; set; } = "other";
    public bool Editable { get; set; }
    public string? Text { get; set; }
    public string? Note { get; set; }
    public bool Edited { get; set; }
}

public partial class InstalledMods
{
    private static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".lsx", ".xml", ".json", ".lsj", ".lua", ".khn", ".md", ".cfg", ".ini", ".yml", ".yaml", ".toml", ".gamescript", ".itemscript", ".charscript", ".xaml", ".div", ".osi" };
    private static readonly HashSet<string> ResourceTypes = new(StringComparer.OrdinalIgnoreCase) { ".lsf", ".lsb", ".lsfx", ".lsbx", ".lsbc", ".lsbs" };

    private readonly SettingsStore _settings;
    private readonly ProjectStore _projects;
    private readonly GameData _game;
    private readonly object _lock = new();

    public InstalledMods(SettingsStore settings, ProjectStore projects, GameData game)
    {
        _settings = settings;
        _projects = projects;
        _game = game;
    }

    private string Root => Path.Combine(_settings.Current.ProjectsDir, "Installed Mods");

    private static string Safe(string pak)
    {
        var name = Path.GetFileName(pak ?? "");
        if (name.Length == 0 || name != pak || !name.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new UserError("That is not the name of a mod file.");
        return name;
    }

    private string InstalledPath(string pak) => Path.Combine(GameLauncher.ModsDir, Safe(pak));
    public string WorkDir(string pak) => Path.Combine(Root, Path.GetFileNameWithoutExtension(Safe(pak)));
    private string FilesDir(string pak) => Path.Combine(WorkDir(pak), "files");
    private string OriginalPak(string pak) => Path.Combine(WorkDir(pak), "original.pak");
    private string StateFile(string pak) => Path.Combine(WorkDir(pak), "workspace.json");

    private WorkspaceState? State(string pak)
    {
        var file = StateFile(pak);
        if (!File.Exists(file)) return null;
        try { return JsonSerializer.Deserialize<WorkspaceState>(File.ReadAllText(file), Json.Options); }
        catch { return null; }
    }

    private void SaveState(string pak, WorkspaceState state) =>
        File.WriteAllText(StateFile(pak), JsonSerializer.Serialize(state, Json.Options));

    private WorkspaceState RequireState(string pak) =>
        State(pak) ?? throw new UserError("That mod has not been unpacked yet.");

    /// <summary>A file of the unpacked mod, by its path inside the pak; never anything outside its folder.</summary>
    private string Resolve(string pak, string path)
    {
        var root = Path.GetFullPath(FilesDir(pak)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, (path ?? "").Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new UserError("That file is not part of the mod.");
        return full;
    }

    private static string KindOf(string path)
    {
        var ext = Path.GetExtension(path);
        if (TextTypes.Contains(ext)) return "text";
        if (ResourceTypes.Contains(ext)) return "resource";
        if (ext.Equals(".loca", StringComparison.OrdinalIgnoreCase)) return "loca";
        if (ext.Equals(".dds", StringComparison.OrdinalIgnoreCase) || ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase)) return "image";
        if (ext.Equals(".gr2", StringComparison.OrdinalIgnoreCase)) return "model";
        return "other";
    }

    // ------------------------------------------------------------------ list

    public List<InstalledMod> List()
    {
        var result = new List<InstalledMod>();
        if (!Directory.Exists(GameLauncher.ModsDir)) return result;
        var projects = _projects.List();
        var ownFolders = projects.Select(p => p.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.GetFiles(GameLauncher.ModsDir, "*.pak").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var info = new FileInfo(path);
            var mod = new InstalledMod { Pak = info.Name, Name = Path.GetFileNameWithoutExtension(info.Name), Size = info.Length, Modified = info.LastWriteTimeUtc };
            try
            {
                ReadMeta(path, mod);
            }
            catch (Exception e)
            {
                mod.Error = "Could not be read: " + e.Message;
            }
            var adopted = projects.FirstOrDefault(p => p.Adopted != null && p.Adopted.Pak.Equals(info.Name, StringComparison.OrdinalIgnoreCase));
            mod.ProjectId = adopted?.Id;
            // made here from scratch; a mod opened in the mod maker has a project too, but is still someone's mod
            mod.OwnProject = adopted == null && mod.Folder.Length > 0 && ownFolders.Contains(mod.Folder);
            var state = State(info.Name);
            mod.Unpacked = state != null && Directory.Exists(FilesDir(info.Name));
            mod.Edited = state?.Edited.Count ?? 0;
            result.Add(mod);
        }
        return result;
    }

    private static void ReadMeta(string pakPath, InstalledMod mod)
    {
        var package = new PackageReader().Read(pakPath);
        try
        {
            var files = package.Files.Where(f => !f.IsDeletion()).ToList();
            mod.FileCount = files.Count;
            var meta = files.FirstOrDefault(f => f.Name.StartsWith("Mods/", StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith("/meta.lsx", StringComparison.OrdinalIgnoreCase));
            if (meta == null) return;
            using var ms = new MemoryStream();
            using (var s = meta.CreateContentReader()) s.CopyTo(ms);
            ms.Position = 0;
            var res = ResourceUtils.LoadResource(ms, ResourceFormat.LSX, ResourceLoadParameters.FromGameVersion(Game.BaldursGate3));
            var module = res.Regions.Values.SelectMany(r => r.Descendants("ModuleInfo")).FirstOrDefault();
            if (module == null) return;
            mod.Name = module.Str("Name") is { Length: > 0 } n ? n : mod.Name;
            mod.Author = module.Str("Author") ?? "";
            mod.Folder = module.Str("Folder") ?? "";
            mod.Description = module.Str("Description") ?? "";
        }
        finally
        {
            (package as IDisposable)?.Dispose();
        }
    }

    // ------------------------------------------------------------------ unpack

    /// <summary>Unpack the installed pak into its work folder. Work already there is kept unless asked to start over.</summary>
    public WorkspaceState Unpack(string pak, bool startOver)
    {
        lock (_lock)
        {
            var source = InstalledPath(pak);
            var existing = State(pak);
            if (existing != null && Directory.Exists(FilesDir(pak)) && !startOver) return existing;
            // Starting over goes back to the mod as it first was, not to an edited copy that was installed since.
            var from = startOver && File.Exists(OriginalPak(pak)) ? OriginalPak(pak) : source;
            if (!File.Exists(from)) throw new UserError("That mod is no longer in the game's Mods folder.");
            var files = FilesDir(pak);
            if (Directory.Exists(files)) Directory.Delete(files, true);
            Directory.CreateDirectory(files);
            if (!File.Exists(OriginalPak(pak))) File.Copy(source, OriginalPak(pak));

            var package = new PackageReader().Read(from);
            try
            {
                foreach (var file in package.Files)
                {
                    if (file.IsDeletion()) continue;
                    var target = Resolve(pak, file.Name);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var src = file.CreateContentReader();
                    using var dst = File.Create(target);
                    src.CopyTo(dst);
                }
            }
            finally
            {
                (package as IDisposable)?.Dispose();
            }
            var state = new WorkspaceState { Pak = Safe(pak) };
            SaveState(pak, state);
            return state;
        }
    }

    public List<WorkspaceFile> Files(string pak)
    {
        var state = RequireState(pak);
        var root = FilesDir(pak);
        if (!Directory.Exists(root)) throw new UserError("That mod has not been unpacked yet.");
        var edited = state.Edited.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f =>
            {
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                return new WorkspaceFile(rel, new FileInfo(f).Length, KindOf(rel), edited.Contains(rel));
            })
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ------------------------------------------------------------------ read

    public FileView Read(string pak, string path)
    {
        var state = RequireState(pak);
        var file = Resolve(pak, path);
        if (!File.Exists(file)) throw new UserError("That file is not in the mod.");
        var view = new FileView { Path = path, Kind = KindOf(path), Edited = state.Edited.Contains(path, StringComparer.OrdinalIgnoreCase) };
        var size = new FileInfo(file).Length;
        switch (view.Kind)
        {
            case "text":
                if (size > 8_000_000) { view.Note = "This text file is too large to edit here. Open the folder and use a text editor."; break; }
                view.Text = File.ReadAllText(file).TrimStart('﻿');
                view.Editable = true;
                break;
            case "resource":
                view.Text = DecodeResource(file);
                view.Editable = view.Text.Length < 8_000_000;
                view.Note = "A binary game file, shown decoded. Saving encodes it again." + (view.Editable ? "" : " It is too large to edit here.");
                break;
            case "loca":
                view.Text = DecodeLoca(file);
                view.Editable = true;
                view.Note = "The mod's texts (names, descriptions), shown decoded. Saving encodes them again.";
                break;
            case "image":
                view.Note = "An image. It is shown, not edited; replace the file in the folder to change it.";
                break;
            case "model":
                view.Text = DescribeModel(file);
                view.Note = "A model. To see or change it, use Import a GR2 File in the Blender panel.";
                break;
            default:
                view.Note = $"A {Path.GetExtension(path).TrimStart('.').ToUpperInvariant()} file ({size:N0} bytes). It is kept as it is when the mod is packed.";
                break;
        }
        return view;
    }

    private static string Temp(string extension) => Path.Combine(Path.GetTempPath(), "bg3mm_" + Guid.NewGuid().ToString("N") + extension);

    private static string DecodeResource(string file)
    {
        var temp = Temp(".lsx");
        try
        {
            var res = ResourceUtils.LoadResource(file, ResourceLoadParameters.FromGameVersion(Game.BaldursGate3));
            ResourceUtils.SaveResource(res, temp, ResourceConversionParameters.FromGameVersion(Game.BaldursGate3));
            return File.ReadAllText(temp).TrimStart('﻿');
        }
        catch (Exception e)
        {
            throw new UserError($"Could not decode this file: {e.Message}");
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static string DecodeLoca(string file)
    {
        var temp = Temp(".xml");
        try
        {
            LocaUtils.Save(LocaUtils.Load(file), temp);
            return File.ReadAllText(temp).TrimStart('﻿');
        }
        catch (Exception e)
        {
            throw new UserError($"Could not decode this file: {e.Message}");
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static string DescribeModel(string file)
    {
        try
        {
            var root = LSLib.Granny.GR2Utils.LoadModel(file);
            var sb = new StringBuilder();
            foreach (var mesh in root.Meshes ?? new())
                sb.AppendLine($"mesh      {mesh.Name}   {mesh.PrimaryVertexData.Vertices.Count:N0} vertices");
            foreach (var skeleton in root.Skeletons ?? new())
                sb.AppendLine($"skeleton  {skeleton.Name}   {skeleton.Bones.Count} bones");
            if (root.Animations is { Count: > 0 }) sb.AppendLine($"animations  {root.Animations.Count}");
            return sb.Length > 0 ? sb.ToString() : "The file holds no mesh, skeleton or animation.";
        }
        catch (Exception e)
        {
            return "Could not read the model: " + e.Message;
        }
    }

    /// <summary>An image of the mod as a PNG, for showing.</summary>
    public byte[] Image(string pak, string path)
    {
        _ = RequireState(pak);
        var file = Resolve(pak, path);
        if (!File.Exists(file) || KindOf(path) != "image") throw new UserError("That is not an image of the mod.");
        if (!Path.GetExtension(file).Equals(".dds", StringComparison.OrdinalIgnoreCase)) return File.ReadAllBytes(file);
        var png = Temp(".png");
        try
        {
            Icons.DdsToPng(File.ReadAllBytes(file), png, 1024);
            return File.ReadAllBytes(png);
        }
        catch (Exception e)
        {
            throw new UserError($"Could not show this image: {e.Message}");
        }
        finally
        {
            if (File.Exists(png)) File.Delete(png);
        }
    }

    // ------------------------------------------------------------------ write

    public FileView Write(string pak, string path, string text)
    {
        lock (_lock)
        {
            var state = RequireState(pak);
            var file = Resolve(pak, path);
            if (!File.Exists(file)) throw new UserError("That file is not in the mod.");
            var kind = KindOf(path);
            text ??= "";
            switch (kind)
            {
                case "text":
                    File.WriteAllText(file, text, new UTF8Encoding(false));
                    break;
                case "resource":
                {
                    // Encoded into a file beside it first: a mistake in the text must not cost the file.
                    var lsx = Temp(".lsx");
                    var encoded = file + ".new";
                    try
                    {
                        File.WriteAllText(lsx, text, new UTF8Encoding(false));
                        var res = ResourceUtils.LoadResource(lsx, ResourceLoadParameters.FromGameVersion(Game.BaldursGate3));
                        ResourceUtils.SaveResource(res, encoded, ResourceUtils.ExtensionToResourceFormat(file), ResourceConversionParameters.FromGameVersion(Game.BaldursGate3));
                        File.Move(encoded, file, true);
                    }
                    catch (Exception e)
                    {
                        throw new UserError($"The text could not be encoded, so nothing was saved: {e.Message}");
                    }
                    finally
                    {
                        foreach (var t in new[] { lsx, encoded }) if (File.Exists(t)) File.Delete(t);
                    }
                    break;
                }
                case "loca":
                {
                    var xml = Temp(".xml");
                    var encoded = file + ".new";
                    try
                    {
                        File.WriteAllText(xml, text, new UTF8Encoding(false));
                        LocaUtils.Save(LocaUtils.Load(xml), encoded, LocaFormat.Loca);
                        File.Move(encoded, file, true);
                    }
                    catch (Exception e)
                    {
                        throw new UserError($"The text could not be encoded, so nothing was saved: {e.Message}");
                    }
                    finally
                    {
                        foreach (var t in new[] { xml, encoded }) if (File.Exists(t)) File.Delete(t);
                    }
                    break;
                }
                default:
                    throw new UserError("That kind of file is not edited here.");
            }
            if (!state.Edited.Contains(path, StringComparer.OrdinalIgnoreCase)) state.Edited.Add(path);
            SaveState(pak, state);
            return Read(pak, path);
        }
    }

    /// <summary>Put one file back as it is in the mod as it was first unpacked.</summary>
    public FileView Revert(string pak, string path)
    {
        lock (_lock)
        {
            var state = RequireState(pak);
            var target = Resolve(pak, path);
            var package = new PackageReader().Read(OriginalPak(pak));
            try
            {
                var entry = package.Files.FirstOrDefault(f => !f.IsDeletion() && f.Name.Equals(path, StringComparison.OrdinalIgnoreCase))
                            ?? throw new UserError("That file was not in the mod as it first was.");
                using var src = entry.CreateContentReader();
                using var dst = File.Create(target);
                src.CopyTo(dst);
            }
            finally
            {
                (package as IDisposable)?.Dispose();
            }
            state.Edited.RemoveAll(e => e.Equals(path, StringComparison.OrdinalIgnoreCase));
            SaveState(pak, state);
            return Read(pak, path);
        }
    }

    // ------------------------------------------------------------------ pack, install, restore

    public object Pack(string pak, bool install)
    {
        lock (_lock)
        {
            var state = RequireState(pak);
            var built = Path.Combine(WorkDir(pak), Safe(pak));
            var build = new PackageBuildData
            {
                Version = PackageVersion.V18,
                Compression = CompressionMethod.LZ4,
                CompressionLevel = LSCompressionLevel.Default
            };
            try
            {
                if (File.Exists(built)) File.Delete(built);
                new Packager().CreatePackage(built, FilesDir(pak), build).Wait();
            }
            catch (Exception e)
            {
                throw new UserError($"The mod could not be packed: {(e.InnerException ?? e).Message}");
            }
            state.PackedAt = DateTime.UtcNow;
            if (install)
            {
                CopyIntoGame(built, pak);
                state.InstalledAt = DateTime.UtcNow;
            }
            SaveState(pak, state);
            return new { pak = built, size = new FileInfo(built).Length, installed = install, edited = state.Edited.Count };
        }
    }

    /// <summary>Put the mod as it first was back into the game.</summary>
    public object Restore(string pak)
    {
        lock (_lock)
        {
            var state = RequireState(pak);
            if (!File.Exists(OriginalPak(pak))) throw new UserError("The copy of the mod as it first was is missing.");
            CopyIntoGame(OriginalPak(pak), pak);
            state.InstalledAt = null;
            SaveState(pak, state);
            return new { restored = true };
        }
    }

    private void CopyIntoGame(string from, string pak)
    {
        if (GameLauncher.IsGameRunning()) throw new UserError("Baldur's Gate 3 is running. Close it before changing a mod it has loaded.");
        // The app keeps installed mod paks open to read from them; let go before overwriting.
        _game.Reset();
        try
        {
            File.Copy(from, InstalledPath(pak), overwrite: true);
        }
        catch (IOException e)
        {
            throw new UserError($"Could not replace {Safe(pak)} in the game's Mods folder because another program has it open ({e.Message}). Close the game or mod manager and try again.");
        }
    }

    /// <summary>Remove the work folder (to the Recycle Bin). The installed mod itself is left as it is.</summary>
    public void Discard(string pak)
    {
        lock (_lock)
        {
            var dir = WorkDir(pak);
            if (!Directory.Exists(dir)) return;
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
    }
}
