using LSLib.Granny.Model;
using LSLib.Granny.Model.CurveData;
using LSLib.LS;
using LSLib.LS.Enums;
using OpenTK.Mathematics;

namespace ModMaker;

// The animations a body really plays in game. A body's base visual lists animation sets, first one first: its
// own (HFL_M_Base), then the sets it borrows from. Conversations are in separate "CINE" sets, and a small body
// borrows most of those from other bodies: a halfling takes what its own CINE set lacks from the gnome's, the
// dwarf's and the human's. So the list is made from those sets, not from the files in the body's own folder.

public partial class GameData
{
    /// <param name="Kind">talk, idle, move, combat, spells, scenes or other.</param>
    /// <param name="Rig">The body the animation was made for, when it is borrowed from another one; else empty.</param>
    /// <param name="Scene">For a cutscene's animation: the scene it belongs to ("Act 1 · CAMP Goblin Hunt Celebration…"); else empty.</param>
    public record BodyAnimation(string Id, string Label, bool Featured, string Kind, string Rig, string Scene = "");

    private readonly Dictionary<string, List<BodyAnimation>> _bodyAnimations = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string>? _animationFiles;

    /// <summary>
    /// The cutscene an animation was made for. The game keeps those in folders by act, place and scene
    /// (_Cinematic/Act01/CAMP/CAMP_GoblinHuntCelebration…/), and names the others SCENE_PLACE_Name_….
    /// </summary>
    private static string SceneOf(string file, string label)
    {
        static string Words(string s) => System.Text.RegularExpressions.Regex.Replace(s.Replace('_', ' '), "(?<=[a-z])(?=[A-Z0-9])", " ").Trim();
        var act = "";
        var folder = "";
        var at = file.IndexOf("/_Cinematic/", StringComparison.OrdinalIgnoreCase);
        if (at >= 0)
        {
            var parts = file[(at + "/_Cinematic/".Length)..].Split('/');
            // Act01 / CAMP / CAMP_SceneName / HFL_M_Rig / file
            if (parts.Length >= 4)
            {
                var number = System.Text.RegularExpressions.Regex.Match(parts[0], "[0-9]+");
                if (number.Success) act = $"Act {int.Parse(number.Value)} · ";
                folder = parts[^3];
                // a folder of its own for the scene; a place's folder (END, CAMP) holds several, told apart by name
                if (folder.Contains('_')) return act + Words(folder);
            }
        }
        var mark = label.IndexOf("SCENE_", StringComparison.OrdinalIgnoreCase);
        if (mark >= 0)
        {
            var tokens = label[(mark + 6)..].Split('_', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2) return act + Words(tokens[0] + " " + tokens[1]);
            if (tokens.Length == 1) return act + Words(tokens[0]);
        }
        return folder.Length > 0 ? act + Words(folder) : "";
    }

