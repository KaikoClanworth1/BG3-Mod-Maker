using System.Globalization;
using System.Text;
using LSLib.LS;

namespace ModMaker;

// The stats of an adopted mod as real entries of its project: its passives become traits, its spells
// and actions become spells, and its equipment becomes items. Each remembers what it was when it was
// read; building writes only what was changed since, into the mod's own stats and text files.

/// <summary>What ties an entry of the project to an entry of the mod it came with.</summary>
public class ImportedRef
{
    /// <summary>The entry's name in the mod's stats.</summary>
    public string Stat { get; set; } = "";
    /// <summary>The stats fields the screen can change, as they were when the mod was read.</summary>
    public Dictionary<string, string> Original { get; set; } = new();
    /// <summary>The mod's texts for its name and description, when it has its own.</summary>
    public string? NameHandle { get; set; }
    public string? DescriptionHandle { get; set; }
    public string OriginalName { get; set; } = "";
    public string OriginalDescription { get; set; } = "";
}

public static class ImportedFields
{
    public static Dictionary<string, string> Of(ModTrait t) => new()
    {
        ["Icon"] = t.Icon,
        ["Boosts"] = t.Boosts
    };

    public static Dictionary<string, string> Of(ModGear g)
    {
        var fields = new Dictionary<string, string>
        {
            ["Rarity"] = g.Rarity,
            ["ValueOverride"] = g.Price is > 0 ? g.Price.Value.ToString(CultureInfo.InvariantCulture) : "",
            ["Boosts"] = g.Boosts,
            ["PassivesOnEquip"] = string.Join(";", g.Passives)
        };
        if (g.Kind == "weapon")
        {
            fields["Damage"] = g.Damage;
            fields["Damage Type"] = g.DamageType;
        }
        else fields["ArmorClass"] = g.ArmorClass?.ToString(CultureInfo.InvariantCulture) ?? "";
        return fields;
    }

    public static readonly string[] SpellKeys = { "Cooldown", "UseCosts", "SpellSuccess", "SpellFail", "SpellProperties", "TooltipDamageList", "DamageType", "TargetRadius" };

    /// <summary>What the spell's fields come to once the choices on the spell screen are applied to what it was.</summary>
    public static Dictionary<string, string> Of(ModSpell s, ImportedRef imported)
    {
        var fields = SpellKeys.ToDictionary(k => k, k => imported.Original.GetValueOrDefault(k, ""));
        if (s.Cooldown != "keep") fields["Cooldown"] = s.Cooldown == "none" ? "" : s.Cooldown;
        if (s.Cost != "keep" || s.NoSpellSlot)
        {
            var costs = fields["UseCosts"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (s.NoSpellSlot) costs.RemoveAll(c => c.StartsWith("SpellSlot", StringComparison.OrdinalIgnoreCase));
            if (s.Cost != "keep")
            {
                costs.RemoveAll(c => c.StartsWith("ActionPoint", StringComparison.Ordinal) || c.StartsWith("BonusActionPoint", StringComparison.Ordinal));
                if (s.Cost == "action") costs.Insert(0, "ActionPoint:1");
                if (s.Cost == "bonus") costs.Insert(0, "BonusActionPoint:1");
            }
            fields["UseCosts"] = string.Join(";", costs);
        }
        if (s.Damage.Length > 0 || s.DamageType.Length > 0)
        {
            foreach (var key in new[] { "SpellSuccess", "SpellFail", "SpellProperties", "TooltipDamageList" })
                if (fields[key].Contains("DealDamage(")) fields[key] = StatText.ReplaceDamage(fields[key], s.Damage, s.DamageType);
            if (s.DamageType.Length > 0 && fields["DamageType"].Length > 0) fields["DamageType"] = s.DamageType;
        }
        if (s.Range is > 0) fields["TargetRadius"] = s.Range.Value.ToString(CultureInfo.InvariantCulture);
        return fields;
    }
}

public partial class InstalledMods
{
    private static readonly string[] GearKinds = { "ring", "amulet", "shield", "armor", "helmet", "gloves", "boots", "cloak", "clothes", "shoes", "instrument" };

