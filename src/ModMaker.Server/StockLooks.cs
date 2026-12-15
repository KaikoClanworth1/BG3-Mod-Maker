using LSLib.LS;

namespace ModMaker;

/// <summary>One texture slot of a stock material, resolved to where its pixels live.</summary>
public class StockTexture
{
    public string Parameter { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Path of a plain DDS in the texture archives, or null for a virtual texture.</summary>
    public string? Dds { get; set; }
    /// <summary>Virtual texture file hash (GTexFileName), or null for a plain texture.</summary>
    public string? GTex { get; set; }
}

/// <summary>The material one mesh of a stock visual is drawn with.</summary>
public class StockMaterial
{
    public string Mesh { get; set; } = "";
    public string MaterialId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Shader { get; set; } = "";
    public List<StockTexture> Textures { get; set; } = new();
    public Dictionary<string, float[]> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public partial class GameData
{
    private Dictionary<string, Node>? _bankNodes;

    /// <summary>Every visual, material, texture and virtual-texture resource of the character banks, by id.</summary>
    private Dictionary<string, Node> BankNodes
    {
        get
        {
            lock (_lock)
            {
                if (_bankNodes != null) return _bankNodes;
                var map = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in Files.Find(p => (p.Contains("/Content/Assets/Characters/", StringComparison.OrdinalIgnoreCase) ||
                                                      p.Contains("/Content/[PAK]_CharacterVisuals/", StringComparison.OrdinalIgnoreCase)) &&
                                                     p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    Resource res;
                    try { res = Files.LoadResource(path); }
                    catch { continue; }
                    foreach (var bank in new[] { "VisualBank", "MaterialBank", "TextureBank", "VirtualTextureBank", "CharacterVisualBank", "SkeletonBank", "PhysicsBank" })
                    {
                        if (!res.Regions.TryGetValue(bank, out var region)) continue;
                        foreach (var node in region.Kids("Resource"))
                        {
                            var id = node.Str("ID");
                            if (id != null) map[id] = node;
                        }
                    }
                }
                return _bankNodes = map;
            }
        }
    }

    private (Node Params, Node Entry)? _clothTemplate;
    private bool _clothTemplateLooked;

    /// <summary>
    /// The cloth settings and the "which physics points each vertex follows" entry of one of the game's
    /// own clothes, to copy for a mod's: every setting and its type then is what the game expects.
    /// </summary>
    public (Node Params, Node Entry)? ClothTemplate()
    {
        lock (_lock)
        {
            if (_clothTemplateLooked) return _clothTemplate;
            _clothTemplateLooked = true;
            foreach (var node in BankNodes.Values)
            {
                var settings = node.Kids("ClothParams").FirstOrDefault();
                var entry = node.Kids("ClothProxyMapping").SelectMany(m => m.Kids("Object"))
                    .FirstOrDefault(o => o.Kids("MapValue").SelectMany(v => v.Kids("Object")).Any());
                if (settings == null || entry == null) continue;
                _clothTemplate ??= (settings, entry);
                // A plain robe skirt: settings that suit most clothing.
                if (node.Str("Name") == "HUM_M_CLT_Robe_Caretaker_Body")
                {
                    _clothTemplate = (settings, entry);
                    break;
                }
            }
            return _clothTemplate;
        }
    }

    /// <summary>A visual, material, texture or character-visual resource of the character banks, or null.</summary>
    /// <summary>Stock visuals that carry cloth physics, counted by slot, with a few names of each (for comparing with what a mod writes).</summary>
    public object ClothSlots() => BankNodes.Values
        .Where(n => n.Kids("ClothParams").Any())
        .GroupBy(n => n.Str("Slot") ?? "")
        .OrderByDescending(g => g.Count())
        .Select(g => new
        {
            slot = g.Key, count = g.Count(),
            examples = g.Take(6).Select(n => new
            {
                name = n.Str("Name"), skeleton = n.Str("SkeletonResource"), collider = n.Str("ClothColliderResourceID"),
                softbody = n.Str("SoftbodyResourceID"), materialType = n.Str("MaterialType"), remap = n.Str("NeedsSkeletonRemap")
            })
        }).ToList();

    public Node? BankNode(string? id) => id != null && BankNodes.TryGetValue(id, out var node) ? node : null;

    /// <summary>Id of the stock material that draws nothing (used on helper meshes such as scalps).</summary>
    public string InvisibleMaterialId =>
        BankNodes.FirstOrDefault(n => n.Value.Str("Name") == "SHARED_InvisibleMat" &&
                                      (n.Value.Str("SourceFile") ?? "").Contains("Invisible", StringComparison.OrdinalIgnoreCase)).Key
        ?? "161b5402-7aea-e244-bf32-9aff5ba3c5c7";

    /// <summary>The preset of any stock race whose character wears the given equipment body, preferring one race.</summary>
    public (Node Preset, string RaceId)? PresetForBody(string bodyKey, string? preferRaceId)
    {
        var races = GetPlayableRaces().Where(r => !r.Custom)
            .OrderBy(r => r.Id.Equals(preferRaceId ?? "", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        foreach (var race in races)
        {
            foreach (var preset in RacePresets(race.Id))
            {
                var template = preset.Str("RootTemplate");
                if (template != null && string.Equals(EquipmentRaceOfTemplate(template), bodyKey, StringComparison.OrdinalIgnoreCase))
                    return (preset, race.Id);
            }
        }
        return null;
    }

    /// <summary>
    /// The head a stock character of this body wears by default: its visual, the skeleton resource of
    /// its face rig and that rig's file. Null when it cannot be traced.
    /// </summary>
    public (string VisualId, string SkeletonId, string SkeletonGr2)? HeadRig(string bodyKey, string? preferRaceId = null)
    {
        var found = PresetForBody(bodyKey, preferRaceId);
        var template = found?.Preset.Str("RootTemplate");
        if (template == null) return null;
        var cv = BankNode(CharacterTemplateValue(template, "CharacterVisualResourceID"));
        var headId = cv?.Kids("Slots").FirstOrDefault(s => s.Str("Slot") == "Head")?.Str("VisualResource");
        if (headId == null && found != null)
        {
            var options = RaceAppearanceVisuals(found.Value.RaceId);
            headId = (options.FirstOrDefault(o => o.Str("SlotName") == "Head" && o.Str("BodyType") == found.Value.Preset.Str("BodyType")
                                                  && o.Str("BodyShape") == found.Value.Preset.Str("BodyShape"))
                      ?? options.FirstOrDefault(o => o.Str("SlotName") == "Head"))?.Str("VisualResource");
        }
        var head = BankNode(headId);
        var skeletonId = head?.Str("SkeletonResource");
        var file = BankNode(skeletonId)?.Str("SourceFile");
        if (headId == null || string.IsNullOrEmpty(skeletonId) || string.IsNullOrEmpty(file) || !Files.Exists(file)) return null;
        return (headId, skeletonId, file);
    }

    /// <summary>
    /// The head whose rig a face with shape keys is put on: the human male head A. Its animations are
    /// the ones every stock head falls back to, and the only generic ones that move all of the game's
    /// shape drivers (a halfling head's own few poses, for one, move none).
    /// </summary>
    public (string VisualId, string SkeletonId, string SkeletonGr2)? ShapeHeadRig()
    {
        var headId = VisualIdForFile("HUM_M_NKD_Head_A.GR2");
        var skeletonId = BankNode(headId)?.Str("SkeletonResource");
        var file = BankNode(skeletonId)?.Str("SourceFile");
        if (headId == null || string.IsNullOrEmpty(skeletonId) || string.IsNullOrEmpty(file) || !Files.Exists(file)) return null;
        return (headId, skeletonId, file);
    }

    private (string VisualId, string Name, string SkeletonId, string SkeletonGr2, List<string> SpringBones)? _springRig;
    private bool _springRigLooked;

    /// <summary>
    /// A stock hairstyle with a physics rig to borrow for a race's own hair. The game moves hair with a
    /// compiled physics file per hair skeleton (rigid bodies and joints for bones named Hair_…); that
    /// file cannot be written here, so a hairstyle made in this tool is hung on a stock one. The rig
    /// with spring bones behind and at both sides of the head and the most bones overall is chosen.
    /// </summary>
    public (string VisualId, string Name, string SkeletonId, string SkeletonGr2, List<string> SpringBones)? SpringHairRig()
    {
        lock (_lock)
        {
            if (_springRigLooked) return _springRig;
            _springRigLooked = true;
            var nodes = BankNodes;
            var best = -1;
            foreach (var (id, visual) in nodes)
            {
                if (visual.Str("Slot") != "Hair" || !visual.Children.ContainsKey("Objects")) continue;
                var skeletonId = visual.Str("SkeletonResource");
                if (string.IsNullOrEmpty(skeletonId) || !nodes.TryGetValue(skeletonId, out var skeleton)) continue;
                var spring = skeleton.Str("SpringResourceID");
                var file = skeleton.Str("SourceFile");
                if (string.IsNullOrEmpty(spring) || spring.StartsWith("00000000") || string.IsNullOrEmpty(file) || !Files.Exists(file)) continue;
                if (!VisualSources.ContainsKey(id)) continue;
                List<string> bones;
                try { bones = ModelConverter.SkeletonBones(Extracted(file)).ToList(); }
                catch { continue; }
                if (!bones.Contains("Head_M")) continue;
                // Only the bones the physics file itself names are simulated; hair skeletons are shared
                // between styles and carry many more.
                var physicsFile = nodes.TryGetValue(spring, out var physics) ? physics.Str("SourceFile") : null;
                if (string.IsNullOrEmpty(physicsFile) || !Files.Exists(physicsFile)) continue;
                string physicsText;
                try { physicsText = System.Text.Encoding.Latin1.GetString(Files.ReadAllBytes(physicsFile)); }
                catch { continue; }
                var springBones = bones.Where(b => b.StartsWith("Hair_", StringComparison.OrdinalIgnoreCase) && physicsText.Contains(b + "\0"))
                    .OrderBy(b => b).ToList();
                if (springBones.Count == 0) continue;
                var score = springBones.Count
                            + (springBones.Any(b => b.Contains("Back")) ? 100 : 0)
                            + (springBones.Any(b => b.Contains("Side")) ? 100 : 0);
                if (score <= best) continue;
                best = score;
                _springRig = (id, visual.Str("Name") ?? id, skeletonId, file, springBones);
            }
            return _springRig;
        }
    }

    /// <summary>
    /// The visuals a stock item shows on a body (following the body's fallbacks), most detailed first:
    /// only ones whose mesh file is known.
    /// </summary>
    public List<string> StockItemVisuals(string templateId, string bodyKey)
    {
        if (!Templates.TryGetValue(templateId, out var template)) return new List<string>();
        var visuals = template.Kids("Equipment").SelectMany(e => e.Kids("Visuals")).SelectMany(v => v.Kids("Object")).ToList();
        var all = AllBodies().ToDictionary(b => b.Key, StringComparer.OrdinalIgnoreCase);
        var sources = VisualSources;
        var key = bodyKey;
        for (var depth = 0; key != null && depth < 8; depth++)
        {
            var entry = visuals.FirstOrDefault(o => string.Equals(o.Str("MapKey"), key, StringComparison.OrdinalIgnoreCase));
            var ids = entry?.Kids("MapValue").Select(m => m.Str("Object")).Where(id => id != null && sources.ContainsKey(id!)).Select(id => id!).ToList();
            if (ids is { Count: > 0 }) return ids;
            key = all.GetValueOrDefault(key)?.DefaultParent;
        }
        return new List<string>();
    }

    /// <summary>
    /// Meshes of a stock item the game never draws: cloth simulation helpers, which a visual lists with
    /// cloth settings and a material that does not exist. Fitted copies must leave them out, or they
    /// show up as a grey shell.
    /// </summary>
    public HashSet<string> StockHiddenMeshes(string templateId)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Templates.TryGetValue(templateId, out var template)) return result;
        var nodes = BankNodes;
        var visualIds = template.Kids("Equipment").SelectMany(e => e.Kids("Visuals")).SelectMany(v => v.Kids("Object"))
            .SelectMany(o => o.Kids("MapValue")).Select(m => m.Str("Object")).Where(id => id != null).Distinct();
        foreach (var id in visualIds)
        {
            if (!nodes.TryGetValue(id!, out var visual)) continue;
            var cloth = visual.Kids("ClothParams").Select(c => c.Str("UUID")).Where(u => u != null).ToHashSet();
            foreach (var obj in visual.Kids("Objects"))
            {
                var objectId = obj.Str("ObjectID") ?? "";
                var parts = objectId.Split('.');
                var material = obj.Str("MaterialID");
                if (parts.Length >= 2 && cloth.Contains(objectId) && (string.IsNullOrEmpty(material) || !nodes.ContainsKey(material)))
                    result.Add(parts[1]);
            }
        }
        return result;
    }

    public record StockAnimation(string Id, string Label, bool Featured);

    private static readonly string[] FeaturedAnimations =
    {
        "DFLT_IDLE_Still_Peace_01", "DFLT_IDLE_Neutral_Combat_01_Loop", "DFLT_LOCO_Walk_F_Peace_01",
        "DFLT_LOCO_Run_F_Peace_01", "DFLT_LOCO_Sprint_F_Combat_01", "DFLT_LOCO_Sneak_F_Combat_01"
    };

    // One generic example of each kind of action, picked as the shortest name that matches.
    private static readonly string[] FeaturedKinds =
    {
        "_CMBT_Melee", "_Melee_", "_Shoot", "_Cast", "_Jump", "_Dash", "_Dodge", "_Victory", "_Death", "_Knockdown", "_Throw", "_Hit_"
    };

    /// <summary>Every animation the game has for a body's rig, a few everyday ones marked as featured.</summary>
    public List<StockAnimation> RigAnimations(string bodyKey)
    {
        var prefix = GetBody(bodyKey).AssetPrefix!;
        foreach (var rig in new[] { prefix, IdleFallback.GetValueOrDefault(prefix) })
        {
            if (rig == null) continue;
            var marker = $"/{rig}_Rig/{rig}_Rig_";
            var byLabel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Files.Find(p => p.Contains(marker, StringComparison.OrdinalIgnoreCase) && p.EndsWith(".GR2", StringComparison.OrdinalIgnoreCase)))
            {
                var label = Path.GetFileNameWithoutExtension(file)[(rig.Length + 5)..];
                if (label.Contains("Additive", StringComparison.OrdinalIgnoreCase)) continue;
                byLabel.TryAdd(label, file);
            }
            if (byLabel.Count == 0) continue;
            var featured = new List<string>(FeaturedAnimations.Where(byLabel.ContainsKey));
            foreach (var kind in FeaturedKinds)
            {
                var pick = byLabel.Keys.Where(l => l.Contains(kind, StringComparison.OrdinalIgnoreCase) && !l.Contains("CINE", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(l => l.Length).ThenBy(l => l, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (pick != null && !featured.Contains(pick, StringComparer.OrdinalIgnoreCase)) featured.Add(pick);
            }
            return featured.Select(l => new StockAnimation(byLabel[l], l, true))
                .Concat(byLabel.Where(kv => !featured.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
                    .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => new StockAnimation(kv.Value, kv.Key, false)))
                .ToList();
        }
        return new List<StockAnimation>();
    }

    /// <summary>One of a rig's animations as a GLB (skeleton + animation), converted once and cached.</summary>
    public string AnimationGlb(string bodyKey, string id)
    {
        var prefix = GetBody(bodyKey).AssetPrefix!;
        var animation = RigAnimations(bodyKey).FirstOrDefault(a => a.Id == id) ?? throw new UserError("That animation is not one of this body's.");
        var glb = CachePath("anims", Path.Combine(prefix, animation.Label + ".glb"));
        lock (_lock)
        {
            if (!File.Exists(glb))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(glb)!);
                try { ModelConverter.AnimationToGlb(Extracted(animation.Id), glb, Extracted(SkeletonGr2(prefix)!)); }
                catch (Exception e) { throw new UserError($"“{animation.Label}” could not be converted: {e.Message}"); }
            }
        }
        return glb;
    }

    /// <summary>The stock bodies a stock item has a mesh of its own for (not through a fallback).</summary>
    public List<BodyVariant> StockItemBodies(string templateId)
    {
        if (!Templates.TryGetValue(templateId, out var template)) return new List<BodyVariant>();
        var all = AllBodies().ToDictionary(b => b.Key, StringComparer.OrdinalIgnoreCase);
        var sources = VisualSources;
        var result = new List<BodyVariant>();
        foreach (var entry in template.Kids("Equipment").SelectMany(e => e.Kids("Visuals")).SelectMany(v => v.Kids("Object")))
        {
            var key = entry.Str("MapKey");
            if (key == null || !all.TryGetValue(key, out var body)) continue;
            if (!entry.Kids("MapValue").Any(m => m.Str("Object") is { } id && sources.ContainsKey(id))) continue;
            if (result.All(b => b.Key != body.Key)) result.Add(body);
        }
        return result.OrderBy(b => b.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A game file copied out to the cache, as a local path.</summary>
    public string ExtractGameFile(string gamePath) => Extracted(gamePath);

    /// <summary>First value of an attribute along a character template's parent chain.</summary>
    public string? CharacterTemplateValue(string templateId, string attribute)
    {
        lock (_lock)
        {
            _ = Templates;
            var id = templateId;
            for (var depth = 0; id != null && depth < 16; depth++)
            {
                if (!_characterTemplates!.TryGetValue(id, out var t)) return null;
                var value = t.Node.Str(attribute);
                if (!string.IsNullOrEmpty(value)) return value;
                id = t.Parent;
            }
            return null;
        }
    }

    private static float[]? Floats(Node node, string attribute)
    {
        if (!node.Attributes.TryGetValue(attribute, out var a)) return null;
        return a.Value switch
        {
            float f => new[] { f },
            double d => new[] { (float)d },
            float[] fs => fs,
            _ => null
        };
    }

    private Dictionary<string, int>? _bodyRegionValues;

    /// <summary>
    /// The number each body region is marked with in the body's vertex colour (Torso 50, Thighs 185…),
    /// from the game's own table.
    /// </summary>
    public Dictionary<string, int> BodyRegionValues
    {
        get
        {
            lock (_lock)
            {
                if (_bodyRegionValues != null) return _bodyRegionValues;
                var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in ModuleFiles("Mods", "EquipmentSettings/VisualSlots.lsx"))
                {
                    try
                    {
                        foreach (var region in Files.LoadResource(path).Regions.Values)
                            foreach (var system in region.Descendants("NakedBodySystem"))
                                foreach (var entry in system.Kids("Object"))
                                    if (entry.Str("MapKey") is { Length: > 0 } name && int.TryParse(entry.Str("MapValue"), out var value))
                                        map[name] = value;
                    }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}");
                    }
                }
                return _bodyRegionValues = map;
            }
        }
    }