    /// <summary>The game's romance and sex scenes. They are left out of the animation lists altogether.</summary>
    private static bool IsIntimate(string file) => System.Text.RegularExpressions.Regex.IsMatch(file,
        "(^|[_/])ROM([_/.]|$)|Romance|Romantic|Sex|Mating|OgreMate|BugBearMate|BugbearOgre|OgreBugbear|Kiss|SkinnyDip|Brothel|Orgy|Haarlep|Incubus|Naked|Seduc|NightWith|Lover|Caress|Intimate|Foreplay",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <param name="WearGlbs">The clothing the stand-in is shown in (the body's default underclothes).</param>
    /// <summary>Set for the request at hand: the previewed race has the romance scenes switched on.</summary>
    [ThreadStatic] public static bool WithRomance;
    /// <summary>A romance scene, for a race that does not have them switched on.</summary>
    private static bool Hidden(string file) => !WithRomance && IsIntimate(file);

    public record ScenePartner(string Role, string Rig, string BodyGlb, string AnimationGlb, List<string> WearGlbs, bool Shared = false);

    /// <summary>Plain clothes of the game's own for a stand-in of this body: the camp clothes, else the underclothes.</summary>
    private List<string> StandInClothes(string bodyKey)
    {
        var stats = ArmorStats;
        foreach (var name in new[] { "ARM_Camp_Body", "ARM_Vanity_Body_Shirt", "ARM_Underwear" })
        {
            var entry = stats.Ordered.FirstOrDefault(e => e.Name == name);
            var template = entry == null ? null : stats.Resolve(entry, "RootTemplate");
            if (template == null) continue;
            try
            {
                var visuals = StockItemVisuals(template, bodyKey).Where(VisualSources.ContainsKey).ToList();
                if (visuals.Count > 0) return visuals;
            }
            catch (Exception) { /* the next kind of clothes */ }
        }
        return new List<string>();
    }

    /// <summary>Where a clip has the hips at its start, or null when it does not say.</summary>
    private static Vector3? HipsAtStart(string gr2)
    {
        try
        {
            var track = (LSLib.Granny.GR2Utils.LoadModel(gr2).TrackGroups ?? new()).SelectMany(g => g.TransformTracks ?? new()).FirstOrDefault(t => t.Name == "Root_M");
            var points = track?.PositionCurve?.CurveData?.GetPoints();
            return points is { Count: > 0 } ? points[0] : null;
        }
        catch (Exception) { return null; }
    }

    private static readonly HashSet<string> CharacterNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Astarion", "Gale", "Shadowheart", "Laezel", "Wyll", "Karlach", "Halsin", "Minthara", "Jaheira", "Minsc", "Volo", "Daisy", "Raphael",
        "Mizora", "Emperor", "Withers", "Elminster", "Mystra", "Orin", "Gortash", "Ketheric", "Isobel", "Aylin", "Zevlor", "Kagha", "Rath",
        "Aradin", "Barth", "Remira", "Nettie", "Arabella", "Mol", "Dammon", "Rolan", "Alfira", "Lakrissa", "Cal", "Lia", "Auntie", "Ethel",
        "Mayrina", "Priestess", "Gut", "Dror", "Ragzlin", "Sazza", "Nere", "Glut", "Spaw", "Omeluum", "Blurg", "Zorru", "Voss", "Vlaakith",
        "Thorm", "Balthazar", "Yurgir", "Malus", "Gerringothe", "Thisobald", "Lorroakan", "Cazador", "Dolly", "Yenna", "Scratch", "Owlbear",
        "Florrick", "Ulder", "Duke", "Sarevok", "Viconia", "Helia", "Dribbles", "Lucretious", "Araj", "Oskar", "Lump", "Zhalk", "Us"
    };
    private static readonly HashSet<string> SceneCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "PLYR", "NPC", "CROWD", "CAMP", "ROM", "CRD", "CFM", "IVB", "WRD", "AVD", "SCO", "SWTD", "DFLT", "LOOP", "CINE", "SCENE", "END", "DEN",
        "GOB", "UND", "FOR", "PLA", "TUT", "CRE", "SCL", "HAV", "TWN", "LOW", "WYR", "EPI", "COMP", "ORI", "GLO", "ACT", "POSE", "IDLE", "ALT",
        "TALL", "SHORT", "FAIL", "PASS", "NEW", "OLD", "RUN", "WALK", "SIT", "LIE", "DIE", "HIT", "MID", "END", "LEFT", "RIGHT", "FWD", "BACK"
    };

    private static bool IsCharacter(string word) =>
        CharacterNames.Contains(word) ||
        (word.Length is >= 3 and <= 6 && word.All(c => c is >= 'A' and <= 'Z') && !SceneCodes.Contains(word));

