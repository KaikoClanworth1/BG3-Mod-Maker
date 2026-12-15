using LSLib.LS;

namespace ModMaker;

public class BodyVariant
{
    /// <summary>EquipmentRace GUID: the key the game uses in an item's Equipment/Visuals map.</summary>
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string RaceId { get; set; } = "";
    public string RaceName { get; set; } = "";
    public string BodyType { get; set; } = "";
    public bool Available { get; set; }
    public bool Custom { get; set; }
    /// <summary>Asset prefix of the mesh/skeleton set this body uses, e.g. HUM_F. Bodies sharing it share a fit.</summary>
    public string? AssetPrefix { get; set; }
    /// <summary>EquipmentRace this one falls back to when an item has no visual for it.</summary>
    public string? DefaultParent { get; set; }
}

public class RaceInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Custom { get; set; }
    public string Source { get; set; } = "";
    public List<BodyVariant> Bodies { get; set; } = new();
}

public class VendorInfo
{
    public string Table { get; set; } = "";
    public string Label { get; set; } = "";
    public string Act { get; set; } = "";
}

/// <summary>One body option of a playable race and the equipment body it wears.</summary>
public class PlayableBody
{
    public string BodyType { get; set; } = "";
    /// <summary>Key of the equipment body (see <see cref="BodyVariant.Key"/>); null when it could not be resolved.</summary>
    public string? EquipmentRace { get; set; }
    public string? EquipmentLabel { get; set; }
    public bool Available { get; set; }
    public List<string> SubRaces { get; set; } = new();
}

/// <summary>A race selectable in character creation.</summary>
public class PlayableRace
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>True when the race is defined by a pak in the user's Mods folder.</summary>
    public bool Custom { get; set; }
    public string Source { get; set; } = "";
    public List<PlayableBody> Bodies { get; set; } = new();
}

/// <summary>A stock hairstyle that can be used as the starting mesh for a new one.</summary>
public class StockHair
{
    public string VisualId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Race and body combinations that offer it, e.g. "Human Female".</summary>
    public List<string> UsedBy { get; set; } = new();
}

public class Catalog
{
    /// <summary>Races a player can pick, with the equipment bodies they wear (filled on request).</summary>
    public List<PlayableRace> PlayableRaces { get; set; } = new();
    public List<RaceInfo> Races { get; set; } = new();
    public List<VendorInfo> Vendors { get; set; } = new();
}

public class GameItemInfo
{
    public string Stat { get; set; } = "";
    public string Name { get; set; } = "";
    public string Slot { get; set; } = "";
    public string Rarity { get; set; } = "";
    public string Source { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public string? Icon { get; set; }
}

public class OutfitConversion
{
    public List<string> MeshNames { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    /// <summary>The body's meshes carry region marks, so worn items can hide the skin they cover.</summary>
    public bool BodyRegions { get; set; }
    /// <summary>
    /// Meshes outside the body proper (the neck piece of the head) that wear the body skin's material and were
    /// given region marks too, so they can be drawn with the very same material as the body skin.
    /// </summary>
    public List<string> SkinSharedMeshes { get; set; } = new();
    /// <summary>Cloth physics found in the mesh: ok or warning, and what moves with what. Null when there is none.</summary>
    public (string Status, string Message)? Cloth { get; set; }
}

/// <summary>Everything the mod maker reads out of the installed game (and installed mods).</summary>
public partial class GameData
{
    // Stock equipment races -> the mesh/skeleton set they are fitted against. Races that wear another
    // race's meshes in game (elves and half-elves wear human meshes) map to that race's assets.
    private static readonly Dictionary<string, string> StockAssets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["7d73f501-f65e-46af-a13b-2cacf3985d05"] = "HUM_M",   // Human Male
        ["71180b76-5752-4a97-b71f-911a69197f58"] = "HUM_F",   // Human Female
        ["e39505f7-f576-4e70-a99e-8e29cd381a11"] = "HUM_MS",  // Human Strong Male
        ["47c0315c-7dc6-4862-b39b-8bf3a10f8b54"] = "HUM_FS",  // Human Strong Female
        ["7dd0aa66-5177-4f65-b7d7-187c02531b0b"] = "HUM_M",   // Elf/Drow Male
        ["ad21d837-2db5-4e46-8393-7d875dd71287"] = "HUM_F",   // Elf/Drow Female
        ["a0737289-ca84-4fde-bd52-25bae4fe8dea"] = "HUM_M",   // Half-Elf Male
        ["541473b3-0bf3-4e68-b1ab-d85894d96d3e"] = "HUM_F",   // Half-Elf Female
        ["6503c830-9200-409a-bd26-895738587a4a"] = "TIF_M",   // Tiefling Male
        ["cf421f4e-107b-4ae6-86aa-090419c624a5"] = "TIF_F",   // Tiefling Female
        ["f07faafa-0c6f-4f79-a049-70e96b23d51b"] = "GTY_M",   // Githyanki Male
        ["06aaae02-bb9e-4fa3-ac00-b08e13a5b0fa"] = "GTY_F",   // Githyanki Female
        ["abf674d2-2ea4-4a74-ade0-125429f69f83"] = "DWR_M",   // Dwarf Male
        ["b4a34ce7-41be-44d9-8486-938fe1472149"] = "DWR_F",   // Dwarf Female
        ["a933e2a8-aee1-4ecb-80d2-8f47b706f024"] = "HFL_M",   // Halfling Male
        ["8f00cf38-4588-433a-8175-8acdbbf33f33"] = "HFL_F",   // Halfling Female
        ["5640e766-aa53-428d-815b-6a0b4ef95aca"] = "GNO_M",   // Gnome Male
        ["c491d027-4332-4fda-948f-4a3df6772baa"] = "GNO_F",   // Gnome Female
        ["9a8bbeba-850c-402f-bac5-ff15696e6497"] = "DGB_M",   // Dragonborn Male
        ["6d38f246-15cb-48b5-9b85-378016a7a78e"] = "DGB_F",   // Dragonborn Female
        ["eb81b1de-985e-4e3a-8573-5717dc1fa15c"] = "HRC_F",   // Half-Orc Female
        ["6dd3db4f-e2db-4097-b82e-12f379f94c2e"] = "HRC_M",   // Half-Orc Male
        ["a5789cd3-ecd6-411b-a53a-368b659bc04a"] = "TIF_FS",  // Tiefling Female Strong
        ["6326d417-315c-4605-964e-d0fad73d719b"] = "TIF_FS",  // Tiefling Karlach
        ["f625476d-29ec-4a6d-9086-42209af0cf6f"] = "TIF_MS",  // Tiefling Male Strong
    };