    /// <summary>The body regions the game's own mesh of an item hides, for one body.</summary>
    public List<string> StockItemHiddenRegions(string templateId, string bodyKey) =>
        StockItemVisuals(templateId, bodyKey)
            .SelectMany(id => BankNode(id)?.Kids("VertexColorMaskSlots") ?? Enumerable.Empty<Node>())
            .Select(n => n.Str("Object") ?? "").Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A stock body as converted, before textures are baked in: it keeps its vertex colours.</summary>
    public string RawBodyGlb(string bodyKey)
    {
        GetBodyGlb(bodyKey);
        return CachePath("bodies", GetBody(bodyKey).AssetPrefix! + ".glb");
    }

    /// <summary>The game's tag that keeps hair visible under headwear (circlets carry it).</summary>
    public const string KeepHairTag = "Never Hide Hair";

    /// <summary>The tags on the game's own meshes of an item ("Hide Ears", "Hide Beard", "Never Hide Hair"…).</summary>
    public List<string> StockItemVisualTags(string templateId, string bodyKey) =>
        StockItemVisuals(templateId, bodyKey)
            .SelectMany(id => BankNode(id)?.Kids("Base") ?? Enumerable.Empty<Node>())
            .SelectMany(b => b.Kids("Tags")).Select(t => t.Str("Object") ?? "").Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The visual tags an item's mesh gets: the game's own for an in-game item, with the hair choice applied.</summary>
    public List<string> VisualTagsOf(ModItem item, string? bodyKey)
    {
        var tags = item.StockItem == null
            ? new List<string>()
            : StockItemVisualTags(item.StockItem.TemplateId, !string.IsNullOrEmpty(item.SeedBody) ? item.SeedBody : bodyKey ?? "");
        if (item.KeepHair == true && !tags.Contains(KeepHairTag, StringComparer.OrdinalIgnoreCase)) tags.Add(KeepHairTag);
        if (item.KeepHair == false) tags.RemoveAll(t => string.Equals(t, KeepHairTag, StringComparison.OrdinalIgnoreCase));
        return tags;
    }

