using System.Text;
using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

// Things a mod can add that need no model of their own: gear that looks like one of the game's items,
// feats, and spells made from one of the game's spells.

/// <summary>
/// A new item that looks like one of the game's own (a ring, an amulet, a weapon, a shield, a piece of
/// armour…) with a name, a description and powers of its own.
/// </summary>
public class ModGear
{
    /// <summary>Set when it came with an adopted mod: it is changed in that mod's own files, not written anew.</summary>
    public ImportedRef? Imported { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString();
    /// <summary>ring, amulet, weapon, shield, armor, helmet, gloves, boots, cloak, clothes, shoes.</summary>
    public string Kind { get; set; } = "ring";
    public string DisplayName { get; set; } = "New Item";
    public string Description { get; set; } = "";
    /// <summary>Fixed when first saved, so saves keep working.</summary>
    public string StatName { get; set; } = "";
    public string Rarity { get; set; } = "Uncommon";
    public int? Price { get; set; }
    /// <summary>The game item it is a copy of (its stats name) and that item's shown name.</summary>
    public string BaseStat { get; set; } = "";
    public string BaseName { get; set; } = "";
    public string? BaseIcon { get; set; }
    /// <summary>Keep what the game item does and add to it; otherwise only the powers given here.</summary>
    public bool KeepBasePowers { get; set; }
    public string Boosts { get; set; } = "";
    public List<string> Passives { get; set; } = new();
    /// <summary>Weapons: damage dice ("1d8") and type; empty keeps the game item's.</summary>
    public string Damage { get; set; } = "";
    public string DamageType { get; set; } = "";
    /// <summary>Weapons: +1, +2, +3 (0 = none).</summary>
    public int Enchantment { get; set; }
    /// <summary>Armour and shields: armour class; null keeps the game item's.</summary>
    public int? ArmorClass { get; set; }
    /// <summary>Item of kind Prop holding a model of its own (weapons, shields, instruments), when it has one.</summary>
    public string? ModelItemId { get; set; }
    public string RootTemplateId { get; set; } = Guid.NewGuid().ToString();
    public string NameHandle { get; set; } = Handles.New();
    public string DescriptionHandle { get; set; } = Handles.New();
    public SpawnOptions Spawn { get; set; } = new();
}

/// <summary>A feat: picked at the levels the game offers one. It gives passives and effects.</summary>
public class ModFeat
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string DisplayName { get; set; } = "New Feat";
    public string Description { get; set; } = "";
    public string StatName { get; set; } = "";
    public string Boosts { get; set; } = "";
    public List<string> Passives { get; set; } = new();
    public bool Repeatable { get; set; }
    public string DescriptionId { get; set; } = Guid.NewGuid().ToString();
    public string NameHandle { get; set; } = Handles.New();
    public string DescriptionHandle { get; set; } = Handles.New();
}

/// <summary>A spell made from one of the game's: the same look, sound and behaviour, with changes.</summary>
public class ModSpell
{
    /// <summary>Set when it came with an adopted mod: it is changed in that mod's own files, not written anew.</summary>
    public ImportedRef? Imported { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string DisplayName { get; set; } = "New Spell";
    public string Description { get; set; } = "";
    public string StatName { get; set; } = "";
    public string BaseSpell { get; set; } = "";
    public string BaseName { get; set; } = "";
    public string? BaseIcon { get; set; }
    /// <summary>"keep", "none", "OncePerTurn", "OncePerCombat", "OncePerShortRest", "OncePerRest".</summary>
    public string Cooldown { get; set; } = "keep";
    /// <summary>"keep", "action", "bonus", "free".</summary>
    public string Cost { get; set; } = "keep";
    /// <summary>Cast without spending a spell slot.</summary>
    public bool NoSpellSlot { get; set; }
    /// <summary>Damage dice ("2d6") and type; empty keeps the game spell's.</summary>
    public string Damage { get; set; } = "";
    public string DamageType { get; set; } = "";
    /// <summary>Range in metres; null keeps the game spell's.</summary>
    public float? Range { get; set; }
    public string NameHandle { get; set; } = Handles.New();
    public string DescriptionHandle { get; set; } = Handles.New();
}

public record GearBase(string Stat, string Name, string Rarity, string? Icon, string Damage, string DamageType, string ArmorClass, string Powers);

public record SpellBase(string Stat, string Name, string Description, string Type, string Level, string? Icon, string Damage, string Cooldown, string Cost, string Range, bool Container);

public static class StatText
{
    /// <summary>Text that ends up inside a quoted stats value: no quotes or line breaks.</summary>
    public static string Clean(string? s) => (s ?? "").Replace("\"", "").Replace("\r", " ").Replace("\n", " ").Trim();

