using System.Globalization;
using System.Text;
using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

// What an unpacked mod holds, as things with named fields instead of files: every stats entry (an
// item, a spell, a passive, a status…) and every record of its definition files (a race, a class, a
// level table row, a character-creation option, an item template, a model, a material…). A change is
// written back into the mod's own file, in the form the game reads.

public record ContentCategory(string Id, string Label, int Count);

public record ContentEntry(string Id, string Category, string Name, string Detail, string File);

public class ContentField
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Type { get; set; } = "";
    public string Value { get; set; } = "";
    public bool ReadOnly { get; set; }
    /// <summary>For a field that names a text of the mod: that text, to read and change.</summary>
    public string? Text { get; set; }
    public bool TextEditable { get; set; }
    public string? Hint { get; set; }
}

public class ContentView
{
    public string Id { get; set; } = "";
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string File { get; set; } = "";
    /// <summary>stat | record</summary>
    public string Kind { get; set; } = "";
    public string? Type { get; set; }
    public string? Using { get; set; }
    public List<ContentField> Fields { get; set; } = new();
    /// <summary>What hangs under a record (lists of tags, sub-entries…): shown, changed in the file view.</summary>
    public List<string> Nested { get; set; } = new();
    public bool CanAddFields { get; set; }
}

public class ContentChange
{
    /// <summary>Field values by key.</summary>
    public Dictionary<string, string> Fields { get; set; } = new();
    /// <summary>Texts by the key of the field that names them.</summary>
    public Dictionary<string, string> Texts { get; set; } = new();
}

