using System.Diagnostics;
using System.Text.Json;

namespace ModMaker;

public class BlenderSession
{
    public string Token { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string ItemName { get; set; } = "";
    public string BodyKey { get; set; } = "";
    public string BodyLabel { get; set; } = "";
    public string BodyGlb { get; set; } = "";
    /// <summary>Stock head for the body, loaded as a fitting reference (needed for helmets and collars).</summary>
    public string? HeadGlb { get; set; }
    /// <summary>The game's blood/dirt splatter texture, for previewing how a bloodied character's clothes look.</summary>
    public string? SplatterPng { get; set; }
    /// <summary>Item kind, so the add-on can offer the right helpers (e.g. head-bone weighting for helmets).</summary>
    public string Kind { get; set; } = "";
    public string OutGlb { get; set; } = "";
    public string BlendPath { get; set; } = "";
    public string SubmitUrl { get; set; } = "";
    /// <summary>Clothing already fitted to another body, imported as a starting point for this one.</summary>
    /// <summary>For a weapon, shield or instrument model: the game item it copies, to line the model up with.</summary>
    public string? PropGlb { get; set; }
    public string? SeedGlb { get; set; }
    public string? SeedLabel { get; set; }
    /// <summary>True when the seed is a stock hair: its own weights are for the face rig, so it is re-weighted to the head bone.</summary>
    public bool SeedRigidHead { get; set; }
    /// <summary>
    /// True when the seed is a stock item made for the stock skeleton while the body in the scene is a
    /// mod race with its own skeleton: the add-on moves the item from the one to the other.
    /// </summary>
    public bool SeedRefit { get; set; }
    /// <summary>For a race body: begin with the game's own body as the model to customise (body, head, hair…), not as a reference.</summary>
    public bool StartFromStock { get; set; }
    public string? StartHairGlb { get; set; }
    public string? StartPrivateGlb { get; set; }
    /// <summary>For an in-game item fitted to a race: the race body's areas as points (a JSON file of x, y, z, mark).</summary>
    public string? BodyAreasFile { get; set; }
    /// <summary>The area marks this item hides in game, and their names.</summary>
    public List<int>? HiddenAreas { get; set; }
    public List<string>? HiddenAreaNames { get; set; }
    /// <summary>Keep the seed on a copy of the armature it came with, for fitting by hand; it moves to the body's armature on send.</summary>
    public bool SeedOwnRig { get; set; }
    /// <summary>Further seed files: an in-game outfit is often several meshes (shirt, trousers…), one file each.</summary>
    public List<string>? SeedMore { get; set; }
    /// <summary>For a race body: the stock bodies the avatar can be converted onto, with their skeleton height.</summary>
    public List<BaseBody>? Bases { get; set; }
    /// <summary>For a race body: where the add-on asks for the files of the base it picked.</summary>
    public string? BaseUrl { get; set; }
    /// <summary>For a race body: a stock hairstyle whose physics rig the avatar's hair can borrow.</summary>
    public HairRig? HairRig { get; set; }
    /// <summary>For a race body whose race has private parts: the game's skeleton that makes them swing.</summary>
    public PrivateRigSession? PrivateRig { get; set; }
    /// <summary>For a race body: a game weapon to show at each place weapons are carried (marker bone -> GLB).</summary>
    public Dictionary<string, string>? Weapons { get; set; }
    /// <summary>For a race body: an outfit already fitted to this race, brought along to look at (never sent back).</summary>
    public WearSession? Wear { get; set; }
    /// <summary>The other items of a set fitted in this same file; each is sent back to its own item.</summary>
    public List<SetPart>? Set { get; set; }
}

public class WearSession
{
    public string ItemId { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Glbs { get; set; } = new();
}

public class PrivateRigSession
{
    public string VisualId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The game's own piece as a GLB: its skeleton, and its weights as an example to copy.</summary>
    public string Glb { get; set; } = "";
    /// <summary>Every bone of that skeleton.</summary>
    public List<string> Bones { get; set; } = new();
    /// <summary>The swinging bones, each with the vertex group that feeds it.</summary>
    public List<SpringGroup> Groups { get; set; } = new();
}

public class SpringGroup
{
    public string Bone { get; set; } = "";
    public string Group { get; set; } = "";
    public string Label { get; set; } = "";
}

public class HairRig
{
    public string VisualId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The stock hairstyle as a GLB; the add-on reads its skeleton's bone positions from it.</summary>
    public string Glb { get; set; } = "";
    public List<string> SpringBones { get; set; } = new();
}

public class BaseBody
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public float HeadHeight { get; set; }
    /// <summary>Height of the hip joint as a share of the head joint's height: how long-legged the body is.</summary>
    public float? LegShare { get; set; }
}

public class BlenderSubmit
{
    public string Token { get; set; } = "";
    /// <summary>For a race body: the base body the add-on converted the avatar onto.</summary>
    public string? BodyKey { get; set; }
    /// <summary>
    /// For a race body that keeps its own proportions: where each matched BG3 joint sits on the avatar,
    /// in Blender coordinates (Z up). The race gets a skeleton of its own built from these.
    /// </summary>
    public Dictionary<string, float[]>? Joints { get; set; }
    /// <summary>For a race body whose hair was weighted onto a stock physics rig: that hairstyle's visual id.</summary>
    public string? HairRig { get; set; }
    /// <summary>For a race body: areas set by hand, as points (Blender x, y, z, region mark).</summary>
    public List<float[]>? Regions { get; set; }
    /// <summary>Cloth physics: per mesh with a Physics vertex group, how freely each vertex moves.</summary>
    public List<ClothPaint>? Cloth { get; set; }
    /// <summary>How each physics mesh moves, as set for its swaying part in Blender (by physics mesh name).</summary>
    public Dictionary<string, PhysicsSetting>? Physics { get; set; }
    /// <summary>For a race body whose private part was also exported on the game's private-part skeleton: that piece's visual id.</summary>
    public string? PrivateRig { get; set; }
    public string GlbPath { get; set; } = "";
    public List<string> MeshNames { get; set; } = new();
    public List<ValidationResult> Validation { get; set; } = new();
}

/// <summary>
/// Hands an item to Blender (base body + add-on + session file) and takes the fitted mesh back.
/// Each body shape (asset prefix such as HUM_F) has its own working folder, Blender file and fitted mesh.
/// </summary>
public partial class BlenderBridge
{
    private readonly SettingsStore _settings;
    private readonly ProjectStore _projects;
    private readonly GameData _game;
    private readonly EventHub _events;

    public BlenderBridge(SettingsStore settings, ProjectStore projects, GameData game, EventHub events)
    {
        _settings = settings;
        _projects = projects;
        _game = game;
        _events = events;
        _projects.OnLoad = MigrateLegacyLayout;
    }

    public static string AddonDir => Path.Combine(AppContext.BaseDirectory, "blender_addon");

    private string ItemDir(ModProject p, ModItem item) => Path.Combine(_projects.ProjectDir(p), "work", item.Id);
    /// <summary>A race body has one working folder whatever base it ends up on; clothing has one per body shape.</summary>
    public string WorkDir(ModProject p, ModItem item, string prefix) =>
        Path.Combine(ItemDir(p, item), item.Kind == ItemKind.Body ? "body" : prefix);

    /// <summary>Stock bodies an avatar can be converted onto: one per distinct skeleton, the plain human ones first.</summary>
    public List<BaseBody> BaseBodies()
    {
        static int Rank(string? prefix) => prefix switch
        {
            null => 9,
            _ when prefix.StartsWith("HUM_") => 0,
            _ when prefix.StartsWith("DWR_") || prefix.StartsWith("HFL_") => 1,
            _ => 2
        };
        var result = new List<BaseBody>();
        var seen = new HashSet<string>();
        // Humans first, so shapes several races share are listed under the plainest name.
        foreach (var race in _game.GetPlayableRaces().Where(r => !r.Custom).OrderBy(r => r.Name == "Human" ? 0 : 1))
        {
            foreach (var option in race.Bodies.Where(b => b.Available))
            {
                BodyVariant body;
                try { body = _game.GetBody(option.EquipmentRace); }
                catch (UserError) { continue; }
                if (body.AssetPrefix == null || !seen.Add(body.AssetPrefix)) continue;
                var height = _game.HeadHeight(body.Key);
                if (height is > 0.3f)
                {
                    var hip = _game.JointHeight(body.Key, "Hip_L");
                    result.Add(new BaseBody { Key = body.Key, Label = body.Label, HeadHeight = height.Value, LegShare = hip / height });
                }
            }
        }
        var prefixes = result.ToDictionary(b => b.Key, b => _game.GetBody(b.Key).AssetPrefix);
        return result.OrderBy(b => Rank(prefixes[b.Key])).ThenBy(b => b.Label).ToList();
    }

