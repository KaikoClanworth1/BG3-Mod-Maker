using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

// Classes and subclasses. Each is made as a copy of one of the game's: its entry in the class list and
// its level-by-level table under new ids, with a name, a description and what each level gives changed.

/// <summary>What one level of a class or subclass gives.</summary>
public class ClassLevel
{
    public int Level { get; set; }
    public List<string> Passives { get; set; } = new();
    /// <summary>Effects in the game's notation, ";" between them.</summary>
    public string Boosts { get; set; } = "";
    /// <summary>Choices and spell grants in the game's notation (SelectSkills(…), AddSpells(…)…).</summary>
    public string Selectors { get; set; } = "";
    /// <summary>Passives this level takes away again (an upgrade replacing an earlier one).</summary>
    public string PassivesRemoved { get; set; } = "";
}

public class ModClass
{
    /// <summary>The class's id in the game.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public bool Subclass { get; set; }
    public string DisplayName { get; set; } = "New Class";
    public string Description { get; set; } = "";
    /// <summary>Fixed when made, so saves keep working.</summary>
    public string InternalName { get; set; } = "";
    /// <summary>The game class or subclass it is a copy of.</summary>
    public string BaseId { get; set; } = "";
    public string BaseName { get; set; } = "";
    /// <summary>A subclass's class: one of the game's, or one of this mod's.</summary>
    public string ParentId { get; set; } = "";
    public string ParentName { get; set; } = "";
    public string TableId { get; set; } = Guid.NewGuid().ToString();
    /// <summary>Classes only: hit points at level 1 and per level after; null keeps the copied class's.</summary>
    public int? BaseHp { get; set; }
    public int? HpPerLevel { get; set; }
    public List<ClassLevel> Levels { get; set; } = new();
    public string NameHandle { get; set; } = Handles.New();
    public string DescriptionHandle { get; set; } = Handles.New();
}

public record GameClass(string Id, string Name, string InternalName, string? ParentId, string ParentName, string Description, int? BaseHp, int? HpPerLevel);

public partial class GameData
{
    private Dictionary<string, Node>? _classNodes;

    /// <summary>Every class and subclass entry, as the last module left it, by id.</summary>
    public Dictionary<string, Node> ClassNodes
    {
        get
        {
            lock (_lock)
            {
                if (_classNodes != null) return _classNodes;
                var map = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
                foreach (var node in DefinitionNodes("ClassDescriptions/ClassDescriptions.lsx", "ClassDescription"))
                {
                    var id = node.Str("UUID");
                    if (id != null) map[id] = node;
                }
                return _classNodes = map;
            }
        }
    }

    private string NodeText(Node node, string attribute)
    {
        var handle = node.Str(attribute);
        return handle != null && Loca.TryGetValue(handle, out var text) ? StripTags(text) : "";
    }

    public GameClass? DescribeClass(string id)
    {
        if (!ClassNodes.TryGetValue(id, out var node)) return null;
        var parent = node.Str("ParentGuid");
        if (parent != null && (parent.Length == 0 || parent.StartsWith("00000000"))) parent = null;
        var name = NodeText(node, "DisplayName");
        var parentName = parent != null && ClassNodes.TryGetValue(parent, out var p) ? NodeText(p, "DisplayName") : "";
        return new GameClass(id, name.Length > 0 ? name : node.Str("Name") ?? id, node.Str("Name") ?? "", parent, parentName,
            NodeText(node, "Description"), int.TryParse(node.Str("BaseHp"), out var hp) ? hp : null,
            int.TryParse(node.Str("HpPerLevel"), out var per) ? per : null);
    }

    public List<GameClass> GameClasses() =>
        ClassNodes.Keys.Select(DescribeClass).Where(c => c != null).Select(c => c!)
            .OrderBy(c => c.ParentId == null ? c.Name : c.ParentName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.ParentId != null).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// A class's or subclass's table, one entry per level (and one more for level 1 when taken as a
    /// second class). Where two modules each have an entry for the same level, the later one is taken.
    /// </summary>
    public List<Node> ClassProgressions(string tableId)
    {
        var byLevel = new Dictionary<(int, bool), Node>();
        foreach (var node in DefinitionNodes("Progressions/Progressions.lsx", "Progression"))
        {
            if (!string.Equals(node.Str("TableUUID"), tableId, StringComparison.OrdinalIgnoreCase)) continue;
            if (!int.TryParse(node.Str("Level"), out var level)) continue;
            byLevel[(level, node.Str("IsMulticlass") == "True")] = node;
        }
        return byLevel.OrderBy(x => x.Key.Item1).ThenBy(x => x.Key.Item2).Select(x => x.Value).ToList();
    }

    public static List<string> SubclassIds(Node progression) =>
        progression.Kids("SubClasses").SelectMany(s => s.Kids("SubClass")).Select(s => s.Str("Object") ?? "").Where(s => s.Length > 0).ToList();

