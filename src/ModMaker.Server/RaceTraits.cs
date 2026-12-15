using LSLib.LS;

namespace ModMaker;

public record PassiveInfo(string Name, string DisplayName, string Description);

public record GodInfo(string Id, string Name);

/// <summary>What a race gets at level 1 and which gods its clerics may not pick.</summary>
public class RaceTraits
{
    public List<string> Passives { get; set; } = new();
    /// <summary>The game's boost list, e.g. "ActionResource(Movement,9,0);Ability(Strength,1)".</summary>
    public string Boosts { get; set; } = "";
    /// <summary>Choices offered in character creation, e.g. "SelectSkills(…,1,HumanVersatility)".</summary>
    public string Selectors { get; set; } = "";
    public List<string> ExcludedGods { get; set; } = new();
}

public partial class GameData
{
    private StatFile? _passives;

    private StatFile PassiveStats
    {
        get
        {
            lock (_lock)
            {
                if (_passives != null) return _passives;
                var stats = new StatFile();
                foreach (var path in ModuleFiles("Public", "Stats/Generated/Data/Passive.txt"))
                    stats.Merge(Files.ReadAllText(path), path.Split('/')[1]);
                return _passives = stats;
            }
        }
    }

    /// <summary>English text for a stats field holding "handle;version".</summary>
    private string StatText(StatFile stats, StatEntry entry, string field)
    {
        var handle = stats.Resolve(entry, field)?.Split(';')[0];
        return handle != null && Loca.TryGetValue(handle, out var text) ? StripTags(text) : "";
    }

    private static string StripTags(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", "").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&").Trim();

    public PassiveInfo DescribePassive(string name)
    {
        var stats = PassiveStats;
        if (!stats.Entries.TryGetValue(name, out var entry)) return new PassiveInfo(name, name, "Not found in the game data.");
        var display = StatText(stats, entry, "DisplayName");
        return new PassiveInfo(name, display.Length > 0 ? display : name, StatText(stats, entry, "Description"));
    }

    /// <summary>Passives whose internal or shown name contains every word of the query.</summary>
    public List<PassiveInfo> FindPassives(string query, int limit = 60)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var stats = PassiveStats;
        var result = new List<PassiveInfo>();
        foreach (var entry in stats.Ordered.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var display = StatText(stats, entry, "DisplayName");
            var haystack = entry.Name + " " + display;
            if (!words.All(w => haystack.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(new PassiveInfo(entry.Name, display.Length > 0 ? display : entry.Name, StatText(stats, entry, "Description")));
            if (result.Count >= limit) break;
        }
        return result;
    }

    public List<GodInfo> Gods()
    {
        var gods = new Dictionary<string, GodInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in DefinitionNodes("Gods/Gods.lsx", "God"))
        {
            var id = node.Str("UUID");
            if (id == null) continue;
            var handle = node.Str("DisplayName");
            var name = handle != null && Loca.TryGetValue(handle, out var text) ? StripTags(text) : node.Str("Name") ?? id;
            gods[id] = new GodInfo(id, name);
        }
        return gods.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The level-by-level entries of a progression table, each as the last module left it.</summary>
    public List<Node> Progressions(string tableId)
    {
        var byId = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in DefinitionNodes("Progressions/Progressions.lsx", "Progression"))
        {
            if (!string.Equals(node.Str("TableUUID"), tableId, StringComparison.OrdinalIgnoreCase)) continue;
            var id = node.Str("UUID");
            if (id != null) byId[id] = node;
        }
        return byId.Values.OrderBy(n => int.TryParse(n.Str("Level"), out var level) ? level : 0).ToList();
    }

    /// <summary>What a stock race gives at level 1, as the starting point for a race made from it.</summary>
    public RaceTraits BaseRaceTraits(string raceId)
    {
        var traits = new RaceTraits();
        var definition = RaceDefinition(raceId);
        if (definition == null) return traits;
        traits.ExcludedGods = definition.Kids("ExcludedGods").Select(g => g.Str("Object") ?? "").Where(g => g.Length > 0).ToList();
        var table = definition.Str("ProgressionTableUUID");
        var first = table == null ? null : Progressions(table).FirstOrDefault(p => p.Str("Level") == "1");
        if (first == null) return traits;
        traits.Passives = (first.Str("PassivesAdded") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        traits.Boosts = first.Str("Boosts") ?? "";
        traits.Selectors = first.Str("Selectors") ?? "";
        return traits;
    }
}