    public static string List(string? s) =>
        string.Join(";", Clean(s).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public static List<string> Names(IEnumerable<string>? names) =>
        (names ?? Enumerable.Empty<string>()).Select(Clean).Where(n => n.Length > 0 && n.All(c => char.IsLetterOrDigit(c) || c == '_')).Distinct().ToList();

    public static bool IsDice(string s) => System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d{1,2}d\d{1,2}([+-]\d{1,2})?$|^\d{1,3}$");

    /// <summary>
    /// Every DealDamage(amount,Type…) in a stats value with the amount and/or the type replaced.
    /// The amount can hold brackets of its own (LevelMapValue(D10Cantrip)), so it is read bracket by bracket.
    /// </summary>
    public static string ReplaceDamage(string value, string dice, string type)
    {
        var sb = new StringBuilder();
        var i = 0;
        const string call = "DealDamage(";
        while (true)
        {
            var at = value.IndexOf(call, i, StringComparison.Ordinal);
            if (at < 0) break;
            var start = at + call.Length;
            var args = new List<(int From, int To)>();
            var depth = 0;
            var from = start;
            var end = -1;
            for (var k = start; k < value.Length; k++)
            {
                var c = value[k];
                if (c == '(') depth++;
                else if (c == ')' && depth > 0) depth--;
                else if (c == ')') { args.Add((from, k)); end = k; break; }
                else if (c == ',' && depth == 0) { args.Add((from, k)); from = k + 1; }
            }
            if (end < 0 || args.Count < 2) break;
            sb.Append(value, i, start - i);
            sb.Append(dice.Length > 0 ? dice : value[args[0].From..args[0].To]);
            sb.Append(',');
            sb.Append(type.Length > 0 ? type : value[args[1].From..args[1].To]);
            i = args[1].To;
        }
        sb.Append(value, i, value.Length - i);
        return sb.ToString();
    }
}

public partial class GameData
{
    private StatFile? _weapons;
    private StatFile? _spells;
    private static readonly string[] SpellFiles = { "Projectile", "ProjectileStrike", "Rush", "Shout", "Target", "Teleportation", "Throw", "Wall", "Zone" };

    public StatFile WeaponStats
    {
        get
        {
            lock (_lock)
            {
                if (_weapons != null) return _weapons;
                var stats = new StatFile();
                foreach (var path in ModuleFiles("Public", "Stats/Generated/Data/Weapon.txt"))
                    stats.Merge(Files.ReadAllText(path), path.Split('/')[1]);
                return _weapons = stats;
            }
        }
    }

    public StatFile SpellStats
    {
        get
        {
            lock (_lock)
            {
                if (_spells != null) return _spells;
                var stats = new StatFile();
                foreach (var file in SpellFiles)
                    foreach (var path in ModuleFiles("Public", $"Stats/Generated/Data/Spell_{file}.txt"))
                        stats.Merge(Files.ReadAllText(path), path.Split('/')[1]);
                return _spells = stats;
            }
        }
    }

    /// <summary>The slot in the game's armour stats a kind of gear goes in; null for weapons.</summary>
    public static string? GearSlot(string kind) => kind switch
    {
        "ring" => "Ring",
        "amulet" => "Amulet",
        "shield" => "Melee Offhand Weapon",
        "armor" => "Breast",
        "helmet" => "Helmet",
        "gloves" => "Gloves",
        "boots" => "Boots",
        "cloak" => "Cloak",
        "clothes" => "VanityBody",
        "shoes" => "VanityBoots",
        "instrument" => "MusicalInstrument",
        _ => null
    };

    public static bool IsGearKind(string kind) => kind == "weapon" || GearSlot(kind) != null;

    public StatFile GearStats(string kind) => kind == "weapon" ? WeaponStats : ArmorStats;