    /// <summary>The levels of a game class or subclass, as the starting point for a copy of it.</summary>
    public List<ClassLevel> ClassLevels(string classId)
    {
        var levels = new List<ClassLevel>();
        if (!ClassNodes.TryGetValue(classId, out var node) || node.Str("ProgressionTableUUID") is not { } table) return levels;
        foreach (var p in ClassProgressions(table))
        {
            if (p.Str("IsMulticlass") == "True") continue;
            levels.Add(new ClassLevel
            {
                Level = int.Parse(p.Str("Level")!),
                Passives = (p.Str("PassivesAdded") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                Boosts = p.Str("Boosts") ?? "",
                Selectors = p.Str("Selectors") ?? "",
                PassivesRemoved = p.Str("PassivesRemoved") ?? ""
            });
        }
        return levels;
    }

    public Node? AbilityPreset(string classId) =>
        DefinitionNodes("CharacterCreationPresets/AbilityDistributionPresets.lsx", "AbilityDistributionPreset")
            .LastOrDefault(n => string.Equals(n.Str("ClassUUID"), classId, StringComparison.OrdinalIgnoreCase));
}

public partial class ModBuilder
{
    private static void SetOrRemove(Node node, string id, string value)
    {
        if (value.Length == 0) node.Attributes.Remove(id);
        else Set(node, id, AttributeType.LSString, value);
    }

