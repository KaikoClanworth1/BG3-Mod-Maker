using System.Globalization;
using System.Text;
using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

// Dyes. A dye in the game is four things: a set of fifteen colours (cloth, leather and metal, three
// each, and six more), a bottle that names that set, a stats entry for the bottle, and a rule that
// says "this bottle on anything dyeable recolours it with that set".

public class ModDye
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string DisplayName { get; set; } = "New Dye";
    public string Description { get; set; } = "";
    /// <summary>Fixed when first saved, so saves keep working.</summary>
    public string StatName { get; set; } = "";
    /// <summary>Uncommon, Rare or VeryRare: what the game's dyes come in.</summary>
    public string Rarity { get; set; } = "Uncommon";
    /// <summary>The game dye whose bottle it looks like and whose colours it started from.</summary>
    public string BaseStat { get; set; } = "";
    public string BaseName { get; set; } = "";
    public string? BaseIcon { get; set; }
    /// <summary>The fifteen colours by the game's name for each (Cloth_Primary…), as linear red, green, blue.</summary>
    public Dictionary<string, float[]> Colors { get; set; } = new();
    public string PresetId { get; set; } = Guid.NewGuid().ToString();
    public string RootTemplateId { get; set; } = Guid.NewGuid().ToString();
    public string NameHandle { get; set; } = Handles.New();
    public string DescriptionHandle { get; set; } = Handles.New();
    public SpawnOptions Spawn { get; set; } = new();
}

public record GameDye(string Stat, string Name, string? Icon, string Rarity, Dictionary<string, float[]> Colors);

public partial class GameData
{
    private StatFile? _objects;
    private Dictionary<string, Node>? _dyePresets;

    public StatFile ObjectStats
    {
        get
        {
            lock (_lock)
            {
                if (_objects != null) return _objects;
                var stats = new StatFile();
                foreach (var path in ModuleFiles("Public", "Stats/Generated/Data/Object.txt"))
                    stats.Merge(Files.ReadAllText(path), path.Split('/')[1]);
                return _objects = stats;
            }
        }
    }

    /// <summary>The colour sets of the game's dyes, by id.</summary>
    private Dictionary<string, Node> DyePresets
    {
        get
        {
            lock (_lock)
            {
                if (_dyePresets != null) return _dyePresets;
                var map = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in Files.Find(p => p.Contains("/Content/", StringComparison.OrdinalIgnoreCase) &&
                                                     p.Contains("DYE", StringComparison.OrdinalIgnoreCase) &&
                                                     p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    Resource res;
                    try { res = Files.LoadResource(path); }
                    catch { continue; }
                    if (!res.Regions.TryGetValue("MaterialPresetBank", out var region)) continue;
                    foreach (var node in region.Kids("Resource"))
                    {
                        var id = node.Str("ID");
                        if (id != null) map[id] = node;
                    }
                }
                return _dyePresets = map;
            }
        }
    }

    public Node? DyePreset(string? id) => id != null && DyePresets.TryGetValue(id, out var node) ? node : null;

    public static Dictionary<string, float[]> DyeColors(Node preset)
    {
        var colors = new Dictionary<string, float[]>();
        foreach (var v in preset.Kids("Presets").SelectMany(p => p.Kids("Vector3Parameters")))
        {
            var name = v.Str("Parameter");
            if (name != null && v.Attributes.TryGetValue("Value", out var value) && value.Value is float[] { Length: 3 } rgb)
                colors[name] = rgb.ToArray();
        }
        return colors;
    }

