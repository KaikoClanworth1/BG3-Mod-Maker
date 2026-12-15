using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

// An installed mod opened in the mod maker as a project.
//
// The project does not re-create the mod: building it starts from the mod's own files (the unpacked
// copy under "Installed Mods"), applies what was changed on the mod maker's screens to those files,
// and adds whatever else the project makes. So everything the mod maker has no screen for is kept
// exactly as the mod's author made it.
//
// Races are the first kind that becomes a real entry: a race of the mod shows on the race screen with
// its name, description, level-1 traits and the gods its clerics cannot pick.

/// <summary>Where an adopted project's mod comes from.</summary>
public class AdoptedMod
{
    /// <summary>File name of the mod in the game's Mods folder; the project builds a pak of the same name.</summary>
    public string Pak { get; set; } = "";
    public string ModName { get; set; } = "";
}

public partial class InstalledMods
{
    /// <summary>The project made from this mod, if it was opened in the mod maker before.</summary>
    public ModProject? ProjectOf(string pak) =>
        _projects.List().FirstOrDefault(p => p.Adopted != null && p.Adopted.Pak.Equals(Safe(pak), StringComparison.OrdinalIgnoreCase));

    public string AdoptedFilesDir(ModProject project) => FilesDir(project.Adopted!.Pak);

    /// <summary>
    /// Make (or find) the project for an installed mod. Its races are read into race entries; a race
    /// the project already has keeps what was changed on it.
    /// </summary>
    public ModProject Adopt(string pak)
    {
        lock (_lock)
        {
            Unpack(pak, false);
            var info = List().FirstOrDefault(m => m.Pak.Equals(Safe(pak), StringComparison.OrdinalIgnoreCase))
                       ?? throw new UserError("That mod is no longer in the game's Mods folder.");
            if (info.OwnProject && ProjectOf(pak) == null)
                throw new UserError("That mod was made in this app: open its own project under Existing mods instead.");
            if (info.Folder.Length == 0) throw new UserError("That mod has no folder name of its own (no meta file), so it cannot be opened as a project. Its files can still be changed.");

            var project = ProjectOf(pak);
            if (project == null)
            {
                var clash = _projects.List().FirstOrDefault(p => p.Folder.Equals(info.Folder, StringComparison.OrdinalIgnoreCase));
                if (clash != null) throw new UserError($"The project “{clash.Name}” already uses this mod's folder name.");
                project = new ModProject
                {
                    Name = info.Name,
                    Author = info.Author,
                    Description = info.Description,
                    // The mod's own folder: what the project adds lands beside the mod's own files.
                    Folder = info.Folder,
                    Adopted = new AdoptedMod { Pak = info.Pak, ModName = info.Name }
                };
            }
            ReadRaces(pak, project);
            ReadStats(pak, project);
            _projects.Save(project);
            return project;
        }
    }