public partial class InstalledMods
{
    private static readonly Dictionary<string, string> CategoryLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stat:Armor"] = "Armour, clothing and jewellery", ["stat:Weapon"] = "Weapons", ["stat:Object"] = "Objects (potions, scrolls, dyes…)",
        ["stat:SpellData"] = "Spells and actions", ["stat:StatusData"] = "Statuses (timed effects)", ["stat:PassiveData"] = "Passives and traits",
        ["stat:Character"] = "Creature and character stats", ["stat:InterruptData"] = "Reactions", ["stat:CriticalHitTypeData"] = "Critical hits",
        ["rec:Race"] = "Races", ["rec:ClassDescription"] = "Classes and subclasses", ["rec:Progression"] = "Level tables", ["rec:ProgressionDescription"] = "Level table texts",
        ["rec:Feat"] = "Feats", ["rec:FeatDescription"] = "Feat texts", ["rec:God"] = "Gods", ["rec:Background"] = "Backgrounds", ["rec:Origin"] = "Origins",
        ["rec:CharacterCreationAppearanceVisual"] = "Character creation: heads, hair and other looks", ["rec:CharacterCreationPreset"] = "Character creation: body presets",
        ["rec:CharacterCreationSharedVisual"] = "Character creation: shared looks", ["rec:CharacterCreationSkinColor"] = "Character creation: skin colours",
        ["rec:CharacterCreationHairColor"] = "Character creation: hair colours", ["rec:CharacterCreationEyeColor"] = "Character creation: eye colours",
        ["rec:CharacterCreationAccessorySet"] = "Character creation: accessories", ["rec:AbilityDistributionPreset"] = "Suggested ability scores",
        ["rec:GameObjects:item"] = "Item templates", ["rec:GameObjects:character"] = "Character templates", ["rec:GameObjects"] = "Templates",
        ["rec:VisualBank"] = "Models (what is drawn)", ["rec:MaterialBank"] = "Materials", ["rec:TextureBank"] = "Textures", ["rec:CharacterVisualBank"] = "Whole characters (what they are drawn from)",
        ["rec:SkeletonBank"] = "Skeletons", ["rec:AnimationBank"] = "Animations", ["rec:AnimationSetBank"] = "Animation sets", ["rec:MaterialPresetBank"] = "Colour sets (dyes)",
        ["rec:VirtualTextureBank"] = "Virtual textures", ["rec:EffectBank"] = "Effects", ["rec:SoundBank"] = "Sounds", ["rec:PhysicsBank"] = "Physics shapes",
        ["rec:ModuleInfo"] = "About the mod", ["rec:SpellList"] = "Spell lists", ["rec:PassiveList"] = "Passive lists", ["rec:SkillList"] = "Skill lists",
        ["rec:AbilityList"] = "Ability lists", ["rec:EquipmentList"] = "Equipment lists", ["rec:Tags"] = "Tags", ["rec:ActionResourceDefinition"] = "Resources (ki, rage…)",
        ["rec:TextureAtlasIconSize"] = "Icon sheet: icon size", ["rec:TextureAtlasPath"] = "Icon sheet: image file", ["rec:TextureAtlasTextureSize"] = "Icon sheet: image size",
        ["rec:CharacterCreationIconSetting"] = "Character creation: icon settings",
        ["rec:ScalarParameters"] = "Material files: numbers", ["rec:Vector3Parameters"] = "Material files: colours", ["rec:VectorParameters"] = "Material files: vectors",
        ["rec:Texture2DParameters"] = "Material files: textures", ["rec:SamplerStateParameters"] = "Material files: texture sampling", ["rec:VirtualTextureParameters"] = "Material files: virtual textures",
        ["rec:IconUV"] = "Icons on an icon sheet", ["rec:EquipmentRace"] = "Equipment bodies", ["rec:Shapeshift"] = "Shapeshift rules",
    };

    private static readonly Dictionary<string, string> FieldLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DisplayName"] = "Name", ["Description"] = "Description", ["ExtraDescription"] = "Extra description", ["ShortDescription"] = "Short description",
        ["Rarity"] = "Rarity", ["ValueOverride"] = "Price (gold)", ["Weight"] = "Weight (kg)", ["ArmorClass"] = "Armour class", ["Damage"] = "Damage",
        ["Damage Type"] = "Damage type", ["VersatileDamage"] = "Damage in two hands", ["Boosts"] = "Effects", ["DefaultBoosts"] = "Built-in effects",
        ["PassivesOnEquip"] = "Passives while worn", ["BoostsOnEquipMainHand"] = "Effects while in the main hand", ["Weapon Properties"] = "Weapon properties",
        ["Cooldown"] = "How often it can be used", ["UseCosts"] = "What it costs to use", ["TargetRadius"] = "Range", ["AreaRadius"] = "Area size",
        ["SpellSuccess"] = "What it does on a hit", ["SpellFail"] = "What it does on a miss", ["SpellProperties"] = "What it always does", ["SpellRoll"] = "The roll it makes",
        ["Level"] = "Level", ["SpellSchool"] = "School of magic", ["Icon"] = "Icon", ["RootTemplate"] = "Item template", ["Slot"] = "Slot",
        ["StackId"] = "Stack id", ["StackType"] = "How it stacks", ["TickType"] = "When it ticks", ["StatusPropertyFlags"] = "Status flags",
        ["Properties"] = "Properties", ["Vitality"] = "Hit points", ["Strength"] = "Strength", ["Dexterity"] = "Dexterity", ["Constitution"] = "Constitution",
        ["Intelligence"] = "Intelligence", ["Wisdom"] = "Wisdom", ["Charisma"] = "Charisma", ["Armor"] = "Armour class", ["Passives"] = "Passives",
        ["Name"] = "Internal name", ["BaseHp"] = "Hit points at level 1", ["HpPerLevel"] = "Hit points per level", ["PassivesAdded"] = "Passives given",
        ["PassivesRemoved"] = "Passives taken away", ["Selectors"] = "Choices and spell grants", ["Scale"] = "Size", ["SourceFile"] = "Model or image file",
        ["Author"] = "Author", ["Version64"] = "Version number", ["Folder"] = "Folder", ["VisualResource"] = "Model", ["SlotName"] = "Slot",
        ["RaceUUID"] = "Race", ["BodyType"] = "Body type (0 male, 1 female)", ["BodyShape"] = "Body shape (0 normal, 1 strong)",
    };

    private static readonly HashSet<string> TextFields = new(StringComparer.OrdinalIgnoreCase)
        { "DisplayName", "Description", "ExtraDescription", "ShortDescription", "TechnicalDescription", "UnknownDescription", "SubclassTitle", "ShortName", "LoreDescription" };

    private static string Label(string key) => FieldLabels.GetValueOrDefault(key, key);

    private static string CategoryLabel(string id)
    {
        if (CategoryLabels.TryGetValue(id, out var label)) return label;
        var raw = id[(id.IndexOf(':') + 1)..];
        return id.StartsWith("stat:") ? raw + " (stats)" : raw;
    }

    // ------------------------------------------------------------------ the mod's own texts

    private sealed record TextHit(string File, string Text);

    /// <summary>Every text the mod carries, by handle. English wins where a mod has several languages.</summary>
    private Dictionary<string, TextHit> TextIndex(string pak)
    {
        var root = FilesDir(pak);
        var map = new Dictionary<string, TextHit>(StringComparer.OrdinalIgnoreCase);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => f.Replace('\\', '/').Contains("/Localization/", StringComparison.OrdinalIgnoreCase) &&
                        (f.EndsWith(".loca", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f.Replace('\\', '/').Contains("/English/", StringComparison.OrdinalIgnoreCase) ? 1 : 0); // English last, so it wins
        foreach (var file in files)
        {
            try
            {
                foreach (var e in LocaUtils.Load(file).Entries) map[e.Key] = new TextHit(file, e.Text ?? "");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Skipping unreadable text file {file}: {e.Message}");
            }
        }
        return map;
    }

    private static string HandleOf(string value) => value.Split(';')[0].Trim();

    private void WriteText(string pak, WorkspaceState state, Dictionary<string, TextHit> texts, string handle, string text)
    {
        if (!texts.TryGetValue(handle, out var hit)) throw new UserError("That text is not one of the mod's own (it is the game's), so it is not changed here.");
        var resource = LocaUtils.Load(hit.File);
        var entry = resource.Entries.FirstOrDefault(e => e.Key.Equals(handle, StringComparison.OrdinalIgnoreCase))
                    ?? throw new UserError("That text is no longer in the mod.");
        entry.Text = text;
        LocaUtils.Save(resource, hit.File);
        MarkEdited(pak, state, hit.File);
    }

    private void MarkEdited(string pak, WorkspaceState state, string file)
    {
        var rel = Path.GetRelativePath(FilesDir(pak), file).Replace('\\', '/');
        if (!state.Edited.Contains(rel, StringComparer.OrdinalIgnoreCase)) state.Edited.Add(rel);
    }

    // ------------------------------------------------------------------ stats

    private IEnumerable<string> StatFiles(string pak) =>
        Directory.EnumerateFiles(FilesDir(pak), "*.txt", SearchOption.AllDirectories)
            .Where(f => f.Replace('\\', '/').Contains("/Stats/Generated/Data/", StringComparison.OrdinalIgnoreCase));

    private static List<StatEntry> ParseStats(string file)
    {
        var stats = new StatFile();
        stats.Merge(File.ReadAllText(file).TrimStart('﻿'), "");
        return stats.Ordered;
    }

    /// <summary>The lines of one entry rewritten with the changed values; everything else in the file stays as it is.</summary>
    public static string ChangeStatEntry(string text, string name, IReadOnlyDictionary<string, string> changes)
    {
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var start = lines.FindIndex(l => l.TrimStart().StartsWith("new entry") && l.Contains('"' + name + '"'));
        if (start < 0) throw new UserError("That entry is no longer in the file.");
        var end = lines.FindIndex(start + 1, l => l.TrimStart().StartsWith("new entry"));
        if (end < 0) end = lines.Count;
        var lastData = start;
        var seen = new HashSet<string>();
        for (var i = start + 1; i < end; i++)
        {
            var line = lines[i].TrimStart();
            if (!line.StartsWith("data ") && !line.StartsWith("type ") && !line.StartsWith("using ")) continue;
            lastData = i;
            if (!line.StartsWith("data ")) continue;
            var a = line.IndexOf('"');
            var b = a < 0 ? -1 : line.IndexOf('"', a + 1);
            if (b < 0) continue;
            var key = line.Substring(a + 1, b - a - 1);
            if (!changes.TryGetValue(key, out var value)) continue;
            seen.Add(key);
            lines[i] = $"data \"{key}\" \"{value}\"";
        }
        // fields the entry did not have yet go after its last line
        var added = changes.Where(c => !seen.Contains(c.Key) && c.Value.Length > 0).Select(c => $"data \"{c.Key}\" \"{c.Value}\"").ToList();
        lines.InsertRange(lastData + 1, added);
        return string.Join(newline, lines);
    }

    // ------------------------------------------------------------------ definition records

    private static bool IsDefinitionFile(string file)
    {
        var ext = Path.GetExtension(file);
        return ext.Equals(".lsx", StringComparison.OrdinalIgnoreCase) || ResourceTypes.Contains(ext);
    }

    private static Resource LoadDefinition(string file) =>
        ResourceUtils.LoadResource(file, ResourceLoadParameters.FromGameVersion(Game.BaldursGate3));

    /// <summary>The records of a definition file: what hangs directly under each of its regions, in file order.</summary>
    private static IEnumerable<(string Region, int Index, Node Node)> Records(Resource resource)
    {
        foreach (var (regionName, region) in resource.Regions)
        {
            Node container = region;
            if (region.Attributes.Count == 0 && region.Children.Count == 1 && region.Children.TryGetValue("root", out var roots) && roots.Count == 1)
                container = roots[0];
            var index = 0;
            foreach (var group in container.Children)
                foreach (var node in group.Value)
                {
                    var at = index++;
                    if (node.Attributes.Count > 0) yield return (regionName, at, node);
                }
        }
    }

    private static string RecordCategory(string region, Node node)
    {
        if (node.Name == "GameObjects") return "rec:GameObjects" + (node.Str("Type") is { Length: > 0 } type ? ":" + type : "");
        if (node.Name == "Resource") return "rec:" + region; // the banks all call their records "Resource"
        return "rec:" + node.Name;
    }

    private static string Show(NodeAttribute attribute) => attribute.Value switch
    {
        null => "",
        TranslatedString ts => ts.Handle ?? "",
        float[] f => string.Join(" ", f.Select(v => v.ToString("R", CultureInfo.InvariantCulture))),
        int[] n => string.Join(" ", n),
        byte[] b => $"({b.Length} bytes)",
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        bool b => b ? "True" : "False",
        IFormattable x => x.ToString(null, CultureInfo.InvariantCulture),
        var other => other.ToString() ?? ""
    };

    private static bool Editable(NodeAttribute attribute) => attribute.Value is not byte[] && attribute.Type != AttributeType.ScratchBuffer;

    private static string RecordName(Node node, Dictionary<string, TextHit> texts)
    {
        if (node.Attributes.TryGetValue("DisplayName", out var display) && display.Value is TranslatedString ts && ts.Handle != null &&
            texts.TryGetValue(ts.Handle, out var hit) && hit.Text.Length > 0)
            return hit.Text;
        foreach (var key in new[] { "Name", "DisplayName", "Parameter", "MapKey", "ID", "UUID", "Object" })
            if (node.Str(key) is { Length: > 0 } value) return value;
        return node.Name;
    }

    // ------------------------------------------------------------------ contents

    public object Contents(string pak)
    {
        _ = RequireState(pak);
        var root = FilesDir(pak);
        var texts = TextIndex(pak);
        var entries = new List<ContentEntry>();
        string Rel(string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

        foreach (var file in StatFiles(pak))
        {
            foreach (var e in ParseStats(file))
            {
                var handle = HandleOf(e.Get("DisplayName") ?? "");
                var name = handle.Length > 0 && texts.TryGetValue(handle, out var hit) && hit.Text.Length > 0 ? hit.Text : e.Name;
                entries.Add(new ContentEntry($"stat|{Rel(file)}|{e.Name}", "stat:" + e.Type, name, e.Name + (e.Using != null ? " · based on " + e.Using : ""), Rel(file)));
            }
        }
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(IsDefinitionFile))
        {
            Resource resource;
            try { resource = LoadDefinition(file); }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Skipping unreadable {file}: {e.Message}");
                continue;
            }
            foreach (var (region, index, node) in Records(resource))
            {
                var name = RecordName(node, texts);
                var key = node.Str("UUID") ?? node.Str("MapKey") ?? node.Str("ID") ?? "";
                entries.Add(new ContentEntry($"rec|{Rel(file)}|{region}|{index}", RecordCategory(region, node), name,
                    key.Length > 0 && key != name ? key : Path.GetFileName(file), Rel(file)));
            }
        }
        var categories = entries.GroupBy(e => e.Category)
            .Select(g => new ContentCategory(g.Key, CategoryLabel(g.Key), g.Count()))
            .OrderBy(c => c.Id.StartsWith("stat:") ? 0 : c.Id is "rec:Race" or "rec:ClassDescription" or "rec:ModuleInfo" ? 1 : 2)
            .ThenBy(c => c.Label, StringComparer.OrdinalIgnoreCase).ToList();
        return new { categories, entries = entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList(), texts = texts.Count };
    }

    public ContentView Entry(string pak, string id)
    {
        var state = RequireState(pak);
        var texts = TextIndex(pak);
        var parts = (id ?? "").Split('|');
        if (parts.Length >= 3 && parts[0] == "stat")
        {
            var file = Resolve(pak, parts[1]);
            var entry = ParseStats(file).FirstOrDefault(e => e.Name == parts[2]) ?? throw new UserError("That entry is no longer in the mod.");
            var view = new ContentView
            {
                Id = id!, Category = CategoryLabel("stat:" + entry.Type), Title = entry.Name, File = parts[1], Kind = "stat",
                Type = entry.Type, Using = entry.Using, CanAddFields = true
            };
            foreach (var (key, value) in entry.Data)
            {
                var field = new ContentField { Key = key, Label = Label(key), Type = "text", Value = value };
                if (TextFields.Contains(key))
                {
                    var handle = HandleOf(value);
                    field.ReadOnly = true; // the handle stays; the text it names is what is changed
                    field.TextEditable = texts.TryGetValue(handle, out var hit);
                    field.Text = hit?.Text ?? "";
                    if (!field.TextEditable) field.Hint = handle.Length > 0 ? "This names one of the game's own texts, not the mod's." : null;
                }
                view.Fields.Add(field);
            }
            if (entry.Using != null) view.Fields.Insert(0, new ContentField { Key = "using", Label = "Based on", Type = "text", Value = entry.Using, ReadOnly = true, Hint = "Everything not listed here comes from this entry." });
            // name and description first
            view.Fields = view.Fields.OrderBy(f => f.Key == "DisplayName" ? 0 : f.Key == "Description" ? 1 : 2).ToList();
            return view;
        }
        if (parts.Length >= 4 && parts[0] == "rec")
        {
            var file = Resolve(pak, parts[1]);
            var resource = LoadDefinition(file);
            var index = int.Parse(parts[3], CultureInfo.InvariantCulture);
            var hit = Records(resource).FirstOrDefault(r => r.Region == parts[2] && r.Index == index);
            if (hit.Node == null) throw new UserError("That entry is no longer in the mod.");
            var node = hit.Node;
            var view = new ContentView
            {
                Id = id!, Category = CategoryLabel(RecordCategory(parts[2], node)), Title = RecordName(node, texts), File = parts[1], Kind = "record", Type = node.Name
            };
            foreach (var (key, attribute) in node.Attributes)
            {
                if (key == "_OriginalFileVersion_") continue;
                var field = new ContentField { Key = key, Label = Label(key), Type = attribute.Type.ToString(), Value = Show(attribute), ReadOnly = !Editable(attribute) };
                if (attribute.Value is TranslatedString ts)
                {
                    field.ReadOnly = true;
                    field.TextEditable = ts.Handle != null && texts.TryGetValue(ts.Handle, out var text);
                    field.Text = ts.Handle != null && texts.TryGetValue(ts.Handle, out var found) ? found.Text : "";
                    if (!field.TextEditable) field.Hint = string.IsNullOrEmpty(ts.Handle) ? null : "This names one of the game's own texts, not the mod's.";
                }
                view.Fields.Add(field);
            }
            view.Fields = view.Fields.OrderBy(f => f.Key == "DisplayName" ? 0 : f.Key == "Description" ? 1 : f.Key == "Name" ? 2 : 3).ToList();
            view.Nested = node.Children.Select(c => $"{c.Key} ({c.Value.Count})").ToList();
            return view;
        }
        throw new UserError("That is not an entry of the mod.");
    }

    private static Node CloneNode(Node source)
    {
        var copy = new Node { Name = source.Name, KeyAttribute = source.KeyAttribute };
        foreach (var (key, attribute) in source.Attributes)
            copy.Attributes[key] = new NodeAttribute(attribute.Type) { Value = attribute.Value is TranslatedString ts ? new TranslatedString { Handle = ts.Handle, Version = ts.Version } : attribute.Value };
        foreach (var group in source.Children)
            foreach (var child in group.Value)
            {
                var c = CloneNode(child);
                c.Parent = copy;
                copy.AppendChild(c);
            }
        return copy;
    }

    /// <summary>A text of the mod's own again under a new handle, so the copy can be worded differently. Null when the text is the game's.</summary>
    private string? CopyText(string pak, WorkspaceState state, Dictionary<string, TextHit> texts, string handle)
    {
        if (!texts.TryGetValue(handle, out var hit)) return null;
        var fresh = Handles.New();
        var resource = LocaUtils.Load(hit.File);
        resource.Entries.Add(new LocalizedText { Key = fresh, Version = 1, Text = hit.Text });
        LocaUtils.Save(resource, hit.File);
        MarkEdited(pak, state, hit.File);
        return fresh;
    }

    /// <summary>
    /// A new entry made as a copy of one the mod has: the same in everything but its name (a stats
    /// entry) or its id (a record), with texts of its own. This is how a new status, object, creature,
    /// look or anything else without a maker of its own is added to a mod.
    /// </summary>
    public ContentView Duplicate(string pak, string id, string? newName)
    {
        lock (_lock)
        {
            var state = RequireState(pak);
            var texts = TextIndex(pak);
            var parts = (id ?? "").Split('|');
            if (parts.Length >= 3 && parts[0] == "stat")
            {
                var name = (newName ?? "").Trim();
                if (name.Length == 0 || !name.All(c => char.IsLetterOrDigit(c) || c == '_'))
                    throw new UserError("Give the copy a name of letters, digits and underscores (it is its name in the game's files).");
                if (StatFiles(pak).Any(f => ParseStats(f).Any(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))))
                    throw new UserError("The mod already has an entry of that name.");
                var file = Resolve(pak, parts[1]);
                var text = File.ReadAllText(file).TrimStart('\uFEFF');
                var newline = text.Contains("\r\n") ? "\r\n" : "\n";
                var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
                var start = lines.FindIndex(l => l.TrimStart().StartsWith("new entry") && l.Contains('"' + parts[2] + '"'));
                if (start < 0) throw new UserError("That entry is no longer in the mod.");
                var end = lines.FindIndex(start + 1, l => l.TrimStart().StartsWith("new entry"));
                if (end < 0) end = lines.Count;
                var block = lines.GetRange(start, end - start).Where(l => l.Trim().Length > 0).ToList();
                block[0] = $"new entry \"{name}\"";
                for (var i = 1; i < block.Count; i++)
                {
                    var line = block[i].TrimStart();
                    if (!line.StartsWith("data ")) continue;
                    var q = line.Split('"');
                    if (q.Length < 5 || !TextFields.Contains(q[1])) continue;
                    var value = q[3];
                    var fresh = CopyText(pak, state, texts, HandleOf(value));
                    if (fresh != null) block[i] = $"data \"{q[1]}\" \"{fresh};1\"";
                }
                while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
                lines.Add("");
                lines.AddRange(block);
                lines.Add("");
                File.WriteAllText(file, string.Join(newline, lines), new UTF8Encoding(false));
                MarkEdited(pak, state, file);
                SaveState(pak, state);
                return Entry(pak, $"stat|{parts[1]}|{name}");
            }
            if (parts.Length >= 4 && parts[0] == "rec")
            {
                var file = Resolve(pak, parts[1]);
                var resource = LoadDefinition(file);
                var index = int.Parse(parts[3], CultureInfo.InvariantCulture);
                var source = Records(resource).FirstOrDefault(r => r.Region == parts[2] && r.Index == index).Node
                             ?? throw new UserError("That entry is no longer in the mod.");
                var copy = CloneNode(source);
                // an id of its own: whichever the kind of record is known by
                var keyed = false;
                foreach (var key in new[] { "UUID", "MapKey", "ID" })
                {
                    if (!copy.Attributes.TryGetValue(key, out var attribute)) continue;
                    copy.Attributes[key] = new NodeAttribute(attribute.Type) { Value = NodeAttribute.ParseFromString(Guid.NewGuid().ToString(), attribute.Type, true) };
                    keyed = true;
                    break;
                }
                if (!keyed && string.IsNullOrWhiteSpace(newName))
                    throw new UserError("This kind of entry is known by its name: give the copy a name of its own.");
                if (!string.IsNullOrWhiteSpace(newName) && copy.Attributes.TryGetValue("Name", out var nameAttribute) && nameAttribute.Value is string)
                    copy.Attributes["Name"] = new NodeAttribute(nameAttribute.Type) { Value = newName.Trim() };
                foreach (var (key, attribute) in copy.Attributes.ToList())
                {
                    if (attribute.Value is not TranslatedString { Handle: { Length: > 0 } handle }) continue;
                    var fresh = CopyText(pak, state, texts, handle);
                    if (fresh != null) copy.Attributes[key] = new NodeAttribute(attribute.Type) { Value = new TranslatedString { Handle = fresh, Version = 1 } };
                }
                var container = source.Parent ?? resource.Regions[parts[2]];
                copy.Parent = container;
                container.AppendChild(copy);
                var encoded = file + ".new";
                try
                {
                    ResourceUtils.SaveResource(resource, encoded, ResourceUtils.ExtensionToResourceFormat(file), ResourceConversionParameters.FromGameVersion(Game.BaldursGate3));
                    File.Move(encoded, file, true);
                }
                finally
                {
                    if (File.Exists(encoded)) File.Delete(encoded);
                }
                MarkEdited(pak, state, file);
                SaveState(pak, state);
                // the copy is the last record of its kind in the file
                var again = Records(LoadDefinition(file)).Where(r => r.Region == parts[2]).ToList();
                var made = again.Last(r => r.Node.Name == source.Name);
                return Entry(pak, $"rec|{parts[1]}|{parts[2]}|{made.Index}");
            }
            throw new UserError("That is not an entry of the mod.");
        }
    }

    public ContentView SaveEntry(string pak, string id, ContentChange change)
    {
        lock (_lock)
        {
            var state = RequireState(pak);
            var texts = TextIndex(pak);
            var before = Entry(pak, id);
            var parts = id.Split('|');
            var file = Resolve(pak, parts[1]);
            var fields = (change.Fields ?? new()).Where(f => f.Key != "using").ToDictionary(f => f.Key, f => f.Value ?? "");
            // only what really changed is written
            foreach (var known in before.Fields)
                if (fields.TryGetValue(known.Key, out var value) && (known.ReadOnly || value == known.Value)) fields.Remove(known.Key);

            if (before.Kind == "stat" && fields.Count > 0)
            {
                foreach (var (key, value) in fields)
                {
                    if (key.Length == 0 || key.Contains('"') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
                        throw new UserError($"“{Label(key)}” cannot hold quotes or line breaks.");
                }
                File.WriteAllText(file, ChangeStatEntry(File.ReadAllText(file).TrimStart('﻿'), parts[2], fields), new UTF8Encoding(false));
                MarkEdited(pak, state, file);
            }
            else if (before.Kind == "record" && fields.Count > 0)
            {
                var resource = LoadDefinition(file);
                var index = int.Parse(parts[3], CultureInfo.InvariantCulture);
                var node = Records(resource).First(r => r.Region == parts[2] && r.Index == index).Node;
                foreach (var (key, value) in fields)
                {
                    if (!node.Attributes.TryGetValue(key, out var attribute)) throw new UserError($"This entry has no “{key}”.");
                    try
                    {
                        node.Attributes[key] = new NodeAttribute(attribute.Type) { Value = NodeAttribute.ParseFromString(value, attribute.Type, true) };
                    }
                    catch (Exception e)
                    {
                        throw new UserError($"“{value}” is not a valid value for “{Label(key)}” ({attribute.Type}): {e.Message}");
                    }
                }
                var encoded = file + ".new";
                try
                {
                    ResourceUtils.SaveResource(resource, encoded, ResourceUtils.ExtensionToResourceFormat(file), ResourceConversionParameters.FromGameVersion(Game.BaldursGate3));
                    File.Move(encoded, file, true);
                }
                finally
                {
                    if (File.Exists(encoded)) File.Delete(encoded);
                }
                MarkEdited(pak, state, file);
            }

            foreach (var (key, text) in change.Texts ?? new())
            {
                var field = before.Fields.FirstOrDefault(f => f.Key == key);
                if (field == null || !field.TextEditable || field.Text == text) continue;
                WriteText(pak, state, texts, HandleOf(field.Value), text ?? "");
            }
            SaveState(pak, state);
            return Entry(pak, id);
        }
    }
}