    /// <summary>Files of the base body the add-on picked for a race body session.</summary>
    /// <summary>Animations of the body a session works on, for trying a fit in motion inside Blender.</summary>
    public object Animations(string token, string body)
    {
        _ = FindSession(token) ?? throw new UserError("Unknown session. Relaunch Blender from BG3 Mod Maker.");
        return _game.RigAnimations(body).Select((a, i) => new { n = i, id = a.Id, label = a.Label, featured = a.Featured });
    }

    public object Animation(string token, string body, string id)
    {
        _ = FindSession(token) ?? throw new UserError("Unknown session. Relaunch Blender from BG3 Mod Maker.");
        return new { glb = _game.AnimationGlb(body, id) };
    }

    /// <summary>
    /// A GLB of an in-game item without the meshes the game never draws (cloth simulation helpers);
    /// the file itself when there are none.
    /// </summary>
    private string WithoutHiddenMeshes(ModItem item, string glb, string outPath)
    {
        if (item.StockItem == null) return glb;
        var hidden = _game.StockHiddenMeshes(item.StockItem.TemplateId);
        if (hidden.Count == 0) return glb;
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        ModelConverter.KeepMeshes(glb, outPath, name => !hidden.Contains(name));
        return outPath;
    }

    public object BaseFiles(string token, string key)
    {
        var found = FindSession(token) ?? throw new UserError("Unknown session. Relaunch Blender from BG3 Mod Maker.");
        if (found.Item3.Bases?.Any(b => b.Key == key) != true) throw new UserError("That body is not one of the bases offered.");
        return new
        {
            bodyGlb = _game.GetBodyGlb(key),
            headGlb = _game.GetHeadGlb(key),
            // The plain file still carries the body's area marks; the textured one does not.
            regionsGlb = _game.RawBodyGlb(key),
            regions = _game.BodyRegionValues
        };
    }
    public string FitGr2(ModProject p, ModItem item, string prefix) => Path.Combine(WorkDir(p, item, prefix), "converted", "outfit.GR2");
    private static string SessionFile(string workDir) => Path.Combine(workDir, "session.json");

    private string? PrefixOf(string? bodyKey)
    {
        if (string.IsNullOrEmpty(bodyKey)) return null;
        try { return _game.GetBody(bodyKey).AssetPrefix; }
        catch (UserError) { return null; }
    }

    /// <summary>Key of the fit an item has for one of the mod's own races.</summary>
    public static string RaceFitKey(ModRace race) => "RACE_" + race.InternalName;

    /// <summary>The mod race an item is fitted for, with that race's body item and converted body; null if not ready.</summary>
    public (ModRace Race, ModItem BodyItem, MeshState Body, string BodyWork)? RaceTarget(ModProject project, ModItem item)
    {
        if (item.ForRaceId == null) return null;
        var race = project.Races.FirstOrDefault(r => r.Id == item.ForRaceId);
        var bodyItem = race?.BodyItemId == null ? null : project.Items.FirstOrDefault(i => i.Id == race.BodyItemId);
        var body = bodyItem?.Fits.Values.OrderByDescending(f => f.ReceivedAt).FirstOrDefault();
        if (race == null || bodyItem == null || body?.BodyKey == null) return null;
        return (race, bodyItem, body, WorkDir(project, bodyItem, "body"));
    }

    /// <summary>The mod races (with a body of their own) an item has a fitted mesh for.</summary>
    public List<(ModRace Race, string BodyWork)> FittedRaces(ModProject project, ModItem item)
    {
        var result = new List<(ModRace, string)>();
        foreach (var race in project.Races)
        {
            if (!item.Fits.ContainsKey(RaceFitKey(race))) continue;
            var bodyItem = race.BodyItemId == null ? null : project.Items.FirstOrDefault(i => i.Id == race.BodyItemId);
            if (bodyItem == null) continue;
            result.Add((race, WorkDir(project, bodyItem, "body")));
        }
        return result;
    }

    /// <summary>item.Mesh always mirrors the fit of the body currently selected for fitting/preview.</summary>
    public void SyncMesh(ModItem item)
    {
        if (item.Kind == ItemKind.Prop)
        {
            item.Mesh = item.Fits.GetValueOrDefault(PropKey) ?? new MeshState();
            return;
        }
        if (item.ForRaceId != null)
        {
            // The fit for the race that is selected; the item may have fits for stock bodies as well.
            item.Mesh = item.Fits.Where(f => f.Key.StartsWith("RACE_"))
                .OrderByDescending(f => f.Value.ReceivedAt).Select(f => f.Value).FirstOrDefault() ?? new MeshState();
            return;
        }
        var prefix = PrefixOf(item.FitBody);
        item.Mesh = prefix != null && item.Fits.TryGetValue(prefix, out var fit) ? fit : new MeshState();
    }

    /// <summary>
    /// Which fitted mesh a body wears: its own shape's fit, else the fit of the body the game falls back
    /// to for it, else the most recently fitted one.
    /// </summary>
    public string? ResolveFit(ModItem item, string bodyKey)
    {
        if (item.Fits.Count == 0) return null;
        var all = _game.AllBodies().ToDictionary(b => b.Key, StringComparer.OrdinalIgnoreCase);
        var cur = all.GetValueOrDefault(bodyKey);
        for (var depth = 0; cur != null && depth < 8; depth++)
        {
            if (cur.AssetPrefix != null && item.Fits.ContainsKey(cur.AssetPrefix)) return cur.AssetPrefix;
            cur = cur.DefaultParent != null ? all.GetValueOrDefault(cur.DefaultParent) : null;
        }
        // Last resort for bodies with no fallback (dwarves, halflings, gnomes...): a fit made for the same
        // sex if there is one, most recent first. It will not sit right, but something is worn.
        static bool IsFemale(string? prefix) => prefix != null && prefix.Split('_').Last().StartsWith('F');
        var female = IsFemale(all.GetValueOrDefault(bodyKey)?.AssetPrefix);
        return item.Fits.Where(f => !f.Key.StartsWith("RACE_")).OrderByDescending(f => IsFemale(f.Key) == female)
            .ThenByDescending(f => f.Value.ReceivedAt).Select(f => f.Key).FirstOrDefault();
    }