    private void ReadRaces(string pak, ModProject project)
    {
        var root = FilesDir(pak);
        var texts = TextIndex(pak);
        string TextOf(Node node, string attribute) =>
            node.Attributes.TryGetValue(attribute, out var a) && a.Value is TranslatedString { Handle: not null } ts && texts.TryGetValue(ts.Handle, out var hit) ? hit.Text : "";

        var playable = _game.GetPlayableRaces();
        // every level table row of the mod, to find each race's first level
        var rows = new List<Node>();
        foreach (var file in Directory.EnumerateFiles(root, "Progressions.lsx", SearchOption.AllDirectories))
        {
            try { rows.AddRange(LoadDefinition(file).Regions.Values.SelectMany(r => r.Descendants("Progression"))); }
            catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {file}: {e.Message}"); }
        }
        foreach (var file in Directory.EnumerateFiles(root, "Races.lsx", SearchOption.AllDirectories))
        {
            Resource resource;
            try { resource = LoadDefinition(file); }
            catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {file}: {e.Message}"); continue; }
            foreach (var node in resource.Regions.Values.SelectMany(r => r.Descendants("Race")))
            {
                var id = node.Str("UUID");
                if (string.IsNullOrEmpty(id) || project.Races.Any(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
                var parent = node.Str("ParentGuid") ?? "";
                var baseRace = playable.FirstOrDefault(r => r.Id.Equals(parent, StringComparison.OrdinalIgnoreCase));
                var table = node.Str("ProgressionTableUUID");
                var first = rows.LastOrDefault(p => string.Equals(p.Str("TableUUID"), table, StringComparison.OrdinalIgnoreCase) &&
                                                    p.Str("Level") == "1" && p.Str("IsMulticlass") != "True");
                var name = TextOf(node, "DisplayName");
                project.Races.Add(new ModRace
                {
                    Id = id,
                    ImportedId = id,
                    DisplayName = name.Length > 0 ? name : node.Str("Name") ?? "Race",
                    Description = TextOf(node, "Description"),
                    InternalName = node.Str("Name") ?? "",
                    BaseRaceId = baseRace?.Id ?? id,
                    BaseRaceName = baseRace?.Name ?? "its own definition",
                    CustomTraits = true,
                    Traits = new RaceTraits
                    {
                        Passives = (first?.Str("PassivesAdded") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                        Boosts = first?.Str("Boosts") ?? "",
                        Selectors = first?.Str("Selectors") ?? "",
                        ExcludedGods = node.Kids("ExcludedGods").Select(g => g.Str("Object") ?? "").Where(g => g.Length > 0).ToList()
                    }
                });
            }
        }
    }
}

public partial class ModBuilder
{
    /// <summary>The mod's own files into the build folder. Returns their paths (relative, with '/').</summary>
    private HashSet<string> CopyAdoptedBase(ModProject project, string buildDir, InstalledMods installed)
    {
        var source = installed.AdoptedFilesDir(project);
        if (!Directory.Exists(source))
            throw new UserError($"The unpacked files of “{project.Adopted!.ModName}” are missing. Unpack the mod again under Mods installed in the game.");
        var copied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, file);
            var target = Path.Combine(buildDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
            copied.Add(rel.Replace('\\', '/'));
        }
        return copied;
    }

    /// <summary>Change one of the mod's own texts, in the build's copy of whichever file holds it.</summary>
    private static bool SetAdoptedText(string buildDir, string? handle, string text)
    {
        if (string.IsNullOrEmpty(handle)) return false;
        foreach (var file in Directory.EnumerateFiles(buildDir, "*", SearchOption.AllDirectories))
        {
            var slashed = file.Replace('\\', '/');
            if (!slashed.Contains("/Localization/", StringComparison.OrdinalIgnoreCase)) continue;
            if (!file.EndsWith(".loca", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
            LocaResource resource;
            try { resource = LocaUtils.Load(file); }
            catch { continue; }
            var entry = resource.Entries.FirstOrDefault(e => e.Key.Equals(handle, StringComparison.OrdinalIgnoreCase));
            if (entry == null) continue;
            if (entry.Text != text)
            {
                entry.Text = text;
                LocaUtils.Save(resource, file);
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// The races that came with the mod: what was changed on the race screen goes into the mod's own
    /// race entry, its first level-table row and its texts. Looks, bodies and everything else stay.
    /// </summary>
    private void ApplyImportedRaces(ModProject project, string buildDir, List<LocalizedText> loca, List<string> warnings)
    {
        var imported = project.Races.Where(r => r.ImportedId != null).ToList();
        if (imported.Count == 0) return;
        var conversion = ResourceConversionParameters.FromGameVersion(Game.BaldursGate3);
        var load = ResourceLoadParameters.FromGameVersion(Game.BaldursGate3);
        var found = new HashSet<string>();
        var tables = new Dictionary<string, ModRace>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(buildDir, "Races.lsx", SearchOption.AllDirectories))
        {
            var resource = ResourceUtils.LoadResource(file, load);
            var changed = false;
            foreach (var node in resource.Regions.Values.SelectMany(r => r.Descendants("Race")).ToList())
            {
                var race = imported.FirstOrDefault(r => r.ImportedId!.Equals(node.Str("UUID"), StringComparison.OrdinalIgnoreCase));
                if (race == null) continue;
                found.Add(race.Id);
                if (node.Str("ProgressionTableUUID") is { Length: > 0 } table) tables[table] = race;
                foreach (var (attribute, text, ownHandle) in new[] { ("DisplayName", race.DisplayName, race.NameHandle), ("Description", race.Description, race.DescriptionHandle) })
                {
                    var handle = node.Attributes.TryGetValue(attribute, out var a) && a.Value is TranslatedString ts ? ts.Handle : null;
                    if (SetAdoptedText(buildDir, handle, text)) continue;
                    // The text was one of the game's (or missing): the race gets a text of its own.
                    Set(node, attribute, AttributeType.TranslatedString, new TranslatedString { Handle = ownHandle, Version = 1 });
                    loca.Add(new LocalizedText { Key = ownHandle, Version = 1, Text = text });
                    changed = true;
                }
                if (race.Traits != null)
                {
                    var before = node.Kids("ExcludedGods").Select(g => g.Str("Object") ?? "").ToList();
                    if (!before.SequenceEqual(race.Traits.ExcludedGods, StringComparer.OrdinalIgnoreCase))
                    {
                        node.Children.Remove("ExcludedGods");
                        foreach (var god in race.Traits.ExcludedGods)
                        {
                            var excluded = new Node { Name = "ExcludedGods" };
                            Set(excluded, "Object", AttributeType.UUID, NodeExtensions.ParseGuid(god));
                            Add(node, excluded);
                        }
                        changed = true;
                    }
                }
            }
            if (changed) ResourceUtils.SaveResource(resource, file, conversion);
        }

        foreach (var file in Directory.EnumerateFiles(buildDir, "Progressions.lsx", SearchOption.AllDirectories))
        {
            var resource = ResourceUtils.LoadResource(file, load);
            var changed = false;
            foreach (var row in resource.Regions.Values.SelectMany(r => r.Descendants("Progression")))
            {
                if (row.Str("Level") != "1" || row.Str("IsMulticlass") == "True") continue;
                if (row.Str("TableUUID") is not { } table || !tables.TryGetValue(table, out var race) || race.Traits == null) continue;
                foreach (var (key, value) in new[] { ("PassivesAdded", string.Join(";", race.Traits.Passives)), ("Boosts", race.Traits.Boosts), ("Selectors", race.Traits.Selectors) })
                {
                    if ((row.Str(key) ?? "") == value) continue;
                    if (value.Length > 0) Set(row, key, AttributeType.LSString, value);
                    else row.Attributes.Remove(key);
                    changed = true;
                }
            }
            if (changed) ResourceUtils.SaveResource(resource, file, conversion);
        }

        foreach (var race in imported.Where(r => !found.Contains(r.Id)))
            warnings.Add($"Race “{race.DisplayName}” is no longer in the mod's own files, so the changes made to it here were left out.");
    }
}