    // Rigs whose own folder has no standing idle borrow the matching human one (same bone names).
    private static readonly Dictionary<string, string> IdleFallback = new()
    {
        ["TIF_M"] = "HUM_M", ["TIF_F"] = "HUM_F", ["TIF_MS"] = "HUM_MS", ["TIF_FS"] = "HUM_FS"
    };

    private static readonly VendorInfo[] KnownVendors =
    {
        new() { Table = "DEN_Entrance_Trade", Label = "Arron (Emerald Grove)", Act = "Act 1" },
        new() { Table = "DEN_Weaponsmith_Trade", Label = "Dammon (Emerald Grove)", Act = "Act 1" },
        new() { Table = "DEN_Volo_Trade", Label = "Volo (camp)", Act = "Act 1+" },
    };

    private static readonly string[] ModuleOrder = { "Shared", "SharedDev", "Gustav", "GustavDev", "GustavX", "Honour", "HonourX" };

    private readonly SettingsStore _settings;
    private readonly object _lock = new();
    private GameFiles? _files;
    private Catalog? _catalog;
    private Dictionary<string, BodyVariant>? _bodies;
    private Dictionary<string, string>? _pathsByFileName;
    private StatFile? _armor;
    private Dictionary<string, Node>? _templates;
    private Dictionary<string, string>? _loca;

    private readonly GameSource _source;
    public GameData(SettingsStore settings, GameSource source) { _settings = settings; _source = source; }

    public void Reset()
    {
        lock (_lock)
        {
            _files?.Dispose();
            _files = null;
            _textures?.Dispose();
            _textures = null;
            foreach (var set in _tileSets.Values) set.Set.Dispose();
            _tileSets.Clear();
            _catalog = null;
            _bodies = null;
            _pathsByFileName = null;
            _skeletons.Clear();
            _armor = null;
            _templates = null;
            _characterTemplates = null;
            _playableRaces = null;
            _visualSources = null;
            _bankNodes = null;
            _springRig = null;
            _springRigLooked = false;
            _materialTemplates = null;
            _loca = null;
        }
    }

    public GameFiles Files
    {
        get
        {
            lock (_lock)
            {
                if (_files != null) return _files;
                _files = new GameFiles(_source.Bytes(), GameLauncher.ModsDir);
                return _files;
            }
        }
    }

    private TexturePaks? _textures;

    /// <summary>The game's texture archives, opened on first use.</summary>
    public TexturePaks Textures
    {
        get
        {
            lock (_lock)
            {
                if (_textures != null) return _textures;
                return _textures = new TexturePaks(_source.Bytes());
            }
        }
    }

