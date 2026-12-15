using LSLib.Granny.Model;

namespace ModMaker;

// How a model's own shape keys (VRChat visemes, VRoid "Fcl_…" expressions, ARKit / Unified Expressions
// names) become the shapes the game drives. The game's face animations move 39 driver bones
// ("<name>_bs_driver" under "blendshape_base"); each sets the weight of the shape key
// "head_blendshape.<name>_bs". A game shape is written as a mix of the model's own shape keys.

public record ShapeSource(string Name, float Weight);
public record ShapeDriver(string Driver, List<ShapeSource> Sources);
public record FaceExpression(string Name, Dictionary<string, float> Weights);

public static class ShapeDrivers
{
    /// <summary>The driver bones the game's shared face animations move (from HUM_M_NKD_Head_A).</summary>
    public static readonly string[] Game =
    {
        "brow_squeeze", "brow_mid_dn_l", "brow_mid_dn_r", "brow_mid_up_l", "brow_mid_up_r", "brow_up_l", "brow_up_r", "brow_dn_l", "brow_dn_r",
        "lips_funnel", "jaw_open", "lowerlip_roll_in", "upperlip_roll_in", "lowerlip_roll_out", "upperlip_roll_out",
        "lips_narrow_l", "lips_narrow_r", "lips_wide_l", "lips_wide_r", "lips_smile_l", "lips_smile_r", "lips_frown_l", "lips_frown_r",
        "sneer_l", "sneer_r", "squint_l", "squint_r", "upperlip_up_l", "upperlip_up_r", "lowerlip_dn_l", "lowerlip_dn_r", "chin_raiser",
        "brow_out_up_l", "brow_out_up_r", "nose_flare", "cheek_puff", "cheek_suck", "mouth_left", "mouth_right"
    };

    /// <summary>Shapes the game has no driver for; a Script Extender script moves these.</summary>
    public static readonly string[] Scripted = { "blink", "blink_l", "blink_r" };

    public static IEnumerable<string> All => Game.Concat(Scripted);

    public static string BoneName(string driver) => driver + "_bs_driver";
    public static string ShapeName(string driver) => "head_blendshape." + driver + "_bs";