    /// <param name="start">False prepares the session (body, head, seed mesh, session file) without opening Blender.</param>
    /// <param name="referenceBody">For a race body: a stock body to load next to the avatar, to shape and pose it against.</param>
    /// <param name="restart">For an in-game item fitted to a race: start over from the game's mesh, setting the saved Blender file aside.</param>
    public BlenderSession Launch(ModProject project, ModItem item, string serverBaseUrl, bool start = true, string? referenceBody = null, bool restart = false,
        bool fromStock = false, string? wearItemId = null)
    {
        var blender = _settings.Current.BlenderPath;
        if (!File.Exists(blender)) throw new UserError("Blender was not found. Set its location in Settings.");
        var bootstrap = Path.Combine(AddonDir, "bootstrap.py");
        if (!File.Exists(bootstrap)) throw new UserError($"The Blender add-on is missing from the app folder ({bootstrap}).");
        if (item.Kind == ItemKind.Prop) return LaunchProp(project, item, serverBaseUrl, start, blender, bootstrap);
        if (item.Kind == ItemKind.Body) return LaunchBody(project, item, serverBaseUrl, start, blender, bootstrap, referenceBody, fromStock, wearItemId);
        if (item.ForRaceId != null) return LaunchForRace(project, item, serverBaseUrl, start, blender, bootstrap, restart);
        if (string.IsNullOrEmpty(item.FitBody)) throw new UserError("Choose which body to fit first.");

        var body = _game.GetBody(item.FitBody);
        var prefix = body.AssetPrefix!;
        var bodyGlb = _game.GetBodyGlb(item.FitBody);

        var work = WorkDir(project, item, prefix);
        Directory.CreateDirectory(work);
        var blend = Path.Combine(work, "fit.blend");

        // Keep the token stable so a .blend reopened later can still send back.
        var existing = ReadSession(work);
        var session = new BlenderSession
        {
            Token = existing?.Token ?? Guid.NewGuid().ToString("N"),
            ProjectId = project.Id,
            ItemId = item.Id,
            ProjectName = project.Name,
            ItemName = item.DisplayName,
            BodyKey = body.Key,
            BodyLabel = body.Label,
            BodyGlb = bodyGlb,
            HeadGlb = _game.GetHeadGlb(item.FitBody),
            SplatterPng = _game.GetSplatterPng(),
            Kind = item.Kind.ToString().ToLowerInvariant(),
            OutGlb = Path.Combine(work, "export", "outfit.glb"),
            BlendPath = blend,
            SubmitUrl = serverBaseUrl.TrimEnd('/') + "/api/blender/submit"
        };

        if (!item.Fits.ContainsKey(prefix))
        {
            // Nothing fitted to this body shape yet: bring along the clothing most recently fitted to
            // another one as a starting point (the add-on only imports it into a scene with no clothing).
            foreach (var (otherPrefix, fit) in item.Fits.Where(f => f.Key != prefix).OrderByDescending(f => f.Value.ReceivedAt))
            {
                var seed = Path.Combine(WorkDir(project, item, otherPrefix), "export", "outfit.glb");
                if (!File.Exists(seed)) continue;
                session.SeedGlb = seed;
                session.SeedLabel = fit.BodyLabel ?? otherPrefix;
                break;
            }
            // No work of the user's own to start from: use the stock hairstyle picked as a template.
            if (session.SeedGlb == null && item.Kind == ItemKind.Hair && item.HairTemplate != null)
            {
                session.SeedGlb = _game.GetVisualGlb(item.HairTemplate.VisualId);
                session.SeedLabel = $"template “{item.HairTemplate.Name}”";
                session.SeedRigidHead = true;
            }
        }
        File.WriteAllText(SessionFile(work), JsonSerializer.Serialize(session, Json.Options));

        var psi = new ProcessStartInfo(blender) { UseShellExecute = false, WorkingDirectory = work };
        if (File.Exists(blend)) psi.ArgumentList.Add(blend);
        psi.ArgumentList.Add("--python");
        psi.ArgumentList.Add(bootstrap);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add("--session");
        psi.ArgumentList.Add(SessionFile(work));
        if (start) Process.Start(psi);
        return session;
    }