    /// <summary>
    /// The mod's classes and subclasses: their entries in the class list, and their level tables, which
    /// are returned to be written with the mod's other progressions. A subclass of one of the game's
    /// classes is also added to that class's own list of subclasses, at the level it is chosen.
    /// </summary>
    private List<Node> WriteClasses(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca,
        ResourceConversionParameters conversion, List<string> warnings)
    {
        var progressions = new List<Node>();
        if (project.Classes.Count == 0) return progressions;
        var f = project.Folder;
        var classes = NewResource("ClassDescriptions", out var classRoot, "root");
        var presets = NewResource("AbilityDistributionPresets", out var presetRoot, "root");
        var written = new List<ModClass>();

        foreach (var c in project.Classes)
        {
            if (!_game.ClassNodes.TryGetValue(c.BaseId, out var stock))
            {
                warnings.Add($"Class “{c.DisplayName}”: the game class it copies ({c.BaseName}) was not found, so it was left out.");
                continue;
            }
            ModClass? ownParent = null;
            if (c.Subclass)
            {
                ownParent = project.Classes.FirstOrDefault(p => !p.Subclass && p.Id == c.ParentId);
                if (ownParent == null && !_game.ClassNodes.ContainsKey(c.ParentId))
                {
                    warnings.Add($"Subclass “{c.DisplayName}”: its class ({c.ParentName}) is no longer there, so it was left out.");
                    continue;
                }
            }
            var node = Clone(stock);
            node.Attributes.Remove("_OriginalFileVersion_");
            Set(node, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(c.Id));
            Set(node, "Name", AttributeType.FixedString, c.InternalName);
            Set(node, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = c.NameHandle, Version = 1 });
            Set(node, "Description", AttributeType.TranslatedString, new TranslatedString { Handle = c.DescriptionHandle, Version = 1 });
            Set(node, "ProgressionTableUUID", AttributeType.UUID, NodeExtensions.ParseGuid(c.TableId));
            if (c.Subclass) Set(node, "ParentGuid", AttributeType.UUID, NodeExtensions.ParseGuid(c.ParentId));
            else
            {
                if (c.BaseHp is { } hp) Set(node, "BaseHp", AttributeType.Int, hp);
                if (c.HpPerLevel is { } per) Set(node, "HpPerLevel", AttributeType.Int, per);
                // The suggested ability scores in character creation: the copied class's.
                if (_game.AbilityPreset(c.BaseId) is { } preset)
                {
                    var copy = Clone(preset);
                    copy.Attributes.Remove("_OriginalFileVersion_");
                    Set(copy, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{c.Id}|AbilityPreset")));
                    Set(copy, "ClassUUID", AttributeType.UUID, NodeExtensions.ParseGuid(c.Id));
                    Add(presetRoot, copy);
                }
            }
            Add(classRoot, node);
            loca.Add(new LocalizedText { Key = c.NameHandle, Version = 1, Text = c.DisplayName });
            loca.Add(new LocalizedText { Key = c.DescriptionHandle, Version = 1, Text = c.Description });
            written.Add(c);

            // The level table: the copied one entry by entry, with what each level gives replaced.
            var stockTable = stock.Str("ProgressionTableUUID") is { } t ? _game.ClassProgressions(t) : new List<Node>();
            var model = stockTable.FirstOrDefault(p => p.Str("IsMulticlass") != "True" && GameData.SubclassIds(p).Count == 0) ?? stockTable.FirstOrDefault();
            if (model == null)
            {
                warnings.Add($"Class “{c.DisplayName}”: the game class it copies has no level table, so it gives nothing.");
                continue;
            }
            var levels = c.Levels.GroupBy(l => l.Level).ToDictionary(g => g.Key, g => g.Last());
            var stockLevels = stockTable.Where(p => p.Str("IsMulticlass") != "True").ToDictionary(p => int.Parse(p.Str("Level")!));
            foreach (var level in levels.Keys.Union(stockLevels.Keys).OrderBy(l => l))
            {
                Node entry;
                if (stockLevels.TryGetValue(level, out var stockEntry)) entry = Clone(stockEntry);
                else
                {
                    entry = Shallow(model);
                    foreach (var key in new[] { "Boosts", "PassivesAdded", "PassivesRemoved", "Selectors", "AllowImprovement", "IsMulticlass" }) entry.Attributes.Remove(key);
                    var levelType = entry.Attributes["Level"].Type;
                    entry.Attributes["Level"] = new NodeAttribute(levelType) { Value = NodeAttribute.ParseFromString(level.ToString(), levelType, true) };
                }
                entry.Attributes.Remove("_OriginalFileVersion_");
                Set(entry, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{c.Id}|Level|{level}")));
                Set(entry, "TableUUID", AttributeType.UUID, NodeExtensions.ParseGuid(c.TableId));
                SetText(entry, "Name", c.InternalName);
                var given = levels.GetValueOrDefault(level) ?? new ClassLevel { Level = level };
                SetOrRemove(entry, "Boosts", given.Boosts);
                SetOrRemove(entry, "PassivesAdded", string.Join(";", given.Passives));
                SetOrRemove(entry, "PassivesRemoved", given.PassivesRemoved);
                SetOrRemove(entry, "Selectors", given.Selectors);
                // A class's own subclasses are the mod's: the game's belong to the class that was copied.
                if (entry.Children.Remove("SubClasses"))
                {
                    var own = project.Classes.Where(s => s.Subclass && s.ParentId == c.Id).ToList();
                    if (own.Count == 0)
                        warnings.Add($"Class “{c.DisplayName}” has no subclass of its own, so at level {level} there is none to choose. Add a subclass and set its class to “{c.DisplayName}”.");
                    else
                    {
                        var list = new Node { Name = "SubClasses" };
                        foreach (var s in own)
                        {
                            var sub = new Node { Name = "SubClass" };
                            Set(sub, "Object", AttributeType.UUID, NodeExtensions.ParseGuid(s.Id));
                            Add(list, sub);
                        }
                        Add(entry, list);
                    }
                }
                progressions.Add(entry);
            }
            // Taken as a second class: the copied class's own reduced first level.
            foreach (var multi in stockTable.Where(p => p.Str("IsMulticlass") == "True"))
            {
                var entry = Clone(multi);
                entry.Attributes.Remove("_OriginalFileVersion_");
                Set(entry, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{c.Id}|Multi|{multi.Str("Level")}")));
                Set(entry, "TableUUID", AttributeType.UUID, NodeExtensions.ParseGuid(c.TableId));
                SetText(entry, "Name", c.InternalName);
                entry.Children.Remove("SubClasses");
                progressions.Add(entry);
            }
        }

        // Subclasses of the game's own classes: that class's entry for the level a subclass is chosen at
        // is written again, whole, with the new ones added to its list.
        foreach (var group in written.Where(c => c.Subclass && _game.ClassNodes.ContainsKey(c.ParentId)).GroupBy(c => c.ParentId))
        {
            var parent = _game.ClassNodes[group.Key];
            var table = parent.Str("ProgressionTableUUID") is { } t ? _game.ClassProgressions(t) : new List<Node>();
            var choice = table.FirstOrDefault(p => GameData.SubclassIds(p).Count > 0);
            if (choice == null)
            {
                warnings.Add($"“{group.First().ParentName}” has no level at which a subclass is chosen, so “{string.Join("”, “", group.Select(c => c.DisplayName))}” cannot be picked.");
                continue;
            }
            var entry = Clone(choice);
            entry.Attributes.Remove("_OriginalFileVersion_");
            var list = entry.Kids("SubClasses").First();
            foreach (var c in group)
            {
                var sub = new Node { Name = "SubClass" };
                Set(sub, "Object", AttributeType.UUID, NodeExtensions.ParseGuid(c.Id));
                Add(list, sub);
            }
            progressions.Add(entry);
            warnings.Add($"The mod adds to {group.First().ParentName}'s list of subclasses. Another mod that adds a {group.First().ParentName} subclass replaces that list (or this one replaces theirs) unless a compatibility mod merges them.");
        }

        if (classRoot.Children.Count > 0)
            ResourceUtils.SaveResource(classes, outPath(new[] { "Public", f, "ClassDescriptions", "ClassDescriptions.lsx" }), conversion);
        if (presetRoot.Children.Count > 0)
            ResourceUtils.SaveResource(presets, outPath(new[] { "Public", f, "CharacterCreationPresets", "AbilityDistributionPresets.lsx" }), conversion);
        return progressions;
    }
}
