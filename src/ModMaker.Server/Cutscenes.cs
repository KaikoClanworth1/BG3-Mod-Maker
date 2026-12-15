using System.Text.Json;
using LSLib.LS;
using OpenTK.Mathematics;

namespace ModMaker;

// Who else is in a cutscene shot, as the game itself decides it.
//
// A cutscene is a timeline (Public/<mod>/Timeline/Generated/<name>.lsf). It lists its actors by an id, and for every
// actor the clips it plays (TLAnimation: which animation slot, from when to when, and the place and facing the clip
// is played at). The scene file beside it (<name>_Scene.lsf) says which character each actor is: an actor is the
// n-th scene actor of its kind, and a scene actor names a character of the game by its id. The animation slot is
// the same for every body; each character finds its own clip for it in its own animation sets.
//
// So, for a clip of the player: find the timelines that use its slot, take the other actors that play something at
// the same time, look up their characters and their own clips, and place them as the timeline does, relative to
// the player.

public partial class GameData
{
    public record SceneCharacter(string Name, string Rig, List<string> ModelGlbs, string AnimationGlb, float[] Position, float Yaw, float Rate, float Offset);

    /// <summary>
    /// A thing a cutscene brings along (a mirror, a cup, a parasite jar). Pinned to a bone of a character
    /// (Holder null = the player, else the name of another character of the shot), with its place and turn inside
    /// that bone; or standing free (Bone null), with its place and turn as seen from the player's clip.
    /// </summary>
    public record SceneProp(string Name, string? ModelGlb, string? Bone, string? Holder, float[] Position, float[] Turn);

    private Dictionary<string, string>? _timelineTemplates;