    /// <summary>The game's dyes: bottle, name and colours.</summary>
    public List<GameDye> GameDyes(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var stats = ObjectStats;
        var result = new List<GameDye>();
        foreach (var e in stats.Ordered)
        {
            if (e.Name.StartsWith('_') || !(stats.Resolve(e, "ObjectCategory") ?? "").StartsWith("Dye", StringComparison.Ordinal)) continue;
            var templateId = stats.Resolve(e, "RootTemplate");
            if (templateId == null || !Templates.TryGetValue(templateId, out var t)) continue;
            var preset = DyePreset(TemplateValue(templateId, "ColorPreset"));
            if (preset == null) continue;
            var handle = t.Str("DisplayName");
            var name = handle != null && Loca.TryGetValue(handle, out var text) ? StripTags(text) : e.Name;
            if (!words.All(w => (e.Name + " " + name).Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(new GameDye(e.Name, name, TemplateValue(templateId, "Icon"), stats.Resolve(e, "Rarity") ?? "Uncommon", DyeColors(preset)));
        }
        return result.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

public partial class ModBuilder
{
    /// <summary>Returns the dyes as items the spawn options can place.</summary>
    private List<ModItem> WriteDyes(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca,
        ResourceConversionParameters conversion, Node templatesRoot, List<string> warnings)
    {
        var placed = new List<ModItem>();
        if (project.Dyes.Count == 0) return placed;
        var f = project.Folder;
        var stats = _game.ObjectStats;
        var presets = NewResource("MaterialPresetBank", out var presetRoot);
        var objects = new StringBuilder();
        var combos = new StringBuilder();
        foreach (var dye in project.Dyes)
        {
            var templateId = stats.Entries.TryGetValue(dye.BaseStat, out var baseStat) ? stats.Resolve(baseStat, "RootTemplate") : null;
            var stockPreset = _game.DyePreset(_game.TemplateValue(templateId, "ColorPreset"));
            if (dye.StatName.Length == 0 || templateId == null || stockPreset == null || !_game.Templates.TryGetValue(templateId, out var stockTemplate))
            {
                warnings.Add($"Dye “{dye.DisplayName}”: pick the game dye it starts from; it was left out.");
                continue;
            }
            // The colour set: the game dye's, entry by entry, with the colours replaced.
            var preset = Clone(stockPreset);
            preset.Attributes.Remove("_OriginalFileVersion_");
            SetText(preset, "ID", dye.PresetId);
            SetText(preset, "Name", dye.StatName + "_Colors");
            foreach (var v in preset.Kids("Presets").SelectMany(p => p.Kids("Vector3Parameters")))
            {
                if (v.Str("Parameter") is { } name && dye.Colors.TryGetValue(name, out var rgb) && rgb.Length == 3 &&
                    v.Attributes.TryGetValue("Value", out var old))
                    v.Attributes["Value"] = new NodeAttribute(old.Type) { Value = rgb.Select(c => Math.Clamp(c, 0f, 1f)).ToArray() };
            }
            Add(presetRoot, preset);

            var template = Clone(stockTemplate);
            template.Attributes.Remove("_OriginalFileVersion_");
            SetText(template, "MapKey", dye.RootTemplateId);
            SetText(template, "Name", dye.StatName);
            SetText(template, "Stats", dye.StatName);
            SetText(template, "ColorPreset", dye.PresetId);
            Set(template, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = dye.NameHandle, Version = 1 });
            Set(template, "Description", AttributeType.TranslatedString, new TranslatedString { Handle = dye.DescriptionHandle, Version = 1 });
            Add(templatesRoot, template);

            objects.AppendLine($"new entry \"{dye.StatName}\"");
            objects.AppendLine("type \"Object\"");
            objects.AppendLine($"using \"{dye.Rarity switch { "VeryRare" => "_Dye_VeryRare", "Rare" => "_Dye_Rare", _ => "_Dyes" }}\"");
            objects.AppendLine($"data \"RootTemplate\" \"{dye.RootTemplateId}\"");
            objects.AppendLine("data \"Priority\" \"1\"");
            objects.AppendLine();

            // The rule the game's own dyes have: the bottle, used up, on anything dyeable.
            combos.AppendLine($"new ItemCombination \"{dye.StatName}\"");
            combos.AppendLine("data \"Type 1\" \"Object\"");
            combos.AppendLine($"data \"Object 1\" \"{dye.StatName}\"");
            combos.AppendLine("data \"Transform 1\" \"Consume\"");
            combos.AppendLine("data \"Type 2\" \"Category\"");
            combos.AppendLine("data \"Object 2\" \"DyableArmor\"");
            combos.AppendLine("data \"Transform 2\" \"Dye\"");
            combos.AppendLine($"data \"DyeColorPresetResource\" \"{dye.PresetId}\"");
            combos.AppendLine();
            combos.AppendLine($"new ItemCombinationResult \"{dye.StatName}_1\"");
            combos.AppendLine("data \"ResultAmount 1\" \"1\"");
            combos.AppendLine();

            loca.Add(new LocalizedText { Key = dye.NameHandle, Version = 1, Text = dye.DisplayName });
            loca.Add(new LocalizedText { Key = dye.DescriptionHandle, Version = 1, Text = dye.Description });
            placed.Add(new ModItem { DisplayName = dye.DisplayName, StatName = dye.StatName, RootTemplateId = dye.RootTemplateId, Spawn = dye.Spawn });
        }
        if (objects.Length == 0) return placed;
        ResourceUtils.SaveResource(presets, outPath(new[] { "Public", f, "Content", "Assets", "Characters", $"[PAK]_{f}_Dyes", "_merged.lsf" }), conversion);
        WriteText(outPath(new[] { "Public", f, "Stats", "Generated", "Data", "Object.txt" }), objects.ToString());
        WriteText(outPath(new[] { "Public", f, "Stats", "Generated", "ItemCombos.txt" }), combos.ToString());
        var undyeable = project.Items.Where(i => i.Kind is not (ItemKind.Hair or ItemKind.Body or ItemKind.Prop) && i.StockItem == null &&
                                                 !i.MaterialOptions.Values.Any(o => GameTextures.IsDyeArea(o.Dye))).Select(i => i.DisplayName).ToList();
        if (undyeable.Count > 0)
            warnings.Add($"No dye changes {string.Join(", ", undyeable.Select(n => $"“{n}”"))}: none of its materials is a dye area (set one under Preview, Materials).");
        return placed;
    }
}