    /// <summary>
    /// Fitting for one of the mod's own races: Blender opens with that race's converted body and its
    /// skeleton. For an in-game item the stock mesh comes along, to be moved onto that skeleton.
    /// </summary>
    private BlenderSession LaunchForRace(ModProject project, ModItem item, string serverBaseUrl, bool start, string blender, string bootstrap, bool restart = false)
    {
        var target = RaceTarget(project, item)
                     ?? throw new UserError("That race has no body of its own yet. Convert its body first (select the race, then Blender Integration).");
        var (race, _, body, bodyWork) = target;
        var bodyGlb = Path.Combine(bodyWork, "export", "outfit.glb");
        if (!File.Exists(bodyGlb)) throw new UserError($"The body of {race.DisplayName} has to be sent from Blender once more before items can be fitted to it.");

        var key = RaceFitKey(race);
        var work = WorkDir(project, item, key);
        Directory.CreateDirectory(work);
        var blend = Path.Combine(work, "fit.blend");
        var existing = ReadSession(work);
        var session = new BlenderSession
        {
            Token = existing?.Token ?? Guid.NewGuid().ToString("N"),
            ProjectId = project.Id,
            ItemId = item.Id,
            ProjectName = project.Name,
            ItemName = item.DisplayName,
            BodyKey = body.BodyKey!,
            BodyLabel = race.DisplayName,
            BodyGlb = bodyGlb,
            SplatterPng = _game.GetSplatterPng(),
            Kind = item.Kind.ToString().ToLowerInvariant(),
            OutGlb = Path.Combine(work, "export", "outfit.glb"),
            BlendPath = blend,
            SubmitUrl = serverBaseUrl.TrimEnd('/') + "/api/blender/submit"
        };
        {
            // What the game hides of the body under this item, so Blender can show the body the same way.
            try
            {
                var marked = Path.Combine(bodyWork, "converted", "regions.glb");
                var values = _game.BodyRegionValues;
                var names = _game.HiddenAreasOf(item, body.BodyKey).Where(values.ContainsKey).ToList();
                if (File.Exists(marked) && names.Count > 0)
                {
                    var areasFile = Path.Combine(work, "body_areas.json");
                    File.WriteAllText(areasFile, JsonSerializer.Serialize(ModelConverter.ReadRegionPoints(marked)));
                    session.BodyAreasFile = areasFile;
                    session.HiddenAreaNames = names;
                    session.HiddenAreas = names.Select(n => values[n]).ToList();
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Could not prepare the body areas for Blender: {e.Message}");
            }
        }
        if ((restart || !item.Fits.ContainsKey(key)) && item.StockItem != null)
        {
            // The stock item as the base body wears it, to be reshaped for this race.
            // Which body's version to start from: the one chosen, else the race's base body.
            var seedBody = !string.IsNullOrEmpty(item.SeedBody) ? item.SeedBody : body.BodyKey!;
            var visuals = _game.StockItemVisuals(item.StockItem.TemplateId, seedBody);
            if (visuals.Count == 0)
                throw new UserError($"“{item.StockItem.Name}” has no mesh for that body in the game data. Choose another version to start from.");
            var seeds = visuals.Select((v, i) => WithoutHiddenMeshes(item, _game.GetVisualGlb(v), Path.Combine(work, "seed", $"{v}.glb"))).ToList();
            session.SeedGlb = seeds[0];
            session.SeedMore = seeds.Skip(1).ToList();
            string seedLabel;
            try { seedLabel = _game.GetBody(seedBody).Label; } catch (UserError) { seedLabel = "another body"; }
            session.SeedLabel = $"the in-game item “{item.StockItem.Name}” ({seedLabel} version)";
            // Another body's version comes on a copy of that body's armature, to be fitted by hand;
            // the base body's own version is moved onto the race's skeleton automatically.
            session.SeedOwnRig = !string.Equals(seedBody, body.BodyKey, StringComparison.OrdinalIgnoreCase);
            session.SeedRefit = !session.SeedOwnRig;
            // A Blender file started from another version (and never sent back) is set aside, so the
            // newly chosen one is what opens.
            if (File.Exists(blend) && (restart || (existing != null && !string.Equals(existing.SeedGlb, session.SeedGlb, StringComparison.OrdinalIgnoreCase))))
                File.Move(blend, Path.Combine(work, $"fit_{DateTime.Now:yyyyMMdd_HHmmss}.blend"), true);
        }
        if (!item.Fits.ContainsKey(key) && item.StockItem == null)
        {
            // The mod's own item, already fitted to some stock body: bring that mesh along and move it
            // onto this race's skeleton, so a hat lands on the head rather than where the other head was.
            foreach (var (otherKey, fit) in item.Fits.Where(f => f.Key != key).OrderByDescending(f => f.Value.ReceivedAt))
            {
                var seed = Path.Combine(WorkDir(project, item, otherKey), "export", "outfit.glb");
                if (!File.Exists(seed)) continue;
                session.SeedGlb = seed;
                session.SeedLabel = fit.BodyLabel ?? otherKey;
                session.SeedRefit = true;
                break;
            }
        }
        File.WriteAllText(SessionFile(work), JsonSerializer.Serialize(session, Json.Options));

        var psi = new ProcessStartInfo(blender) { UseShellExecute = false, WorkingDirectory = work };
        if (File.Exists(blend)) psi.ArgumentList.Add(blend);
        psi.ArgumentList.Add("--python");
        psi.ArgumentList.Add(bootstrap);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add("--session");
        psi.ArgumentList.Add(SessionFile(work));
        if (start) Process.Start(psi);
        return session;
    }

    /// <summary>
    /// A race body starts from the user's own avatar: Blender opens with no stock body, and the add-on
    /// picks the base skeleton (by height) when it converts the avatar.
    /// </summary>
    private BlenderSession LaunchBody(ModProject project, ModItem item, string serverBaseUrl, bool start, string blender, string bootstrap, string? referenceBody,
        bool fromStock = false, string? wearItemId = null)
    {
        var bases = BaseBodies();
        if (bases.Count == 0) throw new UserError("No stock body skeleton could be read from the game data.");
        var work = WorkDir(project, item, "body");
        Directory.CreateDirectory(work);
        var blend = Path.Combine(work, "fit.blend");
        var existing = ReadSession(work);
        var api = serverBaseUrl.TrimEnd('/') + "/api/blender/";
        var session = new BlenderSession
        {
            Token = existing?.Token ?? Guid.NewGuid().ToString("N"),
            ProjectId = project.Id,
            ItemId = item.Id,
            ProjectName = project.Name,
            ItemName = item.DisplayName,
            Kind = "body",
            SplatterPng = _game.GetSplatterPng(),
            OutGlb = Path.Combine(work, "export", "outfit.glb"),
            BlendPath = blend,
            SubmitUrl = api + "submit",
            BaseUrl = api + "base",
            Bases = bases
        };
        try
        {
            if (_game.SpringHairRig() is { } rig)
                session.HairRig = new HairRig { VisualId = rig.VisualId, Name = rig.Name, Glb = _game.GetVisualGlb(rig.VisualId), SpringBones = rig.SpringBones };
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"No hair physics rig available: {e.Message}");
        }
        if (!string.IsNullOrEmpty(wearItemId))
        {
            // An outfit of this mod that is already fitted to this race, to see the body dressed while
            // weapons are placed. It is the file Blender last sent for it.
            var wearRace = project.Races.FirstOrDefault(r => r.Id == item.RaceId);
            var worn = project.Items.FirstOrDefault(i => i.Id == wearItemId && i.Kind != ItemKind.Body);
            if (wearRace == null || worn == null || !worn.Fits.ContainsKey(RaceFitKey(wearRace)))
                throw new UserError("That outfit is not fitted to this race (any more). Pick another one.");
            var wearGlb = Path.Combine(WorkDir(project, worn, RaceFitKey(wearRace)), "export", "outfit.glb");
            if (!File.Exists(wearGlb)) throw new UserError($"“{worn.DisplayName}” has to be sent from Blender once more before it can be brought along.");
            session.Wear = new WearSession { ItemId = worn.Id, Name = worn.DisplayName, Glbs = new List<string> { wearGlb } };
        }
        try { session.Weapons = _game.MarkerWeaponGlbs(); }
        catch (Exception e) { Console.Error.WriteLine($"No weapons to show on the markers: {e.Message}"); }
        try
        {
            var bodyRace = project.Races.FirstOrDefault(r => r.Id == item.RaceId);
            if (bodyRace?.AllowPrivateParts == true)
            {
                // The body the piece belongs to: the one the race is on already, else the one it starts from.
                var key = item.Fits.Values.Select(f => f.BodyKey).FirstOrDefault(k => !string.IsNullOrEmpty(k))
                          ?? (!string.IsNullOrEmpty(referenceBody) ? referenceBody : null)
                          ?? bodyRace.StartBody
                          ?? _game.GetPlayableRaces().FirstOrDefault(r => r.Id.Equals(bodyRace.BaseRaceId, StringComparison.OrdinalIgnoreCase))?.Bodies
                              .FirstOrDefault(b => b.Available && b.EquipmentRace != null)?.EquipmentRace;
                if (key != null && _game.PrivateRig(key, bodyRace.BaseRaceId) is { } pr)
                    session.PrivateRig = new PrivateRigSession
                    {
                        VisualId = pr.VisualId,
                        Name = pr.Name,
                        Glb = _game.GetVisualGlb(pr.VisualId),
                        Bones = pr.Bones,
                        Groups = pr.SpringBones.Select(b => new SpringGroup { Bone = b, Label = GameData.SpringLabel(b), Group = GameData.SpringLabel(b) + "_Physics" }).ToList()
                    };
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"No private-part skeleton available: {e.Message}");
        }
        if (!string.IsNullOrEmpty(referenceBody))
        {
            // A stock body to model against. It also becomes the base the avatar is converted onto,
            // so it is added to the offered bases if it is not one of them already.
            var reference = _game.GetBody(referenceBody);
            session.BodyKey = reference.Key;
            session.BodyLabel = reference.Label;
            session.BodyGlb = _game.GetBodyGlb(reference.Key);
            session.HeadGlb = _game.GetHeadGlb(reference.Key);
            if (bases.All(b => b.Key != reference.Key) && _game.HeadHeight(reference.Key) is { } h)
                bases.Add(new BaseBody { Key = reference.Key, Label = reference.Label, HeadHeight = h, LegShare = _game.JointHeight(reference.Key, "Hip_L") / h });
            if (fromStock)
            {
                // The game's own model as the starting point: its body and head, the hair that body's
                // character has by default, and its private parts when the race allows them.
                var race = project.Races.FirstOrDefault(r => r.Id == item.RaceId);
                session.StartFromStock = true;
                try
                {
                    if (_game.DefaultSlotVisual(reference.Key, race?.BaseRaceId, "Hair") is { } hair) session.StartHairGlb = _game.GetVisualGlb(hair);
                    if (race?.AllowPrivateParts == true && _game.DefaultSlotVisual(reference.Key, race.BaseRaceId, "Private Parts") is { } part)
                        session.StartPrivateGlb = _game.GetVisualGlb(part);
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"Could not prepare the stock hair or private parts: {e.Message}");
                }
                // A scene from earlier work is set aside, so the game's model is what opens.
                if (File.Exists(blend)) File.Move(blend, Path.Combine(work, $"fit_{DateTime.Now:yyyyMMdd_HHmmss}.blend"), true);
            }
        }
        File.WriteAllText(SessionFile(work), JsonSerializer.Serialize(session, Json.Options));

        var psi = new ProcessStartInfo(blender) { UseShellExecute = false, WorkingDirectory = work };
        if (File.Exists(blend)) psi.ArgumentList.Add(blend);
        psi.ArgumentList.Add("--python");
        psi.ArgumentList.Add(bootstrap);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add("--session");
        psi.ArgumentList.Add(SessionFile(work));
        if (start) Process.Start(psi);
        return session;
    }

    private static BlenderSession? ReadSession(string workDir)
    {
        var file = SessionFile(workDir);
        if (!File.Exists(file)) return null;
        try { return JsonSerializer.Deserialize<BlenderSession>(File.ReadAllText(file), Json.Options); }
        catch { return null; }
    }

    private (ModProject, ModItem, BlenderSession, string WorkDir)? FindSession(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        foreach (var p in _projects.List())
        {
            foreach (var item in p.Items)
            {
                var dir = ItemDir(p, item);
                if (!Directory.Exists(dir)) continue;
                foreach (var work in Directory.GetDirectories(dir))
                {
                    var s = ReadSession(work);
                    if (s != null && s.Token == token) return (p, item, s, work);
                }
            }
        }
        return null;
    }

    public static string OwnSkeletonPath(string workDir) => Path.Combine(workDir, "converted", "skeleton.GR2");
    public static string HeadPartPath(string workDir) => Path.Combine(workDir, "converted", "head.GR2");
    public static string HeadSkeletonPath(string workDir) => Path.Combine(workDir, "converted", "head_skeleton.GR2");

