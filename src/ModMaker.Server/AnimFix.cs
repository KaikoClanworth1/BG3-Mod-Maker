using LSLib.Granny.Model;
using LSLib.Granny.Model.CurveData;
using LSLib.LS;
using LSLib.LS.Enums;
using OpenTK.Mathematics;

namespace ModMaker;

// A corrected copy of one of the game's animations for one race. The game has no limits on bones that a mod
// could set: an animation is a fixed turn for every bone. A body with other proportions than the one the
// animation was made for can end up with its arms too far across the chest, say. The correction turns chosen
// groups of bones only part of the way from their rest position to where the animation puts them (or a little
// further), and the race's own list of animation sets gets a set that names the corrected copy. No other race
// and no other animation is touched.

public class AnimationFix
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    /// <summary>The game's animation file this is a corrected copy of.</summary>
    public string Animation { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>Group of bones -> how far they go, in percent of what the animation does (100 = unchanged).</summary>
    public Dictionary<string, int> Amounts { get; set; } = new();
}

public static class AnimationFixer
{
    public static readonly (string Key, string Label)[] Groups =
    {
        ("shoulders", "Shoulders"), ("elbows", "Elbows"), ("wrists", "Wrists"), ("fingers", "Fingers"), ("spine", "Spine and chest"),
        ("neck", "Neck and head"), ("hips", "Hips"), ("knees", "Knees"), ("ankles", "Ankles and toes")
    };

    public static string? GroupOf(string bone)
    {
        if (bone.StartsWith("Dummy", StringComparison.OrdinalIgnoreCase)) return null;
        if (bone.Contains("Finger", StringComparison.OrdinalIgnoreCase)) return "fingers";
        if (bone.StartsWith("Scapula_") || bone.StartsWith("Shoulder_")) return "shoulders";
        if (bone.StartsWith("Elbow_")) return "elbows";
        if (bone.StartsWith("Wrist_")) return "wrists";
        if (bone is "Spine1_M" or "Spine2_M" or "Chest_M") return "spine";
        if (bone is "Neck_M" or "Head_M") return "neck";
        if (bone.StartsWith("Hip_")) return "hips";
        if (bone.StartsWith("Knee_")) return "knees";
        if (bone.StartsWith("Ankle_") || bone.StartsWith("Toes_")) return "ankles";
        return null;
    }

    public static Dictionary<string, int> Clean(IReadOnlyDictionary<string, int>? amounts) =>
        (amounts ?? new Dictionary<string, int>()).Where(a => Groups.Any(g => g.Key == a.Key) && a.Value != 100)
        .ToDictionary(a => a.Key, a => Math.Clamp(a.Value, 0, 150));

    /// <summary>The turn that lies the given share of the way from the rest turn to the animated one.</summary>
    private static Quaternion Part(Quaternion rest, Quaternion animated, float share)
    {
        var delta = Quaternion.Invert(rest) * animated;
        if (delta.W < 0) delta = new Quaternion(-delta.X, -delta.Y, -delta.Z, -delta.W);
        delta.ToAxisAngle(out var axis, out var angle);
        if (float.IsNaN(angle) || Math.Abs(angle) < 1e-6f || axis.LengthSquared < 1e-12f) return animated;
        return Quaternion.Normalize(rest * Quaternion.FromAxisAngle(axis, angle * share));
    }