    /// <summary>Game path of a file known only by its file name (asset names are unique in practice).</summary>
    private string? FindByFileName(string fileName)
    {
        lock (_lock)
        {
            if (_pathsByFileName == null)
            {
                _pathsByFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in Files.Paths)
                {
                    if (!p.EndsWith(".GR2", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = p[(p.LastIndexOf('/') + 1)..];
                    // Names repeat (creatures reuse "HUM_F_Base.GR2"); the playable-race copy wins.
                    if (!_pathsByFileName.TryGetValue(name, out var existing) || AssetRank(p) < AssetRank(existing))
                        _pathsByFileName[name] = p;
                }
            }
            return _pathsByFileName.GetValueOrDefault(fileName);
        }
    }

    private static int AssetRank(string path)
    {
        var rank = path.Length;
        if (!path.Contains("/Characters/", StringComparison.OrdinalIgnoreCase)) rank += 10000;
        if (path.Contains("/_Creatures/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/Crowds/", StringComparison.OrdinalIgnoreCase)) rank += 5000;
        return rank;
    }

    private static IEnumerable<string> ModulesInLoadOrder(IEnumerable<string> modules)
    {
        var list = modules.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return list.OrderBy(m =>
        {
            var i = Array.FindIndex(ModuleOrder, o => o.Equals(m, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? ModuleOrder.Length : i;
        }).ThenBy(m => m, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Files matching Root/&lt;Module&gt;/suffix, ordered the way the game loads modules.</summary>
    private List<string> ModuleFiles(string root, string suffix)
    {
        var prefix = root + "/";
        var matches = Files.Find(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                                      p.EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase))
            .Where(p => p.Split('/').Length == suffix.Split('/').Length + 2)
            .ToDictionary(p => p.Split('/')[1], p => p, StringComparer.OrdinalIgnoreCase);
        return ModulesInLoadOrder(matches.Keys).Select(m => matches[m]).ToList();
    }

    // ------------------------------------------------------------------ races & bodies

    public Catalog GetCatalog()
    {
        lock (_lock)
        {
            if (_catalog != null) return _catalog;

            var variants = new Dictionary<string, BodyVariant>(StringComparer.OrdinalIgnoreCase);
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in ModuleFiles("Mods", "EquipmentSettings/EquipmentRaces.lsx"))
            {
                Resource res;
                try { res = Files.LoadResource(path); }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}");
                    continue;
                }
                var fromMod = Files.IsFromMod(path);
                foreach (var region in res.Regions.Values)
                {
                    foreach (var node in region.Descendants("EquipmentRace"))
                    {
                        var guid = node.Str("Guid");
                        var name = node.Str("Name");
                        if (guid == null || name == null) continue;
                        var existed = variants.ContainsKey(guid);
                        variants[guid] = new BodyVariant
                        {
                            Key = guid,
                            Label = name,
                            DefaultParent = EmptyToNull(node.Str("DefaultParent")),
                            // A stock race redefined by a mod is still a stock race.
                            Custom = fromMod && !existed && !StockAssets.ContainsKey(guid)
                        };
                        sources[guid] = path.Split('/')[1] + (fromMod ? $" ({Files.SourcePak(path)})" : "");
                    }
                }
            }

            foreach (var v in variants.Values)
            {
                v.AssetPrefix = ResolveAssetPrefix(v, variants);
                v.Available = v.AssetPrefix != null && BodyGr2(v.AssetPrefix) != null && SkeletonGr2(v.AssetPrefix) != null;
                (v.RaceName, v.BodyType) = SplitLabel(v.Label);
                v.RaceId = v.RaceName;
            }

            var catalog = new Catalog();
            foreach (var group in variants.Values.GroupBy(v => v.RaceName))
            {
                catalog.Races.Add(new RaceInfo
                {
                    Id = group.Key,
                    Name = group.Key,
                    Custom = group.All(v => v.Custom),
                    Source = string.Join(", ", group.Select(v => sources[v.Key]).Distinct()),
                    Bodies = group.OrderBy(v => BodyOrder(v.BodyType)).ToList()
                });
            }
            catalog.Races = catalog.Races.OrderBy(r => r.Custom).ThenBy(r => r.Name == "Human" ? "" : r.Name).ToList();

            var tables = TreasureTableNames();
            catalog.Vendors = KnownVendors.Where(v => tables.Contains(v.Table)).ToList();

            _bodies = variants;
            _catalog = catalog;
            return catalog;
        }
    }

    private static string? EmptyToNull(string? s) =>
        string.IsNullOrWhiteSpace(s) || s == Guid.Empty.ToString() ? null : s;

    private static string? ResolveAssetPrefix(BodyVariant v, Dictionary<string, BodyVariant> all)
    {
        // Modded equipment races inherit the assets of the stock race they declare as their parent.
        var cur = v;
        for (var depth = 0; cur != null && depth < 8; depth++)
        {
            if (StockAssets.TryGetValue(cur.Key, out var prefix)) return prefix;
            cur = cur.DefaultParent != null ? all.GetValueOrDefault(cur.DefaultParent) : null;
        }
        return null;
    }

    private static (string Race, string BodyType) SplitLabel(string label)
    {
        // "Human Strong Male", "Tiefling Female Strong", "Elf/Drow Male", "Tiefling Karlach"
        var words = label.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var strong = words.Remove("Strong");
        string? sex = null;
        foreach (var s in new[] { "Male", "Female" })
            if (words.Remove(s)) sex = s;
        if (sex == null && words.Count > 1)
        {
            sex = words[^1];
            words.RemoveAt(words.Count - 1);
        }
        var race = string.Join(' ', words).Replace("/", " / ");
        if (race.Length == 0) race = label;
        var body = (sex ?? "Body") + (strong ? " (strong)" : "");
        return (race, body);
    }

    private static int BodyOrder(string bodyType) => bodyType switch
    {
        "Female" => 0, "Male" => 1, "Female (strong)" => 2, "Male (strong)" => 3, _ => 4
    };

    public BodyVariant GetBody(string key)
    {
        GetCatalog();
        var body = _bodies!.GetValueOrDefault(key) ?? throw new UserError("That body no longer exists in the game data.");
        if (!body.Available) throw new UserError($"The base mesh for {body.Label} could not be found in the game files.");
        return body;
    }

    public IEnumerable<BodyVariant> AllBodies()
    {
        GetCatalog();
        return _bodies!.Values;
    }

    private string? BodyGr2(string prefix) => FindByFileName($"{prefix}_NKD_Body_A.GR2");

    /// <summary>
    /// The skeleton file for a body shape. The game has more than one file with the same name for some
    /// shapes (HUM_MS_Base.GR2 exists twice with different bones), so pick the one that actually
    /// contains every bone the body mesh is skinned to, and remember the choice.
    /// </summary>
    private string? SkeletonGr2(string prefix)
    {
        lock (_lock)
        {
            if (_skeletons.TryGetValue(prefix, out var known)) return known;
            var name = $"{prefix}_Base.GR2";
            var candidates = Files.Find(p => p.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(AssetRank).ToList();
            var chosen = candidates.FirstOrDefault();
            var body = BodyGr2(prefix);
            if (candidates.Count > 1 && body != null)
            {
                try
                {
                    var needed = ModelConverter.BoundBones(Extracted(body));
                    chosen = candidates.FirstOrDefault(c => needed.IsSubsetOf(ModelConverter.SkeletonBones(Extracted(c)))) ?? chosen;
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"Could not compare skeletons for {prefix}: {e.Message}");
                }
            }
            return _skeletons[prefix] = chosen;
        }
    }

    private readonly Dictionary<string, string?> _skeletons = new();

    private string? IdleGr2(string prefix)
    {
        var own = FindByFileName($"{prefix}_Rig_DFLT_IDLE_Still_Peace_01.GR2");
        if (own != null) return own;
        return IdleFallback.TryGetValue(prefix, out var fb) ? FindByFileName($"{fb}_Rig_DFLT_IDLE_Still_Peace_01.GR2") : null;
    }

    // Body shapes without a head mesh of their own borrow the nearest one.
    private static readonly Dictionary<string, string[]> HeadFallback = new()
    {
        ["TIF_MS"] = new[] { "TIF_M", "HUM_MS" }
    };

    /// <summary>A stock head for the body shape (the first by name), used as a fitting and preview reference.</summary>
    private string? HeadGr2(string prefix)
    {
        foreach (var p in new[] { prefix }.Concat(HeadFallback.GetValueOrDefault(prefix) ?? Array.Empty<string>()))
        {
            var re = new System.Text.RegularExpressions.Regex($"/{p}_NKD_Head_[A-Z]\\.GR2$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var head = Files.Find(path => re.IsMatch(path) && !path.Contains("/_Creatures/") && !path.Contains("/Crowds/"))
                .OrderBy(path => path[(path.LastIndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (head != null) return head;
        }
        return null;
    }

    /// <summary>The head as a GLB, or null when the game has none we can convert for this body.</summary>
    public string? GetHeadGlb(string bodyKey)
    {
        var prefix = GetBody(bodyKey).AssetPrefix!;
        var glb = CachePath("heads", prefix + ".glb");
        var failed = glb + ".failed";
        lock (_lock)
        {
            if (File.Exists(failed)) return null;
            var head = HeadGr2(prefix);
            if (head == null) return null;
            try
            {
                if (!File.Exists(glb)) ModelConverter.Gr2ToGlb(Extracted(head), glb, dropLods: true);
                return WithStockLook(glb, VisualIdForFile(head));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Head conversion failed for {prefix}: {e.Message}");
                Directory.CreateDirectory(Path.GetDirectoryName(failed)!);
                File.WriteAllText(failed, e.ToString());
                return null;
            }
        }
    }

    // ------------------------------------------------------------------ cached conversions

    private static string CachePath(params string[] parts) =>
        Path.Combine(new[] { SettingsStore.CacheDir }.Concat(parts).ToArray());

    /// <summary>Extract a game file into the cache once and return its local path.</summary>
    private string Extracted(string gamePath)
    {
        var local = CachePath("game", gamePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(local)) Files.ExtractTo(gamePath, local);
        return local;
    }

    public string GetSkeletonGr2(string bodyKey) => Extracted(SkeletonGr2(GetBody(bodyKey).AssetPrefix!)!);

    private readonly Dictionary<string, float?> _headHeights = new();

    /// <summary>Height of any joint of the body's skeleton in its rest pose, or null if unknown.</summary>
    public float? JointHeight(string bodyKey, string bone)
    {
        var prefix = GetBody(bodyKey).AssetPrefix;
        if (prefix == null) return null;
        lock (_lock)
        {
            try
            {
                var skeleton = SkeletonGr2(prefix);
                return skeleton == null ? null : ModelConverter.BoneHeight(Extracted(skeleton), bone);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Could not measure {bone} of the {prefix} skeleton: {e.Message}");
                return null;
            }
        }
    }

    /// <summary>Height of the body's head joint in metres (how tall its skeleton stands), or null if unknown.</summary>
    public float? HeadHeight(string bodyKey)
    {
        var prefix = GetBody(bodyKey).AssetPrefix;
        if (prefix == null) return null;
        lock (_lock)
        {
            if (_headHeights.TryGetValue(prefix, out var known)) return known;
            float? height = null;
            try
            {
                var skeleton = SkeletonGr2(prefix);
                if (skeleton != null) height = ModelConverter.BoneHeight(Extracted(skeleton), "Head_M");
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Could not measure the {prefix} skeleton: {e.Message}");
            }
            return _headHeights[prefix] = height;
        }
    }

    /// <summary>The naked base body (with its full skeleton) as a GLB for Blender and the preview.</summary>
    public string GetBodyGlb(string bodyKey)
    {
        var prefix = GetBody(bodyKey).AssetPrefix!;
        var glb = CachePath("bodies", prefix + ".glb");
        lock (_lock)
        {
            if (!File.Exists(glb))
            {
                Convert(() => ModelConverter.Gr2ToGlb(Extracted(BodyGr2(prefix)!), glb, Extracted(SkeletonGr2(prefix)!), dropLods: true),
                    $"the {prefix} body mesh");
            }
        }
        return WithStockLook(glb, VisualIdForFile(BodyGr2(prefix)!));
    }

    /// <summary>Standing idle for the body's rig, or null when the game has none we can use.</summary>
    public string? GetIdleAnimationGlb(string bodyKey)
    {
        var prefix = GetBody(bodyKey).AssetPrefix!;
        var idle = IdleGr2(prefix);
        if (idle == null) return null;
        var glb = CachePath("anims", prefix + "_idle.glb");
        var failed = glb + ".failed";
        lock (_lock)
        {
            if (File.Exists(failed)) return null;
            if (!File.Exists(glb))
            {
                try
                {
                    ModelConverter.AnimationToGlb(Extracted(idle), glb, Extracted(SkeletonGr2(prefix)!));
                }
                catch (Exception e)
                {
                    // The preview still works in bind pose; remember the failure instead of retrying every request.
                    Console.Error.WriteLine($"Idle animation conversion failed for {prefix}: {e.Message}");
                    Directory.CreateDirectory(Path.GetDirectoryName(failed)!);
                    File.WriteAllText(failed, e.ToString());
                    return null;
                }
            }
        }
        return glb;
    }

    /// <summary>Blender GLB -> game GR2 (on the game's skeleton) -> GLB again for an honest preview.</summary>
    /// <param name="ownSkeleton">A skeleton made for this mesh (a race body with its own proportions) instead of the body's stock one.</param>
    /// <param name="bodyRegions">For a race's own body: which of its meshes get the base body's region marks, so clothing can hide what it covers.</param>
    /// <param name="regionsFile">Body areas set by hand in Blender (a JSON list of x, y, z, region), if any.</param>
    public OutfitConversion ConvertOutfit(string bodyKey, string glbIn, string gr2Out, string previewGlb, string? ownSkeleton = null,
        Func<string, bool>? bodyRegions = null, string? regionsFile = null, string? clothFile = null)
    {
        using var prof_ = Prof.Time("ConvertOutfit");
        var skeleton = ownSkeleton ?? GetSkeletonGr2(bodyKey);
        var result = new OutfitConversion();
        var tagged = Path.Combine(Path.GetDirectoryName(gr2Out)!, "outfit_lslib.glb");
        // Colour layers the model brought along are not marks of ours; they go before any are written.
        try
        {
            var clean = Path.Combine(Path.GetDirectoryName(gr2Out)!, "clean.glb");
            if (ModelConverter.WithoutColors(glbIn, clean)) glbIn = clean;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not remove the exported vertex colours: {e.Message}");
        }
        var painted = false;
        if (bodyRegions != null)
        {
            try
            {
                var prefix = GetBody(bodyKey).AssetPrefix!;
                GetBodyGlb(bodyKey); // makes sure the plain file exists
                var marked = Path.Combine(Path.GetDirectoryName(gr2Out)!, "regions.glb");
                var chosen = regionsFile != null && File.Exists(regionsFile)
                    ? System.Text.Json.JsonSerializer.Deserialize<List<float[]>>(File.ReadAllText(regionsFile))
                    : null;
                // A private part is one area as a whole: every outfit that hides that area hides all of it.
                var privateMark = (byte)BodyRegionValues.GetValueOrDefault("Private_Parts", 40);
                // The skin of the body usually runs on into the head's meshes (the neck). Skin with region
                // marks is drawn by another shader than skin without, and where the two meet the difference
                // shows as a line across the neck. So a mesh outside the body that wears the same material as
                // the body skin gets marks too: all "no area", it is never hidden.
                var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var wears = ModelConverter.GlbMeshMaterials(glbIn);
                    var skin = wears.Where(w => bodyRegions(w.Key) && !ModBuilder.IsPrivateMesh(w.Key)).Select(w => w.Value)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var (mesh, material) in wears)
                        if (!bodyRegions(mesh) && !ModBuilder.IsHairMesh(mesh) && !ModelConverter.IsPhysicsMesh(mesh) && skin.Contains(material))
                            shared.Add(mesh);
                }
                catch (Exception e) { Console.Error.WriteLine($"Could not read which meshes share the body skin: {e.Message}"); }
                if (ModelConverter.PaintBodyRegions(glbIn, CachePath("bodies", prefix + ".glb"), marked, name => bodyRegions(name) || shared.Contains(name), chosen,
                        name => ModBuilder.IsPrivateMesh(name) ? privateMark : shared.Contains(name) ? (byte)0 : null) > 0)
                {
                    glbIn = marked;
                    painted = true;
                    result.SkinSharedMeshes = shared.ToList();
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Body regions could not be marked: {e.Message}");
            }
            if (!painted) result.Warnings.Add("The body's regions could not be marked, so clothing will not hide the skin under it.");
        }
        result.BodyRegions = painted;
        // Cloth physics painted in Blender: how freely each vertex moves goes into the red vertex colour.
        var clothPainted = new List<string>();
        if (clothFile != null && File.Exists(clothFile))
        {
            try
            {
                var paints = System.Text.Json.JsonSerializer.Deserialize<List<ClothPaint>>(File.ReadAllText(clothFile)) ?? new();
                var clothGlb = Path.Combine(Path.GetDirectoryName(gr2Out)!, "cloth.glb");
                clothPainted = ModelConverter.PaintCloth(glbIn, clothGlb, paints);
                if (clothPainted.Count > 0) glbIn = clothGlb;
                else if (paints.Any(p => p.Points.Count > 0))
                {
                    var drawn = paints.Where(p => p.Points.Count > 0 && !ModelConverter.IsPhysicsMesh(p.Mesh)).Select(p => p.Mesh).ToList();
                    result.Warnings.Add(drawn.Count > 0
                        ? $"{string.Join(", ", drawn)} has a Physics vertex group but there is no physics mesh (a simple mesh named “Physics…”) for it to follow, so cloth physics was left off: it is worn as ordinary, still clothing."
                        : "There is a physics mesh but no drawn mesh has a Physics vertex group, so cloth physics was left off.");
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Cloth physics could not be written: {e}");
                result.Warnings.Add("The physics weights could not be written, so the item will not move on its own.");
            }
        }
        try
        {
            var plainGlb = Path.Combine(Path.GetDirectoryName(gr2Out)!, "nocloth.glb");
            var cleared = ModelConverter.ClearOrphanCloth(glbIn, plainGlb);
            if (cleared.Count > 0)
            {
                glbIn = plainGlb;
                result.Warnings.Add($"{string.Join(", ", cleared)} came from a game item that moves as cloth, but its physics mesh is not part of this item, so it is worn as ordinary, still clothing. (Left marked as cloth, the game would crash when the item is worn.)");
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not check the cloth marks: {e.Message}");
        }
        try
        {
            // (no warning: it is simply how the item should be; nothing for the user to do)
            var allDistances = Path.Combine(Path.GetDirectoryName(gr2Out)!, "nolod.glb");
            if (ModelConverter.ClearDetailLevels(glbIn, allDistances).Count > 0) glbIn = allDistances;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not clear the detail-level distances: {e.Message}");
        }
        Convert(() => ModelConverter.AddLsLibMetadata(glbIn, GetBodyGlb(bodyKey), tagged), "the exported file");
        Convert(() => ModelConverter.GlbToGr2(tagged, gr2Out, skeleton), "the mesh to the game's GR2 format");
        try { result.Cloth = ModelConverter.ClothSummary(gr2Out, clothPainted); }
        catch (Exception e) { Console.Error.WriteLine($"Cloth physics could not be checked: {e.Message}"); }
        try { ModelConverter.FixBoneBounds(gr2Out); }
        catch (Exception e) { Console.Error.WriteLine($"Could not complete the bone bounds of {gr2Out}: {e.Message}"); }
        try
        {
            try
            {
                // Identical vertices merged first (they trip LSLib's glTF exporter) and the shape keys
                // written light: quick, and a small file for the browser.
                ModelConverter.Gr2ToPreviewGlb(gr2Out, previewGlb);
            }
            catch (Exception first)
            {
                Console.Error.WriteLine($"The light preview could not be written ({first.Message}); writing it the plain way.");
                try { ModelConverter.Gr2ToGlb(gr2Out, previewGlb); }
                catch (Exception) { ModelConverter.Gr2ToPreviewGlb(gr2Out, previewGlb, lightShapeKeys: false); }
            }
        }
        catch (Exception e)
        {
            // LSLib's GR2 -> glTF step trips over meshes with vertices it considers identical. The game
            // file is unaffected; show the file Blender exported instead of the round-tripped one.
            Console.Error.WriteLine($"Preview round trip failed, using the exported file: {e.Message}");
            File.Copy(tagged, previewGlb, true);
            result.Warnings.Add("The preview shows the mesh as Blender exported it; reading the game file back for the preview failed. The game file itself was written.");
        }
        result.MeshNames = ModelConverter.MeshNames(gr2Out);
        if (result.MeshNames.Count == 0) throw new UserError("The exported file contains no meshes.");
        return result;
    }

    private static void Convert(Action action, string what)
    {
        try { action(); }
        catch (UserError) { throw; }
        catch (Exception e)
        {
            throw new UserError($"Could not convert {what}: {e.Message}");
        }
    }

    // ------------------------------------------------------------------ stats, templates, text

    public StatFile ArmorStats
    {
        get
        {
            lock (_lock)
            {
                if (_armor != null) return _armor;
                var stats = new StatFile();
                foreach (var path in ModuleFiles("Public", "Stats/Generated/Data/Armor.txt"))
                    stats.Merge(Files.ReadAllText(path), path.Split('/')[1]);
                return _armor = stats;
            }
        }
    }

    public StatEntry? FindStat(string dataFile, string name)
    {
        var stats = new StatFile();
        foreach (var path in ModuleFiles("Public", $"Stats/Generated/Data/{dataFile}"))
            stats.Merge(Files.ReadAllText(path), path.Split('/')[1]);
        return stats.Entries.GetValueOrDefault(name);
    }

    private HashSet<string> TreasureTableNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in ModuleFiles("Public", "Stats/Generated/TreasureTable.txt"))
        {
            foreach (var line in Files.ReadAllText(path).Split('\n'))
            {
                var t = line.Trim();
                if (!t.StartsWith("new treasuretable")) continue;
                var a = t.IndexOf('"');
                var b = t.LastIndexOf('"');
                if (a >= 0 && b > a) names.Add(t.Substring(a + 1, b - a - 1));
            }
        }
        return names;
    }

    /// <summary>Item root templates (type "item") from every module, keyed by MapKey.</summary>
    public Dictionary<string, Node> Templates
    {
        get
        {
            lock (_lock)
            {
                if (_templates != null) return _templates;
                var map = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
                var characters = new Dictionary<string, CharacterTemplate>(StringComparer.OrdinalIgnoreCase);
                // The game keeps templates in _merged.lsf; mods often ship one .lsf or .lsx per template.
                var templateFiles = Files.Find(p =>
                    {
                        var parts = p.Split('/');
                        return parts.Length == 4 && parts[0].Equals("Public", StringComparison.OrdinalIgnoreCase) &&
                               parts[2].Equals("RootTemplates", StringComparison.OrdinalIgnoreCase) &&
                               (p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".lsx", StringComparison.OrdinalIgnoreCase));
                    })
                    .GroupBy(p => p.Split('/')[1], StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);
                foreach (var path in ModulesInLoadOrder(templateFiles.Keys).SelectMany(m => templateFiles[m]))
                {
                    Resource res;
                    try { res = Files.LoadResource(path); }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}");
                        continue;
                    }
                    foreach (var region in res.Regions.Values)
                    {
                        foreach (var obj in region.Kids("GameObjects"))
                        {
                            var key = obj.Str("MapKey");
                            if (key == null) continue;
                            var type = obj.Str("Type");
                            if (type == "item") map[key] = obj;
                            else if (type == "character")
                            {
                                // Only what race discovery needs; character templates are large and numerous.
                                characters[key] = new CharacterTemplate(
                                    EmptyToNull(obj.Str("ParentTemplateId")), EmptyToNull(obj.Str("EquipmentRace")), obj.Str("Name"), obj);
                            }
                        }
                    }
                }
                _characterTemplates = characters;
                return _templates = map;
            }
        }
    }

    private record CharacterTemplate(string? Parent, string? EquipmentRace, string? Name, Node Node);

    /// <summary>A character root template (e.g. the one a character-creation preset starts from), or null.</summary>
    public Node? CharacterTemplateNode(string templateId)
    {
        lock (_lock)
        {
            _ = Templates;
            return _characterTemplates!.TryGetValue(templateId, out var t) ? t.Node : null;
        }
    }
    private Dictionary<string, CharacterTemplate>? _characterTemplates;

    /// <summary>The equipment body a character template wears, following its parent templates.</summary>
    private string? EquipmentRaceOf(string templateId)
    {
        _ = Templates; // loads character templates too
        var id = templateId;
        for (var depth = 0; id != null && depth < 16; depth++)
        {
            if (!_characterTemplates!.TryGetValue(id, out var t)) return null;
            if (t.EquipmentRace != null) return t.EquipmentRace;
            id = t.Parent;
        }
        return null;
    }

    private Dictionary<string, string>? _visualSources;

    /// <summary>Mesh file of every character visual (hair, heads, clothing), by VisualBank resource id.</summary>
    private Dictionary<string, string> VisualSources
    {
        get
        {
            lock (_lock)
            {
                if (_visualSources != null) return _visualSources;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (id, node) in BankNodes)
                {
                    var source = node.Str("SourceFile");
                    if (node.Children.ContainsKey("Objects") && !string.IsNullOrEmpty(source) &&
                        source.EndsWith(".GR2", StringComparison.OrdinalIgnoreCase))
                        map[id] = source;
                }
                return _visualSources = map;
            }
        }
    }

