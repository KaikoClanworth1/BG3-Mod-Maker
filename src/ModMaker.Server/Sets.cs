using System.Diagnostics;
using System.Text.Json;

namespace ModMaker;

// Fitting a whole set of armour at once: the body piece, gloves, boots, helmet and cloak that belong together
// are opened in one Blender file, and each piece is sent back to its own item.

/// <summary>Another item fitted in the same Blender file.</summary>
public class SetPart
{
    public string ItemId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Token { get; set; } = "";
    public string OutGlb { get; set; } = "";
    public string? SeedGlb { get; set; }
    public List<string>? SeedMore { get; set; }
    public bool SeedRefit { get; set; }
    public bool SeedOwnRig { get; set; }
    public bool SeedRigidHead { get; set; }
}

public record SetMember(string Id, string Name, string Kind, bool Fitted);
public record SetSuggestion(string Stat, string Name, string Kind, string TemplateId);
public record SetInfo(List<SetMember> InMod, List<SetSuggestion> InGame);

public partial class BlenderBridge
{
    private static bool Wearable(ModItem i) => i.Kind is not (ItemKind.Body or ItemKind.Prop or ItemKind.Hair);

    /// <summary>What an item is fitted to: one of the mod's races, or one of the game's bodies.</summary>
    private static string TargetOf(ModItem i) => i.ForRaceId != null ? "race:" + i.ForRaceId : "body:" + (i.FitBody ?? "");

    /// <summary>The mod's other items that can share a Blender file with this one (fitted to the same body).</summary>
    public List<ModItem> SetMates(ModProject project, ModItem item) =>
        !Wearable(item)
            ? new()
            : project.Items.Where(i => i.Id != item.Id && Wearable(i) && TargetOf(i) == TargetOf(item) && TargetOf(i) != "body:").ToList();

    public bool IsFitted(ModProject project, ModItem item)
    {
        var key = item.ForRaceId != null && project.Races.FirstOrDefault(r => r.Id == item.ForRaceId) is { } race ? RaceFitKey(race) : PrefixOf(item.FitBody);
        return key != null && item.Fits.ContainsKey(key);
    }

    /// <summary>Opens one Blender file with this item and the others of its set in it.</summary>
    public BlenderSession LaunchSet(ModProject project, ModItem item, List<ModItem> others, string serverBaseUrl, bool start = true)
    {
        var blender = _settings.Current.BlenderPath;
        if (!File.Exists(blender)) throw new UserError("Blender was not found. Set its location in Settings.");
        var bootstrap = Path.Combine(AddonDir, "bootstrap.py");
        if (!File.Exists(bootstrap)) throw new UserError($"The Blender add-on is missing from the app folder ({bootstrap}).");
        if (!Wearable(item)) throw new UserError("Only clothing and armour can be fitted as a set.");
        if (others.Count == 0) throw new UserError("Tick at least one other piece to fit together with this one.");
        var mates = SetMates(project, item);
        foreach (var other in others)
            if (!mates.Contains(other))
                throw new UserError($"“{other.DisplayName}” is fitted to another body than “{item.DisplayName}”, so they cannot share a Blender file.");

        // Each piece keeps its own session (its token and where its export goes); the set file names them all.
        static void StartFromLastSend(BlenderSession s)
        {
            // A piece already fitted has no game mesh to start from: its own last send is the start in a new set file.
            if (s.SeedGlb != null || !File.Exists(s.OutGlb)) return;
            s.SeedGlb = s.OutGlb;
            s.SeedMore = null;
            s.SeedRefit = false;
            s.SeedOwnRig = false;
        }
        var main = Launch(project, item, serverBaseUrl, start: false);
        StartFromLastSend(main);
        main.Set = new List<SetPart>();
        foreach (var other in others)
        {
            var s = Launch(project, other, serverBaseUrl, start: false);
            StartFromLastSend(s);
            main.Set.Add(new SetPart
            {
                ItemId = other.Id, Name = other.DisplayName, Token = s.Token, OutGlb = s.OutGlb, SeedGlb = s.SeedGlb, SeedMore = s.SeedMore,
                SeedRefit = s.SeedRefit, SeedOwnRig = s.SeedOwnRig, SeedRigidHead = s.SeedRigidHead
            });
        }
        var work = Path.GetDirectoryName(main.BlendPath)!;
        main.BlendPath = Path.Combine(work, "set.blend");
        main.SeedLabel = $"a set of {others.Count + 1} pieces";
        // Beside the item's own session file, which stays as it is for fitting the piece alone.
        var sessionFile = Path.Combine(work, "session_set.json");
        File.WriteAllText(sessionFile, JsonSerializer.Serialize(main, Json.Options));

        var psi = new ProcessStartInfo(blender) { UseShellExecute = false, WorkingDirectory = work };
        if (File.Exists(main.BlendPath)) psi.ArgumentList.Add(main.BlendPath);
        psi.ArgumentList.Add("--python");
        psi.ArgumentList.Add(bootstrap);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add("--session");
        psi.ArgumentList.Add(sessionFile);
        if (start) Process.Start(psi);
        return main;
    }
}

public partial class GameData
{
    private static readonly ItemKind[] SetKinds = { ItemKind.Armor, ItemKind.Outfit, ItemKind.Gloves, ItemKind.Boots, ItemKind.Helmet, ItemKind.Cloak };
    private static readonly HashSet<string> PlainWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "of", "a", "an", "armour", "armor", "gloves", "gauntlets", "boots", "helmet", "helm", "hood", "hat", "cloak", "cape", "robe", "robes",
        "leather", "studded", "padded", "hide", "chain", "mail", "shirt", "scale", "plate", "half", "splint", "ring", "breastplate", "simple", "clothes",
        "circlet", "mask", "shoes", "bracers", "cowl"
    };

    /// <summary>
    /// The game's items in the other slots that seem to belong with this one. The game does not mark sets, so
    /// this goes by name: the same start of the internal name (MAG_Infernal_…) or the same telling word in the
    /// name shown (“Helldusk …”).
    /// </summary>
    public List<SetSuggestion> SetSuggestions(string stat, string name)
    {
        static string Stem(string s)
        {
            var parts = s.Split('_');
            return parts.Length >= 3 ? parts[0] + "_" + parts[1] : "";
        }
        static string Telling(string n) =>
            n.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim(',', '\'', '’')).FirstOrDefault(w => w.Length > 3 && !PlainWords.Contains(w)) ?? "";
        var stem = Stem(stat);
        var word = Telling(name);
        var result = new List<SetSuggestion>();
        foreach (var kind in SetKinds)
            foreach (var other in FindItems(kind, ""))
            {
                if (other.Stat == stat || string.IsNullOrEmpty(other.TemplateId) || other.Name.Length == 0) continue;
                var sameStem = stem.Length > 0 && !stem.StartsWith("ARM_", StringComparison.OrdinalIgnoreCase) && Stem(other.Stat) == stem;
                var sameWord = word.Length > 0 && string.Equals(Telling(other.Name), word, StringComparison.OrdinalIgnoreCase);
                if (sameStem || sameWord) result.Add(new SetSuggestion(other.Stat, other.Name, kind.ToString().ToLowerInvariant(), other.TemplateId));
            }
        return result.DistinctBy(s => s.Stat).Take(16).ToList();
    }
}