    /// <summary>Read the mod's passives, spells and equipment into the project. What the project already has is left alone.</summary>
    private void ReadStats(string pak, ModProject project)
    {
        var texts = TextIndex(pak);
        var mod = new StatFile();
        foreach (var file in StatFiles(pak)) mod.Merge(File.ReadAllText(file).TrimStart('﻿'), "");

        // A value of the entry itself, or of what it is based on: in the mod first, then in the game.
        string Value(StatEntry entry, string key, StatFile? game)
        {
            var seen = 0;
            for (var e = entry; e != null && seen++ < 32;)
            {
                if (e.Get(key) is { } own) return own;
                if (e.Using == null) break;
                if (mod.Entries.TryGetValue(e.Using, out var next)) { e = next; continue; }
                return game != null && game.Entries.TryGetValue(e.Using, out var stock) ? game.Resolve(stock, key) ?? "" : "";
            }
            return "";
        }
        (string? Handle, string Text) TextOf(string value)
        {
            var handle = HandleOf(value);
            if (handle.Length == 0) return (null, "");
            if (texts.TryGetValue(handle, out var hit)) return (handle, hit.Text);
            return (null, _game.Loca.TryGetValue(handle, out var stock) ? stock : "");
        }

        // The mod's own item templates: an item's name, description and icon are on its template.
        var templates = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(FilesDir(pak), "*", SearchOption.AllDirectories)
                     .Where(f => IsDefinitionFile(f) && f.Replace('\\', '/').Contains("/RootTemplates/", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                foreach (var node in LoadDefinition(file).Regions.Values.SelectMany(r => r.Descendants("GameObjects")))
                    if (node.Str("MapKey") is { Length: > 0 } key) templates[key] = node;
            }
            catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {file}: {e.Message}"); }
        }

        foreach (var e in mod.Ordered)
        {
            if (e.Name.StartsWith('_')) continue; // a base other entries build on, not something a player meets
            if (e.Type == "PassiveData" && project.Traits.All(t => t.StatName != e.Name))
            {
                var name = TextOf(e.Get("DisplayName") ?? "");
                var description = TextOf(e.Get("Description") ?? "");
                var trait = new ModTrait
                {
                    DisplayName = name.Text.Length > 0 ? name.Text : e.Name,
                    Description = description.Text,
                    StatName = e.Name,
                    Icon = e.Get("Icon") ?? "",
                    Boosts = e.Get("Boosts") ?? ""
                };
                trait.Imported = new ImportedRef
                {
                    Stat = e.Name, Original = ImportedFields.Of(trait), NameHandle = name.Handle, DescriptionHandle = description.Handle,
                    OriginalName = trait.DisplayName, OriginalDescription = trait.Description
                };
                project.Traits.Add(trait);
            }
            else if (e.Type == "SpellData" && project.Spells.All(s => s.StatName != e.Name))
            {
                var name = TextOf(Value(e, "DisplayName", _game.SpellStats));
                var description = TextOf(Value(e, "Description", _game.SpellStats));
                var spell = new ModSpell
                {
                    DisplayName = name.Text.Length > 0 ? name.Text : e.Name,
                    Description = description.Text,
                    StatName = e.Name,
                    BaseSpell = e.Using ?? e.Name,
                    BaseName = e.Using != null ? e.Using : "its own definition",
                    BaseIcon = Value(e, "Icon", _game.SpellStats) is { Length: > 0 } icon ? icon : null
                };
                var imported = new ImportedRef
                {
                    Stat = e.Name, NameHandle = name.Handle, DescriptionHandle = description.Handle,
                    OriginalName = spell.DisplayName, OriginalDescription = spell.Description
                };
                foreach (var key in ImportedFields.SpellKeys) imported.Original[key] = Value(e, key, _game.SpellStats);
                spell.Imported = imported;
                project.Spells.Add(spell);
            }
            else if ((e.Type == "Armor" || e.Type == "Weapon") && project.Gear.All(g => g.StatName != e.Name))
            {
                var game = e.Type == "Weapon" ? _game.WeaponStats : _game.ArmorStats;
                var kind = e.Type == "Weapon" ? "weapon" : GearKinds.FirstOrDefault(k => GameData.GearSlot(k) == Value(e, "Slot", game));
                if (kind == null) continue; // a slot the item screen has no kind for (underwear…): it stays in Contents
                var templateId = Value(e, "RootTemplate", game);
                var template = templates.GetValueOrDefault(templateId) ?? _game.Templates.GetValueOrDefault(templateId);
                var name = TextOf(template?.Str("DisplayName") ?? "");
                var description = TextOf(template?.Str("Description") ?? "");
                var gear = new ModGear
                {
                    Kind = kind,
                    DisplayName = name.Text.Length > 0 ? name.Text : e.Name,
                    Description = description.Text,
                    StatName = e.Name,
                    Rarity = Value(e, "Rarity", game) is { Length: > 0 } rarity ? rarity : "Common",
                    Price = int.TryParse(e.Get("ValueOverride"), out var price) && price > 0 ? price : null,
                    BaseStat = e.Using ?? "",
                    BaseName = "the mod's own item",
                    BaseIcon = template?.Str("Icon"),
                    KeepBasePowers = true,
                    Boosts = e.Get("Boosts") ?? "",
                    Passives = (e.Get("PassivesOnEquip") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                    Damage = e.Get("Damage") ?? "",
                    DamageType = e.Get("Damage Type") ?? "",
                    ArmorClass = int.TryParse(e.Get("ArmorClass"), out var ac) ? ac : null,
                    Spawn = new SpawnOptions { TutorialChest = false, DebugSpell = false }
                };
                if (templateId.Length > 0) gear.RootTemplateId = templateId;
                gear.Imported = new ImportedRef
                {
                    Stat = e.Name, Original = ImportedFields.Of(gear), NameHandle = name.Handle, DescriptionHandle = description.Handle,
                    OriginalName = gear.DisplayName, OriginalDescription = gear.Description
                };
                project.Gear.Add(gear);
            }
        }
    }
}

public partial class ModBuilder
{
    /// <summary>
    /// The entries that came with an adopted mod: what was changed on their screens goes into the mod's
    /// own stats entry and texts, in the build's copy. Only what differs from when the mod was read is written.
    /// </summary>
    private void ApplyImportedStats(ModProject project, string buildDir, List<string> warnings)
    {
        var changes = new List<(string Label, ImportedRef Ref, Dictionary<string, string> Fields, string Name, string Description)>();
        foreach (var t in project.Traits.Where(t => t.Imported != null))
            changes.Add(($"Trait “{t.DisplayName}”", t.Imported!, ImportedFields.Of(t), t.DisplayName, t.Description));
        foreach (var s in project.Spells.Where(s => s.Imported != null))
            changes.Add(($"Spell “{s.DisplayName}”", s.Imported!, ImportedFields.Of(s, s.Imported!), s.DisplayName, s.Description));
        foreach (var g in project.Gear.Where(g => g.Imported != null))
            changes.Add(($"“{g.DisplayName}”", g.Imported!, ImportedFields.Of(g), g.DisplayName, g.Description));
        if (changes.Count == 0) return;

        var statFiles = Directory.EnumerateFiles(buildDir, "*.txt", SearchOption.AllDirectories)
            .Where(f => f.Replace('\\', '/').Contains("/Stats/Generated/Data/", StringComparison.OrdinalIgnoreCase)).ToList();
        var contents = statFiles.ToDictionary(f => f, f => File.ReadAllText(f).TrimStart('﻿'));
        var dirty = new HashSet<string>();

        foreach (var (label, imported, fields, name, description) in changes)
        {
            var changed = fields.Where(f => f.Value != imported.Original.GetValueOrDefault(f.Key, "")).ToDictionary(f => f.Key, f => f.Value);
            if (changed.Count > 0)
            {
                var marker = "new entry \"" + imported.Stat + "\"";
                var file = statFiles.FirstOrDefault(f => contents[f].Contains(marker));
                if (file == null)
                    warnings.Add($"{label} is no longer in the mod's own stats, so the changes made to it here were left out.");
                else if (changed.Any(c => c.Value.Contains('"') || c.Value.Contains('\n')))
                    warnings.Add($"{label}: a value holds a quote or a line break, which stats cannot; its changes were left out.");
                else
                {
                    contents[file] = InstalledMods.ChangeStatEntry(contents[file], imported.Stat, changed);
                    dirty.Add(file);
                }
            }
            foreach (var (handle, text, original, what) in new[]
                     {
                         (imported.NameHandle, name, imported.OriginalName, "name"),
                         (imported.DescriptionHandle, description, imported.OriginalDescription, "description")
                     })
            {
                if (text == original) continue;
                if (!SetAdoptedText(buildDir, handle, text))
                    warnings.Add($"{label}: its {what} is one of the game's own texts (or the mod gives it none), so the new {what} was left out.");
            }
        }
        foreach (var file in dirty) File.WriteAllText(file, contents[file], new UTF8Encoding(false));
    }
}