    // Per driver, the ways to make it, best first; the first whose shape keys all exist is used.
    // The last ways of some drivers are stand-ins for models without the exact key (a lower lip pulled
    // down shown as a slightly open jaw, and so on): close enough that the game's poses read right.
    // There is no stand-in for the nose: a model without a nose shape key simply does not flare it.
    // "A+B" mixes two keys, "*0.5" scales one. {S} is Left/Right, {U} is L/R (the driver's own side).
    // The Japanese names are the MMD ones many VRChat models carry (まばたき blink, 口角上げ mouth corners up,
    // 困る troubled brows…); there the left-side key has no mark and the right-side one ends in 右: {M}.
    // What each does was measured on one such model: 上/下 move the brows, 軽蔑 lifts the lower
    // lid, "MR→"/"ML←" pull the corner of the mouth on the character's left/right, "N-Size1" widens the nose.
    private static readonly (string Driver, string[] Ways)[] Table =
    {
        ("brow_squeeze", new[] { "BrowPinch*0.6", "BrowPinchLeft*0.6+BrowPinchRight*0.6", "Fcl_BRW_Angry*0.5", "怒り*0.5" }),
        ("brow_mid_dn_{u}", new[] { "BrowPinch{S}*0.4", "BrowDown{S}*0.4", "Fcl_BRW_Angry*0.2", "怒り*0.2" }),
        ("brow_dn_{u}", new[] { "BrowDown{S}", "BrowLowerer{S}", "BrowDown*0.5", "Fcl_BRW_Angry*0.3", "下_{U}*0.5", "下*0.25" }),
        ("brow_mid_up_{u}", new[] { "BrowInnerUp{S}*0.5", "BrowInnerUp*0.25", "Fcl_BRW_Sorrow*0.25", "困る*0.25" }),
        ("brow_up_{u}", new[] { "BrowInnerUp{S}*0.5+BrowOuterUp{S}*0.5", "BrowUp{S}", "Fcl_BRW_Surprised*0.25", "上_{U}*0.5", "上*0.25" }),
        ("brow_out_up_{u}", new[] { "BrowOuterUp{S}*0.5", "Fcl_BRW_Surprised*0.25", "上_{U}*0.25", "上*0.12" }),
        ("lips_funnel", new[] { "LipFunnel", "MouthFunnel", "vrc.v_ou*0.7", "Fcl_MTH_U*0.7", "う*0.7" }),
        ("jaw_open", new[] { "JawOpen", "vrc.v_aa", "Fcl_MTH_A", "あ" }),
        ("lowerlip_roll_in", new[] { "LipSuckLower", "MouthRollLower", "Fcl_MTH_Close*0.7", "vrc.v_pp*0.7" }),
        ("upperlip_roll_in", new[] { "LipSuckUpper", "MouthRollUpper" }),
        ("lowerlip_roll_out", new[] { "LipFunnelLower*0.5", "LipFunnelLowerLeft*0.5+LipFunnelLowerRight*0.5", "LipFunnel*0.3", "MouthFunnel*0.3" }),
        ("upperlip_roll_out", new[] { "LipFunnelUpper*0.5", "LipFunnelUpperLeft*0.5+LipFunnelUpperRight*0.5", "LipFunnel*0.3", "MouthFunnel*0.3" }),
        ("lips_narrow_{u}", new[] { "LipPucker{S}", "LipPucker*0.5", "MouthPucker*0.5", "口小さい_{U}", "口小さい*0.5", "vrc.v_ou*0.3" }),
        ("lips_wide_{u}", new[] { "MouthStretch{S}", "MouthStretch*0.5", "口横広げ_{U}", "口横広げ*0.5", "vrc.v_ih*0.3", "Fcl_MTH_I*0.3" }),
        ("lips_smile_{u}", new[] { "MouthSmile{S}", "MouthSmile*0.5", "Fcl_MTH_Joy*0.5", "Fcl_MTH_Fun*0.5", "口角上げ_{U}", "口角上げ*0.5", "にやり*0.5" }),
        ("lips_frown_{u}", new[] { "MouthFrown{S}", "MouthSad{S}", "MouthFrown*0.5", "Fcl_MTH_Sorrow*0.5", "Fcl_MTH_Angry*0.5", "口角下げ_{U}", "口角下げ*0.5" }),
        // The game's sneer is mostly a wrinkled nose and runs at 10-30% through ordinary conversation; the
        // upper lip standing in for it must stay small or the teeth show all the time (seen in game 2026-11-18).
        ("sneer_{u}", new[] { "NoseSneer{S}", "MouthUpperUp{S}*0.15" }),
        ("squint_{u}", new[] { "EyeSquint{S}", "EyeSquint*0.5", "Fcl_EYE_Joy_{U}*0.4", "Fcl_EYE_Joy*0.2", "軽蔑_{U}", "軽蔑*0.5", "ウィンク{M}*0.4", "笑い*0.2" }),
        ("upperlip_up_{u}", new[] { "MouthUpperUp{S}", "MouthUpperUp*0.5" }),
        ("lowerlip_dn_{u}", new[] { "MouthLowerDown{S}", "MouthLowerDown*0.5", "JawOpen*0.2", "vrc.v_aa*0.2", "Fcl_MTH_A*0.2" }),
        ("chin_raiser", new[] { "MouthRaiserLower", "MouthShrugLower", "ChinRaiser", "Fcl_MTH_Up*0.3", "MouthClosed*0.3" }),
        ("nose_flare", new[] { "NoseFlare", "NoseDilator", "NoseDilatorLeft*0.5+NoseDilatorRight*0.5", "N-Size1" }),
        ("cheek_puff", new[] { "CheekPuff", "CheekPuffLeft+CheekPuffRight", "face-cheek balloon", "face-cheek balloon_L+face-cheek balloon_R" }),
        ("cheek_suck", new[] { "CheekSuck", "CheekSuckLeft+CheekSuckRight" }),
        ("mouth_left", new[] { "MouthLeft", "MR→" }),
        ("mouth_right", new[] { "MouthRight", "ML←" }),
        ("blink", new[] { "EyeClosed", "EyeClosedLeft+EyeClosedRight", "Fcl_EYE_Close", "Blink", "vrc.blink", "まばたき", "EyesClosed" }),
        ("blink_{u}", new[] { "EyeClosed{S}", "Fcl_EYE_Close_{U}", "Blink_{U}", "Blink{S}", "Wink{S}", "まばたき_{U}", "ウィンク２{M}", "ウィンク2{M}" }),
    };