    public static string HairPartPath(string workDir) => Path.Combine(workDir, "converted", "hair.GR2");
    private static string HairRigFile(string workDir) => Path.Combine(workDir, "converted", "hair_rig.txt");
    private static string HeadRigFile(string workDir) => Path.Combine(workDir, "converted", "head_rig.txt");

    /// <summary>The stock head whose rig the head part was converted onto, when it is not the body's own stock head.</summary>
    public string? HeadRigOf(string workDir)
    {
        var file = HeadRigFile(workDir);
        return File.Exists(file) && File.Exists(HeadPartPath(workDir)) ? File.ReadAllText(file).Trim() : null;
    }

    /// <summary>True when a "head…" mesh of this converted body has shape keys the game drives.</summary>
    private static bool HeadHasGameShapeKeys(string work)
    {
        var gr2 = Path.Combine(work, "converted", "outfit.GR2");
        if (!File.Exists(gr2)) return false;
        try
        {
            return (LSLib.Granny.GR2Utils.LoadModel(gr2).Meshes ?? new()).Any(m => IsHeadMesh(m.Name ?? "") &&
                m.MorphTargets?.Any(t => (t.ScalarName ?? "").StartsWith("head_blendshape.", StringComparison.OrdinalIgnoreCase)) == true);
        }
        catch (Exception) { return false; }
    }

    /// <summary>Builds or removes the head part of a body item's fits again, after its setting changed (no Blender needed).</summary>
    public void RebuildHeadParts(ModProject project, ModItem item)
    {
        using var prof_ = Prof.Time("RebuildHeadParts");
        foreach (var (prefix, fit) in item.Fits)
        {
            if (fit.BodyKey == null) continue;
            var work = WorkDir(project, item, prefix);
            if (!File.Exists(Path.Combine(work, "converted", "outfit_lslib.glb"))) continue;
            var note = BuildHeadPart(item, fit.BodyKey, work);
            fit.Validation.RemoveAll(v => v.Check == "head");
            if (note != null) fit.Validation.Add(note);
        }
    }

    /// <summary>The stock hairstyle whose physics rig this body's hair uses, or null.</summary>
    public string? HairRigOf(string workDir)
    {
        var file = HairRigFile(workDir);
        return File.Exists(file) && File.Exists(HairPartPath(workDir)) ? File.ReadAllText(file).Trim() : null;
    }

