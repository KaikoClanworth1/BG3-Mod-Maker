using System.Text.RegularExpressions;

namespace ModMaker;

// Any rigged character model of the game, found by plain words, for bringing into Blender:
// bodies, heads, hair, clothing and creatures, each with the skeleton it is bound to.

public record GameModel(string Id, string Name, string Group, string Slot, string Label);

public partial class GameData
{
    /// <summary>
    /// What a plain word means in the game's file names. The game names its models by short codes
    /// (HUM_F_NKD_Body_A = human, female, naked body), so "female" must find "_F_" and not every name
    /// with those letters in it.
    /// </summary>
    private static readonly Dictionary<string, string> ModelWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["male"] = @"(^|_)MS?(_|$)", ["man"] = @"(^|_)MS?(_|$)", ["men"] = @"(^|_)MS?(_|$)",
        ["female"] = @"(^|_)FS?(_|$)", ["woman"] = @"(^|_)FS?(_|$)", ["women"] = @"(^|_)FS?(_|$)",
        ["strong"] = @"(^|_)(MS|FS)(_|$)", ["big"] = @"(^|_)(MS|FS)(_|$)",
        ["human"] = @"(^|_)HUM(_|$)|/Humans/", ["humans"] = @"(^|_)HUM(_|$)|/Humans/",
        ["elf"] = @"(^|_)ELF(_|$)|/Elves/", ["elves"] = @"(^|_)ELF(_|$)|/Elves/",
        ["halfelf"] = @"(^|_)HEL(_|$)", ["half-elf"] = @"(^|_)HEL(_|$)",
        ["drow"] = @"(^|_)(DRW|DROW)(_|$)|/Drow/",
        ["tiefling"] = @"(^|_)TIF(_|$)|/Tieflings/", ["tieflings"] = @"(^|_)TIF(_|$)|/Tieflings/", ["teefling"] = @"(^|_)TIF(_|$)|/Tieflings/",
        ["teeflin"] = @"(^|_)TIF(_|$)|/Tieflings/", ["tieflin"] = @"(^|_)TIF(_|$)|/Tieflings/",
        ["dwarf"] = @"(^|_)DWR(_|$)|/Dwarves/", ["dwarves"] = @"(^|_)DWR(_|$)|/Dwarves/",
        ["gnome"] = @"(^|_)GNO(_|$)|/Gnomes/", ["gnomes"] = @"(^|_)GNO(_|$)|/Gnomes/",
        ["halfling"] = @"(^|_)HFL(_|$)|/Halflings/", ["halflings"] = @"(^|_)HFL(_|$)|/Halflings/",
        ["githyanki"] = @"(^|_)GTY(_|$)|/Githyanki/", ["gith"] = @"(^|_)GTY(_|$)|/Githyanki/",
        ["dragonborn"] = @"(^|_)DGB(_|$)|/Dragonborn/",
        ["halforc"] = @"(^|_)HRC(_|$)|/HalfOrcs/", ["half-orc"] = @"(^|_)HRC(_|$)|/HalfOrcs/", ["orc"] = @"(^|_)HRC(_|$)|/HalfOrcs/",
        ["goblin"] = @"(^|_)GOB(_|$)|/Goblins/", ["goblins"] = @"(^|_)GOB(_|$)|/Goblins/",
        ["base"] = @"NKD_Body", ["body"] = @"_Body", ["naked"] = @"(^|_)NKD(_|$)", ["nude"] = @"(^|_)NKD(_|$)",
        ["head"] = @"_Head(?!wear)", ["face"] = @"_Head(?!wear)", ["hat"] = @"Headwear", ["helmet"] = @"Headwear", ["hair"] = @"(^|_)HAIR(_|$)|_Hair",
        ["armor"] = @"(^|_)ARM(_|$)", ["armour"] = @"(^|_)ARM(_|$)", ["clothes"] = @"(^|_)(CLT|ARM)(_|$)", ["clothing"] = @"(^|_)(CLT|ARM)(_|$)",
    };

    private static readonly Regex ChildModel = new(@"(^|[_/])(CHD|CHILD|CHILDREN|KID|KIDS)([_/.]|$)|FeyChild", RegexOptions.IgnoreCase);

    private static readonly HashSet<string> GameModules = new(StringComparer.OrdinalIgnoreCase)
        { "Shared", "SharedDev", "Gustav", "GustavDev", "GustavX", "Game", "Engine", "Honour", "HonourX", "ModBrowser", "PhotoMode" };

    private List<(string Id, string Name, string Path, string Group, string Slot)>? _modelIndex;

    private List<(string Id, string Name, string Path, string Group, string Slot)> ModelIndex
    {
        get
        {
            lock (_lock)
            {
                if (_modelIndex != null) return _modelIndex;
                var list = new List<(string, string, string, string, string)>();
                foreach (var (id, source) in VisualSources)
                {
                    // Only the game's own: a mod installed in the game's Mods folder is read along with it.
                    var module = source.Split('/') is { Length: > 3 } seg && seg[0] == "Generated" && seg[1] == "Public" ? seg[2] : "";
                    if (module.Length > 0 && !GameModules.Contains(module) && !module.StartsWith("DiceSet", StringComparison.OrdinalIgnoreCase)) continue;
                    var node = BankNode(id);
                    var name = node?.Str("Name") ?? Path.GetFileNameWithoutExtension(source);
                    // ".../Characters/_Models/Humans/HUM_ARM_ChainShirt/Resources/x.GR2" -> "Humans"
                    var parts = source.Split('/');
                    var at = Array.FindIndex(parts, p => p.Equals("Characters", StringComparison.OrdinalIgnoreCase));
                    var folders = at >= 0 ? parts.Skip(at + 1).Take(parts.Length - at - 2).Where(p => !p.StartsWith('_') && p != "Resources").ToList() : new List<string>();
                    var group = folders.Count > 0 ? folders[0] : "";
                    var slot = node?.Str("Slot") ?? "";
                    // Private-part pieces are not offered here; a race's own are handled where its body is made.
                    if (slot == "Private Parts" || name.Contains("Genital", StringComparison.OrdinalIgnoreCase)) continue;
                    // Child characters are not offered either.
                    if (ChildModel.IsMatch(name) || ChildModel.IsMatch(source)) continue;
                    list.Add((id, name, source, group, slot));
                }
                return _modelIndex = list.OrderBy(m => m.Item2, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    /// <summary>
    /// Models whose name or folder has every word of the query; a word the table above knows is looked
    /// for by its code. Bare bodies come first, then heads and hair, then the rest.
    /// </summary>
    public List<GameModel> FindModels(string query, int limit = 200)
    {
        var tests = new List<Func<string, string, bool>>();
        foreach (var word in query.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (ModelWords.TryGetValue(word, out var pattern))
            {
                var regex = new Regex(pattern, RegexOptions.IgnoreCase);
                // the plain word still counts where a model is simply called that ("Hag", "Child")
                tests.Add((name, path) => regex.IsMatch(name) || regex.IsMatch(path) || name.Contains(word, StringComparison.OrdinalIgnoreCase) && word.Length > 4);
            }
            else tests.Add((name, path) => name.Contains(word, StringComparison.OrdinalIgnoreCase) || path.Contains(word, StringComparison.OrdinalIgnoreCase));
        }
        static int Rank(string name) =>
            name.Contains("NKD_Body", StringComparison.OrdinalIgnoreCase) ? 0
            : name.Contains("_Body", StringComparison.OrdinalIgnoreCase) && !name.Contains("ARM", StringComparison.OrdinalIgnoreCase) ? 1
            : name.Contains("NKD_Head", StringComparison.OrdinalIgnoreCase) ? 2
            : name.Contains("Hair", StringComparison.OrdinalIgnoreCase) ? 3 : 4;
        return ModelIndex.Where(m => tests.All(t => t(m.Name, m.Path)))
            .OrderBy(m => Rank(m.Name)).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(m => new GameModel(m.Id, m.Name, m.Group, m.Slot, m.Group.Length > 0 ? $"{m.Name}  ({m.Group})" : m.Name))
            .ToList();
    }

    public int ModelCount => ModelIndex.Count;

    /// <summary>
    /// A GR2 file as something Blender can open: a file on disk (unpacked from the game or anywhere
    /// else), or a path inside the game's own files. What the search leaves out by name is left out here too.
    /// </summary>
    public (string Glb, string Name) Gr2ForBlender(string path)
    {
        var given = (path ?? "").Trim().Trim('"');
        if (!given.EndsWith(".gr2", StringComparison.OrdinalIgnoreCase)) throw new UserError("That is not a GR2 file.");
        var name = Path.GetFileNameWithoutExtension(given);
        var slashed = given.Replace('\\', '/');
        if (ChildModel.IsMatch(name) || ChildModel.IsMatch(slashed) || name.Contains("Genital", StringComparison.OrdinalIgnoreCase))
            throw new UserError("That model is not on offer: child characters and private-part pieces are left out, as in the search.");
        string local;
        if (Path.IsPathRooted(given) && File.Exists(given)) local = given;
        else
        {
            var inGame = Files.Find(p => p.Equals(slashed, StringComparison.OrdinalIgnoreCase)).FirstOrDefault()
                         ?? Files.Find(p => p.EndsWith("/" + slashed.TrimStart('/'), StringComparison.OrdinalIgnoreCase)).FirstOrDefault()
                         ?? throw new UserError("That file was not found, on disk or in the game's files.");
            local = Extracted(inGame);
        }
        var info = new FileInfo(local);
        var key = System.Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
            System.Text.Encoding.UTF8.GetBytes(local.ToLowerInvariant() + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks)))[..16];
        var glb = CachePath("gr2", $"{name}.{key}.glb");
        lock (_lock)
        {
            if (!File.Exists(glb))
            {
                var root = LSLib.Granny.GR2Utils.LoadModel(local);
                if (root.Meshes == null || root.Meshes.Count == 0)
                    throw new UserError(root.Animations is { Count: > 0 }
                        ? "That file holds an animation and no model. Animations are played from the Animation list instead."
                        : "That file holds a skeleton only, with no mesh to bring in.");
                Convert(() => ModelConverter.Gr2ToGlb(local, glb, dropLods: true), "the GR2 file");
            }
        }
        return (glb, name);
    }

    /// <summary>
    /// A whole character of the game by its character-visual id: every piece it is drawn from (head,
    /// hair, clothing, or the bare body when it wears nothing over it). Null when the id is not a
    /// character; an error when any piece is one the search does not offer.
    /// </summary>
    public (string Name, List<GameModel> Parts)? CharacterModels(string id)
    {
        var key = (id ?? "").Trim().Trim('{', '}', '"');
        var node = BankNode(key);
        if (node == null || !node.Children.ContainsKey("Slots") && node.Str("BodySetVisual") == null) return null;
        var name = node.Str("Name") ?? key;
        var ids = node.Kids("Slots").Select(s => s.Str("VisualResource") ?? "").Where(v => v.Length > 0).ToList();
        // Nothing worn on the body: the bare body is what is seen.
        var wearsBody = node.Kids("Slots").Any(s => s.Str("Slot") == "Body");
        if (!wearsBody && node.Str("BodySetVisual") is { Length: > 0 } body) ids.Insert(0, body);
        var parts = new List<GameModel>();
        foreach (var part in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!VisualSources.ContainsKey(part)) continue; // a slot with no mesh of its own
            var model = ModelByIdOrName(part);
            if (model == null || ChildModel.IsMatch(name))
                throw new UserError("That character is not on offer: it is, or has a piece that is, one the search leaves out (child characters, private-part pieces, installed mods).");
            parts.Add(model);
        }
        if (parts.Count == 0) throw new UserError("That character has no model of its own that could be read.");
        return (name, parts);
    }

    /// <summary>
    /// One model by its id in the game's files or by its exact name. Only what the search offers can
    /// be had this way: the list is the one place that says what is on offer.
    /// </summary>
    public GameModel? ModelByIdOrName(string idOrName)
    {
        var key = (idOrName ?? "").Trim().Trim('{', '}', '"');
        if (key.Length == 0) return null;
        var hit = ModelIndex.FirstOrDefault(m => m.Id.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (hit.Id == null) hit = ModelIndex.FirstOrDefault(m => m.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        return hit.Id == null ? null : new GameModel(hit.Id, hit.Name, hit.Group, hit.Slot, hit.Group.Length > 0 ? $"{hit.Name}  ({hit.Group})" : hit.Name);
    }
}

public partial class BlenderBridge
{
    /// <summary>The game's rigged models matching a search typed in Blender.</summary>
    public object Models(string token, string query)
    {
        _ = FindSession(token) ?? throw new UserError("Unknown session. Relaunch Blender from BG3 Mod Maker.");
        return new { total = _game.ModelCount, models = _game.FindModels(query ?? "") };
    }

    /// <summary>One of them as a file Blender can open: its meshes on the skeleton they are bound to.</summary>
    public object Model(string token, string id)
    {
        _ = FindSession(token) ?? throw new UserError("Unknown session. Relaunch Blender from BG3 Mod Maker.");
        if (id.Trim().Trim('"').EndsWith(".gr2", StringComparison.OrdinalIgnoreCase))
        {
            var file = _game.Gr2ForBlender(id);
            return new { glb = file.Glb, name = file.Name };
        }
        if (_game.CharacterModels(id) is { } character)
            return new { name = character.Name, glbs = character.Parts.Select(p => _game.GetVisualGlb(p.Id)).ToList(), parts = character.Parts.Select(p => p.Name).ToList() };
        var model = _game.ModelByIdOrName(id)
                    ?? throw new UserError("No model with that id or name is on offer. Ids are the game's visual ids (as the search lists them); child characters, private-part pieces and installed mods are not offered.");
        return new { glb = _game.GetVisualGlb(model.Id), id = model.Id, name = model.Name, label = model.Label };
    }
}
