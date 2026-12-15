using System.Collections;
using System.Globalization;
using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

// Reading a saved game for what the party carries, so an item somebody wears there can be chosen for fitting
// without knowing its name.
//
// A save (.lsv) is a package; its Globals.lsf lists every global character and item. Found on a Patch 8 honour
// mode save (2026-12-01):
//  - an item in somebody's inventory has exactly the position ("Translate") of the character holding it;
//  - what is worn is in the region "NewAge": a binary block ("LSMF") of the game's entity data. It is not read in
//    full. Two things in it are enough: the contents of every inventory are written as runs of 16-byte entity ids
//    (the "Entity" of the item's Creator, last eight bytes pair-swapped), a character's worn things first; and the
//    slot numbers of the worn things are written elsewhere as an array of 16-bit numbers in the same order,
//    starting on an 8-byte boundary and padded with zeroes (for example 1 18 2 10 16 5 17 11 0 4 3 12 7 9 = armour,
//    camp shoes, cloak, gloves, instrument, bow, camp clothes, amulet, helmet, shield, weapon, ring, ring, boots).
//    So for a run of things a character holds, the array is searched for: each number must be a slot that thing
//    can go in, no slot twice. The longest find per character is taken.
//  - (the Flags of an item do NOT say whether it is worn: bit 26 was tried and is wrong.)

public record SaveInfo(string Id, string Name, string Leader, DateTime Saved, string Level, bool Image);
public record SaveItem(string Stat, string Name, string Slot, string Kind, string Rarity, string TemplateId, string? Icon, bool Worn);
/// <param name="WornKnown">What this character wears could be read; when false no item is marked.</param>
public record SaveCharacter(string Name, bool Leader, List<SaveItem> Items, bool WornKnown);

public partial class GameData
{
    public static string SavesDir => Path.Combine(SettingsStore.UserDataDir, "PlayerProfiles", "Public", "Savegames", "Story");