    /// <summary>Game items a new piece of gear of this kind can be a copy of.</summary>
    public List<GearBase> FindGear(string kind, string query, int limit = 200)
    {
        var slot = GearSlot(kind);
        var stats = GearStats(kind);
        var templates = Templates;
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = new List<GearBase>();
        foreach (var e in stats.Ordered)
        {
            if (e.Name.StartsWith('_')) continue;
            if (slot != null && stats.Resolve(e, "Slot") != slot) continue;
            var templateId = stats.Resolve(e, "RootTemplate");
            if (templateId == null || !templates.TryGetValue(templateId, out var t)) continue;
            var name = "";
            var handle = t.Str("DisplayName");
            if (handle != null && Loca.TryGetValue(handle, out var text)) name = StripTags(text);
            if (name.Length == 0) continue; // not something a player ever sees
            var haystack = e.Name + " " + name;
            if (!words.All(w => haystack.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            var powers = string.Join(";", new[] { "Boosts", "DefaultBoosts", "PassivesOnEquip", "PassivesMainHand" }
                .Select(k => stats.Resolve(e, k) ?? "").Where(v => v.Length > 0));
            result.Add(new GearBase(e.Name, name, stats.Resolve(e, "Rarity") ?? "Common", t.Str("Icon"),
                stats.Resolve(e, "Damage") ?? "", stats.Resolve(e, "Damage Type") ?? "", stats.Resolve(e, "ArmorClass") ?? "", powers));
            if (result.Count >= limit) break;
        }
        return result;
    }

    private SpellBase DescribeSpell(StatFile stats, StatEntry e, string display) => new(
        e.Name, display, StatText(stats, e, "Description"), stats.Resolve(e, "SpellType") ?? "", stats.Resolve(e, "Level") ?? "",
        stats.Resolve(e, "Icon"), stats.Resolve(e, "TooltipDamageList") ?? "", stats.Resolve(e, "Cooldown") ?? "",
        stats.Resolve(e, "UseCosts") ?? "", stats.Resolve(e, "TargetRadius") ?? "",
        !string.IsNullOrEmpty(stats.Resolve(e, "ContainerSpells")));

    /// <summary>Game spells (and weapon actions, class actions…) whose name contains every word of the query.</summary>
    public List<SpellBase> FindSpells(string query, int limit = 80)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var stats = SpellStats;
        var result = new List<SpellBase>();
        foreach (var e in stats.Ordered.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var display = StatText(stats, e, "DisplayName");
            if (display.Length == 0) continue;
            var haystack = e.Name + " " + display;
            if (!words.All(w => haystack.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(DescribeSpell(stats, e, display));
            if (result.Count >= limit) break;
        }
        // The plain spell before its monster and item versions: shortest internal name first among equals.
        return result.OrderBy(s => !s.Name.Equals(query.Trim(), StringComparison.OrdinalIgnoreCase)).ThenBy(s => s.Stat.Length).ToList();
    }
}

public partial class ModBuilder
{
    private static string PowerLines(string boosts, IEnumerable<string> passives, bool clear)
    {
        var sb = new StringBuilder();
        var p = string.Join(";", passives);
        if (boosts.Length > 0 || clear) sb.AppendLine($"data \"Boosts\" \"{boosts}\"");
        if (p.Length > 0 || clear) sb.AppendLine($"data \"PassivesOnEquip\" \"{p}\"");
        return sb.ToString();
    }

    /// <summary>Gear, feats and spells. Returns the gear as items the spawn options can place.</summary>
    private List<ModItem> WriteExtras(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca,
        ResourceConversionParameters conversion, Node templatesRoot, StringBuilder armor, List<string> warnings)
    {
        var f = project.Folder;
        var placed = new List<ModItem>();
        var weapons = new StringBuilder();

        foreach (var gear in project.Gear)
        {
            if (gear.Imported != null)
            {
                // It is the mod's own item: nothing is written anew, but it can still be placed.
                placed.Add(new ModItem { DisplayName = gear.DisplayName, StatName = gear.StatName, RootTemplateId = gear.RootTemplateId, Spawn = gear.Spawn });
                continue;
            }
            var stats = _game.GearStats(gear.Kind);
            if (gear.StatName.Length == 0 || !stats.Entries.TryGetValue(gear.BaseStat, out var baseStat))
            {
                warnings.Add($"“{gear.DisplayName}”: pick the game item it should look like; it was left out.");
                continue;
            }
            var baseTemplate = stats.Resolve(baseStat, "RootTemplate");
            if (baseTemplate == null || !_game.Templates.TryGetValue(baseTemplate, out var stockTemplate))
            {
                warnings.Add($"“{gear.DisplayName}”: the game item it copies ({gear.BaseName}) is no longer in the game data; it was left out.");
                continue;
            }
            var template = Clone(stockTemplate);
            Set(template, "MapKey", AttributeType.FixedString, gear.RootTemplateId);
            Set(template, "Name", AttributeType.LSString, gear.StatName);
            Set(template, "Stats", AttributeType.FixedString, gear.StatName);
            Set(template, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = gear.NameHandle, Version = 1 });
            Set(template, "Description", AttributeType.TranslatedString, new TranslatedString { Handle = gear.DescriptionHandle, Version = 1 });
            template.Attributes.Remove("_OriginalFileVersion_");
            // A model of its own replaces what is drawn; everything else stays the game item's.
            var model = gear.ModelItemId == null ? null : project.Items.FirstOrDefault(i => i.Id == gear.ModelItemId);
            if (model != null && model.Fits.TryGetValue(BlenderBridge.PropKey, out var modelFit) &&
                File.Exists(_bridge.FitGr2(project, model, BlenderBridge.PropKey)))
                Set(template, "VisualTemplate", AttributeType.FixedString, modelFit.VisualResourceId);
            else if (model != null)
                warnings.Add($"“{gear.DisplayName}”: its own model has not been sent from Blender yet, so it looks like {gear.BaseName}.");
            Add(templatesRoot, template);

            var weapon = gear.Kind == "weapon";
            var sb = weapon ? weapons : armor;
            sb.AppendLine($"new entry \"{gear.StatName}\"");
            sb.AppendLine(weapon ? "type \"Weapon\"" : "type \"Armor\"");
            sb.AppendLine($"using \"{baseStat.Name}\"");
            sb.AppendLine($"data \"RootTemplate\" \"{gear.RootTemplateId}\"");
            sb.AppendLine($"data \"Rarity\" \"{gear.Rarity}\"");
            if (gear.Price is > 0) sb.AppendLine($"data \"ValueOverride\" \"{gear.Price}\"");
            // Without "keep", nothing of the copied item's own powers stays.
            var clear = !gear.KeepBasePowers;
            var boosts = gear.Boosts;
            if (gear.KeepBasePowers)
            {
                var own = stats.Resolve(baseStat, "Boosts") ?? "";
                boosts = string.Join(";", new[] { own.Trim(';'), boosts }.Where(x => x.Length > 0));
            }
            var passives = gear.Passives.ToList();
            if (gear.KeepBasePowers)
                passives = (stats.Resolve(baseStat, "PassivesOnEquip") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Concat(passives).Distinct().ToList();
            sb.Append(PowerLines(boosts, passives, clear));
            if (weapon)
            {
                if (gear.Damage.Length > 0) sb.AppendLine($"data \"Damage\" \"{gear.Damage}\"");
                if (gear.DamageType.Length > 0) sb.AppendLine($"data \"Damage Type\" \"{gear.DamageType}\"");
                if (clear)
                {
                    sb.AppendLine("data \"PassivesMainHand\" \"\"");
                    sb.AppendLine("data \"PassivesOffHand\" \"\"");
                }
                if (gear.Enchantment > 0)
                {
                    // The way the game's own +1 weapons are written (WPN_Longsword_1).
                    sb.AppendLine($"data \"DefaultBoosts\" \"WeaponEnchantment({gear.Enchantment});WeaponProperty(Magical)\"");
                    var properties = (stats.Resolve(baseStat, "Weapon Properties") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
                    if (!properties.Contains("Magical")) properties.Add("Magical");
                    sb.AppendLine($"data \"Weapon Properties\" \"{string.Join(";", properties)}\"");
                }
                else if (clear) sb.AppendLine("data \"DefaultBoosts\" \"\"");
            }
            else if (gear.ArmorClass is { } ac) sb.AppendLine($"data \"ArmorClass\" \"{ac}\"");
            sb.AppendLine();

            loca.Add(new LocalizedText { Key = gear.NameHandle, Version = 1, Text = gear.DisplayName });
            loca.Add(new LocalizedText { Key = gear.DescriptionHandle, Version = 1, Text = gear.Description });
            placed.Add(new ModItem { DisplayName = gear.DisplayName, StatName = gear.StatName, RootTemplateId = gear.RootTemplateId, Spawn = gear.Spawn });
        }
        if (weapons.Length > 0) WriteText(outPath(new[] { "Public", f, "Stats", "Generated", "Data", "Weapon.txt" }), weapons.ToString());

        WriteFeats(project, outPath, loca, conversion);
        WriteSpells(project, outPath, loca, warnings);
        return placed;
    }

    /// <summary>
    /// Feats the way the game lists its own: an entry naming the passives it gives, and a description
    /// entry with the text. A feat's own effects go on a passive made for it.
    /// </summary>
    private static void WriteFeats(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca, ResourceConversionParameters conversion)
    {
        var ready = project.Feats.Where(x => x.StatName.Length > 0).ToList();
        if (ready.Count == 0) return;
        var f = project.Folder;
        var feats = NewResource("Feats", out var featRoot, "root");
        var descriptions = NewResource("FeatDescriptions", out var descriptionRoot, "root");
        var passiveText = new StringBuilder();
        foreach (var feat in ready)
        {
            var passives = feat.Passives.ToList();
            if (feat.Boosts.Length > 0)
            {
                passiveText.AppendLine($"new entry \"{feat.StatName}\"");
                passiveText.AppendLine("type \"PassiveData\"");
                passiveText.AppendLine($"data \"DisplayName\" \"{feat.NameHandle};1\"");
                passiveText.AppendLine($"data \"Description\" \"{feat.DescriptionHandle};1\"");
                passiveText.AppendLine("data \"Icon\" \"PassiveFeature_Generic_Tactical\"");
                passiveText.AppendLine("data \"Properties\" \"Highlighted\"");
                passiveText.AppendLine($"data \"Boosts\" \"{feat.Boosts}\"");
                passiveText.AppendLine();
                passives.Insert(0, feat.StatName);
            }
            var node = new Node { Name = "Feat" };
            if (feat.Repeatable) Set(node, "CanBeTakenMultipleTimes", AttributeType.Bool, true);
            Set(node, "Name", AttributeType.FixedString, feat.StatName);
            if (passives.Count > 0) Set(node, "PassivesAdded", AttributeType.LSString, string.Join(";", passives));
            Set(node, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(feat.Id));
            Add(featRoot, node);

            var description = new Node { Name = "FeatDescription" };
            Set(description, "Description", AttributeType.TranslatedString, new TranslatedString { Handle = feat.DescriptionHandle, Version = 1 });
            Set(description, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = feat.NameHandle, Version = 1 });
            Set(description, "ExactMatch", AttributeType.FixedString, feat.StatName);
            Set(description, "FeatId", AttributeType.UUID, NodeExtensions.ParseGuid(feat.Id));
            Set(description, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(feat.DescriptionId));
            Add(descriptionRoot, description);

            loca.Add(new LocalizedText { Key = feat.NameHandle, Version = 1, Text = feat.DisplayName });
            loca.Add(new LocalizedText { Key = feat.DescriptionHandle, Version = 1, Text = feat.Description });
        }
        ResourceUtils.SaveResource(feats, outPath(new[] { "Public", f, "Feats", "Feats.lsx" }), conversion);
        ResourceUtils.SaveResource(descriptions, outPath(new[] { "Public", f, "Feats", "FeatDescriptions.lsx" }), conversion);
        if (passiveText.Length > 0)
            WriteText(outPath(new[] { "Public", f, "Stats", "Generated", "Data", "Passive_Feats.txt" }), passiveText.ToString());
    }

    /// <summary>
    /// Each spell inherits everything from the game spell it was made from (animation, effects, sound,
    /// targeting) and replaces its name, its description and what was changed.
    /// </summary>
    private void WriteSpells(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca, List<string> warnings)
    {
        if (project.Spells.Count == 0) return;
        var stats = _game.SpellStats;
        var text = new StringBuilder();
        foreach (var spell in project.Spells)
        {
            if (spell.Imported != null) continue; // the mod's own spell: changed in the mod's stats
            if (spell.StatName.Length == 0 || !stats.Entries.TryGetValue(spell.BaseSpell, out var stock))
            {
                warnings.Add($"Spell “{spell.DisplayName}”: pick the game spell it is made from; it was left out.");
                continue;
            }
            string Stock(string key) => stats.Resolve(stock, key) ?? "";
            text.AppendLine($"new entry \"{spell.StatName}\"");
            text.AppendLine("type \"SpellData\"");
            text.AppendLine($"data \"SpellType\" \"{Stock("SpellType")}\"");
            text.AppendLine($"using \"{stock.Name}\"");
            text.AppendLine($"data \"DisplayName\" \"{spell.NameHandle};1\"");
            text.AppendLine($"data \"Description\" \"{spell.DescriptionHandle};1\"");
            // The new text has no numbered blanks to fill in.
            if (Stock("DescriptionParams").Length > 0) text.AppendLine("data \"DescriptionParams\" \"\"");
            // It stands on its own: not a button inside another spell's group, nor a stronger cast of another.
            if (Stock("SpellContainerID").Length > 0) text.AppendLine("data \"SpellContainerID\" \"\"");
            if (Stock("RootSpellID").Length > 0) text.AppendLine("data \"RootSpellID\" \"\"");
            if (Stock("ContainerSpells").Length > 0)
                warnings.Add($"Spell “{spell.DisplayName}”: “{spell.BaseName}” is a group that opens other spells; the new spell opens the game's own ones, unchanged.");
            if (spell.Cooldown != "keep") text.AppendLine($"data \"Cooldown\" \"{(spell.Cooldown == "none" ? "" : spell.Cooldown)}\"");
            if (spell.Cost != "keep" || spell.NoSpellSlot)
            {
                var costs = Stock("UseCosts").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (spell.NoSpellSlot) costs.RemoveAll(c => c.StartsWith("SpellSlot", StringComparison.OrdinalIgnoreCase));
                if (spell.Cost != "keep")
                {
                    costs.RemoveAll(c => c.StartsWith("ActionPoint", StringComparison.Ordinal) || c.StartsWith("BonusActionPoint", StringComparison.Ordinal));
                    if (spell.Cost == "action") costs.Insert(0, "ActionPoint:1");
                    if (spell.Cost == "bonus") costs.Insert(0, "BonusActionPoint:1");
                }
                text.AppendLine($"data \"UseCosts\" \"{string.Join(";", costs)}\"");
            }
            if (spell.Damage.Length > 0 || spell.DamageType.Length > 0)
            {
                var changed = false;
                foreach (var key in new[] { "SpellSuccess", "SpellFail", "SpellProperties", "TooltipDamageList" })
                {
                    var value = Stock(key);
                    if (!value.Contains("DealDamage(")) continue;
                    text.AppendLine($"data \"{key}\" \"{StatText.ReplaceDamage(value, spell.Damage, spell.DamageType)}\"");
                    changed = true;
                }
                if (spell.DamageType.Length > 0 && Stock("DamageType").Length > 0) text.AppendLine($"data \"DamageType\" \"{spell.DamageType}\"");
                if (!changed) warnings.Add($"Spell “{spell.DisplayName}”: “{spell.BaseName}” deals no damage of its own, so the damage change does nothing.");
            }
            if (spell.Range is > 0)
                text.AppendLine($"data \"TargetRadius\" \"{spell.Range.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"");
            text.AppendLine();
            loca.Add(new LocalizedText { Key = spell.NameHandle, Version = 1, Text = spell.DisplayName });
            loca.Add(new LocalizedText { Key = spell.DescriptionHandle, Version = 1, Text = spell.Description });
        }
        if (text.Length == 0) return;
        WriteText(outPath(new[] { "Public", project.Folder, "Stats", "Generated", "Data", "Spell_Mod.txt" }), text.ToString());
        // A spell reaches a character only through something that unlocks it.
        var everything = string.Join(";", project.Traits.Select(t => t.Boosts).Concat(project.Feats.Select(x => x.Boosts))
            .Concat(project.Gear.Select(g => g.Boosts)).Concat(project.Items.Select(i => i.Boosts))
            .Concat(project.Races.Select(r => r.Traits?.Boosts ?? ""))
            .Concat(project.Classes.SelectMany(c => c.Levels).Select(l => l.Boosts)));
        foreach (var spell in project.Spells.Where(s => s.Imported == null && s.StatName.Length > 0 && !everything.Contains($"UnlockSpell({s.StatName}")))
            warnings.Add($"Spell “{spell.DisplayName}” is not given by anything yet: add the effect “Grants a spell” to a trait, a class level, a feat or an item.");
    }
}