    /// <summary>
    /// The body areas an item hides by default: the game's own list for an in-game item; for underwear
    /// made here what the game's own underwear hides (the private parts and the modesty leaf); none otherwise.
    /// </summary>
    public List<string> DefaultHiddenAreas(ModItem item, string? bodyKey) =>
        item.StockItem == null
            ? item.Kind == ItemKind.Underwear ? new List<string> { "Private_Parts", "ModestyLeaf" } : new List<string>()
            : StockItemHiddenRegions(item.StockItem.TemplateId, !string.IsNullOrEmpty(item.SeedBody) ? item.SeedBody : bodyKey ?? "");

    /// <summary>The body areas an item hides: what was ticked for it, else its default.</summary>
    public List<string> HiddenAreasOf(ModItem item, string? bodyKey) => item.HiddenAreas ?? DefaultHiddenAreas(item, bodyKey);

    /// <summary>
    /// The mesh a stock body's character has in one of its slots by default ("Hair", "Private Parts",
    /// "Head"), as a visual resource id; null when it has none there.
    /// </summary>
    public string? DefaultSlotVisual(string bodyKey, string? preferRaceId, string slot)
    {
        var found = PresetForBody(bodyKey, preferRaceId);
        var templateId = found?.Preset.Str("RootTemplate");
        var visualId = templateId == null ? null : CharacterTemplateValue(templateId, "CharacterVisualResourceID");
        var id = BankNode(visualId)?.Kids("Slots").FirstOrDefault(s => s.Str("Slot") == slot)?.Str("VisualResource");
        return id != null && VisualSources.ContainsKey(id) ? id : null;
    }