    /// <summary>
    /// What an item actor of a timeline is. The game keeps a small template per such actor, in
    /// Public/&lt;module&gt;/TimelineTemplates/&lt;timeline&gt;/&lt;actor&gt;.lsf, that names the item it is a copy of.
    /// </summary>
    private (string Name, string? Glb)? TimelineProp(string actor)
    {
        string? path;
        lock (_lock)
        {
            _timelineTemplates ??= Files.Find(p => p.Contains("/TimelineTemplates/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase))
                .GroupBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            if (!_timelineTemplates.TryGetValue(actor, out path)) return null;
        }
        Node? own;
        lock (_lock) own = Files.LoadResource(path).Regions.Values.SelectMany(r => r.Descendants("GameObjects")).FirstOrDefault();
        if (own == null) return null;
        var parent = own.Str("ParentTemplateId");
        var visual = own.Str("VisualTemplate") is { Length: > 0 } v ? v : TemplateValue(parent, "VisualTemplate");
        var name = "";
        if ((own.Str("DisplayName") ?? TemplateValue(parent, "DisplayName")) is { } handle) Loca.TryGetValue(handle.Split(';')[0], out name!);
        if (string.IsNullOrWhiteSpace(name)) name = (TemplateValue(parent, "Name") ?? own.Str("Name") ?? "item").Replace('_', ' ');
        return (name, ItemModel(visual, name));
    }

    /// <summary>An item's model as a file the viewer loads, from its visual; null when there is none.</summary>
    public string? ItemModel(string? visual, string name)
    {
        string? glb = null;
        try
        {
            var source = ItemVisual(visual)?.Str("SourceFile");
            if (!string.IsNullOrEmpty(source) && Files.Exists(source))
            {
                var gr2 = Extracted(source);
                var made = CachePath("weapons", Path.GetFileNameWithoutExtension(source) + ".glb");
                lock (_lock)
                    if (!File.Exists(made)) Convert(() => ModelConverter.Gr2ToGlb(gr2, made, dropLods: true), "the game item's model");
                glb = made;
            }
        }
        catch (Exception e) { Console.Error.WriteLine($"The model of the item {name} could not be made: {e.Message}"); }
        return glb;
    }

    public class CutsceneIndexState
    {
        public bool Ready { get; set; }
        public bool Running { get; set; }
        public int Done { get; set; }
        public int Total { get; set; }
        public string? Error { get; set; }
    }

    private class CutsceneIndex
    {
        public List<string> Timelines { get; set; } = new();
        /// <summary>Animation slot -> the timelines (by number) that play it.</summary>
        public Dictionary<string, List<int>> Slots { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>A character placed in the game -> its template and its own look, when it has one.</summary>
        public Dictionary<string, string[]> Characters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Animation slot (only those a timeline plays) -> every clip any animation set of the game fills it with.</summary>
        public Dictionary<string, List<string>> SlotFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private CutsceneIndex? _cutscenes;
    /// <summary>When set, the steps of the last look-up are noted here (for finding out why someone is missing).</summary>
    public List<string>? SceneTrace;
    private void Trace(string what) => SceneTrace?.Add(what);
    private readonly CutsceneIndexState _cutsceneState = new();
    private readonly object _cutsceneLock = new();
    /// <summary>Per body: animation file -> the slots it fills in that body's sets.</summary>
    private readonly Dictionary<string, Dictionary<string, List<string>>> _bodySlots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A timeline writes an id with the bytes of its last two groups swapped pairwise; this turns it back.</summary>
    private static string SwapId(string id)
    {
        if (id.Length != 36) return id;
        var c = id.ToCharArray();
        void Swap(int at)
        {
            (c[at], c[at + 2]) = (c[at + 2], c[at]);
            (c[at + 1], c[at + 3]) = (c[at + 3], c[at + 1]);
        }
        Swap(19);
        Swap(24);
        Swap(28);
        Swap(32);
        return new string(c);
    }

    private static string CutsceneIndexFile => CachePath("cutscenes_v3.json");

    public CutsceneIndexState CutsceneState()
    {
        lock (_cutsceneLock)
        {
            if (_cutscenes == null && !_cutsceneState.Running && File.Exists(CutsceneIndexFile))
            {
                try
                {
                    _cutscenes = JsonSerializer.Deserialize<CutsceneIndex>(File.ReadAllText(CutsceneIndexFile));
                    _cutsceneState.Ready = _cutscenes != null;
                }
                catch (Exception) { _cutscenes = null; }
            }
            return new CutsceneIndexState { Ready = _cutsceneState.Ready, Running = _cutsceneState.Running, Done = _cutsceneState.Done, Total = _cutsceneState.Total, Error = _cutsceneState.Error };
        }
    }

    /// <summary>Reads every cutscene of the game once, in the background, and keeps what is needed in the cache.</summary>
    public void StartCutsceneIndex()
    {
        lock (_cutsceneLock)
        {
            if (CutsceneState().Ready || _cutsceneState.Running) return;
            _cutsceneState.Running = true;
            _cutsceneState.Error = null;
        }
        var thread = new Thread(() =>
        {
            try
            {
                var index = new CutsceneIndex();
                var timelines = Files.Find(p => p.Contains("/Timeline/Generated/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase)
                                               && !p.EndsWith("_Scene.lsf", StringComparison.OrdinalIgnoreCase) && !p.EndsWith("_Prefetch.lsf", StringComparison.OrdinalIgnoreCase)).ToList();
                var characters = Files.Find(p => p.Contains("/Characters/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase) &&
                                                (p.Contains("/Globals/", StringComparison.OrdinalIgnoreCase) || p.Contains("/Levels/", StringComparison.OrdinalIgnoreCase))).ToList();
                lock (_cutsceneLock) _cutsceneState.Total = timelines.Count + characters.Count;
                foreach (var path in characters)
                {
                    try
                    {
                        Resource res;
                        lock (_lock) res = Files.LoadResource(path);
                        foreach (var node in res.Regions.Values.SelectMany(r => r.Descendants("GameObjects")))
                            if (node.Str("MapKey") is { } id && node.Str("TemplateName") is { } template)
                                index.Characters[id] = new[] { template, node.Str("CharacterVisualResourceID") ?? "", node.Str("Name") ?? "" };
                    }
                    catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}"); }
                    lock (_cutsceneLock) _cutsceneState.Done++;
                }
                foreach (var path in timelines)
                {
                    try
                    {
                        Resource res;
                        lock (_lock) res = Files.LoadResource(path);
                        var slots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var c in res.Regions.Values.SelectMany(r => r.Descendants("EffectComponent")))
                            if (c.Str("Type") == "TLAnimation" && c.Str("AnimationSourceId") is { Length: 36 } slot) slots.Add(slot);
                        if (slots.Count > 0)
                        {
                            index.Timelines.Add(path);
                            foreach (var slot in slots)
                            {
                                if (!index.Slots.TryGetValue(slot, out var list)) index.Slots[slot] = list = new List<int>();
                                list.Add(index.Timelines.Count - 1);
                            }
                        }
                    }
                    catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}"); }
                    lock (_cutsceneLock) _cutsceneState.Done++;
                }
                // Every clip that fills one of those slots, whatever set it is in: a companion's own clips are in sets
                // of their own that their body does not list.
                AnimationLookup(Array.Empty<string>(), Array.Empty<string>(), index: true);
                var files = _animationFiles ?? new();
                var sets = Files.Find(p => p.Contains("/Content/Assets/Characters/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase)).ToList();
                lock (_cutsceneLock) _cutsceneState.Total += sets.Count;
                foreach (var path in sets)
                {
                    try
                    {
                        Resource res;
                        lock (_lock) res = Files.LoadResource(path);
                        if (res.Regions.TryGetValue("AnimationSetBank", out var bank))
                            foreach (var entry in bank.Descendants("Animation").SelectMany(a => a.Kids("Object")))
                                if (entry.Str("MapKey") is { } slot && index.Slots.ContainsKey(slot) && entry.Str("ID") is { } id && files.TryGetValue(id, out var file))
                                {
                                    if (!index.SlotFiles.TryGetValue(slot, out var list)) index.SlotFiles[slot] = list = new List<string>();
                                    if (!list.Contains(file, StringComparer.OrdinalIgnoreCase)) list.Add(file);
                                }
                    }
                    catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {path}: {e.Message}"); }
                    lock (_cutsceneLock) _cutsceneState.Done++;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(CutsceneIndexFile)!);
                File.WriteAllText(CutsceneIndexFile, JsonSerializer.Serialize(index));
                lock (_cutsceneLock)
                {
                    _cutscenes = index;
                    _cutsceneState.Ready = true;
                    _cutsceneState.Running = false;
                }
                // reading eleven thousand files leaves a great deal of memory behind: give it back
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();
            }
            catch (Exception e)
            {
                lock (_cutsceneLock)
                {
                    _cutsceneState.Running = false;
                    _cutsceneState.Error = e.Message;
                }
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "cutscene index" };
        thread.Start();
    }

    private static readonly System.Text.RegularExpressions.Regex YoungOrDummy = new(
        "Boy|Girl|Child|Kid|Teen|Youth|Young|Baby|Toddler|Infant|Orphan|Urchin|Student|Pupil|Tiefling_?Child|Dummy|Placeholder|Mannequin|Mate$|OgreMate|BugBearMate",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static bool NotShown(string name) => ChildModel.IsMatch(name) || YoungOrDummy.IsMatch(name);

    private static float YawOf(float[] q) => q.Length >= 4 ? 2f * MathF.Atan2(q[1], q[3]) : 0f;

    /// <summary>The clip a character plays for an animation slot: the first of its own animation sets that fills it.</summary>
    private string? ClipOfSlot(Node baseVisual, string slot)
    {
        var setIds = baseVisual.Kids("AnimationWaterfall").Select(w => w.Str("Object") ?? "").Where(x => x.Length > 0).Distinct().ToList();
        var (_, sets) = AnimationLookup(Array.Empty<string>(), setIds, index: true);
        foreach (var setId in setIds)
        {
            if (!sets.TryGetValue(setId, out var set)) continue;
            foreach (var entry in set.Descendants("AnimationSubSets").SelectMany(s => s.Kids("Object")).SelectMany(s => s.Kids("Animation")).SelectMany(a => a.Kids("Object")))
                if (string.Equals(entry.Str("MapKey"), slot, StringComparison.OrdinalIgnoreCase) && entry.Str("ID") is { } id &&
                    _animationFiles != null && _animationFiles.TryGetValue(id, out var file) && Files.Exists(file))
                    return file;
        }
        return null;
    }

    /// <summary>
    /// A character of the game as the models it is drawn with (body, head, hair… each on the same bones), its
    /// build, and the entry that names its bones and animation sets. Null for anything that is not a person the
    /// preview shows: no look of its own, a creature without a body of the known builds, or a child.
    /// </summary>
    private (string Name, string Rig, Node BaseVisual, List<string> Models, string Skeleton)? CharacterLook(string characterId)
    {
        var index = _cutscenes;
        string? template = characterId, visualId = null, name = null;
        if (index != null && index.Characters.TryGetValue(characterId, out var placed))
        {
            template = placed[0];
            visualId = placed[1].Length > 0 ? placed[1] : null;
            name = placed[2];
        }
        visualId ??= template == null ? null : CharacterTemplateValue(template, "CharacterVisualResourceID");
        var look = BankNode(visualId);
        var baseVisual = BankNode(look?.Str("BaseVisual"));
        var skeleton = BankNode(baseVisual?.Str("SkeletonResource"))?.Str("SourceFile");
        if (look == null || baseVisual == null || string.IsNullOrEmpty(skeleton) || !Files.Exists(skeleton)) return null;
        var rig = Path.GetFileNameWithoutExtension(skeleton);
        if (rig.EndsWith("_Base", StringComparison.OrdinalIgnoreCase)) rig = rig[..^5];
        name ??= template == null ? null : CharacterTemplateValue(template, "Name");
        name ??= rig;
        // Never a child, and not the placeholder figures the game stands in for the player.
        if (NotShown(rig) || NotShown(name) || NotShown(look.Str("Name") ?? "") || NotShown(template ?? "")) return null;

        var models = new List<string>();
        var bare = false;
        foreach (var slot in look.Kids("Slots"))
        {
            var slotName = slot.Str("Slot") ?? "";
            var id = slot.Str("VisualResource");
            if (id == null || !VisualSources.ContainsKey(id)) continue;
            var visualName = BankNode(id)?.Str("Name") ?? "";
            if (NotShown(visualName)) return null;
            if (slotName.Contains("Private", StringComparison.OrdinalIgnoreCase) || visualName.Contains("Genital", StringComparison.OrdinalIgnoreCase) ||
                visualName.Contains("Private", StringComparison.OrdinalIgnoreCase)) continue;
            if (visualName.Contains("_NKD_Body", StringComparison.OrdinalIgnoreCase) || slotName.Equals("Underwear", StringComparison.OrdinalIgnoreCase)) bare = true;
            if (slotName.Equals("Underwear", StringComparison.OrdinalIgnoreCase)) continue;
            try { models.Add(GetVisualGlb(id)); }
            catch (Exception) { /* a piece that cannot be read is left out */ }
        }
        if (models.Count == 0) return null;
        // A character whose look is its bare body (the companions are dressed by what they carry, which is not
        // part of their look) gets the game's plain camp clothes; without any, it is not shown.
        if (bare)
        {
            GetCatalog();
            BodyVariant? BodyOf(string r) => _bodies!.Values.FirstOrDefault(b => b.Available && string.Equals(b.AssetPrefix, r, StringComparison.OrdinalIgnoreCase));
            var build = rig.Contains('_') ? rig[(rig.IndexOf('_') + 1)..] : "M";
            var body = BodyOf(rig) ?? BodyOf("HUM_" + build) ?? BodyOf("HUM_M");
            var clothes = body == null ? new List<string>() : StandInClothes(body.Key);
            if (clothes.Count == 0) return null;
            models.AddRange(clothes.Select(GetVisualGlb));
        }
        var pretty = System.Text.RegularExpressions.Regex.Replace(name, "^(S_)?(Player_|GLO_|CAMP_|[A-Z]{3}_)+", "");
        pretty = System.Text.RegularExpressions.Regex.Replace(pretty, "_[0-9a-f]{8}-.*$", "").Replace('_', ' ').Trim();
        return (pretty.Length > 0 ? pretty : name, rig, baseVisual, models, skeleton);
    }

    /// <summary>The other characters of the shot a clip of the player belongs to, as the game's timeline has them.</summary>
    /// <param name="heldAt">When given: filled with the bones of the player the scene pins an item to (Dummy_R_Hand…).</param>
    /// <param name="props">When given: filled with the things the scene brings along that are with the player or near.</param>
    public List<SceneCharacter> SceneCharacters(string bodyKey, string id, List<string>? heldAt = null, List<SceneProp>? props = null)
    {
        var result = new List<SceneCharacter>();
        var index = _cutscenes;
        var mine = BodyAnimationOf(bodyKey, id);
        if (index == null || Hidden(mine.Id)) return result;
        var prefix = GetBody(bodyKey).AssetPrefix!;
        List<string>? mySlots = null;
        lock (_lock)
        {
            // by the clip's name: the same shot exists once per body, and the game may fill the slot with another
            // body's copy than the one the list shows
            if (_bodySlots.TryGetValue(prefix + (WithRomance ? "|romance" : ""), out var byLabel)) byLabel.TryGetValue(mine.Label, out mySlots);
        }
        // A timeline names a clip by the slot it fills or by the clip's own entry, so both count; and so do the
        // copies of the same shot made for other bodies.
        mySlots = new List<string>(mySlots ?? new List<string>());
        {
            var name = Path.GetFileName(mine.Id);
            // (some bodies' copies carry an extra word in front: DFLT_SCENE_… beside SCENE_…)
            var from = name.IndexOf("SCENE_", StringComparison.OrdinalIgnoreCase);
            var shot = from >= 0 ? name[from..] : name[(name.IndexOf("_Rig_", StringComparison.OrdinalIgnoreCase) + 1)..];
            var folder = mine.Id[..mine.Id.LastIndexOf('/')];
            var copies = Files.Find(p => p.EndsWith(shot, StringComparison.OrdinalIgnoreCase) && p.Contains("/_Anims/", StringComparison.OrdinalIgnoreCase)).Take(40).Append(mine.Id).Distinct().ToList();
            var (entries, _) = AnimationLookup(copies, Array.Empty<string>());
            foreach (var copy in copies)
                if (entries.TryGetValue(copy, out var found))
                    mySlots.AddRange(found.Select(e => e.Str("ID")).Where(x => x != null)!);
        }
        Trace($"slots and entries of the clip: {mySlots.Count}");
        if (mySlots.Count == 0) return result;

        // the timeline that plays this clip; with several, the one named most like the clip
        var words = Path.GetFileNameWithoutExtension(mine.Id).Split('_').Where(w => w.Length > 2).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var timeline = mySlots.SelectMany(s => index.Slots.TryGetValue(s, out var t) ? t : new List<int>()).Distinct().Select(n => index.Timelines[n])
            .Where(p => !Hidden(p))
            .OrderByDescending(p => Path.GetFileNameWithoutExtension(p).Split('_').Count(words.Contains)).ThenBy(p => p.Length).FirstOrDefault();
        Trace($"timeline: {timeline ?? "none"}");
        if (timeline == null) return result;

        Resource content, scene;
        try
        {
            lock (_lock)
            {
                content = Files.LoadResource(timeline);
                var scenePath = timeline[..^4] + "_Scene.lsf";
                if (!Files.Exists(scenePath)) return result;
                scene = Files.LoadResource(scenePath);
            }
        }
        catch (Exception) { return result; }

        // actor -> (is the player, kind of scene actor, which one of that kind)
        var actors = new Dictionary<string, (bool Player, string Kind, int Number, string Role)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in content.Regions.Values.SelectMany(r => r.Descendants("TimelineActorData")).SelectMany(d => d.Kids("Object")))
        {
            var value = entry.Kids("Value").FirstOrDefault();
            if (entry.Str("MapKey") is not { } actor || value == null) continue;
            int.TryParse(value.Str("SceneActorIndex"), out var number);
            actors[actor] = (value.Str("IsPlayer") == "True", value.Str("SceneActorType") ?? "", number, value.Str("ActorTypeId") ?? "");
        }
        // kind of scene actor -> the characters of that kind, in order
        var cast = new Dictionary<string, List<string>>();
        foreach (var actor in scene.Regions.Values.SelectMany(r => r.Descendants("TLActor")))
        {
            var kind = actor.Str("ActorType") ?? "";
            if (!cast.TryGetValue(kind, out var list)) cast[kind] = list = new List<string>();
            list.Add(actor.Str("TemplateId") is { Length: 36 } template ? template : "");
        }

        var clips = new List<(string Actor, string Slot, float Start, float End, float[] Position, float[] Turn, float Rate, float Offset)>();
        foreach (var c in content.Regions.Values.SelectMany(r => r.Descendants("EffectComponent")))
        {
            if (c.Str("Type") != "TLAnimation" || c.Str("AnimationSourceId") is not { Length: 36 } slot) continue;
            var actor = c.Kids("Actor").FirstOrDefault()?.Str("UUID");
            var target = c.Kids("TargetTransform").FirstOrDefault();
            if (actor == null) continue;
            static float F(string? s, float otherwise) => float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : otherwise;
            clips.Add((actor, slot, F(c.Str("StartTime"), 0f), F(c.Str("EndTime"), 0f),
                target == null ? new[] { 0f, 0f, 0f } : Floats(target, "Position") ?? new[] { 0f, 0f, 0f },
                target == null ? new[] { 0f, 0f, 0f, 1f } : Floats(target, "RotationQuat") ?? new[] { 0f, 0f, 0f, 1f },
                F(c.Str("AnimationPlayRate"), 1f), F(c.Str("AnimationPlayStartOffset"), 0f)));
        }
        var own = clips.Where(c => mySlots.Contains(c.Slot, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(c => actors.TryGetValue(c.Actor, out var a) && a.Player).ThenBy(c => c.Start).Cast<(string Actor, string Slot, float Start, float End, float[] Position, float[] Turn, float Rate, float Offset)?>().FirstOrDefault();
        Trace($"actors {actors.Count}, cast kinds {string.Join(",", cast.Select(c => c.Key + ":" + c.Value.Count))}, clips {clips.Count}, own clip found: {own != null}");
        if (own == null) return result;
        var me = own.Value;
        var myHips = HipsAtStart(Extracted(mine.Id)) ?? Vector3.Zero;
        var myYaw = YawOf(me.Turn);
        // Items of the scene are actors of their own, pinned to a bone of a character: those pinned to the player.
        if (heldAt != null)
            foreach (var c in content.Regions.Values.SelectMany(r => r.Descendants("EffectComponent")).Where(c => c.Str("Type") == "TLTransform"))
            {
                var pinned = c.Kids("Actor").FirstOrDefault()?.Str("UUID");
                if (pinned == null || !actors.TryGetValue(pinned, out var what) || !what.Role.Equals("item", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var frame in c.Descendants("frameOfReference"))
                    if (string.Equals(frame.Str("targetId"), me.Actor, StringComparison.OrdinalIgnoreCase) && frame.Str("targetBone") is { Length: > 0 } bone &&
                        !heldAt.Contains(bone, StringComparer.OrdinalIgnoreCase))
                        heldAt.Add(bone);
            }

        var shownAs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // actor -> the name it is shown under
        var seen = new HashSet<string>();
        foreach (var group in clips.Where(c => !c.Actor.Equals(me.Actor, StringComparison.OrdinalIgnoreCase)).GroupBy(c => c.Actor, StringComparer.OrdinalIgnoreCase))
        {
            if (result.Count >= 5) break;
            if (!actors.TryGetValue(group.Key, out var who) || who.Player) { Trace($"actor {group.Key}: the player or unknown"); continue; }
            // Only the scene's speaking characters. Its "peanut" places are for whoever of the party stands by, and
            // carry a placeholder character.
            if (!who.Role.Equals("character", StringComparison.OrdinalIgnoreCase)) { Trace($"actor {group.Key}: a bystander place ({who.Role})"); continue; }
            if (!seen.Add(who.Kind + "#" + who.Number)) continue;
            if (!cast.TryGetValue(who.Kind, out var ofKind) || who.Number < 0 || who.Number >= ofKind.Count || ofKind[who.Number].Length == 0) { Trace($"actor {group.Key}: kind {who.Kind} #{who.Number} names no character"); continue; }
            // what this actor plays while the player's clip runs
            // (a clip that does not overlap on paper still counts: the nearest one in time)
            var theirs = group.Select(c => (Clip: c, Overlap: Math.Min(c.End, me.End) - Math.Max(c.Start, me.Start)))
                .OrderByDescending(x => x.Overlap).Select(x => x.Clip).Cast<(string Actor, string Slot, float Start, float End, float[] Position, float[] Turn, float Rate, float Offset)?>().FirstOrDefault();
            if (theirs == null) { Trace($"actor {group.Key} ({ofKind[who.Number]}): plays nothing during the clip"); continue; }
            var t = theirs.Value;
            try
            {
                var character = CharacterLook(ofKind[who.Number]);
                if (character == null) { Trace($"character {ofKind[who.Number]}: no look that can be shown"); continue; }
                var c = character.Value;
                var file = ClipOfSlot(c.BaseVisual, t.Slot);
                // named by the clip's own entry, not by a slot
                if (file == null && _animationFiles != null && _animationFiles.TryGetValue(t.Slot, out var direct) && Files.Exists(direct)) file = direct;
                if (file == null && index.SlotFiles.TryGetValue(t.Slot, out var anyBody))
                {
                    // not in the sets of the character's body: the clip made for its build, wherever it is kept
                    static string RigOf(string f) => System.Text.RegularExpressions.Regex.Match(Path.GetFileName(f), "^([A-Za-z0-9]+_[A-Za-z]+)_Rig_").Groups[1].Value;
                    var build = c.Rig.Contains('_') ? c.Rig[(c.Rig.IndexOf('_') + 1)..] : "M";
                    file = anyBody.FirstOrDefault(f => RigOf(f).Equals(c.Rig, StringComparison.OrdinalIgnoreCase) && Files.Exists(f))
                           ?? anyBody.FirstOrDefault(f => RigOf(f).Equals("HUM_" + build, StringComparison.OrdinalIgnoreCase) && Files.Exists(f));
                }
                if (file == null || Hidden(file)) { Trace($"{c.Name}: no clip for slot {t.Slot}"); continue; }

                // Both in the timeline's own space: where the hips are when the clips start.
                static Vector3 Placed(float[] at, float yaw, Vector3 hips) =>
                    new(at[0] + hips.X * MathF.Cos(yaw) + hips.Z * MathF.Sin(yaw), at[1] + hips.Y, at[2] - hips.X * MathF.Sin(yaw) + hips.Z * MathF.Cos(yaw));
                var theirYaw = YawOf(t.Turn);
                var theirHips = HipsAtStart(Extracted(file)) ?? Vector3.Zero;
                var a = Placed(me.Position, myYaw, myHips);
                var b = Placed(t.Position, theirYaw, theirHips);
                // Shots in which the two are in body contact are left without the other character.
                var gap = Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Z - b.Z, 2));
                Trace($"{c.Name}: {gap:0.00} m from the player, clip {Path.GetFileName(file)}");

                // The other character's place and facing as seen from the player's clip (which the preview plays at
                // the centre, unturned).
                var dx = t.Position[0] - me.Position[0];
                var dz = t.Position[2] - me.Position[2];
                var position = new[] { dx * MathF.Cos(-myYaw) + dz * MathF.Sin(-myYaw), t.Position[1] - me.Position[1], -dx * MathF.Sin(-myYaw) + dz * MathF.Cos(-myYaw) };
                var glb = CachePath("anims2", Path.Combine("_cast", c.Rig, Path.GetFileNameWithoutExtension(file) + ".glb"));
                lock (_lock)
                {
                    if (!File.Exists(glb))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(glb)!);
                        ModelConverter.AnimationToGlb(Extracted(file), glb, Extracted(c.Skeleton));
                    }
                }
                // in step with the player's clip when the two run together; a clip from another moment just plays
                var together = Math.Min(t.End, me.End) - Math.Max(t.Start, me.Start) > 0.05f;
                var rate = together && me.Rate > 0.01f ? t.Rate / me.Rate : 1f;
                var offset = together ? Math.Max(0f, t.Offset + (me.Start - t.Start) * t.Rate - me.Offset * rate) : 0f;
                result.Add(new SceneCharacter(c.Name, c.Rig, c.Models, glb, position, theirYaw - myYaw, rate, offset));
                shownAs[group.Key] = c.Name;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"A character of {Path.GetFileName(timeline)} could not be prepared: {e.Message}");
            }
        }

        // The things of the scene: each an actor of its own, moved by "TLTransform" steps that pin it to a bone of
        // a character or put it somewhere in the scene.
        if (props != null)
        {
            static float F(string? s, float otherwise) => float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : otherwise;
            var steps = content.Regions.Values.SelectMany(r => r.Descendants("EffectComponent")).Where(c => c.Str("Type") == "TLTransform").ToList();
            var data = content.Regions.Values.SelectMany(r => r.Descendants("TimelineActorData")).SelectMany(d => d.Kids("Object")).ToList();
            foreach (var (actor, what) in actors.Where(a => a.Value.Role.Equals("item", StringComparison.OrdinalIgnoreCase)))
            {
                if (props.Count >= 12) break;
                try
                {
                    // the step that runs while the player's clip does (else the nearest in time)
                    var step = steps.Where(c => string.Equals(c.Kids("Actor").FirstOrDefault()?.Str("UUID"), actor, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(c => Math.Min(F(c.Str("EndTime"), 0f), me.End) - Math.Max(F(c.Str("StartTime"), 0f), me.Start)).FirstOrDefault();
                    var start = data.FirstOrDefault(o => string.Equals(o.Str("MapKey"), actor, StringComparison.OrdinalIgnoreCase))?.Kids("Value").FirstOrDefault()?.Kids("InitialTransform").FirstOrDefault();
                    var frame = step?.Descendants("frameOfReference").FirstOrDefault(f => f.Str("targetBone") is { Length: > 0 });
                    var channels = step?.Kids("TransformChannels").SelectMany(t => t.Kids("TransformChannel")).ToList() ?? new List<Node>();
                    Node? KeyOf(int n) => channels.Count > n ? channels[n].Descendants("Key").FirstOrDefault() : null;
                    var pinned = frame != null;
                    var from = pinned ? null : start == null ? null : Floats(start, "Position");
                    var at = new[] { 0, 1, 2 }.Select(n => KeyOf(n)?.Str("Value") is { } text ? F(text, 0f) : from != null && from.Length > n ? from[n] : 0f).ToArray();
                    var turn = (KeyOf(3) is { } key ? Floats(key, "Value") : null) ?? (pinned || start == null ? null : Floats(start, "RotationQuat")) ?? new[] { 0f, 0f, 0f, 1f };
                    if (turn.Length < 4) turn = new[] { 0f, 0f, 0f, 1f };
                    string? holder = null;
                    if (pinned)
                    {
                        var target = frame!.Str("targetId") ?? "";
                        if (!target.Equals(me.Actor, StringComparison.OrdinalIgnoreCase) && !shownAs.TryGetValue(target, out holder)) { Trace($"item {actor}: held by somebody not shown"); continue; }
                    }
                    else
                    {
                        // as seen from the player's clip, like the other characters; only what is within reach
                        var dx = at[0] - me.Position[0];
                        var dz = at[2] - me.Position[2];
                        at = new[] { dx * MathF.Cos(-myYaw) + dz * MathF.Sin(-myYaw), at[1] - me.Position[1], -dx * MathF.Sin(-myYaw) + dz * MathF.Cos(-myYaw) };
                        if (MathF.Sqrt(at[0] * at[0] + at[2] * at[2]) > 3f) { Trace($"item {actor}: {MathF.Sqrt(at[0] * at[0] + at[2] * at[2]):0.0} m away, left out"); continue; }
                        var q = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, -myYaw) * new System.Numerics.Quaternion(turn[0], turn[1], turn[2], turn[3]);
                        turn = new[] { q.X, q.Y, q.Z, q.W };
                    }
                    var prop = TimelineProp(actor);
                    if (prop == null) { Trace($"item {actor}: no template of its own"); continue; }
                    // something without a model is only worth a marker in the player's own hand
                    if (prop.Value.Glb == null && (!pinned || holder != null)) { Trace($"item {prop.Value.Name}: no model, left out"); continue; }
                    Trace($"item {prop.Value.Name}: {(pinned ? $"in {frame!.Str("targetBone")} of {holder ?? "the player"}" : "standing free")}, model {(prop.Value.Glb == null ? "none" : Path.GetFileName(prop.Value.Glb))}");
                    props.Add(new SceneProp(prop.Value.Name, prop.Value.Glb, pinned ? frame!.Str("targetBone") : null, holder, at, turn));
                }
                catch (Exception e) { Console.Error.WriteLine($"An item of {Path.GetFileName(timeline)} could not be prepared: {e.Message}"); }
            }
        }
        return result;
    }
}