    /// <summary>Writes a copy of the animation in which the bones of the given groups go only part of the way.</summary>
    /// <returns>How many bones were changed.</returns>
    public static int Apply(string animGr2, string skeletonGr2, IReadOnlyDictionary<string, int> amounts, string outGr2)
    {
        var rest = LSLib.Granny.GR2Utils.LoadModel(skeletonGr2).Skeletons[0].Bones
            .GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First().Transform.Rotation);
        var root = LSLib.Granny.GR2Utils.LoadModel(animGr2);
        var changed = 0;
        foreach (var track in (root.TrackGroups ?? new()).SelectMany(g => g.TransformTracks ?? new()))
        {
            var group = GroupOf(track.Name ?? "");
            if (group == null || !amounts.TryGetValue(group, out var percent) || percent == 100) continue;
            if (!rest.TryGetValue(track.Name!, out var restTurn) || track.OrientationCurve == null) continue;
            var share = percent / 100f;
            switch (track.OrientationCurve.CurveData)
            {
                case D4Constant32f still:
                {
                    var q = Part(restTurn, still.GetQuaternions()[0], share);
                    still.Controls = new[] { q.X, q.Y, q.Z, q.W };
                    break;
                }
                case DaIdentity:
                {
                    var q = Part(restTurn, Quaternion.Identity, share);
                    track.OrientationCurve.CurveData = new D4Constant32f
                    {
                        CurveDataHeader_D4Constant32f = new CurveDataHeader { Format = (byte)CurveFormat.D4Constant32f, Degree = 0 },
                        Controls = new[] { q.X, q.Y, q.Z, q.W }
                    };
                    break;
                }
                case { } curve:
                {
                    // A moving bone: the same curve (same knots, same kind of curve) with every control turn brought
                    // part of the way, stored as plain numbers.
                    var header = curve.GetType().GetFields().Select(f => f.GetValue(curve)).OfType<CurveDataHeader>().FirstOrDefault();
                    var knots = curve.GetKnots();
                    var turns = curve.GetQuaternions();
                    if (header == null || knots.Count != turns.Count || knots.Count == 0) continue;
                    var result = new List<Quaternion>(turns.Count);
                    foreach (var turn in turns)
                    {
                        var q = Part(restTurn, turn, share);
                        // neighbours on the same side, so the game blends between them the short way
                        if (result.Count > 0)
                        {
                            var last = result[^1];
                            if (last.X * q.X + last.Y * q.Y + last.Z * q.Z + last.W * q.W < 0) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
                        }
                        result.Add(q);
                    }
                    var plain = new DaK32fC32f
                    {
                        CurveDataHeader_DaK32fC32f = new CurveDataHeader { Format = (byte)CurveFormat.DaK32fC32f, Degree = header.Degree }
                    };
                    plain.SetKnots(knots);
                    plain.SetQuaternions(result);
                    track.OrientationCurve.CurveData = plain;
                    break;
                }
                default:
                    continue;
            }
            changed++;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(outGr2)!);
        var o = new LSLib.Granny.Model.ExporterOptions();
        o.LoadGameSettings(Game.BaldursGate3);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = outGr2;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        return changed;
    }
}

