using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModMaker;

/// <summary>Hair is not an inventory item: it is a hairstyle offered in character creation.</summary>
/// <remarks>Body is the custom body of one of the mod's own races, converted from the user's avatar.</remarks>
/// <remarks>Underwear is what a character wears under everything else (its own equipment slot); it shows when no clothing covers it.</remarks>
public enum ItemKind { Outfit, Armor, Helmet, Gloves, Boots, Cloak, Hair, Body, Underwear, Prop }

public class SpawnOptions
{
    /// <summary>Put the item in the Nautiloid tutorial chest (new game only).</summary>
    public bool TutorialChest { get; set; } = true;
    /// <summary>Trader treasure tables that should stock the item.</summary>
    public List<string> Vendors { get; set; } = new();
    /// <summary>Grant every player a debug spell that summons a chest holding the item.</summary>
    public bool DebugSpell { get; set; } = true;
}

public class MeshState
{
    /// <summary>VisualBank resource id of this fit; stable across re-sends.</summary>
    public string VisualResourceId { get; set; } = Guid.NewGuid().ToString();
    /// <summary>Body this mesh was fitted to in Blender.</summary>
    public string? BodyKey { get; set; }
    public string? BodyLabel { get; set; }
    /// <summary>GLB received from Blender, relative to the project directory.</summary>
    public string? GlbPath { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public List<string> MeshNames { get; set; } = new();
    public List<ValidationResult> Validation { get; set; } = new();
    /// <summary>Material and texture info per mesh, read from the GLB Blender exported.</summary>
    public List<MeshMaterial> Materials { get; set; } = new();
    /// <summary>For a race body: its meshes carry the base body's region marks (see PaintBodyRegions).</summary>
    public bool BodyRegions { get; set; }
    /// <summary>Meshes of the head that wear the body skin's material and carry region marks too (the neck piece); see ConvertOutfit.</summary>
    public List<string>? SkinSharedMeshes { get; set; }
}

public class ValidationResult
{
    public string Check { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>ok | warning | error</summary>
    public string Status { get; set; } = "ok";
    public string? Message { get; set; }
}

/// <summary>A stock hairstyle chosen as the starting mesh for a new one.</summary>
public class HairTemplate
{
    /// <summary>VisualBank resource id of the stock hair.</summary>
    public string VisualId { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>An item that already exists in the game, picked to be given a mesh for one of the mod's races.</summary>
public class StockItemRef
{
    public string Stat { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public string Name { get; set; } = "";
}

public class ModItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public ItemKind Kind { get; set; } = ItemKind.Outfit;
    public string DisplayName { get; set; } = "New Outfit";
    public string Description { get; set; } = "";
    /// <summary>Stats entry name, e.g. MYMOD_Outfit_Wanderer. Generated from the display name.</summary>
    public string StatName { get; set; } = "";
    public string Rarity { get; set; } = "Uncommon";
    /// <summary>What the item is worth in gold; null = whatever its rarity gives it in game.</summary>
    public int? Price { get; set; }
    /// <summary>
    /// Headwear: whether the wearer's hair stays visible. Null = the default (hidden for an item made
    /// here, as the game has it for an in-game item).
    /// </summary>
    public bool? KeepHair { get; set; }
    /// <summary>For a body: id of the mod race it belongs to.</summary>
    public string? RaceId { get; set; }
    /// <summary>
    /// For a body, experimental: make the "head…" meshes a separate head on the game's face rig so the
    /// eye bones can move. Tried in game on 2026-11-12: the eyes did not move and the head vanished in
    /// cutscenes, so it is off unless switched on.
    /// </summary>
    public bool FaceRigHead { get; set; }
    /// <summary>
    /// With the head on the face rig: how much of the game's eye movement the eyes take, in percent
    /// (null = all of it). The game aims the eye bones itself; this is the only limit there is.
    /// </summary>
    public int? EyeMovement { get; set; }
    /// <summary>
    /// With the head on the face rig: give the left and right shape of every pair the same content, so
    /// the game's deliberately lopsided face poses show evenly on both sides.
    /// </summary>
    public bool EvenExpressions { get; set; }
    /// <summary>
    /// How each physics mesh of the item moves in game, by the physics mesh's name ("Physics_Hair").
    /// A mesh without an entry moves like the game's own clothes.
    /// </summary>
    public Dictionary<string, PhysicsSetting>? Physics { get; set; }
    /// <summary>For a race body whose private part swings on the game's spring bones: how it swings. Null = as the game's own.</summary>
    public SwingSetting? PrivateSwing { get; set; }
    /// <summary>
    /// With the head on the face rig and a blink shape key: the blink shape of each eye is driven by the
    /// game's upper eyelid bone, so the eyes close when the game closes them (asleep).
    /// </summary>
    public bool EyelidBones { get; set; }
    /// <summary>Strength of the game-driven eye (squint), brow and mouth shapes in percent (null = 100).</summary>
    public int? EyeExpression { get; set; }
    public int? BrowExpression { get; set; }
    public int? MouthExpression { get; set; }
    /// <summary>
    /// For a body, experimental: hang the "hair…" meshes on a stock hairstyle's physics rig. Tried in
    /// game on 2026-11-12: the hair was pulled far out of shape, so it is off unless switched on.
    /// </summary>
    public bool HairPhysics { get; set; }
    /// <summary>
    /// Id of one of this mod's races (with a body of its own) the item is fitted for, instead of stock
    /// bodies. The mesh is fitted on that race's body and skeleton.
    /// </summary>
    public string? ForRaceId { get; set; }
    /// <summary>
    /// The in-game item this entry gives a mesh to. Such an entry adds nothing new to the game: the
    /// stock item keeps its name, stats, icon and materials and only gains a look for <see cref="ForRaceId"/>.
    /// </summary>
    public StockItemRef? StockItem { get; set; }
    /// <summary>
    /// For an in-game item fitted to a mod race: the stock body whose version of the item is loaded as
    /// the starting mesh (a human's often suits better than the base body's). Null = the race's base body.
    /// </summary>
    public string? SeedBody { get; set; }
    /// <summary>
    /// Body areas this item hides when worn (the game's names: Torso, wrists, Thighs…). Null = the
    /// default: the game's own list for an in-game item, nothing for an item made here.
    /// </summary>
    public List<string>? HiddenAreas { get; set; }
    /// <summary>For hair: ids of the races (stock, modded, or this mod's own) that can pick it.</summary>
    public List<string> HairRaces { get; set; } = new();
    /// <summary>For hair: a stock hairstyle whose mesh is loaded into Blender as the starting point.</summary>
    public HairTemplate? HairTemplate { get; set; }
    /// <summary>default = the icon of the stock item this one is based on; stock = <see cref="StockIcon"/>; custom = the item's own image.</summary>
    public string IconMode { get; set; } = "default";
    /// <summary>Name of a stock game icon, used when <see cref="IconMode"/> is "stock".</summary>
    public string? StockIcon { get; set; }
    /// <summary>Changes whenever the icon does, so the UI can refresh its picture.</summary>
    public long IconVersion { get; set; }
    /// <summary>Body variant the mesh is fitted to in Blender (key from the race catalog).</summary>
    public string? FitBody { get; set; }
    /// <summary>All body variants that may wear the item (keys from the race catalog).</summary>
    public List<string> Bodies { get; set; } = new();
    public string RootTemplateId { get; set; } = Guid.NewGuid().ToString();
    public string VisualResourceId { get; set; } = Guid.NewGuid().ToString();
    public string NameHandle { get; set; } = Handles.New();
    public string DescriptionHandle { get; set; } = Handles.New();
    /// <summary>Mirror of the fit for <see cref="FitBody"/> (empty when that body shape has none yet).</summary>
    public MeshState Mesh { get; set; } = new();
    /// <summary>Fitted meshes keyed by body shape (asset prefix such as HUM_F). Bodies of one shape share a fit.</summary>
    public Dictionary<string, MeshState> Fits { get; set; } = new();
    /// <summary>Per-material choices, keyed by Blender material name; kept across re-sends and shared by all fits.</summary>
    public Dictionary<string, MaterialOptions> MaterialOptions { get; set; } = new();
    public SpawnOptions Spawn { get; set; } = new();
    /// <summary>Powers while worn: effects in the game's notation (";" between them) and passives.</summary>
    public string Boosts { get; set; } = "";
    public List<string> Passives { get; set; } = new();
    /// <summary>Armour class of its own (armour only); null keeps the plain item's.</summary>
    public int? ArmorClass { get; set; }
}

/// <summary>A new playable race, made as a copy of a stock race under its own name.</summary>
public class ModRace
{
    /// <summary>The race's UUID in game. Never changes, so saves keep working.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string DisplayName { get; set; } = "New Race";
    public string Description { get; set; } = "";
    /// <summary>UUID of the race whose bodies, appearance options and racial traits are copied.</summary>
    public string BaseRaceId { get; set; } = "";
    public string BaseRaceName { get; set; } = "";
    /// <summary>Internal race name, fixed at creation.</summary>
    public string InternalName { get; set; } = "";
    public string NameHandle { get; set; } = Handles.New();
    public string DescriptionHandle { get; set; } = Handles.New();
    /// <summary>
    /// The race's own equipment body id: what stock items are given a mesh for. It falls back to the base
    /// body's, so items without a fitted mesh still show the stock one.
    /// </summary>
    public string EquipmentRaceId { get; set; } = Guid.NewGuid().ToString();
    /// <summary>Item (kind Body) holding this race's own body mesh, or null while it uses the base race's bodies.</summary>
    public string? BodyItemId { get; set; }
    /// <summary>
    /// How big the race's characters are in game, 1 = as modelled. The game scales the whole character
    /// (mesh, skeleton, animations, worn items) from this one value on the character template.
    /// </summary>
    public float Scale { get; set; } = 1f;
    /// <summary>Which of the base race's bodies the race is shown with, and started from in Blender (an equipment body key).</summary>
    public string? StartBody { get; set; }
    /// <summary>
    /// Whether characters of this race have private parts: the body's "privatepart…" meshes become the
    /// race's entry in the game's Private Parts slot. Off (the default) they are left out altogether.
    /// </summary>
    public bool AllowPrivateParts { get; set; }
    /// <summary>The story tag the game puts on the character: "penis", "vulva", or "auto" (by the body's type).</summary>
    public string PrivateKind { get; set; } = "auto";
    /// <summary>Set when the race has a portrait icon of its own (work/race_&lt;id&gt;/portrait.png); changes with each new image.</summary>
    public long PortraitVersion { get; set; }
    /// <summary>
    /// The race's own level-1 passives, boosts, choices and excluded gods; null while it simply has
    /// its base race's.
    /// </summary>
    public RaceTraits? Traits { get; set; }
    /// <summary>Sent by the editor: whether the race has traits of its own (Traits) or its base race's.</summary>
    public bool CustomTraits { get; set; }
    /// <summary>
    /// For a race that came with an adopted mod: its id in that mod's files. Its looks and bodies are the
    /// mod's own; only its name, description, level-1 traits and excluded gods are changed from here.
    /// </summary>
    public string? ImportedId { get; set; }
    /// <summary>Corrected copies of single game animations, used by this race only.</summary>
    public List<AnimationFix> AnimationFixes { get; set; } = new();
    /// <summary>The game's romance scenes are listed for this race, with their other characters and body-contact shots.</summary>
    public bool RomanceScenes { get; set; }
}

/// <summary>A deity added by the mod.</summary>
public class ModGod
{
    /// <summary>The god's UUID in game. Never changes, so saves keep working.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string DisplayName { get; set; } = "New God";
    public string Description { get; set; } = "";
    public string NameHandle { get; set; } = Handles.New();
    public string DescriptionHandle { get; set; } = Handles.New();
    /// <summary>The tag the game sets on a character who chose this god (dialogue and scripts test it).</summary>
    public string TagId { get; set; } = Guid.NewGuid().ToString();
}

/// <summary>
/// A racial trait made in this mod: a passive of its own, with a name and a description the game
/// shows, and the effects it has. A race gets it by listing its <see cref="StatName"/> among its traits.
/// </summary>
public class ModTrait
{
    /// <summary>Set when it came with an adopted mod: it is changed in that mod's own files, not written anew.</summary>
    public ImportedRef? Imported { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string DisplayName { get; set; } = "New Trait";
    public string Description { get; set; } = "";
    /// <summary>The passive's name in the game's stats. Fixed when the trait is first saved, so saves keep working.</summary>
    public string StatName { get; set; } = "";
    /// <summary>One of the game's own passive icons.</summary>
    public string Icon { get; set; } = "PassiveFeature_Generic_Magical";
    /// <summary>The effects, in the game's notation, separated by ";" (e.g. "Ability(Strength,1);DarkvisionRangeMin(12)").</summary>
    public string Boosts { get; set; } = "";
    public string NameHandle { get; set; } = Handles.New();
    public string DescriptionHandle { get; set; } = Handles.New();
}

public class ModProject
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "My Awesome Mod";
    /// <summary>Folder name used inside the pak (Mods/&lt;Folder&gt;, Public/&lt;Folder&gt;). Never changes after creation.</summary>
    public string Folder { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public int[] Version { get; set; } = { 1, 0, 0, 0 };
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<ModItem> Items { get; set; } = new();
    public List<ModRace> Races { get; set; } = new();
    /// <summary>Gods this mod adds: a cleric can choose them as their deity in character creation.</summary>
    public List<ModGod> Gods { get; set; } = new();
    /// <summary>Racial traits this mod adds; a race lists the ones it has among its passives.</summary>
    public List<ModTrait> Traits { get; set; } = new();
    /// <summary>Items that look like one of the game's own, feats, and spells made from the game's.</summary>
    public List<ModGear> Gear { get; set; } = new();
    public List<ModFeat> Feats { get; set; } = new();
    public List<ModSpell> Spells { get; set; } = new();
    /// <summary>Classes and subclasses, each a copy of one of the game's.</summary>
    public List<ModClass> Classes { get; set; } = new();
    public List<ModDye> Dyes { get; set; } = new();
    /// <summary>Voices with the modder's own recordings, offered in character creation.</summary>
    public List<ModVoice> Voices { get; set; } = new();
    /// <summary>Set when the project is an installed mod opened in the mod maker: it builds on that mod's own files.</summary>
    public AdoptedMod? Adopted { get; set; }
    public string? LastBuiltPak { get; set; }
    public DateTime? LastBuiltAt { get; set; }
}

public static class Handles
{
    /// <summary>Localization handle: 'h' + guid with dashes replaced by 'g'.</summary>
    public static string New() => "h" + Guid.NewGuid().ToString().Replace('-', 'g');
}

public static partial class Names
{
    [GeneratedRegex("[^A-Za-z0-9]+")]
    private static partial Regex NonAlnum();

    /// <summary>"My Awesome Mod!" -> "MyAwesomeMod"</summary>
    public static string Pascal(string s)
    {
        var parts = NonAlnum().Split(s).Where(p => p.Length > 0)
            .Select(p => char.ToUpperInvariant(p[0]) + p[1..]);
        var joined = string.Concat(parts);
        if (joined.Length == 0) joined = "Mod";
        if (char.IsDigit(joined[0])) joined = "M" + joined;
        return joined;
    }
}

public class ProjectStore
{
    private readonly SettingsStore _settings;
    private readonly object _lock = new();

    public ProjectStore(SettingsStore settings) => _settings = settings;

    /// <summary>Runs on every project read from disk; used to upgrade projects saved by older versions.</summary>
    public Action<ModProject>? OnLoad { get; set; }

    private string Root
    {
        get
        {
            var dir = _settings.Current.ProjectsDir;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public string ProjectDir(ModProject p) => Path.Combine(Root, p.Folder);

    /// <summary>Where an item's custom icon image is kept (present only once one was uploaded or captured).</summary>
    public string IconPath(ModProject p, ModItem item) => Path.Combine(ProjectDir(p), "work", item.Id, "icon.png");
    /// <summary>The image a race's characters show as their icon (turn order, party list), when it has its own.</summary>
    public string PortraitPath(ModProject p, ModRace race) => Path.Combine(ProjectDir(p), "work", "race_" + race.Id, "portrait.png");
    private static string ProjectFile(string dir) => Path.Combine(dir, "project.json");

    public List<ModProject> List()
    {
        var result = new List<ModProject>();
        foreach (var dir in Directory.GetDirectories(Root))
        {
            var p = TryLoad(dir);
            if (p == null) continue;
            try { OnLoad?.Invoke(p); }
            catch (Exception e) { Console.Error.WriteLine($"Could not upgrade project {p.Name}: {e.Message}"); }
            result.Add(p);
        }
        return result.OrderByDescending(p => p.UpdatedAt).ToList();
    }

    private static ModProject? TryLoad(string dir)
    {
        var file = ProjectFile(dir);
        if (!File.Exists(file)) return null;
        try { return JsonSerializer.Deserialize<ModProject>(File.ReadAllText(file), Json.Options); }
        catch { return null; }
    }

    public ModProject? Get(string id) => List().FirstOrDefault(p => p.Id == id);

    public ModProject Create(string name, string author, string description)
    {
        lock (_lock)
        {
            var p = new ModProject { Name = name.Trim(), Author = author.Trim(), Description = description.Trim() };
            var baseFolder = Names.Pascal(p.Name);
            var folder = baseFolder;
            var n = 2;
            while (Directory.Exists(Path.Combine(Root, folder))) folder = $"{baseFolder}{n++}";
            p.Folder = folder;
            Directory.CreateDirectory(ProjectDir(p));
            Save(p);
            return p;
        }
    }

    public void Save(ModProject p)
    {
        lock (_lock)
        {
            p.UpdatedAt = DateTime.UtcNow;
            var dir = ProjectDir(p);
            Directory.CreateDirectory(dir);
            File.WriteAllText(ProjectFile(dir), JsonSerializer.Serialize(p, Json.Options));
        }
    }

    public void Delete(ModProject p)
    {
        lock (_lock)
        {
            var dir = ProjectDir(p);
            // Only remove directories that are really mod maker projects.
            if (!File.Exists(ProjectFile(dir))) return;
            // A project holds hours of Blender work, so deleting one must be undoable: it goes to the
            // Recycle Bin, never straight off the disk.
            try
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            catch (Exception e) when (e is not UserError)
            {
                throw new UserError($"The project could not be moved to the Recycle Bin, so it was left where it is ({e.Message}).");
            }
        }
    }

    /// <summary>Unique stat name inside the project, prefixed with the mod folder to avoid clashing with other mods.</summary>
    public static string MakeStatName(ModProject p, ModItem item)
    {
        var baseName = $"{p.Folder.ToUpperInvariant()}_{item.Kind}_{Names.Pascal(item.DisplayName)}";
        var name = baseName;
        var n = 2;
        while (p.Items.Any(i => i.Id != item.Id && i.StatName == name)) name = $"{baseName}{n++}";
        return name;
    }
}

/// <summary>The few cloth settings worth changing by hand; the rest stay as the game's own clothes have them.</summary>
/// <summary>
/// How a part on the game's spring bones swings, each in percent of the game's own (100 = unchanged).
/// The game lets such a bone turn freely within a small range and pulls it back softly beyond that.
/// </summary>
public class SwingSetting
{
    /// <summary>The share of the part that swings at all (the rest follows the body); 100 = as weighted in Blender.</summary>
    public int? Amount { get; set; }
    /// <summary>How far it may turn before it is pulled back.</summary>
    public int? Range { get; set; }
    /// <summary>How hard it is pulled back.</summary>
    public int? Stiffness { get; set; }
    /// <summary>How quickly the movement dies down.</summary>
    public int? Damping { get; set; }

    public bool IsDefault => (Amount ?? 100) == 100 && (Range ?? 100) == 100 && (Stiffness ?? 100) == 100 && (Damping ?? 100) == 100;
    public bool ChangesSpring => (Range ?? 100) != 100 || (Stiffness ?? 100) != 100 || (Damping ?? 100) != 100;
}

public class PhysicsSetting
{
    /// <summary>How hard the part is pulled back to where the animation has it (game default 250; lower sways more).</summary>
    public float? PullBack { get; set; }
    /// <summary>How quickly the swaying settles (game default 50; higher stops sooner).</summary>
    public float? Settle { get; set; }
    /// <summary>How stiff the part is, in percent (100 = as the game's clothes).</summary>
    public int? Stiffness { get; set; }
    /// <summary>How much the part resists bending, in percent (100 = as the game's clothes, which keep their shape).</summary>
    public int? Bend { get; set; }
    /// <summary>How far it may stretch: 1 = not at all, 1.2 = a fifth longer (the game's clothes).</summary>
    public float? Stretch { get; set; }
    /// <summary>Whether the game's wind moves it.</summary>
    public bool? Wind { get; set; }
}