    /// <summary>Names compared without case, punctuation or spacing (and as the game file stores them).</summary>
    public static string Plain(string name) =>
        new(ModelConverter.ShapeKeyName(name).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>For the shape keys a model has: which game (and scripted) shapes can be made, and from what.</summary>
    public static List<ShapeDriver> Resolve(IEnumerable<string> shapeKeys)
    {
        var have = new Dictionary<string, string>();
        foreach (var name in shapeKeys) have.TryAdd(Plain(name), name);
        var result = new List<ShapeDriver>();
        foreach (var (pattern, ways) in Table)
        {
            var sides = pattern.Contains("{u}") ? new[] { ("l", "Left", "L", ""), ("r", "Right", "R", "右") } : new[] { ("", "", "", "") };
            foreach (var (u, s, cap, mmd) in sides)
            {
                var driver = pattern.Replace("{u}", u);
                // a model that already has the game's own shape (a converted file read back) uses it as it is
                if (have.TryGetValue(Plain(ShapeName(driver)), out var own))
                {
                    result.Add(new ShapeDriver(driver, new List<ShapeSource> { new(own, 1f) }));
                    continue;
                }
                foreach (var way in ways)
                {
                    var parts = way.Replace("{S}", s).Replace("{U}", cap).Replace("{M}", mmd).Split('+').Select(p =>
                    {
                        var bits = p.Split('*');
                        var weight = bits.Length > 1 ? float.Parse(bits[1], System.Globalization.CultureInfo.InvariantCulture) : 1f;
                        return (Key: Plain(bits[0]), Weight: weight);
                    }).ToList();
                    if (!parts.All(p => have.ContainsKey(p.Key))) continue;
                    result.Add(new ShapeDriver(driver, parts.Select(p => new ShapeSource(have[p.Key], p.Weight)).ToList()));
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>Gives a skeleton the bones the shapes are driven by, under its head bone. True when any was added.</summary>
    public static bool AddBones(List<Bone> bones)
    {
        var head = bones.FindIndex(b => b.Name == "Head_M");
        if (head < 0) return false;
        var added = false;
        int Ensure(string name, int parent)
        {
            var at = bones.FindIndex(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) return at;
            bones.Add(new Bone
            {
                Name = name,
                ParentIndex = parent,
                Transform = new LSLib.Granny.GR2.Transform(),
                LODError = bones[head].LODError,
                ExtendedData = bones[head].ExtendedData
            });
            added = true;
            return bones.Count - 1;
        }
        var root = Ensure("blendshape_base", head);
        foreach (var driver in All) Ensure(BoneName(driver), root);
        return added;
    }
}

public record FaceRig(string Id, string Label, int Drivers, int Poses);

public partial class GameData
{
    private readonly Dictionary<string, List<FaceExpression>> _faceExpressions = new(StringComparer.OrdinalIgnoreCase);
    private List<(FaceRig Rig, List<string> Files)>? _faceRigs;
    private readonly object _faceLock = new();
    private const string PoseMarker = "_EMOT_Pose_";
    public const string DefaultFaceRig = "HUM_M_Head_A_Rig";

    private static readonly (string Code, string Name)[] RaceCodes =
    {
        ("HUM", "Human"), ("ELF", "Elf"), ("HEL", "Half-elf"), ("HRC", "Half-orc"), ("HFL", "Halfling"), ("DWR", "Dwarf"), ("GNO", "Gnome"),
        ("TIF", "Tiefling"), ("GTY", "Githyanki"), ("DGB", "Dragonborn"), ("DRO", "Drow"),
    };

    private static string FaceRigLabel(string id)
    {
        var parts = id.Split('_');
        var race = RaceCodes.FirstOrDefault(r => r.Code.Equals(parts[0], StringComparison.OrdinalIgnoreCase)).Name;
        if (race == null) return id.Replace("_Rig", "").Replace('_', ' ');
        var body = parts.Length > 1 ? parts[1].ToUpperInvariant() switch { "M" => "male", "F" => "female", "MS" => "male, strong", "FS" => "female, strong", _ => null } : null;
        var rest = string.Join(' ', parts.Skip(body == null ? 1 : 2).Where(x => !x.Equals("Rig", StringComparison.OrdinalIgnoreCase) && !x.Equals("Head", StringComparison.OrdinalIgnoreCase)));
        return race + (body == null ? "" : " " + body) + (rest.Length > 0 ? " (" + (rest.Length == 1 ? "head " + rest : rest) + ")" : "");
    }

    private static Dictionary<string, float> DriverWeights(string localGr2, out int drivers)
    {
        var root = LSLib.Granny.GR2Utils.LoadModel(localGr2);
        var weights = new Dictionary<string, float>();
        drivers = 0;
        foreach (var track in (root.TrackGroups ?? new()).SelectMany(g => g.TransformTracks ?? new()))
        {
            if (!track.Name.EndsWith("_bs_driver", StringComparison.OrdinalIgnoreCase)) continue;
            drivers++;
            if (track.PositionCurve?.CurveData is not LSLib.Granny.Model.CurveData.D3Constant32f c || c.Controls is not { Length: >= 1 }) continue;
            var w = c.Controls[0] / 0.01f;
            if (w > 0.02f) weights[track.Name[..^"_bs_driver".Length]] = MathF.Round(Math.Min(w, 1.5f), 3);
        }
        return weights;
    }

    /// <summary>
    /// The game's face rigs that have emotion poses, each with how many shape drivers its poses move
    /// (a rig with none animates its face with bones only, so it says nothing about shape keys).
    /// </summary>
    public List<FaceRig> FaceRigs()
    {
        lock (_faceLock)
        {
            if (_faceRigs == null)
            {
                var list = new List<(FaceRig, List<string>)>();
                var groups = Files.Find(p => p.Contains(PoseMarker, StringComparison.OrdinalIgnoreCase) && p.EndsWith(".gr2", StringComparison.OrdinalIgnoreCase)
                                             && p.Contains("_Rig/", StringComparison.OrdinalIgnoreCase) && !ChildModel.IsMatch(p))
                    .GroupBy(p => p[..p.LastIndexOf('/')].Split('/').Last(), StringComparer.OrdinalIgnoreCase);
                foreach (var g in groups.OrderBy(g => g.Key))
                {
                    var files = g.OrderBy(p => p).ToList();
                    var drivers = 0;
                    try { DriverWeights(LocalGameFile(files[0])!, out drivers); }
                    catch (Exception e) { Console.Error.WriteLine($"Could not read the face rig {g.Key}: {e.Message}"); }
                    list.Add((new FaceRig(g.Key, FaceRigLabel(g.Key), drivers, files.Count), files));
                }
                _faceRigs = list;
            }
            return _faceRigs.Select(r => r.Rig).ToList();
        }
    }

    /// <summary>The face rig that belongs to a body (by its code, such as HFL_M), or the default.</summary>
    public string FaceRigFor(string? bodyCode)
    {
        var rigs = FaceRigs();
        if (!string.IsNullOrEmpty(bodyCode))
        {
            var own = rigs.Where(r => r.Id.StartsWith(bodyCode + "_Head", StringComparison.OrdinalIgnoreCase)).OrderByDescending(r => r.Drivers).ThenBy(r => r.Id).FirstOrDefault();
            if (own != null) return own.Id;
        }
        return DefaultFaceRig;
    }

    /// <summary>
    /// A face rig's emotion poses, each as the weights it gives the shape drivers. A driver bone carries
    /// its weight as its sideways position: 1 cm = 1.
    /// </summary>
    public List<FaceExpression> FaceExpressions(string? rig = null)
    {
        FaceRigs();
        lock (_faceLock)
        {
            var entry = _faceRigs!.FirstOrDefault(r => r.Rig.Id.Equals(rig ?? DefaultFaceRig, StringComparison.OrdinalIgnoreCase));
            if (entry.Rig == null) return new List<FaceExpression>();
            if (_faceExpressions.TryGetValue(entry.Rig.Id, out var known)) return known;
            var list = new List<FaceExpression>();
            foreach (var path in entry.Files)
            {
                try
                {
                    var weights = DriverWeights(LocalGameFile(path)!, out _);
                    var name = Path.GetFileNameWithoutExtension(path);
                    name = name[(name.IndexOf(PoseMarker, StringComparison.OrdinalIgnoreCase) + PoseMarker.Length)..].Replace('_', ' ');
                    list.Add(new FaceExpression(name, weights));
                }
                catch (Exception e) { Console.Error.WriteLine($"Could not read the face pose {path}: {e.Message}"); }
            }
            return _faceExpressions[entry.Rig.Id] = list;
        }
    }
}