public partial class GameData
{
    private readonly Dictionary<string, List<Node>> _animationEntries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Node> _animationSets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The game's animation-bank entries for the given animation files, and its animation sets with the given ids.
    /// The game has far too many of both to keep them all at hand, so they are looked up when a build needs them.
    /// </summary>
    public (Dictionary<string, List<Node>> Entries, Dictionary<string, Node> Sets) AnimationLookup(IEnumerable<string> files, IEnumerable<string> setIds, bool index = false)
    {
        lock (_lock)
        {
            var wantFiles = files.Where(f => !_animationEntries.ContainsKey(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wantSets = setIds.Where(s => !_animationSets.ContainsKey(s)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // index: also note, once, which file every animation entry of the game names
            var indexing = index && _animationFiles == null;
            var allFiles = indexing ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : null;
            if (wantFiles.Count > 0 || wantSets.Count > 0 || indexing)
            {
                foreach (var f in wantFiles) _animationEntries[f] = new List<Node>();
                foreach (var path in Files.Find(p => p.Contains("/Content/Assets/Characters/", StringComparison.OrdinalIgnoreCase) &&
                                                     p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    Resource res;
                    try { res = Files.LoadResource(path); }
                    catch { continue; }
                    if (allFiles != null && res.Regions.TryGetValue("AnimationBank", out var every))
                        foreach (var node in every.Kids("Resource"))
                            if (node.Str("ID") is { } entryId && node.Str("SourceFile") is { Length: > 0 } entryFile) allFiles[entryId] = entryFile;
                    if (wantFiles.Count > 0 && res.Regions.TryGetValue("AnimationBank", out var animations))
                        foreach (var node in animations.Kids("Resource"))
                            if (node.Str("SourceFile") is { } source && wantFiles.Contains(source)) _animationEntries[source].Add(node);
                    if (wantSets.Count > 0 && res.Regions.TryGetValue("AnimationSetBank", out var sets))
                        foreach (var node in sets.Kids("Resource"))
                            if (node.Str("ID") is { } id && wantSets.Contains(id)) _animationSets[id] = node;
                }
            }
            if (allFiles != null) _animationFiles = allFiles;
            return (_animationEntries, _animationSets);
        }
    }

    /// <summary>A corrected copy of one of a body's animations, as a game file. Made once per set of amounts.</summary>
    public string FixedAnimationGr2(string bodyKey, string id, IReadOnlyDictionary<string, int> amounts)
    {
        var prefix = GetBody(bodyKey).AssetPrefix!;
        var animation = BodyAnimationOf(bodyKey, id);
        var clean = AnimationFixer.Clean(amounts);
        var key = string.Join("_", clean.OrderBy(a => a.Key).Select(a => a.Key + a.Value));
        var gr2 = CachePath("animfix", Path.Combine(prefix, (animation.Rig.Length > 0 ? animation.Rig + "@" : "") + animation.Label + "__" + key + ".GR2"));
        lock (_lock)
        {
            if (!File.Exists(gr2))
            {
                try { AnimationFixer.Apply(Extracted(animation.Id), Extracted(SkeletonGr2(prefix)!), clean, gr2); }
                catch (Exception e) { throw new UserError($"“{animation.Label}” could not be changed: {e.Message}"); }
            }
        }
        return gr2;
    }

    /// <summary>The corrected copy as a model the preview can play.</summary>
    public string FixedAnimationGlb(string bodyKey, string id, IReadOnlyDictionary<string, int> amounts)
    {
        var gr2 = FixedAnimationGr2(bodyKey, id, amounts);
        var glb = Path.ChangeExtension(gr2, ".glb");
        try { return PreviewAnimation(GetBody(bodyKey).AssetPrefix!, BodyAnimationOf(bodyKey, id), gr2, glb); }
        catch (Exception e) when (e is not UserError) { throw new UserError($"The changed animation could not be shown: {e.Message}"); }
    }
}

public partial class ModBuilder
{
    /// <summary>Races with a base visual of their own, noted while their bodies are written: (race, its base visual, its body).</summary>
    private readonly List<(ModRace Race, Node BaseVisual, string BodyKey)> _animationTargets = new();

    /// <summary>
    /// The corrected animations of each race: the changed files, an entry for each in the animation bank, a set
    /// that names them in place of the game's, and that set put in front of the race's own list of sets.
    /// </summary>
    private void WriteAnimationFixes(ModProject project, Func<string[], string> outPath, Resource visuals, List<string> warnings)
    {
        var targets = _animationTargets.ToList();
        _animationTargets.Clear();
        var f = project.Folder;
        foreach (var race in project.Races.Where(r => r.AnimationFixes.Count > 0 && targets.All(t => t.Race != r)))
            warnings.Add($"Race “{race.DisplayName}”: its corrected animations were left out, because they need the race to have a body of its own with its own proportions.");
        foreach (var (race, baseVisual, bodyKey) in targets)
        {
            if (race.AnimationFixes.Count == 0) continue;
            var replaced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // game animation id -> the corrected one
            var (stockEntries, stockSets) = _game.AnimationLookup(race.AnimationFixes.Select(x => x.Animation),
                baseVisual.Kids("AnimationWaterfall").Select(w => w.Str("Object") ?? "").Where(x => x.Length > 0));
            var entries = new List<Node>();
            foreach (var fix in race.AnimationFixes)
            {
                var amounts = AnimationFixer.Clean(fix.Amounts);
                if (amounts.Count == 0) continue;
                var stock = stockEntries.TryGetValue(fix.Animation, out var found) ? found : new List<Node>();
                if (stock.Count == 0)
                {
                    warnings.Add($"Race “{race.DisplayName}”: the animation “{fix.Label}” has no entry in the game data, so its correction was left out.");
                    continue;
                }
                string made;
                GameData.WithRomance = race.RomanceScenes;
                try { made = _game.FixedAnimationGr2(bodyKey, fix.Animation, amounts); }
                catch (UserError e)
                {
                    warnings.Add($"Race “{race.DisplayName}”: {e.Message}");
                    continue;
                }
                var name = Path.GetFileNameWithoutExtension(fix.Animation);
                var rel = $"Generated/Public/{f}/Assets/{race.InternalName}_Animations/{name}.GR2";
                CopyTo(made, outPath(rel.Split('/')));
                foreach (var entry in stock)
                {
                    var stockId = entry.Str("ID");
                    if (stockId == null || replaced.ContainsKey(stockId)) continue;
                    var id = StableGuid($"{race.Id}|animation|{stockId}");
                    var copy = Clone(entry);
                    SetText(copy, "ID", id);
                    SetText(copy, "Name", $"{race.InternalName}_{entry.Str("Name")}");
                    SetText(copy, "SourceFile", rel);
                    var template = entry.Str("Template") ?? "";
                    var dot = template.IndexOf('.', Math.Max(0, template.LastIndexOf('/')));
                    SetText(copy, "Template", rel[..^".GR2".Length] + (dot >= 0 ? template[dot..] : ".Anim.0"));
                    copy.Attributes.Remove("_OriginalFileVersion_");
                    entries.Add(copy);
                    replaced[stockId] = id;
                }
            }
            if (replaced.Count == 0) continue;

            // A set that holds, slot for slot, only the animations that are replaced.
            Node? set = null, subSets = null;
            var slots = 0;
            foreach (var layer in baseVisual.Kids("AnimationWaterfall").Select(w => stockSets.TryGetValue(w.Str("Object") ?? "", out var s) ? s : null).Where(n => n != null))
            {
                foreach (var stockSubSet in layer!.Descendants("AnimationSubSets").SelectMany(s => s.Kids("Object")))
                {
                    Node? subSet = null;
                    foreach (var slot in stockSubSet.Kids("Animation").SelectMany(a => a.Kids("Object")))
                    {
                        if (slot.Str("ID") is not { } stockId || !replaced.TryGetValue(stockId, out var id)) continue;
                        if (set == null)
                        {
                            set = Shallow(layer);
                            SetText(set, "ID", StableGuid($"{race.Id}|AnimationSet"));
                            SetText(set, "Name", $"{race.InternalName}_Corrections");
                            set.Attributes.Remove("_OriginalFileVersion_");
                            var animationSet = Shallow(layer.Kids("AnimationSet").First());
                            var bank = Shallow(layer.Descendants("AnimationBank").First());
                            subSets = new Node { Name = "AnimationSubSets" };
                            Add(set, animationSet);
                            Add(animationSet, bank);
                            Add(bank, subSets);
                        }
                        var key = stockSubSet.Str("MapKey") ?? "";
                        subSet ??= subSets!.Kids("Object").FirstOrDefault(o => (o.Str("MapKey") ?? "") == key);
                        if (subSet == null)
                        {
                            subSet = Shallow(stockSubSet);
                            Add(subSets!, subSet);
                            Add(subSet, new Node { Name = "Animation" });
                        }
                        var list = subSet.Kids("Animation").First();
                        if (list.Kids("Object").Any(o => o.Str("MapKey") == slot.Str("MapKey"))) continue;
                        var mine = Shallow(slot);
                        SetText(mine, "ID", id);
                        Add(list, mine);
                        slots++;
                    }
                }
            }
            if (set == null)
            {
                warnings.Add($"Race “{race.DisplayName}”: none of its corrected animations is in the animation sets its body uses, so they were left out.");
                continue;
            }
            var animations = visuals.Regions.TryGetValue("AnimationBank", out var a1) ? a1 : AddRegion(visuals, "AnimationBank");
            foreach (var entry in entries) Add(animations, entry);
            var sets = visuals.Regions.TryGetValue("AnimationSetBank", out var a2) ? a2 : AddRegion(visuals, "AnimationSetBank");
            Add(sets, set);

            // In front of the race's own list and at its end: whichever end the game reads first, this set is found.
            var setId = set.Str("ID")!;
            Node Layer()
            {
                var layer = new Node { Name = "AnimationWaterfall", Parent = baseVisual };
                Set(layer, "Object", AttributeType.FixedString, setId);
                return layer;
            }
            if (baseVisual.Children.TryGetValue("AnimationWaterfall", out var layers))
            {
                layers.Insert(0, Layer());
                layers.Add(Layer());
            }
            else Add(baseVisual, Layer());
        }
    }
}