    /// <summary>
    /// The other characters of a cutscene clip: the clips of the same shot made for other bodies (the game names
    /// them alike, apart from who plays them: …_BiteIntense_LOOP_PLYR and …_BiteIntense_LOOP_AST), each with a
    /// plain body of its build to play it on. For looking at the player's own clip in its setting.
    /// </summary>
    public List<ScenePartner> ScenePartners(string bodyKey, string id)
    {
        var result = new List<ScenePartner>();
        var mine = BodyAnimationOf(bodyKey, id);
        var at = mine.Id.IndexOf("/_Cinematic/", StringComparison.OrdinalIgnoreCase);
        if (at < 0 || Hidden(mine.Id)) return result;
        static (string Rig, string[] Tokens)? Parse(string file)
        {
            var match = System.Text.RegularExpressions.Regex.Match(Path.GetFileNameWithoutExtension(file), @"^([A-Za-z0-9]+_[A-Za-z]+)_Rig_(.+)$");
            return match.Success ? (match.Groups[1].Value, match.Groups[2].Value.Split('_', StringSplitOptions.RemoveEmptyEntries)) : null;
        }
        static bool IsPlayer(string token) => token.Equals("PLYR", StringComparison.OrdinalIgnoreCase) || token.Equals("Player", StringComparison.OrdinalIgnoreCase);
        var own = Parse(mine.Id);
        if (own == null) return result;
        var shot = own.Value.Tokens.Where(x => !IsPlayer(x)).ToList();
        // the scene's folder: the clip lies in it, or in a folder per body inside it
        var folder = mine.Id[..mine.Id.LastIndexOf('/')];
        if (folder.EndsWith("_Rig", StringComparison.OrdinalIgnoreCase) || System.Text.RegularExpressions.Regex.IsMatch(folder, "/[A-Z]{3}_[A-Z]{1,2}$")) folder = folder[..folder.LastIndexOf('/')];
        GetCatalog();
        // Who else is in the scene: every clip that is not the player's names its character near the end
        // (…_DrawDagger_AST_LOOP, …_StruggleIdle_Astarion). The clip of the very same shot is used when there is
        // one; the game often names the two sides of a shot differently, and then the nearest one stands in.
        static bool IsFiller(string x) => x.Length <= 2 || int.TryParse(x, out _) ||
            x.ToUpperInvariant() is "IN" or "OUT" or "LOOP" or "START" or "END" or "IDLE" or "DFLT" or "SCENE" or "CINE" or "SHOT" or "ALT" or "NESTED";
        var sceneWords = new HashSet<string>(folder[(folder.LastIndexOf('/') + 1)..].Split('_'), StringComparer.OrdinalIgnoreCase);
        var best = new Dictionary<string, (int Score, string File, string Rig, string Name)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files.Find(p => p.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".GR2", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (file.Equals(mine.Id, StringComparison.OrdinalIgnoreCase) || Hidden(file)) continue;
            var other = Parse(file);
            if (other == null || other.Value.Tokens.Any(IsPlayer)) continue;
            // the character: the last word that is not a filler and not part of the scene's own name
            var who = other.Value.Tokens.LastOrDefault(x => !IsFiller(x) && !sceneWords.Contains(x) && !shot.Contains(x, StringComparer.OrdinalIgnoreCase))
                      ?? other.Value.Tokens.LastOrDefault(x => !IsFiller(x));
            // Only words that name someone: the game's short codes (AST, DSY, GOR) and the names of its characters.
            // Anything else at the end of a name is a part of the shot, not a person.
            if (who == null || !IsCharacter(who)) continue;
            // AST and Astarion are the same character
            var key = who.Length >= 3 ? who[..3] : who;
            var shared = other.Value.Tokens.Count(x => !IsFiller(x) && !sceneWords.Contains(x) && shot.Contains(x, StringComparer.OrdinalIgnoreCase));
            var exact = shot.All(x => other.Value.Tokens.Contains(x, StringComparer.OrdinalIgnoreCase));
            var loops = other.Value.Tokens.Any(x => x.Equals("LOOP", StringComparison.OrdinalIgnoreCase) || x.Contains("Idle", StringComparison.OrdinalIgnoreCase));
            var score = (exact ? 1000 : 0) + shared * 10 + (loops ? 1 : 0);
            if (!best.TryGetValue(key, out var known) || score > known.Score)
                best[key] = (score, file, other.Value.Rig, (known.Name is { Length: > 0 } n && n.Length > who.Length ? n : who) + "");
            else if (who.Length > known.Name.Length) best[key] = known with { Name = who };
        }
        var myHips = HipsAtStart(Extracted(mine.Id));
        foreach (var (role, file, rig) in best.Values.OrderByDescending(x => x.Score).Take(5)
                     .Select(x => (x.Name + (x.Score >= 1000 ? "" : " (nearest clip)"), x.File, x.Rig)))
        {
            // An elf, a half-elf or a drow wears the human body of its build, so that is what stands in for it.
            BodyVariant? BodyOf(string r) => _bodies!.Values.FirstOrDefault(b => b.Available && string.Equals(b.AssetPrefix, r, StringComparison.OrdinalIgnoreCase));
            var build = rig.Contains('_') ? rig[(rig.IndexOf('_') + 1)..] : "M";
            var body = BodyOf(rig) ?? BodyOf("HUM_" + build) ?? BodyOf("HUM_M");
            var skeleton = SkeletonGr2(rig) ?? (body?.AssetPrefix is { } bodyRig ? SkeletonGr2(bodyRig) : null);
            if (body == null || skeleton == null) continue;
            try
            {
                // Shots in which the characters are in body contact (one over the other, a grab, a carry) are made
                // around one shared spot: their clips start well apart. Stand-ins are left out of those; they are
                // only shown standing by, apart from the character.
                // A shot the characters play together is made around one shared spot (their clips start apart);
                // the stand-in then stays where its clip puts it.
                var hips = HipsAtStart(Extracted(file));
                var shared = myHips is { } mineAt && hips is { } theirsAt && Math.Sqrt(Math.Pow(mineAt.X - theirsAt.X, 2) + Math.Pow(mineAt.Z - theirsAt.Z, 2)) > 0.3;
                // A stand-in is never shown bare: without the body's default underclothes it is left out.
                var wear = StandInClothes(body.Key);
                if (wear.Count == 0) continue;
                var glb = CachePath("anims2", Path.Combine("_partners", rig, Path.GetFileNameWithoutExtension(file) + ".glb"));
                lock (_lock)
                {
                    if (!File.Exists(glb))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(glb)!);
                        ModelConverter.AnimationToGlb(Extracted(file), glb, Extracted(skeleton));
                    }
                }
                result.Add(new ScenePartner(role, rig, RawBodyGlb(body.Key), glb, wear.Select(GetVisualGlb).ToList(), shared));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"The cutscene partner {role} could not be prepared: {e.Message}");
            }
        }
        return result;
    }

    private static string AnimationKind(string label, bool conversationSet)
    {
        bool Has(string part) => label.Contains(part, StringComparison.OrdinalIgnoreCase);
        if (Has("CINE_") || label.StartsWith("DFLT_PM_", StringComparison.OrdinalIgnoreCase)) return "talk";
        if (conversationSet) return Has("SCENE_") ? "scenes" : "talk";
        if (Has("SCENE_")) return "scenes";
        if (Has("_SPL_")) return "spells";
        if (Has("_CMBT_") || Has("_REAC_") || Has("_DIE_") || Has("_STAT_")) return "combat";
        if (Has("_LOCO_") || Has("Jump") || Has("Climb")) return "move";
        if (Has("_IDLE_")) return "idle";
        return "other";
    }

    /// <summary>Every animation of the sets a body uses, in the game's own order of preference.</summary>
    public List<BodyAnimation> BodyAnimations(string bodyKey)
    {
        var prefix = GetBody(bodyKey).AssetPrefix!;
        var listKey = prefix + (WithRomance ? "|romance" : "");
        lock (_lock)
        {
            if (_bodyAnimations.TryGetValue(listKey, out var known)) return known;
        }
        var result = new List<BodyAnimation>();
        var slotsOfFile = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var baseVisual = BankNodes.Values.FirstOrDefault(n => n.Str("Name") == prefix + "_Base" &&
                                                              n.Kids("AnimationWaterfall").Any(w => (w.Str("Object") ?? "").Length > 0));
        if (baseVisual != null)
        {
            var setIds = baseVisual.Kids("AnimationWaterfall").Select(w => w.Str("Object") ?? "").Where(x => x.Length > 0).Distinct().ToList();
            var (_, sets) = AnimationLookup(Array.Empty<string>(), setIds, index: true);
            var files = _animationFiles ?? new();
            var slots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var setId in setIds)
            {
                if (!sets.TryGetValue(setId, out var set)) continue;
                var conversation = (set.Str("Name") ?? "").Contains("CINE", StringComparison.OrdinalIgnoreCase);
                foreach (var subSet in set.Descendants("AnimationSubSets").SelectMany(s => s.Kids("Object")))
                    foreach (var slot in subSet.Kids("Animation").SelectMany(a => a.Kids("Object")))
                    {
                        // the first set that fills a slot is the one the game uses
                        if (!slots.Add((subSet.Str("MapKey") ?? "") + "|" + slot.Str("MapKey"))) continue;
                        if (slot.Str("ID") is not { } id || !files.TryGetValue(id, out var file) || !Files.Exists(file)) continue;
                        if (Hidden(file)) continue;
                        var name = Path.GetFileNameWithoutExtension(file);
                        var match = System.Text.RegularExpressions.Regex.Match(name, @"^([A-Za-z0-9]+_[A-Za-z]+)_Rig_(.+)$");
                        var label = match.Success ? match.Groups[2].Value : name;
                        var rig = match.Success ? match.Groups[1].Value : "";
                        if (label.Contains("Additive", StringComparison.OrdinalIgnoreCase)) continue;
                        if (slot.Str("MapKey") is { Length: > 0 } slotKey)
                        {
                            if (!slotsOfFile.TryGetValue(label, out var filled)) slotsOfFile[label] = filled = new List<string>();
                            filled.Add(slotKey);
                        }
                        if (!labels.Add(label)) continue;
                        var scene = SceneOf(file, label);
                        var inSceneFolder = file.Contains("/_Cinematic/", StringComparison.OrdinalIgnoreCase);
                        var kind = inSceneFolder ? "scenes" : AnimationKind(label, conversation);
                        result.Add(new BodyAnimation(file, label, false, kind,
                            rig.Equals(prefix, StringComparison.OrdinalIgnoreCase) ? "" : rig, kind == "scenes" ? (scene.Length > 0 ? scene : "Other scenes") : ""));
                    }
            }
        }
        if (result.Count == 0)
            // No sets found for this body: what lies in its own folder.
            result = RigAnimations(bodyKey).Select(a => new BodyAnimation(a.Id, a.Label, a.Featured, AnimationKind(a.Label, false), "")).ToList();
        else
        {
            var byLabel = result.ToDictionary(a => a.Label, StringComparer.OrdinalIgnoreCase);
            var featured = new List<string>(FeaturedAnimations.Where(byLabel.ContainsKey));
            foreach (var kind in FeaturedKinds)
            {
                var pick = byLabel.Keys.Where(l => l.Contains(kind, StringComparison.OrdinalIgnoreCase) && !l.Contains("CINE", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(l => l.Length).ThenBy(l => l, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (pick != null && !featured.Contains(pick, StringComparer.OrdinalIgnoreCase)) featured.Add(pick);
            }
            result = featured.Select(l => byLabel[l] with { Featured = true })
                .Concat(result.Where(a => !featured.Contains(a.Label, StringComparer.OrdinalIgnoreCase)).OrderBy(a => a.Label, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }
        lock (_lock)
        {
            _bodyAnimations[listKey] = result;
            _bodySlots[listKey] = slotsOfFile;
        }
        return result;
    }

    private BodyAnimation BodyAnimationOf(string bodyKey, string id) =>
        BodyAnimations(bodyKey).FirstOrDefault(a => a.Id == id) ?? throw new UserError("That animation is not one of this body's.");

    /// <summary>
    /// A game animation file as a model the preview can play on this body. One borrowed from another body is
    /// first given this body's bone lengths (the game's files carry the lengths of the body they were made for).
    /// </summary>
    private string PreviewAnimation(string prefix, BodyAnimation animation, string gr2, string glb)
    {
        lock (_lock)
        {
            if (File.Exists(glb)) return glb;
            Directory.CreateDirectory(Path.GetDirectoryName(glb)!);
            var skeleton = Extracted(SkeletonGr2(prefix)!);
            var source = gr2;
            if (animation.Rig.Length > 0 && SkeletonGr2(animation.Rig) is { } theirs)
            {
                source = Path.ChangeExtension(glb, ".onbody.GR2");
                AdaptToBody(gr2, Extracted(theirs), skeleton, source);
            }
            ModelConverter.AnimationToGlb(source, glb, skeleton);
            return glb;
        }
    }

    public string BodyAnimationGlb(string bodyKey, string id)
    {
        var prefix = GetBody(bodyKey).AssetPrefix!;
        var animation = BodyAnimationOf(bodyKey, id);
        var glb = CachePath("anims2", Path.Combine(prefix, (animation.Rig.Length > 0 ? animation.Rig + "@" : "") + animation.Label + ".glb"));
        try { return PreviewAnimation(prefix, animation, Extracted(animation.Id), glb); }
        catch (Exception e) when (e is not UserError) { throw new UserError($"“{animation.Label}” could not be converted: {e.Message}"); }
    }

    private static void AdaptToBody(string animGr2, string theirSkeleton, string bodySkeleton, string outGr2)
    {
        static Dictionary<string, Vector3> Rest(string gr2) => LSLib.Granny.GR2Utils.LoadModel(gr2).Skeletons[0].Bones
            .GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First().Transform.Translation);
        var mine = Rest(bodySkeleton);
        var theirs = Rest(theirSkeleton);
        // how much lower (or higher) this body's hips are: everything that moves through space scales with it
        var ratio = mine.TryGetValue("Root_M", out var a) && theirs.TryGetValue("Root_M", out var b) && b.Length > 1e-4f ? a.Length / b.Length : 1f;
        var root = LSLib.Granny.GR2Utils.LoadModel(animGr2);
        foreach (var track in (root.TrackGroups ?? new()).SelectMany(g => g.TransformTracks ?? new()))
        {
            var curve = track.PositionCurve?.CurveData;
            if (curve == null || track.Name == null || !mine.TryGetValue(track.Name, out var rest)) continue;
            List<Vector3> points;
            List<float> knots;
            try
            {
                points = curve.GetPoints();
                knots = curve.GetKnots();
            }
            catch (Exception) { continue; }
            var moving = points.Count > 1 && points.Count == knots.Count;
            var travels = track.Name == "Root_M" || track.Name.StartsWith("Dummy", StringComparison.OrdinalIgnoreCase);
            if (!moving)
            {
                // a bone's fixed place is its length: this body's own, except for what travels
                var p = travels && points.Count == 1 ? points[0] * ratio : rest;
                track.PositionCurve!.CurveData = new D3Constant32f
                {
                    CurveDataHeader_D3Constant32f = new CurveDataHeader { Format = (byte)CurveFormat.D3Constant32f, Degree = 0 },
                    Controls = new[] { p.X, p.Y, p.Z }
                };
                continue;
            }
            var header = curve.GetType().GetFields().Select(f => f.GetValue(curve)).OfType<CurveDataHeader>().FirstOrDefault();
            var plain = new DaK32fC32f
            {
                CurveDataHeader_DaK32fC32f = new CurveDataHeader { Format = (byte)CurveFormat.DaK32fC32f, Degree = header?.Degree ?? 1 }
            };
            plain.SetKnots(knots);
            plain.SetPoints(points.Select(p => p * ratio).ToList());
            track.PositionCurve!.CurveData = plain;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(outGr2)!);
        var o = new ExporterOptions();
        o.LoadGameSettings(Game.BaldursGate3);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = outGr2;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
    }
}