    /// <summary>Visual resource id of a stock body's nude mesh.</summary>
    public string? BodyVisualId(string bodyKey)
    {
        var gr2 = BodyGr2(GetBody(bodyKey).AssetPrefix!);
        return gr2 == null ? null : VisualIdForFile(gr2);
    }

    /// <summary>Visual resource id for a mesh file, e.g. the nude body or a head.</summary>
    public string? VisualIdForFile(string gr2Path)
    {
        var name = Path.GetFileName(gr2Path);
        return VisualSources.FirstOrDefault(v => v.Value.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)).Key;
    }

    /// <summary>The top-detail meshes of a stock visual with the material and textures each uses.</summary>
    public List<StockMaterial> StockMaterials(string visualId)
    {
        var nodes = BankNodes;
        var result = new List<StockMaterial>();
        if (!nodes.TryGetValue(visualId, out var visual)) return result;
        foreach (var obj in visual.Kids("Objects"))
        {
            // ObjectID is "<file>.<mesh>.<index>".
            var parts = (obj.Str("ObjectID") ?? "").Split('.');
            var materialId = obj.Str("MaterialID");
            if (parts.Length < 2 || materialId == null || !nodes.TryGetValue(materialId, out var mat)) continue;
            var entry = new StockMaterial
            {
                Mesh = parts[1],
                MaterialId = materialId,
                Name = mat.Str("Name") ?? "",
                Shader = Path.GetFileNameWithoutExtension(mat.Str("SourceFile") ?? "")
            };
            foreach (var t in mat.Kids("Texture2DParameters").Concat(mat.Kids("VirtualTextureParameters")))
            {
                var id = t.Str("ID");
                if (t.Str("Enabled") != "True" || id == null || !nodes.TryGetValue(id, out var tex)) continue;
                var gtex = tex.Str("GTexFileName");
                var source = tex.Str("SourceFile");
                entry.Textures.Add(new StockTexture
                {
                    Parameter = t.Str("ParameterName") ?? "",
                    Name = tex.Str("Name") ?? "",
                    Dds = string.IsNullOrEmpty(source) ? null : source,
                    GTex = string.IsNullOrEmpty(gtex) ? null : gtex
                });
            }
            foreach (var p in mat.Kids("ScalarParameters").Concat(mat.Kids("Vector3Parameters")).Concat(mat.Kids("VectorParameters")))
            {
                var name = p.Str("ParameterName");
                var value = Floats(p, "Value");
                if (p.Str("Enabled") == "True" && name != null && value != null) entry.Values[name] = value;
            }
            result.Add(entry);
        }
        return result;
    }
}