    /// <summary>
    /// For a race body whose hair was weighted onto a stock hair physics rig: the "hair…" meshes
    /// converted onto that stock hair skeleton. The game keeps that skeleton where the stock hairstyle
    /// has it and carries it to the wearer's head, so the mesh is moved to where the stock head is.
    /// </summary>
    private ValidationResult? BuildHairPart(ModItem item, string work)
    {
        var hair = HairPartPath(work);
        if (File.Exists(hair)) File.Delete(hair);
        if (!item.HairPhysics) return null;
        var rigFile = HairRigFile(work);
        var jointsFile = Path.Combine(work, "converted", "joints.json");
        if (!File.Exists(rigFile) || !File.Exists(jointsFile)) return null;
        var result = new ValidationResult { Check = "hair", Label = "Hair physics" };
        try
        {
            var rig = _game.SpringHairRig();
            if (rig == null || !rig.Value.VisualId.Equals(File.ReadAllText(rigFile).Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("the stock hair rig it was weighted to is no longer in the game data");
            var blender = JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(jointsFile)) ?? new();
            if (!blender.TryGetValue("Head_M", out var head) || head.Length < 3) throw new InvalidOperationException("the head joint is unknown");
            var tagged = Path.Combine(work, "converted", "outfit_lslib.glb");
            var sub = Path.Combine(work, "converted", "hair_lslib.glb");
            if (ModelConverter.KeepMeshes(tagged, sub, ModBuilder.IsHairMesh) == 0) return null;
            var skeleton = _game.ExtractGameFile(rig.Value.SkeletonGr2);
            ModelConverter.GlbToGr2(sub, hair, skeleton);
            var stockHead = ModelConverter.BonePosition(skeleton, "Head_M") ?? throw new InvalidOperationException("the stock hair skeleton has no head bone");
            // Blender (x, y, z) is (x, z, -y) in the game's files.
            ModelConverter.TranslateMeshes(hair, stockHead[0] - head[0], stockHead[1] - head[2], stockHead[2] + head[1]);
            result.Status = "ok";
            result.Message = $"The hair uses the physics rig of the stock hairstyle {rig.Value.Name}: the parts weighted to hair bones swing with it.";
        }
        catch (Exception e)
        {
            if (File.Exists(hair)) File.Delete(hair);
            result.Status = "warning";
            result.Message = $"The hair could not be put on a stock physics rig ({e.Message}); it will not move on its own.";
        }
        return result;
    }

    public static string PrivatePartPath(string workDir) => Path.Combine(workDir, "converted", "private.GR2");
    /// <summary>For a body with a skeleton of its own: the game's private-part skeleton rebuilt on that body's bones.</summary>
    public static string PrivateSkeletonPath(string workDir) => Path.Combine(workDir, "converted", "private_skeleton.GR2");
    private static string PrivateRigFile(string workDir) => Path.Combine(workDir, "converted", "private_rig.txt");
    private static string PrivateExport(string workDir) => Path.Combine(workDir, "export", "private.glb");

    /// <summary>The game piece whose swinging skeleton this body's private part is on, or null.</summary>
    public string? PrivateRigOf(string workDir)
    {
        var file = PrivateRigFile(workDir);
        return File.Exists(file) && File.Exists(PrivatePartPath(workDir)) ? File.ReadAllText(file).Trim() : null;
    }

    /// <summary>
    /// For a race body whose "privatepart…" meshes were painted with physics groups: the copy of them
    /// Blender exported on the game's private-part skeleton, converted for the game.
    /// </summary>
    private ValidationResult? BuildPrivatePart(ModProject project, ModItem item, string bodyKey, string work)
    {
        var part = PrivatePartPath(work);
        if (File.Exists(part)) File.Delete(part);
        var ownRig = PrivateSkeletonPath(work);
        if (File.Exists(ownRig)) File.Delete(ownRig);
        var rigFile = PrivateRigFile(work);
        var glb = PrivateExport(work);
        if (!File.Exists(rigFile) || !File.Exists(glb)) return null;
        var result = new ValidationResult { Check = "private", Label = "Private parts physics" };
        try
        {
            var race = project.Races.FirstOrDefault(r => r.Id == item.RaceId);
            if (race?.AllowPrivateParts != true) throw new InvalidOperationException("the race does not allow private parts");
            var rig = _game.PrivateRig(bodyKey, race.BaseRaceId) ?? throw new InvalidOperationException("the game has no swinging private-part skeleton for this body");
            if (!rig.VisualId.Equals(File.ReadAllText(rigFile).Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("it was set up for another body's private-part skeleton; open Blender from the app and send again");
            // A body with a skeleton of its own: the game poses the bones the piece shares with the body
            // (pelvis, hips) from that body, so the piece's skeleton has to have them where the body has them.
            // As for a head on the face rig: the shared bones are the body's own, the swinging ones stay.
            string? skeleton = null;
            if (File.Exists(OwnSkeletonPath(work)))
            {
                File.Copy(rig.SkeletonGr2, ownRig, true);
                ModelConverter.GraftHeadSkeleton(OwnSkeletonPath(work), ownRig);
                // The swinging bones are where the game's own piece is; this body's piece may sit elsewhere.
                try { ModelConverter.MoveSwingBonesToMesh(ownRig, glb, rig.SpringBones); }
                catch (Exception e) { Console.Error.WriteLine($"The swinging bones could not be moved to the piece: {e.Message}"); }
                skeleton = ownRig;
            }
            _game.ConvertPrivatePart(bodyKey, rig, glb, part, skeleton);
            var bound = ModelConverter.BoundBones(part);
            var moving = rig.SpringBones.Where(bound.Contains).Select(GameData.SpringLabel).ToList();
            if (moving.Count == 0) throw new InvalidOperationException("no vertex is in a physics group");
            result.Status = "ok";
            result.Message = $"The private part is on the game's own swinging bones ({string.Join(", ", moving).ToLowerInvariant()}); the rest of it follows the hips.";
        }
        catch (Exception e)
        {
            if (File.Exists(part)) File.Delete(part);
            if (File.Exists(ownRig)) File.Delete(ownRig);
            result.Status = "warning";
            result.Message = $"The private part could not be made to swing ({e.Message}); it follows the hips rigidly.";
        }
        return result;
    }

    /// <summary>Meshes of a race body that are skin a garment can cover: everything but the head and hair.</summary>
    public static bool IsBodySkinMesh(string meshName) => !IsHeadMesh(meshName) && !ModBuilder.IsHairMesh(meshName);

    public static bool IsHeadMesh(string meshName) => ModBuilder.PartName(meshName).StartsWith("head", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// For a race body with eye bones: the meshes named "head…" converted a second time onto the
    /// game's face rig (a copy of it with the avatar's joints), because only that rig has eye bones
    /// the game moves. Returns a note for the check list, or null when there is nothing to do.
    /// </summary>
    private ValidationResult? BuildHeadPart(ModItem item, string bodyKey, string work)
    {
        var head = HeadPartPath(work);
        var skeleton = HeadSkeletonPath(work);
        foreach (var old in new[] { head, skeleton, HeadRigFile(work) }) if (File.Exists(old)) File.Delete(old);
        if (!item.FaceRigHead) return null;
        var jointsFile = Path.Combine(work, "converted", "joints.json");
        if (!File.Exists(jointsFile)) return null;
        var blender = JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(jointsFile)) ?? new();
        // A face with shape keys the game drives goes onto the rig whose animations move those drivers;
        // the game plays face animations only on a head part, never on the body.
        var shapeKeys = HeadHasGameShapeKeys(work);
        if (!shapeKeys && !blender.ContainsKey("eye_l") && !blender.ContainsKey("eye_r")) return null;
        var result = new ValidationResult { Check = "head", Label = "Head on the face rig" };
        try
        {
            var rig = (shapeKeys ? _game.ShapeHeadRig() : null) ?? _game.HeadRig(bodyKey)
                      ?? throw new InvalidOperationException("the stock head of this body was not found in the game data");
            var tagged = Path.Combine(work, "converted", "outfit_lslib.glb");
            var sub = Path.Combine(work, "converted", "head_lslib.glb");
            if (ModelConverter.KeepMeshes(tagged, sub, IsHeadMesh) == 0) return null;
            var joints = blender.Where(j => j.Value.Length >= 3).ToDictionary(j => j.Key, j => new[] { j.Value[0], j.Value[2], -j.Value[1] });
            ModelConverter.BuildOffsetSkeleton(_game.ExtractGameFile(rig.SkeletonGr2), joints, skeleton);
            // the bones shared with the body exactly as the body has them, so the head stays on the neck
            if (File.Exists(OwnSkeletonPath(work)))
            {
                var bound = (LSLib.Granny.GR2Utils.LoadModel(Path.Combine(work, "converted", "outfit.GR2")).Meshes ?? new())
                    .Where(m => IsHeadMesh(m.Name ?? "")).SelectMany(m => m.BoneBindings ?? new()).Select(b => b.BoneName).ToHashSet();
                ModelConverter.GraftHeadSkeleton(OwnSkeletonPath(work), skeleton, bound);
            }
            // closing the eyes: each eye's blink shape is driven by the game's upper eyelid bone
            var lidEyes = 0;
            if (shapeKeys && item.EyelidBones)
            {
                var sleeping = _game.Files.Find(p => p.EndsWith("/HUM_M_Head_A_Rig_DFLT_EMOT_Pose_Sleeping_A.GR2", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                if (sleeping != null && _game.LocalGameFile(sleeping) is { } sleepingFile)
                    lidEyes = ModelConverter.HangBlinkOnEyelids(skeleton, _game.ExtractGameFile(rig.SkeletonGr2), sleepingFile);
            }
            ModelConverter.GlbToGr2(sub, head, skeleton);
            var eyeNote = "";
            if (shapeKeys && item.EyelidBones)
                eyeNote += lidEyes > 0
                    ? " The blink shape follows the game's upper eyelid bones, so the eyes close when the game closes them."
                    : " The blink shape could not be tied to the game's eyelid bones.";
            if (shapeKeys && (item.EvenExpressions || item.EyeExpression != null || item.BrowExpression != null || item.MouthExpression != null))
            {
                var tuned = ModelConverter.TuneExpressions(head, item.EvenExpressions, (item.EyeExpression ?? 100) / 100f,
                    (item.BrowExpression ?? 100) / 100f, (item.MouthExpression ?? 100) / 100f);
                if (tuned > 0)
                    eyeNote += " Expressions tuned: " + string.Join(", ", new[]
                    {
                        item.EvenExpressions ? "left and right evened out" : null,
                        item.EyeExpression is int ee ? $"eyes {ee}%" : null,
                        item.BrowExpression is int be ? $"brows {be}%" : null,
                        item.MouthExpression is int me ? $"mouth {me}%" : null
                    }.Where(x => x != null)) + ".";
            }
            if (item.EyeMovement is int percent && percent < 100)
            {
                var (changed, rigidMeshes) = ModelConverter.LimitEyeMovement(head, percent / 100f);
                eyeNote += changed > 0 ? $" The eyes follow the game's eye bones by {percent}%."
                    : rigidMeshes > 0 ? " The eye movement limit could not be applied: the eye meshes hang rigidly from one eye bone each."
                    : "";
            }
            // the boxes the game culls by; without them the head vanishes in close-ups
            ModelConverter.FixBoneBounds(head);
            if (shapeKeys) File.WriteAllText(HeadRigFile(work), rig.VisualId);
            result.Status = "ok";
            result.Message = shapeKeys
                ? "The head meshes are a head part of their own on the game's face rig, so the game's face animations drive their shape keys."
                : "The head meshes are also converted onto the game's face rig, with the eyes on its eye bones.";
            result.Message += eyeNote;
        }
        catch (Exception e)
        {
            foreach (var old in new[] { head, skeleton, HeadRigFile(work) }) if (File.Exists(old)) File.Delete(old);
            result.Status = "warning";
            result.Message = $"The head could not be put on the game's face rig ({e.Message}); it stays part of the body and the eyes will not move.";
        }
        return result;
    }

    /// <summary>
    /// The race body's own skeleton, built from the joints the add-on sent (if it sent any): the stock
    /// skeleton of the base body with offset bones that hold the avatar's proportions.
    /// </summary>
    private string? BuildOwnSkeleton(string bodyKey, string work)
    {
        var jointsFile = Path.Combine(work, "converted", "joints.json");
        var path = OwnSkeletonPath(work);
        if (!File.Exists(jointsFile))
        {
            if (File.Exists(path)) File.Delete(path);
            return null;
        }
        var blender = JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(jointsFile)) ?? new();
        // Blender is Z up; the game files are Y up: (x, y, z) -> (x, z, -y). A rotation (w, x, y, z) that
        // follows the position turns the same way: its axis is converted like a position.
        var joints = blender.Where(j => j.Value.Length >= 3)
            .ToDictionary(j => j.Key, j => j.Value.Length >= 7
                ? new[] { j.Value[0], j.Value[2], -j.Value[1], j.Value[3], j.Value[4], j.Value[6], -j.Value[5] }
                : new[] { j.Value[0], j.Value[2], -j.Value[1] });
        try
        {
            ModelConverter.BuildOffsetSkeleton(_game.GetSkeletonGr2(bodyKey), joints, path);
        }
        catch (Exception e)
        {
            throw new UserError($"Could not build a skeleton with the avatar's proportions: {e.Message}");
        }
        return path;
    }

    /// <summary>Called by the add-on's "Send back to Mod Maker".</summary>
    public string Receive(BlenderSubmit submit)
    {
        var found = FindSession(submit.Token) ?? throw new UserError("Unknown session. Relaunch Blender from BG3 Mod Maker.");
        var (project, item, session, work) = found;

        // Only accept the file this session was told to write.
        if (!string.Equals(Path.GetFullPath(submit.GlbPath), Path.GetFullPath(session.OutGlb), StringComparison.OrdinalIgnoreCase))
            throw new UserError("Unexpected export path.");
        if (!File.Exists(session.OutGlb)) throw new UserError("The exported file was not found.");
        if (item.Kind == ItemKind.Prop) return ReceiveProp(project, item, session, work, submit);

        var bodyKey = session.BodyKey;
        if (item.Kind == ItemKind.Body)
        {
            // The add-on chose the base while converting the avatar.
            if (string.IsNullOrEmpty(submit.BodyKey) || session.Bases?.Any(b => b.Key == submit.BodyKey) != true)
                throw new UserError("Convert the avatar to a BG3 body in Blender before sending it.");
            bodyKey = submit.BodyKey;
        }
        var body = _game.GetBody(bodyKey);
        var prefix = body.AssetPrefix!;
        var gr2 = Path.Combine(work, "converted", "outfit.GR2");
        var previewGlb = Path.Combine(work, "converted", "preview.glb");
        // A body that keeps its own proportions gets a skeleton of its own; remember the joints so the
        // mesh can be converted again later without Blender.
        var jointsFile = Path.Combine(work, "converted", "joints.json");
        if (item.Kind == ItemKind.Body)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(jointsFile)!);
            if (submit.Joints is { Count: > 0 }) File.WriteAllText(jointsFile, JsonSerializer.Serialize(submit.Joints));
            else if (File.Exists(jointsFile)) File.Delete(jointsFile);
        }
        // Body areas set by hand in Blender are kept next to the mesh, so it can be converted again later.
        var regionsFile = Path.Combine(work, "converted", "regions.json");
        if (item.Kind == ItemKind.Body)
        {
            if (submit.Regions is { Count: > 0 }) File.WriteAllText(regionsFile, JsonSerializer.Serialize(submit.Regions));
            else if (File.Exists(regionsFile)) File.Delete(regionsFile);
        }
        // Cloth physics painted in Blender is kept next to the mesh too.
        var clothFile = Path.Combine(work, "converted", "cloth.json");
        Directory.CreateDirectory(Path.GetDirectoryName(clothFile)!);
        if (submit.Cloth is { Count: > 0 }) File.WriteAllText(clothFile, JsonSerializer.Serialize(submit.Cloth));
        else if (File.Exists(clothFile)) File.Delete(clothFile);
        // The settings chosen in Blender for each swaying part replace the item's own for that physics mesh;
        // settings for physics meshes that are no longer sent are dropped.
        if (submit.Physics is { Count: > 0 })
        {
            item.Physics ??= new Dictionary<string, PhysicsSetting>();
            foreach (var (name, how) in submit.Physics)
                if (ModelConverter.IsPhysicsMesh(name) && how != null) item.Physics[name] = how;
        }
        if (item.Physics != null)
        {
            var sent = (submit.Cloth ?? new()).Select(c => c.Mesh).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var gone in item.Physics.Keys.Where(k => !sent.Contains(k)).ToList()) item.Physics.Remove(gone);
            if (item.Physics.Count == 0) item.Physics = null;
        }
        var ownSkeleton = BuildOwnSkeleton(bodyKey, work);
        // An item fitted for one of the mod's races goes on that race's skeleton and is filed under it.
        var raceTarget = RaceTarget(project, item);
        string? bodyLabel = null;
        if (raceTarget != null)
        {
            prefix = RaceFitKey(raceTarget.Value.Race);
            bodyLabel = raceTarget.Value.Race.DisplayName;
            var raceSkeleton = OwnSkeletonPath(raceTarget.Value.BodyWork);
            if (File.Exists(raceSkeleton)) ownSkeleton = raceSkeleton;
        }
        var conversion = _game.ConvertOutfit(bodyKey, WithoutHiddenMeshes(item, session.OutGlb, Path.Combine(work, "converted", "visible.glb")),
            gr2, previewGlb, ownSkeleton, item.Kind == ItemKind.Body ? IsBodySkinMesh : null, regionsFile, clothFile);

        var validation = submit.Validation.ToList();
        if (conversion.Cloth is { } cloth)
            validation.Add(new ValidationResult { Check = "cloth", Label = "Cloth physics", Status = cloth.Status, Message = cloth.Message });
        if (item.Kind == ItemKind.Body && BuildHeadPart(item, bodyKey, work) is { } headNote) validation.Add(headNote);
        if (item.Kind == ItemKind.Body)
        {
            if (!string.IsNullOrWhiteSpace(submit.HairRig)) File.WriteAllText(HairRigFile(work), submit.HairRig);
            else if (File.Exists(HairRigFile(work))) File.Delete(HairRigFile(work));
            if (BuildHairPart(item, work) is { } hairNote) validation.Add(hairNote);
            if (!string.IsNullOrWhiteSpace(submit.PrivateRig) && File.Exists(PrivateExport(work))) File.WriteAllText(PrivateRigFile(work), submit.PrivateRig);
            else
            {
                foreach (var old in new[] { PrivateRigFile(work), PrivateExport(work) }) if (File.Exists(old)) File.Delete(old);
            }
            if (BuildPrivatePart(project, item, bodyKey, work) is { } privateNote) validation.Add(privateNote);
        }
        if (ownSkeleton != null)
        {
            validation.Add(new ValidationResult
            {
                Check = "skeleton",
                Label = "Own skeleton",
                Status = "ok",
                Message = "This body keeps its own proportions: it has a skeleton of its own that stock animations drive."
            });
        }
        validation.Add(new ValidationResult
        {
            Check = "gr2",
            Label = "Converted to game format (GR2)",
            Status = conversion.Warnings.Count > 0 ? "warning" : "ok",
            Message = conversion.Warnings.Count > 0 ? string.Join(" ", conversion.Warnings) : null
        });

        var projectDir = _projects.ProjectDir(project);
        List<MeshMaterial> materials;
        try
        {
            materials = GlbMaterials.Extract(session.OutGlb, Path.Combine(work, "converted", "textures"), projectDir);
        }
        catch (Exception e)
        {
            throw new UserError($"Could not read the materials from the exported file: {e.Message}");
        }
        materials.RemoveAll(m => ModelConverter.IsPhysicsMesh(m.Mesh)); // a physics mesh is never drawn
        var textured = materials.Count(m => m.BaseColor != null);
        validation.Add(new ValidationResult
        {
            Check = "game-textures",
            Label = "Textures for the game",
            Status = textured == materials.Count ? "ok" : "warning",
            Message = textured == materials.Count
                ? $"{textured} base colour texture(s) received"
                : $"{materials.Count - textured} of {materials.Count} mesh(es) have no base colour texture and will use a flat colour in game."
        });

        item.Fits.TryGetValue(prefix, out var previous);
        if (item.Kind == ItemKind.Body)
        {
            // One body per race: a conversion onto a different base replaces the earlier one.
            previous ??= item.Fits.Values.FirstOrDefault();
            item.Fits.Clear();
            item.Bodies.Clear();
            item.FitBody = body.Key;
        }
        item.Fits[prefix] = new MeshState
        {
            // The visual id stays the same across re-sends so saves keep pointing at the same resource.
            VisualResourceId = previous?.VisualResourceId ?? Guid.NewGuid().ToString(),
            BodyKey = body.Key,
            BodyLabel = bodyLabel ?? body.Label,
            Materials = materials,
            GlbPath = Path.GetRelativePath(projectDir, previewGlb),
            ReceivedAt = DateTime.UtcNow,
            MeshNames = conversion.MeshNames,
            BodyRegions = conversion.BodyRegions,
            SkinSharedMeshes = conversion.SkinSharedMeshes.Count > 0 ? conversion.SkinSharedMeshes : null,
            Validation = validation
        };
        if (raceTarget == null && !item.Bodies.Contains(body.Key)) item.Bodies.Add(body.Key);
        SyncMesh(item);
        _projects.Save(project);
        _events.Publish("mesh-received", new { projectId = project.Id, itemId = item.Id, bodyKey = body.Key });
        return $"Received {conversion.MeshNames.Count} mesh(es) for {bodyLabel ?? body.Label} at {DateTime.Now:t}";
    }

    /// <summary>
    /// Convert every fit again from the file Blender last exported. Used after the converter itself
    /// changes, so existing work picks the change up without another trip through Blender.
    /// </summary>
    public int Reconvert(ModProject project, ModItem item)
    {
        using var prof_ = Prof.Time("reconvert (whole)");
        var done = 0;
        foreach (var (prefix, fit) in item.Fits)
        {
            var work = WorkDir(project, item, prefix);
            var export = Path.Combine(work, "export", "outfit.glb");
            if (fit.BodyKey == null || !File.Exists(export)) continue;
            var conversion = _game.ConvertOutfit(fit.BodyKey, WithoutHiddenMeshes(item, export, Path.Combine(work, "converted", "visible.glb")),
                Path.Combine(work, "converted", "outfit.GR2"), Path.Combine(work, "converted", "preview.glb"),
                item.Kind == ItemKind.Body ? BuildOwnSkeleton(fit.BodyKey, work)
                : prefix.StartsWith("RACE_") && FittedRaces(project, item).FirstOrDefault(r => RaceFitKey(r.Race) == prefix) is { Race: not null } rt
                  && File.Exists(OwnSkeletonPath(rt.BodyWork)) ? OwnSkeletonPath(rt.BodyWork)
                : null,
                item.Kind == ItemKind.Body ? IsBodySkinMesh : null, Path.Combine(work, "converted", "regions.json"),
                Path.Combine(work, "converted", "cloth.json"));
            fit.MeshNames = conversion.MeshNames;
            fit.Validation.RemoveAll(v => v.Check == "cloth");
            if (conversion.Cloth is { } cloth)
                fit.Validation.Add(new ValidationResult { Check = "cloth", Label = "Cloth physics", Status = cloth.Status, Message = cloth.Message });
            fit.BodyRegions = conversion.BodyRegions;
            fit.SkinSharedMeshes = conversion.SkinSharedMeshes.Count > 0 ? conversion.SkinSharedMeshes : null;
            if (item.Kind == ItemKind.Body)
            {
                var note = BuildHeadPart(item, fit.BodyKey, work);
                fit.Validation.RemoveAll(v => v.Check == "head");
                if (note != null) fit.Validation.Add(note);
                var hairNote = BuildHairPart(item, work);
                fit.Validation.RemoveAll(v => v.Check == "hair");
                if (hairNote != null) fit.Validation.Add(hairNote);
                var privateNote = BuildPrivatePart(project, item, fit.BodyKey, work);
                fit.Validation.RemoveAll(v => v.Check == "private");
                if (privateNote != null) fit.Validation.Add(privateNote);
            }
            // Read the materials again too, so anything newly understood (names, glow, alpha) is picked up.
            fit.Materials = GlbMaterials.Extract(export, Path.Combine(work, "converted", "textures"), _projects.ProjectDir(project));
            fit.Materials.RemoveAll(m => ModelConverter.IsPhysicsMesh(m.Mesh));
            fit.ReceivedAt = DateTime.UtcNow; // refreshes the preview
            done++;
        }
        SyncMesh(item);
        _projects.Save(project);
        return done;
    }

    /// <summary>
    /// Projects made before per-body fits kept one mesh directly in work/&lt;item&gt;. Move it into the
    /// folder of the body shape it was fitted to and register it as that shape's fit.
    /// </summary>
    private void MigrateLegacyLayout(ModProject project)
    {
        // Fits saved before materials carried their Blender name: fall back to the mesh name.
        foreach (var m in project.Items.SelectMany(i => i.Fits.Values).SelectMany(f => f.Materials))
            if (string.IsNullOrEmpty(m.Name)) m.Name = m.Mesh;

        var changed = false;
        foreach (var item in project.Items)
        {
            var dir = ItemDir(project, item);
            var legacySession = ReadSession(dir);
            var legacyGr2 = Path.Combine(dir, "converted", "outfit.GR2");
            if (legacySession == null && !File.Exists(legacyGr2)) continue;

            var sessionPrefix = PrefixOf(legacySession?.BodyKey);
            string? meshPrefix = null;
            if (File.Exists(legacyGr2) && item.Mesh.GlbPath != null)
            {
                var export = Path.Combine(dir, "export", "outfit.glb");
                var sessionIsOlder = File.Exists(export) &&
                                     File.GetLastWriteTimeUtc(SessionFile(dir)) <= File.GetLastWriteTimeUtc(export);
                // A session written after the last export belongs to a later launch on some other body.
                meshPrefix = sessionIsOlder && sessionPrefix != null
                    ? sessionPrefix
                    : item.Bodies.Select(PrefixOf).FirstOrDefault(p => p != null && p != sessionPrefix) ?? sessionPrefix;
            }

            void Move(string name, string prefix, string? newName = null)
            {
                var src = Path.Combine(dir, name);
                var dst = Path.Combine(dir, prefix, newName ?? name);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                if (Directory.Exists(src) && !Directory.Exists(dst)) Directory.Move(src, dst);
                else if (File.Exists(src) && !File.Exists(dst)) File.Move(src, dst);
            }

            if (meshPrefix != null)
            {
                Move("converted", meshPrefix);
                Move("export", meshPrefix);
                if (meshPrefix != sessionPrefix)
                {
                    // The Blender file of that fit was set aside as fit_<timestamp>.blend by the old launcher.
                    var aside = Directory.GetFiles(dir, "fit_*.blend").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                    if (aside != null) Move(Path.GetFileName(aside), meshPrefix, "fit.blend");
                }

                var oldRoot = Path.Combine("work", item.Id) + Path.DirectorySeparatorChar;
                var newRoot = Path.Combine("work", item.Id, meshPrefix) + Path.DirectorySeparatorChar;
                string? Fix(string? p) => p != null && p.StartsWith(oldRoot, StringComparison.OrdinalIgnoreCase) &&
                                          !p.StartsWith(newRoot, StringComparison.OrdinalIgnoreCase)
                    ? newRoot + p[oldRoot.Length..] : p;
                var fit = item.Mesh;
                fit.GlbPath = Fix(fit.GlbPath);
                foreach (var m in fit.Materials)
                {
                    m.BaseColor = Fix(m.BaseColor); m.Normal = Fix(m.Normal);
                    m.MetalRough = Fix(m.MetalRough); m.Occlusion = Fix(m.Occlusion);
                }
                fit.VisualResourceId = item.VisualResourceId;
                var fitBody = _game.AllBodies().FirstOrDefault(b => b.AssetPrefix == meshPrefix && item.Bodies.Contains(b.Key))
                              ?? _game.AllBodies().FirstOrDefault(b => b.AssetPrefix == meshPrefix);
                fit.BodyKey = fitBody?.Key;
                fit.BodyLabel = fitBody?.Label;
                item.Fits[meshPrefix] = fit;
            }

            if (legacySession != null && sessionPrefix != null)
            {
                Move("fit.blend", sessionPrefix);
                var work = Path.Combine(dir, sessionPrefix);
                Directory.CreateDirectory(work);
                legacySession.OutGlb = Path.Combine(work, "export", "outfit.glb");
                legacySession.BlendPath = Path.Combine(work, "fit.blend");
                File.WriteAllText(SessionFile(work), JsonSerializer.Serialize(legacySession, Json.Options));
            }
            if (File.Exists(SessionFile(dir))) File.Delete(SessionFile(dir));
            SyncMesh(item);
            changed = true;
        }
        if (changed) _projects.Save(project);
    }
}

/// <summary>An error whose message is safe and useful to show to the user as-is.</summary>
public class UserError(string message) : Exception(message);