    private static readonly Dictionary<string, ItemKind> WornSlots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Breast"] = ItemKind.Armor, ["VanityBody"] = ItemKind.Outfit, ["Helmet"] = ItemKind.Helmet, ["Gloves"] = ItemKind.Gloves,
        ["Boots"] = ItemKind.Boots, ["VanityBoots"] = ItemKind.Boots, ["Cloak"] = ItemKind.Cloak, ["Underwear"] = ItemKind.Underwear,
    };

    // The companions' characters (the game's own template table read here holds items only).
    private static readonly Dictionary<string, string> Companions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["c7c13742-bacd-460a-8f65-f864fe41f255"] = "Astarion", ["3ed74f06-3c60-42dc-83f6-f034cb47c679"] = "Shadowheart",
        ["58a69333-40bf-8358-1d17-fff240d7fb12"] = "Lae'zel", ["ad9af97d-75da-406a-ae13-7071c563f604"] = "Gale",
        ["c774d764-4a17-48dc-b470-32ace9ce447d"] = "Wyll", ["2c76687d-93a2-477b-8b18-8a14b549304c"] = "Karlach",
        ["91b6b200-7d00-4d62-8dc9-99e8339dfa1a"] = "Jaheira", ["7628bc0e-52b8-42a7-856a-13a6fd413323"] = "Halsin",
        ["0de603c5-42e2-4811-9dad-f652de080eba"] = "Minsc", ["25721313-0c15-4935-8176-9f134385451b"] = "Minthara",
    };

    private readonly Dictionary<string, (DateTime Written, List<SaveCharacter> Party)> _saveParties = new(StringComparer.OrdinalIgnoreCase);

    private static string SaveFile(string id)
    {
        if (id.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || id.Contains("..")) throw new UserError("That is not a save.");
        var dir = Path.Combine(SavesDir, id);
        var file = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.lsv").FirstOrDefault() : null;
        return file ?? throw new UserError("That save is no longer there.");
    }

    public static string? SaveImage(string id)
    {
        var dir = Path.GetDirectoryName(SaveFile(id))!;
        return Directory.EnumerateFiles(dir, "*.webp").FirstOrDefault();
    }

    private static Resource? SavePart(string lsv, string name)
    {
        using var package = new PackageReader().Read(lsv);
        var f = package.Files.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (f == null) return null;
        using var src = f.CreateContentReader();
        using var ms = new MemoryStream();
        src.CopyTo(ms);
        ms.Position = 0;
        return ResourceUtils.LoadResource(ms, ResourceFormat.LSF, ResourceLoadParameters.FromGameVersion(Game.BaldursGate3));
    }

    private static IEnumerable<Node> AllNodes(Resource r)
    {
        IEnumerable<Node> Walk(Node n)
        {
            yield return n;
            foreach (var c in n.Children.SelectMany(c => c.Value))
            foreach (var d in Walk(c)) yield return d;
        }
        return r.Regions.Values.SelectMany(Walk);
    }

    /// <summary>"Tav-371312671041__QuickSave_18" → "QuickSave 18"; "…__HonourMode" → "Honour mode".</summary>
    private static string SaveLabel(string folder)
    {
        var at = folder.LastIndexOf("__", StringComparison.Ordinal);
        var kind = (at >= 0 ? folder[(at + 2)..] : folder).Replace('_', ' ');
        return kind.Equals("HonourMode", StringComparison.OrdinalIgnoreCase) ? "Honour mode" : kind;
    }

    /// <summary>The saved games, newest first.</summary>
    public static List<SaveInfo> Saves(int max = 40)
    {
        var result = new List<SaveInfo>();
        if (!Directory.Exists(SavesDir)) return result;
        var files = Directory.EnumerateDirectories(SavesDir).Select(d => Directory.EnumerateFiles(d, "*.lsv").FirstOrDefault()).Where(f => f != null)
            .Select(f => new FileInfo(f!)).OrderByDescending(f => f.LastWriteTime).Take(max);
        foreach (var f in files)
        {
            var id = f.Directory!.Name;
            string leader = "", level = "";
            try
            {
                var meta = SavePart(f.FullName, "meta.lsf");
                var node = meta == null ? null : AllNodes(meta).FirstOrDefault(n => n.Attributes.ContainsKey("LeaderName"));
                leader = node?.Str("LeaderName") ?? "";
                level = node?.Str("Level") ?? "";
            }
            catch (Exception e) { Console.Error.WriteLine($"The save {id} could not be read: {e.Message}"); }
            result.Add(new SaveInfo(id, SaveLabel(id), leader, f.LastWriteTime, level, Directory.EnumerateFiles(f.DirectoryName!, "*.webp").Any()));
        }
        return result;
    }

    private static string Place(Node n)
    {
        if (!n.Attributes.TryGetValue("Translate", out var a) || a.Value == null) return "";
        return a.Value is IEnumerable e and not string
            ? string.Join(" ", e.Cast<object>().Select(v => System.Convert.ToSingle(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture)))
            : a.Value.ToString() ?? "";
    }

    /// <summary>The slot numbers (as the entity data writes them) a stat's "Slot" can mean.</summary>
    private static int[] SlotNumbers(string slot)
    {
        var s = slot.Replace(" ", "").ToLowerInvariant();
        if (s.Contains("melee")) return new[] { 3, 4 };
        if (s.Contains("ranged")) return new[] { 5, 6 };
        return s switch
        {
            "helmet" => new[] { 0 }, "breast" => new[] { 1 }, "cloak" => new[] { 2 }, "ring" or "ring2" => new[] { 7, 12 },
            "underwear" => new[] { 8 }, "boots" => new[] { 9 }, "gloves" => new[] { 10 }, "amulet" => new[] { 11 },
            "wings" => new[] { 13 }, "horns" => new[] { 14 }, "overhead" => new[] { 15 }, "musicalinstrument" => new[] { 16 },
            "vanitybody" => new[] { 17 }, "vanityboots" => new[] { 18 },
            _ => Array.Empty<int>()
        };
    }

    /// <summary>An entity id as the entity data holds it: the 16 bytes as two numbers.</summary>
    private static (ulong, ulong) EntityKey(string? guid)
    {
        if (!Guid.TryParse(guid, out var g)) return (0, 0);
        var b = g.ToByteArray();
        for (var i = 8; i < 16; i += 2) (b[i], b[i + 1]) = (b[i + 1], b[i]);
        return (BitConverter.ToUInt64(b, 0), BitConverter.ToUInt64(b, 8));
    }

    /// <summary>Per character (by place): the items it wears. Characters whose slot numbers were not found are absent.</summary>
    private static Dictionary<string, HashSet<int>> WornItems(byte[] blob, (ulong, ulong)[] ids, string[] places, int[][] allowed, HashSet<string> people)
    {
        var byId = new Dictionary<(ulong, ulong), int>();
        for (var i = 0; i < ids.Length; i++) if (ids[i] != (0, 0)) byId.TryAdd(ids[i], i);
        var at = new Dictionary<int, int>();   // where an item's id stands in the block -> the item
        var last = 0;
        for (var o = 0; o + 16 <= blob.Length; o += 8)
            if (byId.TryGetValue((BitConverter.ToUInt64(blob, o), BitConverter.ToUInt64(blob, o + 8)), out var item)) { at[o] = item; last = o; }
        var masks = allowed.Select(a => a.Aggregate(0u, (m, k) => m | 1u << k)).ToArray();

        var best = new Dictionary<string, List<int>>();
        var from = (last + 16 + 7) / 8 * 8;   // the slot numbers stand after the ids
        foreach (var (offset, first) in at)
        {
            var place = places[first];
            if (masks[first] == 0 || !people.Contains(place)) continue;
            var run = new List<int>();
            for (var o = offset; run.Count < 19 && at.TryGetValue(o, out var item) && places[item] == place && masks[item] != 0; o += 16) run.Add(item);
            if (run.Count < 3 || (best.TryGetValue(place, out var known) && known.Count >= run.Count)) continue;
            var firstMask = masks[first];
            for (var a = from; a + 2 * run.Count <= blob.Length; a += 8)
            {
                var k0 = blob[a] | blob[a + 1] << 8;
                if (k0 > 20 || (firstMask & 1u << k0) == 0) continue;
                uint used = 0;
                var n = 0;
                for (; n < run.Count; n++)
                {
                    var k = blob[a + 2 * n] | blob[a + 2 * n + 1] << 8;
                    if (k > 20 || (used & 1u << k) != 0 || (masks[run[n]] & 1u << k) == 0) break;
                    used |= 1u << k;
                }
                if (n < 3) continue;
                // the numbers end here: zeroes up to the next 8-byte boundary
                var ends = true;
                for (var x = a + 2 * n; x % 8 != 0 && x + 1 < blob.Length; x += 2) ends &= blob[x] == 0 && blob[x + 1] == 0;
                if (!ends) continue;
                if (!best.TryGetValue(place, out var b) || n > b.Count) best[place] = run.Take(n).ToList();
            }
        }
        return best.ToDictionary(b => b.Key, b => b.Value.ToHashSet());
    }

    /// <summary>
    /// The player characters and companions of a save, each with the clothing and armour they carry; what
    /// they wear comes first. Characters carrying none are left out.
    /// </summary>
    public List<SaveCharacter> SaveParty(string id)
    {
        var file = SaveFile(id);
        var written = File.GetLastWriteTimeUtc(file);
        lock (_saveParties)
            if (_saveParties.TryGetValue(file, out var known) && known.Written == written) return known.Party;

        var globals = SavePart(file, "Globals.lsf") ?? throw new UserError("This save has no list of characters (Globals.lsf).");
        var leaderName = "";
        try
        {
            var meta = SavePart(file, "meta.lsf");
            leaderName = (meta == null ? null : AllNodes(meta).FirstOrDefault(n => n.Attributes.ContainsKey("LeaderName")))?.Str("LeaderName") ?? "";
        }
        catch { /* the name is a nicety */ }

        var stats = ArmorStats;
        var templates = Templates;
        var loca = Loca;

        // the save's own templates (a custom character is one), for names the game files do not have
        var cached = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        if (globals.Regions.TryGetValue("CacheTemplates", out var cache))
            foreach (var t in cache.Descendants("Template"))
                if (t.Str("MapKey") is { } key) cached.TryAdd(key, t);

        string? NameOf(string? templateId)
        {
            for (var hops = 0; templateId != null && hops < 6; hops++)
            {
                Node? t = templates.TryGetValue(templateId, out var a) ? a : cached.TryGetValue(templateId, out var b) ? b : null;
                if (t == null) return null;
                if (t.Str("DisplayName") is { } handle && loca.TryGetValue(handle.Split(';')[0], out var name) && !string.IsNullOrWhiteSpace(name)) return name;
                templateId = t.Str("TemplateName") ?? t.Str("ParentTemplateId");
            }
            return null;
        }

        var people = new List<(string Place, string? Template)>();
        if (globals.Regions.TryGetValue("Characters", out var characters))
        {
            var creators = characters.Descendants("Creator").ToList();
            var nodes = characters.Descendants("Character").ToList();
            for (var i = 0; i < nodes.Count; i++)
            {
                if (!nodes[i].Kids("PlayerData").Any()) continue;
                var template = creators.Count == nodes.Count ? creators[i].Str("TemplateID") : nodes[i].Str("CurrentTemplate");
                people.Add((Place(nodes[i]), template));
            }
        }

        // every item of the save: where it is, what it could be worn as, and its id in the entity data
        var weapons = WeaponStats;
        var itemNodes = globals.Regions.TryGetValue("Items", out var items) ? items.Descendants("Item").ToList() : new List<Node>();
        var itemCreators = items?.Descendants("Creator").ToList() ?? new List<Node>();
        var places = new string[itemNodes.Count];
        var allowed = new int[itemNodes.Count][];
        var wearable = new SaveItem?[itemNodes.Count];
        for (var i = 0; i < itemNodes.Count; i++)
        {
            var item = itemNodes[i];
            places[i] = Place(item);
            allowed[i] = Array.Empty<int>();
            var stat = item.Str("Stats");
            if (string.IsNullOrEmpty(stat)) continue;
            if (!stats.Entries.TryGetValue(stat, out var entry))
            {
                if (weapons.Entries.TryGetValue(stat, out var weapon)) allowed[i] = SlotNumbers(weapons.Resolve(weapon, "Slot") ?? "");
                continue;
            }
            var slot = stats.Resolve(entry, "Slot") ?? "";
            allowed[i] = SlotNumbers(slot);
            if (!WornSlots.TryGetValue(slot, out var kind)) continue;
            var templateId = stats.Resolve(entry, "RootTemplate") ?? "";
            string name = "";
            string? icon = null;
            if (templates.TryGetValue(templateId, out var t))
            {
                if (t.Str("DisplayName") is { } handle) loca.TryGetValue(handle, out name!);
                icon = t.Str("Icon");
            }
            if (string.IsNullOrEmpty(name) || templateId.Length == 0) continue;
            wearable[i] = new SaveItem(stat, name, slot, kind.ToString().ToLowerInvariant(), stats.Resolve(entry, "Rarity") ?? "Common", templateId, icon, false);
        }

        // what each character wears, from the entity data
        var worn = new Dictionary<string, HashSet<int>>();
        try
        {
            var blob = globals.Regions.TryGetValue("NewAge", out var age) && age.Attributes.TryGetValue("NewAge", out var raw) ? raw.Value as byte[] : null;
            if (blob != null && itemCreators.Count == itemNodes.Count)
            {
                var ids = itemCreators.Select(c => EntityKey(c.Str("Entity"))).ToArray();
                worn = WornItems(blob, ids, places, allowed, people.Select(p => p.Place).Where(p => p.Length > 0).ToHashSet());
            }
        }
        catch (Exception e) { Console.Error.WriteLine($"What is worn in the save {id} could not be read: {e.Message}"); }

        var carried = new Dictionary<string, List<SaveItem>>();
        for (var i = 0; i < itemNodes.Count; i++)
        {
            if (wearable[i] is not { } w) continue;
            if (!carried.TryGetValue(places[i], out var list)) carried[places[i]] = list = new();
            var isWorn = worn.TryGetValue(places[i], out var set) && set.Contains(i);
            var at = list.FindIndex(x => x.Stat == w.Stat);
            if (at >= 0) { if (isWorn) list[at] = list[at] with { Worn = true }; continue; }
            list.Add(w with { Worn = isWorn });
        }

        var party = new List<SaveCharacter>();
        var own = new List<(List<SaveItem> Items, bool Known)>();
        foreach (var (place, template) in people)
        {
            if (place.Length == 0 || !carried.TryGetValue(place, out var list)) continue;
            list = list.OrderByDescending(x => x.Worn).ThenBy(x => x.Slot).ThenBy(x => x.Name).ToList();
            var name = template != null && Companions.TryGetValue(template, out var companion) ? companion : NameOf(template);
            if (name != null) party.Add(new SaveCharacter(name, false, list, worn.ContainsKey(place)));
            else own.Add((list, worn.ContainsKey(place)));
        }
        // characters made in character creation have no name in the files read here: the one the player dressed
        // most is taken for the save's leader
        own = own.OrderByDescending(l => l.Items.Count(i => i.Worn)).ThenByDescending(l => l.Items.Count).ToList();
        for (var i = 0; i < own.Count; i++)
            party.Add(new SaveCharacter(i == 0 && leaderName.Length > 0 ? leaderName : "Custom character" + (own.Count > 2 ? " " + (i + 1) : ""), i == 0, own[i].Items, own[i].Known));
        party = party.OrderByDescending(c => c.Leader).ThenByDescending(c => c.Items.Count(i => i.Worn)).ThenBy(c => c.Name).ToList();
        lock (_saveParties) _saveParties[file] = (written, party);
        return party;
    }
}