    /// <summary>Stock hairstyles offered to the given races in character creation, one entry per mesh.</summary>
    public List<StockHair> StockHairs(IEnumerable<string> raceIds)
    {
        var wanted = raceIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loca = Loca;
        var races = GetPlayableRaces().ToDictionary(r => r.Id, r => r.Name, StringComparer.OrdinalIgnoreCase);
        var sources = VisualSources;
        var result = new Dictionary<string, StockHair>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in DefinitionNodes("CharacterCreation/CharacterCreationAppearanceVisuals.lsx", "CharacterCreationAppearanceVisual"))
        {
            if (option.Str("SlotName") != "Hair") continue;
            var raceId = option.Str("RaceUUID");
            var visual = option.Str("VisualResource");
            if (raceId == null || visual == null || !wanted.Contains(raceId) || !sources.ContainsKey(visual)) continue;
            var body = (option.Str("BodyType") == "1" ? "Female" : "Male") + (option.Str("BodyShape") == "1" ? " (strong)" : "");
            var who = $"{races.GetValueOrDefault(raceId, "?")} {body}";
            if (result.TryGetValue(visual, out var existing))
            {
                if (!existing.UsedBy.Contains(who)) existing.UsedBy.Add(who);
                continue;
            }
            var handle = option.Str("DisplayName");
            var name = handle != null && loca.TryGetValue(handle, out var text) && text.Length > 0
                ? text
                : Path.GetFileNameWithoutExtension(sources[visual]);
            result[visual] = new StockHair { VisualId = visual, Name = name, UsedBy = { who } };
        }
        return result.Values.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.UsedBy[0]).ToList();
    }

    /// <summary>A stock character visual's mesh as a GLB (its own skeleton, top detail level only).</summary>
    public string GetVisualGlb(string visualId)
    {
        if (!VisualSources.TryGetValue(visualId, out var source))
            throw new UserError("That hairstyle is no longer in the game data. Pick another template.");
        var glb = CachePath("visuals", visualId + ".glb");
        lock (_lock)
        {
            if (!File.Exists(glb))
                Convert(() => ModelConverter.Gr2ToGlb(Extracted(source), glb, dropLods: true), "the template hair");
        }
        return WithStockLook(glb, visualId);
    }

    public string? EquipmentRaceOfTemplate(string templateId)
    {
        lock (_lock) return EquipmentRaceOf(templateId);
    }

    /// <summary>
    /// Races a player can pick in character creation, stock and from installed mods, with the equipment
    /// body each of their body options wears. A race counts as modded when a mod pak defines it.
    /// </summary>
    public List<PlayableRace> GetPlayableRaces()
    {
        GetCatalog();
        lock (_lock)
        {
            if (_playableRaces != null) return _playableRaces;
            var loca = Loca;

            // Race definitions: later modules override earlier ones.
            var races = new Dictionary<string, (string Name, string? Handle, string? Parent, string Source, bool FromMod)>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in ModuleFiles("Public", "Races/Races.lsx"))
            {
                Resource res;
                try { res = Files.LoadResource(path); }
                catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}"); continue; }
                var fromMod = Files.IsFromMod(path);
                foreach (var race in res.Regions.Values.SelectMany(r => r.Descendants("Race")))
                {
                    var uuid = race.Str("UUID");
                    if (uuid == null) continue;
                    // A mod that only tweaks a stock race does not make it a modded race.
                    var modded = fromMod && !(races.TryGetValue(uuid, out var prev) && !prev.FromMod);
                    races[uuid] = (race.Str("Name") ?? uuid, race.Str("DisplayName"), EmptyToNull(race.Str("ParentGuid")),
                        path.Split('/')[1] + (fromMod ? $" ({Files.SourcePak(path)})" : ""), modded);
                }
            }

            string RaceName(string uuid)
            {
                if (!races.TryGetValue(uuid, out var r)) return uuid;
                return r.Handle != null && loca.TryGetValue(r.Handle, out var text) && text.Length > 0 ? text : r.Name;
            }

            var result = new Dictionary<string, PlayableRace>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in ModuleFiles("Public", "CharacterCreationPresets/CharacterCreationPresets.lsx"))
            {
                Resource res;
                try { res = Files.LoadResource(path); }
                catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}"); continue; }
                var fromMod = Files.IsFromMod(path);
                foreach (var preset in res.Regions.Values.SelectMany(r => r.Descendants("CharacterCreationPreset")))
                {
                    var raceId = EmptyToNull(preset.Str("RaceUUID"));
                    var template = EmptyToNull(preset.Str("RootTemplate"));
                    if (raceId == null || template == null) continue;
                    var subRaceId = EmptyToNull(preset.Str("SubRaceUUID"));
                    var female = preset.Str("BodyType") == "1";
                    var strong = preset.Str("BodyShape") == "1";
                    var bodyLabel = (female ? "Female" : "Male") + (strong ? " (strong)" : "");

                    if (!result.TryGetValue(raceId, out var race))
                    {
                        races.TryGetValue(raceId, out var def);
                        race = new PlayableRace
                        {
                            Id = raceId,
                            Name = RaceName(raceId),
                            Custom = def.FromMod || (fromMod && !races.ContainsKey(raceId)),
                            Source = def.Source ?? path.Split('/')[1]
                        };
                        result[raceId] = race;
                    }

                    var equipment = EquipmentRaceOf(template);
                    BodyVariant? variant = null;
                    if (equipment != null && !_bodies!.TryGetValue(equipment, out variant))
                    {
                        // The mod gave its race an equipment body of its own without describing it. Register
                        // it, fitted against the human body of the same build until told otherwise.
                        var prefix = "HUM_" + (female ? "F" : "M") + (strong ? "S" : "");
                        variant = new BodyVariant
                        {
                            Key = equipment,
                            Label = $"{race.Name} {bodyLabel}",
                            RaceId = race.Name,
                            RaceName = race.Name,
                            BodyType = bodyLabel,
                            Custom = true,
                            AssetPrefix = prefix,
                            Available = BodyGr2(prefix) != null && SkeletonGr2(prefix) != null
                        };
                        _bodies[equipment] = variant;
                        var group = _catalog!.Races.FirstOrDefault(r => r.Id == race.Name);
                        if (group == null)
                        {
                            group = new RaceInfo { Id = race.Name, Name = race.Name, Custom = true, Source = race.Source };
                            _catalog.Races.Add(group);
                        }
                        group.Bodies.Add(variant);
                    }

                    var subRace = subRaceId != null ? RaceName(subRaceId) : null;
                    var existing = race.Bodies.FirstOrDefault(b => b.BodyType == bodyLabel && b.EquipmentRace == equipment);
                    if (existing == null)
                    {
                        existing = new PlayableBody
                        {
                            BodyType = bodyLabel,
                            EquipmentRace = equipment,
                            EquipmentLabel = variant?.Label,
                            Available = variant?.Available ?? false
                        };
                        race.Bodies.Add(existing);
                    }
                    if (subRace != null && !existing.SubRaces.Contains(subRace)) existing.SubRaces.Add(subRace);
                }
            }

            return _playableRaces = result.Values
                .OrderBy(r => r.Custom ? 0 : 1).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    private List<PlayableRace>? _playableRaces;

    /// <summary>Nodes with a given name from one definition file of every module, in load order.</summary>
    private IEnumerable<Node> DefinitionNodes(string relativePath, string nodeName)
    {
        foreach (var path in ModuleFiles("Public", relativePath))
        {
            Resource res;
            try { res = Files.LoadResource(path); }
            catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}"); continue; }
            foreach (var node in res.Regions.Values.SelectMany(r => r.Descendants(nodeName))) yield return node;
        }
    }

    /// <summary>The definition of a race (the last module to define it wins), or null.</summary>
    public Node? RaceDefinition(string raceId) =>
        DefinitionNodes("Races/Races.lsx", "Race")
            .LastOrDefault(r => string.Equals(r.Str("UUID"), raceId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Character-creation presets (one per selectable body) of a race.</summary>
    public List<Node> RacePresets(string raceId) =>
        DefinitionNodes("CharacterCreationPresets/CharacterCreationPresets.lsx", "CharacterCreationPreset")
            .Where(p => string.Equals(p.Str("RaceUUID"), raceId, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Appearance options (heads, hair, beards, horns...) offered to a race in character creation.</summary>
    public List<Node> RaceAppearanceVisuals(string raceId) =>
        DefinitionNodes("CharacterCreation/CharacterCreationAppearanceVisuals.lsx", "CharacterCreationAppearanceVisual")
            .Where(p => string.Equals(p.Str("RaceUUID"), raceId, StringComparison.OrdinalIgnoreCase)).ToList();

    public Dictionary<string, string> Loca
    {
        get
        {
            lock (_lock)
            {
                if (_loca != null) return _loca;
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                var bytes = _source.Bytes();
                const string pak = "Data/Localization/English.pak";
                if (bytes.Exists(pak))
                {
                    try
                    {
                        foreach (var file in PakFile.Open(bytes, pak).Files.Where(f => f.Name.EndsWith(".loca", StringComparison.OrdinalIgnoreCase) && !f.IsDeletion))
                        {
                            using var ms = new MemoryStream(file.Read());
                            foreach (var e in LocaUtils.Load(ms, LocaFormat.Loca).Entries) map[e.Key] = e.Text;
                        }
                    }
                    catch (UserError) { throw; }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine($"Could not read English localization: {e.Message}");
                    }
                }
                // Installed mods carry their own text (race names, item names) inside their paks.
                foreach (var path in Files.Find(p => p.StartsWith("Localization/English/", StringComparison.OrdinalIgnoreCase) &&
                                                     p.EndsWith(".loca", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    try
                    {
                        using var ms = new MemoryStream(Files.ReadAllBytes(path));
                        foreach (var e in LocaUtils.Load(ms, LocaFormat.Loca).Entries) map[e.Key] = e.Text;
                    }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}");
                    }
                }
                return _loca = map;
            }
        }
    }

    /// <summary>
    /// The texture the character shaders use for blood (red channel) and dirt (green channel) when a
    /// character gets bloodied or dirty, as a PNG for the preview and Blender. Null if it cannot be read.
    /// </summary>
    public string? GetSplatterPng()
    {
        const string gamePath = "Generated/Public/Shared/Assets/Characters/_Models/_SharedAssets/SHARED_Skin/Resources/CHAR_Creature_Splatter.DDS";
        var png = CachePath("overlays", "splatter.png");
        lock (_lock)
        {
            if (File.Exists(png)) return png;
            try
            {
                // Texture paks are not part of the normal index (they are huge); open the one that holds it.
                foreach (var pakName in new[] { "Textures.pak", "Gustav_Textures.pak" })
                {
                    var bytes = _source.Bytes();
                    var pak = "Data/" + pakName;
                    if (!bytes.Exists(pak)) continue;
                    var file = PakFile.Open(bytes, pak).Files.Find(f => string.Equals(f.Name, gamePath, StringComparison.OrdinalIgnoreCase) && !f.IsDeletion);
                    if (file == null) continue;
                    Icons.DdsToPng(file.Read(), png, 1024);
                    return png;
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Could not read the splatter texture: {e.Message}");
            }
            return null;
        }
    }

    private Dictionary<string, Node>? _materialTemplates;

    /// <summary>
    /// One stock character material per plain (non virtual-texture) shader, used as the pattern for new
    /// materials so every parameter the shader expects is present. Keyed by shader file name without
    /// extension, e.g. CHAR_BASE_AlphaTest.
    /// </summary>
    public Dictionary<string, Node> MaterialTemplates
    {
        get
        {
            lock (_lock)
            {
                if (_materialTemplates != null) return _materialTemplates;
                const string shaderDir = "Public/Shared/Assets/Materials/Characters/";
                var wanted = new[] { "basecolor", "normalmap", "physicalmap" };
                var banks = Files.Find(p => p.Contains("/Content/Assets/Characters/", StringComparison.OrdinalIgnoreCase) &&
                                            p.EndsWith("/_merged.lsf", StringComparison.OrdinalIgnoreCase) &&
                                            (p.Contains("_Clothing") || p.Contains("_Armor")))
                    .OrderBy(p => p.Contains("/Humans/") ? 0 : 1).ThenBy(p => p, StringComparer.Ordinal).ToList();

                var found = new Dictionary<string, (Node Node, int Score)>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in banks)
                {
                    Resource res;
                    try { res = Files.LoadResource(path); }
                    catch { continue; }
                    if (!res.Regions.TryGetValue("MaterialBank", out var bank)) continue;
                    foreach (var mat in bank.Kids("Resource"))
                    {
                        var shader = mat.Str("SourceFile") ?? "";
                        if (!shader.StartsWith(shaderDir, StringComparison.OrdinalIgnoreCase)) continue;
                        var name = Path.GetFileNameWithoutExtension(shader);
                        if (name.EndsWith("_VT", StringComparison.OrdinalIgnoreCase) || name.Contains("_VT_")) continue;
                        var textures = mat.Kids("Texture2DParameters").ToList();
                        var names = textures.Select(t => t.Str("ParameterName")).ToHashSet();
                        if (!wanted.All(names.Contains)) continue;
                        // Prefer a material that does not use a dye mask: nothing to undo when cloning it.
                        var mask = textures.FirstOrDefault(t => t.Str("ParameterName") == "MSKColor");
                        var score = mask == null || mask.Str("Enabled") != "True" ? 1 : 0;
                        if (!found.TryGetValue(name, out var cur) || score > cur.Score) found[name] = (mat, score);
                    }
                }
                if (found.Count == 0)
                    throw new UserError("No stock character material on a plain (non virtual-texture) shader was found in the game data.");
                var map = found.ToDictionary(f => f.Key, f => f.Value.Node, StringComparer.OrdinalIgnoreCase);
                // Skin that glows and still hides under clothing (SkinGlow.cs); it has no base colour texture.
                if (FindSkinGlowTemplate() is { } skinGlow) map[SkinGlowShader] = skinGlow;
                return _materialTemplates = map;
            }
        }
    }
    /// <summary>Icons of stock items of the same kind that have a full-size picture in the game files.</summary>
    public List<StockIcon> StockIcons(ItemKind kind, string query)
    {
        var slot = SlotFor(kind);
        var stats = ArmorStats;
        var templates = Templates;
        var loca = Loca;
        var q = query.Trim();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<StockIcon>();
        foreach (var e in stats.Ordered)
        {
            if (stats.Resolve(e, "Slot") != slot) continue;
            var templateId = stats.Resolve(e, "RootTemplate");
            if (templateId == null || !templates.TryGetValue(templateId, out var t)) continue;
            var icon = t.Str("Icon");
            if (string.IsNullOrEmpty(icon) || !Files.Exists(Icons.TooltipPath(icon))) continue;
            var name = "";
            var handle = t.Str("DisplayName");
            if (handle != null && loca.TryGetValue(handle, out var text)) name = text;
            if (q.Length > 0 && !name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !icon.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(icon)) continue;
            result.Add(new StockIcon { Icon = icon, Name = name });
        }
        return result;
    }

    public static string SlotFor(ItemKind kind) => kind switch
    {
        ItemKind.Outfit => "VanityBody",
        ItemKind.Armor => "Breast",
        ItemKind.Helmet => "Helmet",
        ItemKind.Gloves => "Gloves",
        ItemKind.Boots => "Boots",
        ItemKind.Cloak => "Cloak",
        ItemKind.Underwear => "Underwear",
        ItemKind.Hair => "(none)", // not an inventory item, so no stock item shares a slot with it
        _ => "Breast"
    };

    public List<GameItemInfo> FindItems(ItemKind kind, string query)
    {
        var slot = SlotFor(kind);
        var stats = ArmorStats;
        var templates = Templates;
        var loca = Loca;
        var q = query.Trim();
        var result = new List<GameItemInfo>();
        foreach (var e in stats.Ordered)
        {
            if (e.Name.StartsWith('_')) continue; // abstract base entries
            if (stats.Resolve(e, "Slot") != slot) continue;
            var name = "";
            string? icon = null;
            var templateId = stats.Resolve(e, "RootTemplate");
            if (templateId != null && templates.TryGetValue(templateId, out var t))
            {
                var handle = t.Str("DisplayName");
                if (handle != null) loca.TryGetValue(handle, out name!);
                icon = t.Str("Icon");
            }
            name ??= "";
            if (q.Length > 0 && !name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(new GameItemInfo
            {
                Stat = e.Name,
                Name = name,
                Slot = slot,
                Rarity = stats.Resolve(e, "Rarity") ?? "Common",
                Source = e.Source,
                TemplateId = templateId ?? "",
                Icon = icon
            });
            if (result.Count >= 300) break;
        }
        return result;
    }
}
