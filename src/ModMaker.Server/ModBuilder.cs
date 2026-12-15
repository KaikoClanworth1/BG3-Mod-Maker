using System.Text;
using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

public class BuildResult
{
    public string PakPath { get; set; } = "";
    public List<string> Files { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    /// <summary>Where the build's time went: stage -> seconds (calls).</summary>
    public Dictionary<string, string> Timings { get; set; } = new();
}

/// <summary>Turns a project into a mod folder tree and packs it into a .pak the game can load.</summary>
public partial class ModBuilder
{
    // A stock cloth material, only used if a mesh somehow ends up without a generated material.
    private const string FallbackMaterial = "5fe6de59-b755-2206-6bc5-12a2a8ee073c";
    // The material id the game's own physics meshes carry: it names no material, so the mesh is not drawn.
    private const string PhysicsMeshMaterial = "9e2966c7-b61c-4bc1-bef1-a79cb5fde067";

    private static readonly Dictionary<ItemKind, string[]> PreferredBaseStats = new()
    {
        [ItemKind.Outfit] = new[] { "ARM_Vanity_Body_Citizen" },
        [ItemKind.Armor] = new[] { "ARM_Leather_Body", "ARM_Padded_Body" },
        [ItemKind.Underwear] = new[] { "ARM_Underwear" },
    };

    private readonly ProjectStore _projects;
    /// <summary>Set while a build writes the debug spawn spell: the debug log scripts go in with it.</summary>
    private bool _debugLog;
    private readonly GameData _game;
    private readonly BlenderBridge _bridge;

    private readonly InstalledMods _installed;

    public ModBuilder(ProjectStore projects, GameData game, BlenderBridge bridge, InstalledMods installed)
    {
        _installed = installed;
        _projects = projects;
        _game = game;
        _bridge = bridge;
    }

    public static string DebugSpellName(ModProject p) => $"Shout_{p.Folder}_DebugSpawn";
    public static string CustomIconName(ModItem item) => $"{item.StatName}_Icon";

    /// <summary>Icon of the stock item a new item of this kind is cloned from (what "default" means).</summary>
    public string? BaseIconName(ItemKind kind)
    {
        if (kind == ItemKind.Hair) return null; // hair is not an inventory item and has no icon
        var id = _game.ArmorStats.Resolve(PickBaseStat(kind), "RootTemplate");
        return id != null && _game.Templates.TryGetValue(id, out var t) ? t.Str("Icon") : null;
    }

    private bool HasCustomIcon(ModProject p, ModItem item) =>
        item.IconMode == "custom" && File.Exists(_projects.IconPath(p, item));

    public BuildResult Build(ModProject project)
    {
        Prof.Reset();
        var prof_ = Prof.Time("build (whole)");
        var result = new BuildResult();
        var projectDir = _projects.ProjectDir(project);
        var buildDir = Path.Combine(projectDir, "build");
        if (Directory.Exists(buildDir)) Directory.Delete(buildDir, true);
        Directory.CreateDirectory(buildDir);
        // An installed mod opened as a project: its own files come first, everything here goes on top.
        var adoptedFiles = project.Adopted != null ? CopyAdoptedBase(project, buildDir, _installed) : null;
        var buildStarted = DateTime.UtcNow;

        var ready = new List<ModItem>();
        foreach (var item in project.Items)
        {
            // A fit whose converted mesh has gone missing on disk cannot be built.
            foreach (var prefix in item.Fits.Keys.Where(k => !File.Exists(_bridge.FitGr2(project, item, k))).ToList())
            {
                result.Warnings.Add($"“{item.DisplayName}”: the mesh fitted to {item.Fits[prefix].BodyLabel ?? prefix} is missing on disk and was skipped. Send it from Blender again.");
                item.Fits.Remove(prefix);
            }
            if (item.Fits.Count == 0)
            {
                if (item.Kind != ItemKind.Prop) result.Warnings.Add($"“{item.DisplayName}” has no mesh yet and was left out.");
                continue;
            }
            ready.Add(item);
        }
        if (ready.Count == 0 && project.Races.Count == 0 && project.Gear.Count == 0 && project.Feats.Count == 0 &&
            project.Spells.Count == 0 && project.Traits.Count == 0 && project.Gods.Count == 0 && project.Classes.Count == 0 && project.Dyes.Count == 0 && project.Adopted == null)
            throw new UserError("There is nothing to build yet: no item has a mesh and the mod has nothing else in it.");

        var f = project.Folder;
        string Out(params string[] parts) => Path.Combine(new[] { buildDir }.Concat(parts).ToArray());

        var loca = new List<LocalizedText>();
        var templates = NewResource("Templates", out var templatesRoot);
        var visuals = NewResource("VisualBank", out var visualRoot);
        var materialRoot = AddRegion(visuals, "MaterialBank");
        var textureRoot = AddRegion(visuals, "TextureBank");
        var armor = new StringBuilder();

        var hairOptions = new List<Node>();
        // Races that have at least one item fitted for them get their own equipment body.
        var fittedRaces = new HashSet<string>();
        var raceBodies = new Dictionary<string, RaceBody>(StringComparer.OrdinalIgnoreCase);
        // Skeleton entries made while the items are written; they go into the skeleton bank once it exists.
        var ownSkeletons = new List<Node>();
        var ownPhysics = new List<Node>();
        foreach (var item in ready)
        {
            if (item.Kind == ItemKind.Prop)
            {
                // The model of a weapon, shield or instrument; the item itself is written with the gear.
                BuildPropVisual(project, item, Out, projectDir, visualRoot, materialRoot, textureRoot, result.Warnings);
                continue;
            }
            if (item.Kind == ItemKind.Body)
            {
                // A race's own body: mesh, materials and a body visual; WriteRaces wires it to the race.
                var (prefix, fit) = item.Fits.OrderByDescending(x => x.Value.ReceivedAt).First();
                var bodyGr2 = _bridge.FitGr2(project, item, prefix);
                var bodyName = $"{item.StatName}_{prefix}";
                var bodyRel = $"Generated/Public/{f}/Assets/{item.StatName}/{bodyName}.GR2";
                var bodyMaterials = BuildMaterials(item, fit, bodyName, bodyGr2, f, projectDir, Out, materialRoot, textureRoot, result.Warnings);
                // Meshes named "hair…" become the race's own hairstyle (so helmets can hide it); everything
                // else, the head included, is the body.
                var hasHair = fit.MeshNames.Any(IsHairMesh);
                var hasBody = fit.MeshNames.Any(n => !IsHairMesh(n) && !IsPrivateMesh(n));
                // Meshes named "private…" are never part of the body: they are the race's private parts when
                // the race allows them, and are left out when it does not.
                var hasPrivate = fit.MeshNames.Any(IsPrivateMesh);
                var bodyRace = project.Races.FirstOrDefault(r => r.Id == item.RaceId);
                // With eye bones, the "head…" meshes were also converted onto the game's face rig; that
                // copy becomes the race's head and the body file leaves them out.
                var workDir = _bridge.WorkDir(project, item, prefix);
                var headPart = BlenderBridge.HeadPartPath(workDir);
                var headSkeleton = BlenderBridge.HeadSkeletonPath(workDir);
                var ownHead = File.Exists(headPart) && File.Exists(headSkeleton) && fit.MeshNames.Any(n => !IsHairMesh(n) && !BlenderBridge.IsHeadMesh(n));
                bool InBody(string n) => !IsHairMesh(n) && !IsPrivateMesh(n) && !(ownHead && BlenderBridge.IsHeadMesh(n));
                if (!hasBody)
                {
                    result.Warnings.Add($"“{item.DisplayName}”: every mesh is named “hair…”, so there is no body. Rename the body and head meshes.");
                    continue;
                }
                // The game draws every mesh of the file a visual names, so the hair gets a file of its own.
                var bodyFile = Out(bodyRel.Split('/'));
                string? ownHair = null;
                string? ownPrivate = null;
                if (hasPrivate && bodyRace?.AllowPrivateParts == true)
                {
                    var privateRel = $"Generated/Public/{f}/Assets/{item.StatName}/{bodyName}_Private.GR2";
                    var privateFile = Out(privateRel.Split('/'));
                    // Painted with physics groups, it ships the copy made on the game's private-part skeleton and
                    // names that skeleton, whose spring bones the game swings; otherwise it follows the hips.
                    var swingId = _bridge.PrivateRigOf(workDir);
                    var swingVisual = swingId != null ? _game.BankNode(swingId) : null;
                    if (swingVisual != null) CopyTo(BlenderBridge.PrivatePartPath(workDir), privateFile);
                    else ModelConverter.CopyMeshes(bodyGr2, privateFile, IsPrivateMesh);
                    // How much of the piece swings: the rest of each swinging weight goes back to the pelvis.
                    var swing = item.PrivateSwing;
                    if (swingVisual != null && swing?.Amount is int swingAmount && swingAmount < 100)
                    {
                        try
                        {
                            var rigInfo = fit.BodyKey != null ? _game.PrivateRig(fit.BodyKey, bodyRace.BaseRaceId) : null;
                            if (rigInfo != null) ModelConverter.MoveWeightShare(privateFile, rigInfo.SpringBones, "Root_M", swingAmount / 100f);
                        }
                        catch (Exception e)
                        {
                            result.Warnings.Add($"“{item.DisplayName}”: the amount of swing of the private part could not be set ({e.Message}); it swings as weighted in Blender.");
                        }
                    }
                    ownPrivate = StableGuid($"{item.Id}|OwnPrivate");
                    var privateVisual = BuildVisual(item, fit, privateFile, privateRel, bodyMaterials, (ownPrivate, "Private Parts", "", _ => true));
                    if (swingVisual != null)
                    {
                        foreach (var key in new[] { "SkeletonResource", "SkeletonSlot", "NeedsSkeletonRemap" })
                        {
                            if (swingVisual.Attributes.TryGetValue(key, out var attr))
                                privateVisual.Attributes[key] = new NodeAttribute(attr.Type) { Value = attr.Value };
                        }
                        // On a body with a skeleton of its own the piece has its own copy of the game's
                        // private-part skeleton (on the body's bones): shipped with the mod, with an entry
                        // that is the game's own (so the same bones swing) but names our file.
                        var ownRig = BlenderBridge.PrivateSkeletonPath(workDir);
                        var stockRig = _game.BankNode(swingVisual.Str("SkeletonResource"));
                        // Range, stiffness and settling live in the spring file the skeleton entry names: with
                        // settings of its own the mod ships a changed copy of the game's file and an entry for it.
                        string? ownSpringId = null;
                        if (stockRig != null && swing is { ChangesSpring: true })
                        {
                            try
                            {
                                var stockSpring = _game.BankNode(stockRig.Str("SpringResourceID")) ?? throw new InvalidOperationException("the game's spring entry was not found");
                                var stockFile = stockSpring.Str("SourceFile") ?? throw new InvalidOperationException("the game's spring entry names no file");
                                var changedSpring = GameData.PatchSpringFile(_game.Files.ReadAllBytes(stockFile),
                                    (swing.Range ?? 100) / 100f, (swing.Stiffness ?? 100) / 100f, (swing.Damping ?? 100) / 100f);
                                var springRel = $"Public/{f}/Assets/{item.StatName}/{bodyName}_Private_Spring.bin";
                                var springFile = Out(springRel.Split('/'));
                                Directory.CreateDirectory(Path.GetDirectoryName(springFile)!);
                                File.WriteAllBytes(springFile, changedSpring);
                                ownSpringId = StableGuid($"{item.Id}|OwnPrivateSpring");
                                var springNode = Clone(stockSpring);
                                SetText(springNode, "ID", ownSpringId);
                                SetText(springNode, "Name", $"{bodyName}_Private_Spring");
                                SetText(springNode, "SourceFile", springRel);
                                SetText(springNode, "Template", springRel[..^".bin".Length]);
                                springNode.Attributes.Remove("_OriginalFileVersion_");
                                // its object list is keyed by the entry's own id
                                foreach (var objectList in springNode.Kids("ObjectTemplates"))
                                    if (objectList.Attributes.TryGetValue("UUID", out var listKey))
                                        objectList.Attributes["UUID"] = new NodeAttribute(listKey.Type) { Value = listKey.Type == AttributeType.UUID ? NodeExtensions.ParseGuid(ownSpringId) : ownSpringId };
                                ownPhysics.Add(springNode);
                            }
                            catch (Exception e)
                            {
                                ownSpringId = null;
                                result.Warnings.Add($"“{item.DisplayName}”: the swing settings of the private part could not be written ({e.Message}); it swings as the game's own does.");
                            }
                        }
                        var hasOwnRig = File.Exists(ownRig);
                        if (stockRig != null && (hasOwnRig || ownSpringId != null))
                        {
                            var rigId = StableGuid($"{item.Id}|OwnPrivateSkeleton");
                            var rigNode = Clone(stockRig);
                            SetText(rigNode, "ID", rigId);
                            SetText(rigNode, "Name", $"{bodyName}_Private_Base");
                            if (hasOwnRig)
                            {
                                var rigRel = $"Generated/Public/{f}/Assets/{item.StatName}/{bodyName}_Private_Base.GR2";
                                CopyTo(ownRig, Out(rigRel.Split('/')));
                                var stockTemplate = stockRig.Str("Template") ?? "";
                                var dot = stockTemplate.IndexOf('.', stockTemplate.LastIndexOf('/') + 1);
                                SetText(rigNode, "SourceFile", rigRel);
                                SetText(rigNode, "Template", rigRel[..^".GR2".Length] + (dot >= 0 ? stockTemplate[dot..] : ".Dummy_Root.0"));
                            }
                            if (ownSpringId != null) SetText(rigNode, "SpringResourceID", ownSpringId);
                            rigNode.Attributes.Remove("_OriginalFileVersion_");
                            ownSkeletons.Add(rigNode);
                            SetText(privateVisual, "SkeletonResource", rigId);
                        }
                    }
                    else if (fit.MeshNames.Any(n => ModelConverter.IsPhysicsMesh(n) && IsPrivateMesh(n)))
                    {
                        // A swaying part (cloth) on the private part: the game runs cloth on body, cloak and head
                        // pieces only, so there it would simply not move.
                        result.Warnings.Add($"“{item.DisplayName}”: the private part has a swaying part, which the game does not move on that piece. Use “Private parts physics” at the bottom of the add-on's Physics tab instead (put its vertices in the Shaft, Tip and Scrotum groups) and Send again.");
                    }
                    // It carries the area mark, so clothing that hides the area hides it.
                    if (fit.BodyRegions) Set(privateVisual, "SupportsVertexColorMask", AttributeType.Bool, true);
                    Add(visualRoot, privateVisual);
                }
                else if (hasPrivate)
                {
                    result.Warnings.Add($"“{item.DisplayName}”: its private-part mesh was left out, because the race does not allow private parts (race details).");
                }
                if (hasHair || ownHead || hasPrivate)
                {
                    ModelConverter.CopyMeshes(bodyGr2, bodyFile, InBody);
                    var bodyVisual = BuildVisual(item, fit, bodyFile, bodyRel, bodyMaterials);
                    if (fit.BodyRegions && fit.BodyKey != null) WithMaskSlots(bodyVisual, BodyMaskSlots(fit.BodyKey), true);
                    Add(visualRoot, bodyVisual);
                }
                if (hasHair)
                {
                    var hairRel = $"Generated/Public/{f}/Assets/{item.StatName}/{bodyName}_Hair.GR2";
                    var hairFile = Out(hairRel.Split('/'));
                    ownHair = StableGuid($"{item.Id}|OwnHair");
                    // Hair weighted onto a stock physics rig ships that conversion and points at the
                    // stock hair skeleton (which carries the physics); otherwise it is plain, rigid hair.
                    var rigId = _bridge.HairRigOf(workDir);
                    var rigVisual = rigId != null ? _game.BankNode(rigId) : null;
                    if (rigVisual != null)
                    {
                        CopyTo(BlenderBridge.HairPartPath(workDir), hairFile);
                        var hairVisual = BuildVisual(item, fit, hairFile, hairRel, bodyMaterials, (ownHair, "Hair", "", _ => true));
                        foreach (var key in new[] { "SkeletonResource", "NeedsSkeletonRemap", "HairType" })
                        {
                            if (rigVisual.Attributes.TryGetValue(key, out var attr))
                                hairVisual.Attributes[key] = new NodeAttribute(attr.Type) { Value = attr.Value };
                        }
                        Add(visualRoot, hairVisual);
                    }
                    else
                    {
                        ModelConverter.CopyMeshes(bodyGr2, hairFile, IsHairMesh);
                        Add(visualRoot, BuildVisual(item, fit, hairFile, hairRel, bodyMaterials, (ownHair, "Hair", "", _ => true)));
                    }
                }
                if (!hasHair && !ownHead && !hasPrivate)
                {
                    CopyTo(bodyGr2, bodyFile);
                    var wholeVisual = BuildVisual(item, fit, bodyFile, bodyRel, bodyMaterials);
                    if (fit.BodyRegions && fit.BodyKey != null) WithMaskSlots(wholeVisual, BodyMaskSlots(fit.BodyKey), true);
                    Add(visualRoot, wholeVisual);
                }
                Node? headVisual = null;
                string? headSkeletonRel = null;
                if (ownHead)
                {
                    var headRel = $"Generated/Public/{f}/Assets/{item.StatName}/{bodyName}_Head.GR2";
                    var headFile = Out(headRel.Split('/'));
                    CopyTo(headPart, headFile);
                    headSkeletonRel = $"Generated/Public/{f}/Assets/{item.StatName}/{bodyName}_Head_Base.GR2";
                    CopyTo(headSkeleton, Out(headSkeletonRel.Split('/')));
                    headVisual = BuildVisual(item, fit, headFile, headRel, bodyMaterials, (StableGuid($"{item.Id}|OwnHead"), "Head", "", _ => true));
                }
                // A body that keeps its own proportions ships the skeleton that holds them.
                string? skeletonRel = null;
                var ownSkeleton = BlenderBridge.OwnSkeletonPath(_bridge.WorkDir(project, item, prefix));
                if (File.Exists(ownSkeleton))
                {
                    skeletonRel = $"Generated/Public/{f}/Assets/{item.StatName}/{bodyName}_Base.GR2";
                    CopyTo(ownSkeleton, Out(skeletonRel.Split('/')));
                }
                if (item.RaceId != null && fit.BodyKey != null)
                    raceBodies[item.RaceId] = new RaceBody(fit, ownHair, skeletonRel, headVisual, headSkeletonRel, ownPrivate,
                        ownHead ? _bridge.HeadRigOf(workDir) : null, UsesSkinGlow(bodyMaterials.Values));
                continue;
            }
            if (item.Kind == ItemKind.Hair)
            {
                foreach (var (prefix, fit) in item.Fits.OrderBy(x => x.Key))
                {
                    var hairGr2 = _bridge.FitGr2(project, item, prefix);
                    var hairName = $"{item.StatName}_{prefix}";
                    var hairRel = $"Generated/Public/{f}/Assets/{item.StatName}/{hairName}.GR2";
                    CopyTo(hairGr2, Out(hairRel.Split('/')));
                    var hairMaterials = BuildMaterials(item, fit, hairName, hairGr2, f, projectDir, Out, materialRoot, textureRoot, result.Warnings);
                    Add(visualRoot, BuildVisual(item, fit, hairGr2, hairRel, hairMaterials));
                }
                hairOptions.AddRange(BuildHairOptions(project, item, result.Warnings));
                loca.Add(new LocalizedText { Key = item.NameHandle, Version = 1, Text = item.DisplayName });
                continue;
            }
            var raceTarget = _bridge.RaceTarget(project, item);
            if (item.StockItem != null)
            {
                // An in-game item given a mesh for one of the mod's races: nothing new is added to the
                // game, the stock item's own template just gains a look for that race's equipment body.
                if (raceTarget == null || !item.Fits.TryGetValue(BlenderBridge.RaceFitKey(raceTarget.Value.Race), out var raceFit))
                {
                    result.Warnings.Add($"“{item.DisplayName}” is not fitted to its race yet and was left out.");
                    continue;
                }
                var raceKey = BlenderBridge.RaceFitKey(raceTarget.Value.Race);
                var stockGr2 = _bridge.FitGr2(project, item, raceKey);
                var stockName = $"{item.StatName}_{raceKey}";
                var stockRel = $"Generated/Public/{f}/Assets/{item.StatName}/{stockName}.GR2";
                CopyTo(stockGr2, Out(stockRel.Split('/')));
                var stockMaterials = BuildMaterials(item, raceFit, stockName, stockGr2, f, projectDir, Out, materialRoot, textureRoot, result.Warnings);
                // Meshes that kept their stock name keep the stock material, with everything the game does with it.
                foreach (var visualId in _game.StockItemVisuals(item.StockItem.TemplateId,
                             !string.IsNullOrEmpty(item.SeedBody) ? item.SeedBody : raceFit.BodyKey ?? ""))
                {
                    foreach (var obj in _game.BankNode(visualId)?.Kids("Objects") ?? Enumerable.Empty<Node>())
                    {
                        var parts = (obj.Str("ObjectID") ?? "").Split('.');
                        var material = obj.Str("MaterialID");
                        if (parts.Length >= 2 && !string.IsNullOrEmpty(material) && stockMaterials.ContainsKey(parts[1]))
                            stockMaterials[parts[1]] = material;
                    }
                }
                // The regions the game's own mesh of the item hides are hidden by the fitted one too.
                // (or the ones ticked for it on Item Details)
                var hides = _game.HiddenAreasOf(item, raceFit.BodyKey);
                Add(visualRoot, WithTags(WithMaskSlots(BuildVisual(item, raceFit, stockGr2, stockRel, stockMaterials), hides, false),
                    _game.VisualTagsOf(item, raceFit.BodyKey)));
                var overridden = BuildStockOverride(item, raceTarget.Value.Race, raceFit, result.Warnings);
                if (overridden != null)
                {
                    Add(templatesRoot, overridden);
                    fittedRaces.Add(raceTarget.Value.Race.Id);
                }
                continue;
            }
            var baseStat = PickBaseStat(item.Kind);
            // One mesh, material set and visual resource per fitted body shape.
            foreach (var (prefix, fit) in item.Fits.OrderBy(x => x.Key))
            {
                var gr2 = _bridge.FitGr2(project, item, prefix);
                // A model converted by an older version of the mod maker gets today's repairs before it is used.
                try
                {
                    if (ModelConverter.FixBoneBounds(gr2) is > 0 and var mended)
                        result.Warnings.Add($"“{item.DisplayName}”: {mended} bone bound(s) of its model were repaired (bones the mesh named without using them). This is the fault that could break a mesh up in some cutscenes.");
                }
                catch (Exception e) { Console.Error.WriteLine($"Could not check the bone bounds of {gr2}: {e.Message}"); }
                var name = $"{item.StatName}_{prefix}";
                var gr2Rel = $"Generated/Public/{f}/Assets/{item.StatName}/{name}.GR2";
                CopyTo(gr2, Out(gr2Rel.Split('/')));
                var materialIds = BuildMaterials(item, fit, name, gr2, f, projectDir, Out, materialRoot, textureRoot, result.Warnings);
                Add(visualRoot, WithTags(WithMaskSlots(BuildVisual(item, fit, gr2, gr2Rel, materialIds), _game.HiddenAreasOf(item, fit.BodyKey), false),
                    _game.VisualTagsOf(item, fit.BodyKey)));
            }
            // Fits made for the mod's own races count whichever body is selected for fitting right now.
            var itemRaces = _bridge.FittedRaces(project, item).Select(r => r.Race).ToList();
            var template = BuildTemplate(item, baseStat, result.Warnings, itemRaces);
            foreach (var r in itemRaces) fittedRaces.Add(r.Id);
            if (HasCustomIcon(project, item)) Set(template, "Icon", AttributeType.FixedString, CustomIconName(item));
            else if (item.IconMode == "stock" && !string.IsNullOrEmpty(item.StockIcon)) Set(template, "Icon", AttributeType.FixedString, item.StockIcon);
            else if (item.IconMode == "custom") result.Warnings.Add($"“{item.DisplayName}”: the custom icon image is missing, so the default icon was used.");
            Add(templatesRoot, template);

            armor.AppendLine($"new entry \"{item.StatName}\"");
            armor.AppendLine("type \"Armor\"");
            armor.AppendLine($"using \"{baseStat.Name}\"");
            armor.AppendLine($"data \"RootTemplate\" \"{item.RootTemplateId}\"");
            armor.AppendLine($"data \"Rarity\" \"{item.Rarity}\"");
            if (item.Price is > 0) armor.AppendLine($"data \"ValueOverride\" \"{item.Price}\"");
            armor.Append(PowerLines(item.Boosts, item.Passives, false));
            if (item.ArmorClass is { } ownAc && item.Kind == ItemKind.Armor) armor.AppendLine($"data \"ArmorClass\" \"{ownAc}\"");
            armor.AppendLine();

            loca.Add(new LocalizedText { Key = item.NameHandle, Version = 1, Text = item.DisplayName });
            loca.Add(new LocalizedText { Key = item.DescriptionHandle, Version = 1, Text = item.Description });
        }

        var conversion = ResourceConversionParameters.FromGameVersion(Game.BaldursGate3);
        // Hair is picked in character creation; everything else is an inventory item with stats and spawns.
        var wearables = ready.Where(i => i.Kind != ItemKind.Hair && i.Kind != ItemKind.Body && i.Kind != ItemKind.Prop && i.StockItem == null).ToList();
        var fittedStock = ready.Where(i => i.StockItem != null).ToList();
        var characterVisualRoot = AddRegion(visuals, "CharacterVisualBank");
        var skeletonRoot = AddRegion(visuals, "SkeletonBank");
        foreach (var node in ownSkeletons) Add(skeletonRoot, node);
        if (ownPhysics.Count > 0)
        {
            var physicsRoot = AddRegion(visuals, "PhysicsBank");
            foreach (var node in ownPhysics) Add(physicsRoot, node);
        }
        var classProgressions = WriteClasses(project, Out, loca, conversion, result.Warnings);
        WriteRaces(project, Out, loca, conversion, result.Warnings, hairOptions, raceBodies, templatesRoot, visualRoot, characterVisualRoot, skeletonRoot, fittedRaces, classProgressions);
        ApplyImportedRaces(project, buildDir, loca, result.Warnings);
        ApplyImportedStats(project, buildDir, result.Warnings);
        WriteGods(project, Out, loca, conversion);
        WriteVoices(project, Out, loca, conversion, result.Warnings);
        WriteTraitPassives(project, Out, loca, result.Warnings);
        var gearItems = WriteExtras(project, Out, loca, conversion, templatesRoot, armor, result.Warnings);
        gearItems.AddRange(WriteDyes(project, Out, loca, conversion, templatesRoot, result.Warnings));
        if (characterVisualRoot.Children.Count == 0) visuals.Regions.Remove("CharacterVisualBank");
        if (skeletonRoot.Children.Count == 0) visuals.Regions.Remove("SkeletonBank");
        WriteAnimationFixes(project, Out, visuals, result.Warnings);
        if (ready.Count > 0)
            ResourceUtils.SaveResource(visuals, Out("Public", f, "Content", "Assets", "Characters", $"[PAK]_{f}", "_merged.lsf"), conversion);
        if (templatesRoot.Children.Count > 0)
            ResourceUtils.SaveResource(templates, Out("Public", f, "RootTemplates", "_merged.lsf"), conversion);
        if (armor.Length > 0)
            WriteText(Out("Public", f, "Stats", "Generated", "Data", "Armor.txt"), armor.ToString());

        // Custom icons: images, the inventory atlas, and the texture resource the atlas description points at.
        var customIcons = wearables.Where(i => HasCustomIcon(project, i))
            .Select(i => (CustomIconName(i), _projects.IconPath(project, i))).ToList();
        // the mod maker's own helper spells (debug spawn, log mark, voices) carry signs of their own
        var helperIcons = new HashSet<string>();
        try
        {
            var drawn = Path.Combine(Path.GetTempPath(), "bg3modmaker_icons");
            foreach (var kind in new[] { "spawn", "mark", "voice", "voiceown" })
            {
                var png = Path.Combine(drawn, kind + ".png");
                Icons.DrawHelperIcon(kind, png);
                customIcons.Add((HelperIcon(project, kind), png));
                helperIcons.Add(HelperIcon(project, kind));
            }
        }
        catch (Exception e) { result.Warnings.Add($"The icons of the debug and voice spells could not be drawn ({e.Message}); they will show an empty icon."); }
        var atlas = Icons.WriteCustom(f, customIcons, Out, helperIcons);
        if (atlas != null)
        {
            var ui = NewResource("TextureBank", out var uiRoot);
            var tex = new Node { Name = "Resource" };
            Set(tex, "ID", AttributeType.FixedString, atlas.Value.Id);
            Set(tex, "Localized", AttributeType.Bool, false);
            Set(tex, "Name", AttributeType.LSString, atlas.Value.Name);
            Set(tex, "SRGB", AttributeType.Bool, true);
            Set(tex, "SourceFile", AttributeType.LSString, atlas.Value.SourceFile);
            Set(tex, "Streaming", AttributeType.Bool, true);
            Set(tex, "Template", AttributeType.FixedString, atlas.Value.Name);
            Set(tex, "Type", AttributeType.Int, 0);
            Add(uiRoot, tex);
            ResourceUtils.SaveResource(ui, Out("Public", f, "Content", "UI", "[PAK]_UI", "_merged.lsf"), conversion);
        }

        WriteSpawns(project, wearables.Concat(gearItems).ToList(), fittedStock, Out, loca, result.Warnings);

        // An adopted mod keeps its own meta file (its id is what saves and the game's mod list know it by).
        if (project.Adopted == null) WriteText(Out("Mods", f, "meta.lsx"), MetaLsx(project));
        var locaPath = Out("Localization", "English", $"{f}_ModMaker.loca");
        if (project.Adopted == null) locaPath = Out("Localization", "English", $"{f}.loca");
        if (project.Adopted == null || loca.Count > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(locaPath)!);
            LocaUtils.Save(new LocaResource { Entries = loca }, locaPath);
        }

        if (project.Adopted == null) WriteGuiMetadata(Path.Combine(buildDir, "Mods", f, "GUI"));

        if (adoptedFiles != null)
        {
            // A file of the mod that the mod maker wrote its own version of is no longer the author's.
            var replaced = adoptedFiles.Where(rel => !rel.EndsWith("Races.lsx", StringComparison.OrdinalIgnoreCase) &&
                                                     !rel.EndsWith("Progressions.lsx", StringComparison.OrdinalIgnoreCase) &&
                                                     !rel.Contains("/Stats/Generated/Data/", StringComparison.OrdinalIgnoreCase) &&
                                                     !rel.Contains("/Localization/", StringComparison.OrdinalIgnoreCase) &&
                                                     File.GetLastWriteTimeUtc(Path.Combine(buildDir, rel)) >= buildStarted).ToList();
            foreach (var rel in replaced)
                result.Warnings.Add($"“{rel}” of the original mod was replaced by a file the mod maker wrote for something added to this project. What the original file held is not in the built mod.");
        }

        try
        {
            var trimmed = 0;
            foreach (var gr2 in Directory.EnumerateFiles(buildDir, "*.gr2", SearchOption.AllDirectories).ToList())
                trimmed += ModelConverter.TrimShapeKeysForGame(gr2);
            if (trimmed > 0)
                result.Warnings.Add($"{trimmed} shape keys the game has nothing to drive with (the model's own ones) were left out of the built mod. They stay in the project and in the preview.");
        }
        catch (Exception e) { Console.Error.WriteLine($"The shape keys could not be trimmed: {e.Message}"); }

        try { WriteShapeScript(buildDir, f, result.Warnings); }
        catch (Exception e) { Console.Error.WriteLine($"The blink script could not be written: {e.Message}"); }
        // With the debug spawn spell comes the game log (after the other scripts, which it hooks into).
        if (_debugLog)
        {
            _debugLog = false;
            try
            {
                WriteDebugLog(buildDir, project);
                result.Warnings.Add("Debug spawn is on: the mod also keeps a debug log in game (Script Extender) and has a “Mark the Log” spell. Both go when Debug spawn is turned off.");
            }
            catch (Exception e) { Console.Error.WriteLine($"The debug log scripts could not be written: {e.Message}"); }
        }

        // Files the project carries as they are (the folder "extra files" beside project.json): each goes
        // into the mod at the same relative path, over anything written above. For things the mod maker
        // has no page for, such as a Script Extender script or a replaced game file.
        var extraDir = Path.Combine(projectDir, "extra files");
        if (Directory.Exists(extraDir))
        {
            var extras = Directory.EnumerateFiles(extraDir, "*", SearchOption.AllDirectories).ToList();
            foreach (var file in extras)
            {
                var target = Path.Combine(buildDir, Path.GetRelativePath(extraDir, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, true);
            }
            if (extras.Count > 0) result.Warnings.Add($"{extras.Count} file(s) from the project's “extra files” folder were added to the mod as they are.");
        }

        var pak = Path.Combine(projectDir, project.Adopted?.Pak ?? $"{f}.pak");
        var build = new PackageBuildData
        {
            Version = PackageVersion.V18,
            Compression = CompressionMethod.LZ4,
            // Fast: the pak comes out a little larger and is written several times quicker.
            CompressionLevel = LSCompressionLevel.Fast
        };
        using (Prof.Time("pack the pak")) new Packager().CreatePackage(pak, buildDir, build).Wait();

        result.PakPath = pak;
        result.Files = Directory.EnumerateFiles(buildDir, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(buildDir, p).Replace('\\', '/')).OrderBy(p => p).ToList();
        project.LastBuiltPak = pak;
        project.LastBuiltAt = DateTime.UtcNow;
        _projects.Save(project);
        prof_.Dispose();
        result.Timings = Prof.Report();
        return result;
    }

    // ------------------------------------------------------------------ stats base

    private StatEntry PickBaseStat(ItemKind kind)
    {
        var stats = _game.ArmorStats;
        var templates = _game.Templates;
        if (PreferredBaseStats.TryGetValue(kind, out var preferred))
        {
            foreach (var name in preferred)
                if (stats.Entries.TryGetValue(name, out var e) && HasTemplate(e)) return e;
        }

        // Otherwise the plainest stock item for the slot: no special properties, a usable template.
        var slot = GameData.SlotFor(kind);
        var candidate = stats.Ordered.FirstOrDefault(e =>
            !e.Name.StartsWith('_') && stats.Resolve(e, "Slot") == slot && HasTemplate(e) &&
            string.IsNullOrEmpty(stats.Resolve(e, "Boosts")) && string.IsNullOrEmpty(stats.Resolve(e, "PassivesOnEquip")) &&
            (stats.Resolve(e, "Rarity") ?? "Common") == "Common");
        return candidate ?? throw new UserError($"No stock {kind} item was found in the game data to base the new item on.");

        bool HasTemplate(StatEntry e)
        {
            var id = stats.Resolve(e, "RootTemplate");
            return id != null && templates.ContainsKey(id);
        }
    }

    // ------------------------------------------------------------------ root template

    /// <summary>
    /// A copy of a stock item's own template (same id, so it replaces it) whose looks also name the
    /// mesh fitted for one of the mod's races.
    /// </summary>
    private Node? BuildStockOverride(ModItem item, ModRace race, MeshState fit, List<string> warnings)
    {
        if (!_game.Templates.TryGetValue(item.StockItem!.TemplateId, out var stock))
        {
            warnings.Add($"“{item.DisplayName}”: the in-game item is no longer in the game data and was left out.");
            return null;
        }
        var template = Clone(stock);
        template.Attributes.Remove("_OriginalFileVersion_");
        var visuals = template.Kids("Equipment").SelectMany(e => e.Kids("Visuals")).FirstOrDefault();
        if (visuals == null)
        {
            warnings.Add($"“{item.DisplayName}”: this in-game item takes its look from another item, so a mesh cannot be added to it here. It was left out.");
            return null;
        }
        if (visuals.Children.TryGetValue("Object", out var entries))
            entries.RemoveAll(o => string.Equals(o.Str("MapKey"), race.EquipmentRaceId, StringComparison.OrdinalIgnoreCase));
        var entry = new Node { Name = "Object" };
        Set(entry, "MapKey", AttributeType.UUID, NodeExtensions.ParseGuid(race.EquipmentRaceId));
        var value = new Node { Name = "MapValue" };
        Set(value, "Object", AttributeType.FixedString, fit.VisualResourceId);
        Add(entry, value);
        Add(visuals, entry);
        return template;
    }

    private Node BuildTemplate(ModItem item, StatEntry baseStat, List<string> warnings, List<ModRace>? forRaces = null)
    {
        var baseId = _game.ArmorStats.Resolve(baseStat, "RootTemplate")!;
        var template = Clone(_game.Templates[baseId]);

        Set(template, "MapKey", AttributeType.FixedString, item.RootTemplateId);
        Set(template, "Name", AttributeType.LSString, item.StatName);
        Set(template, "Stats", AttributeType.FixedString, item.StatName);
        Set(template, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = item.NameHandle, Version = 1 });
        Set(template, "Description", AttributeType.TranslatedString, new TranslatedString { Handle = item.DescriptionHandle, Version = 1 });
        template.Attributes.Remove("_OriginalFileVersion_");

        var equipment = template.Kids("Equipment").FirstOrDefault();
        if (equipment == null)
        {
            equipment = new Node { Name = "Equipment" };
            Add(template, equipment);
        }

        // Our mesh replaces every stock visual; nothing of the cloned item's look should remain.
        equipment.Children.Remove("Visuals");
        equipment.Children.Remove("ParentRace");
        equipment.Children.Remove("VisualSet");
        Add(equipment, new Node { Name = "ParentRace" });

        var visualsNode = new Node { Name = "Visuals" };
        var known = _game.AllBodies().ToDictionary(b => b.Key, StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var key in item.Bodies.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!known.ContainsKey(key))
            {
                warnings.Add($"“{item.DisplayName}”: a selected body no longer exists in the game data and was skipped.");
                continue;
            }
            var obj = new Node { Name = "Object" };
            Set(obj, "MapKey", AttributeType.UUID, NodeExtensions.ParseGuid(key));
            var value = new Node { Name = "MapValue" };
            // Each body wears the mesh fitted to its own shape, or the nearest fallback.
            var resolved = _bridge.ResolveFit(item, key);
            if (resolved == null) continue;
            Set(value, "Object", AttributeType.FixedString, item.Fits[resolved].VisualResourceId);
            Add(obj, value);
            Add(visualsNode, obj);
            added++;
        }
        foreach (var forRace in forRaces ?? new List<ModRace>())
        {
            if (!item.Fits.TryGetValue(BlenderBridge.RaceFitKey(forRace), out var raceFit)) continue;
            var obj = new Node { Name = "Object" };
            Set(obj, "MapKey", AttributeType.UUID, NodeExtensions.ParseGuid(forRace.EquipmentRaceId));
            var value = new Node { Name = "MapValue" };
            Set(value, "Object", AttributeType.FixedString, raceFit.VisualResourceId);
            Add(obj, value);
            Add(visualsNode, obj);
            added++;
        }
        if (added == 0) throw new UserError($"“{item.DisplayName}” has no body selected. Pick at least one in step 4.");
        Add(equipment, visualsNode);
        return template;
    }

    // ------------------------------------------------------------------ visual bank

    /// <summary>A race body arrives as one file; meshes named "hair…" are the race's own hairstyle, the rest its body.</summary>
    /// <summary>Meshes named "private…" (privatepart) are the race's private parts: a piece of their own in the game's slot for them.</summary>
    /// <summary>
    /// A mesh's name for deciding which part of a body it belongs to: a physics mesh ("Physics_Hair")
    /// goes wherever the mesh it moves goes, because the game pairs the two inside one file.
    /// </summary>
    public static string PartName(string meshName)
    {
        var name = meshName.TrimStart('_', ' ');
        return name.StartsWith("physics_", StringComparison.OrdinalIgnoreCase) ? name["physics_".Length..].TrimStart('_', ' ') : name;
    }

    public static bool IsPrivateMesh(string meshName) => PartName(meshName).StartsWith("private", StringComparison.OrdinalIgnoreCase);

    public static bool IsHairMesh(string meshName) => PartName(meshName).StartsWith("hair", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Say which body regions a visual is about: for a body, the regions that can be hidden on it (it
    /// must carry the marks, hence the flag); for a garment, the regions it hides.
    /// </summary>
    private static Node WithMaskSlots(Node visual, IEnumerable<string> slots, bool carriesMarks)
    {
        var list = slots.Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        // A body carries the marks whether or not its stock visual lists regions of its own (the human
        // bodies list none): without this flag the game does not cut it under clothing.
        if (carriesMarks) Set(visual, "SupportsVertexColorMask", AttributeType.Bool, true);
        if (list.Count == 0) return visual;
        foreach (var slot in list)
        {
            var node = new Node { Name = "VertexColorMaskSlots" };
            Set(node, "Object", AttributeType.FixedString, slot);
            Add(visual, node);
        }
        return visual;
    }

    /// <summary>
    /// Tags on a mesh that tell the game how it sits with the rest of the character: "Hide Ears",
    /// "Hide Beard", and "Never Hide Hair", which keeps the hair visible under headwear.
    /// </summary>
    private static Node WithTags(Node visual, IEnumerable<string> tags)
    {
        var holder = visual.Kids("Base").FirstOrDefault();
        if (holder == null) return visual;
        var have = holder.Kids("Tags").Select(t => t.Str("Object") ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags.Where(t => !string.IsNullOrEmpty(t) && have.Add(t)))
        {
            var node = new Node { Name = "Tags" };
            Set(node, "Object", AttributeType.FixedString, tag);
            Add(holder, node);
        }
        return visual;
    }

    /// <summary>The regions a stock body can have hidden, as its own visual lists them.</summary>
    private List<string> BodyMaskSlots(string bodyKey)
    {
        try
        {
            var visual = _game.BankNode(_game.BodyVisualId(bodyKey));
            return visual?.Kids("VertexColorMaskSlots").Select(n => n.Str("Object") ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
        }
        catch (UserError) { return new List<string>(); }
    }

    /// <param name="part">For a visual made of only some meshes of the file: its id, slot, name suffix and which meshes.</param>
    private Node BuildVisual(ModItem item, MeshState fit, string gr2Path, string gr2Rel, Dictionary<string, string> materialIds,
        (string Id, string Slot, string Suffix, Func<string, bool> Include)? part = null)
    {
        using var prof_ = Prof.Time("BuildVisual");
        // Soft shading asked for on a material is given to the meshes that wear it, in the built file only.
        try
        {
            float Soft(string meshName)
            {
                var material = fit.Materials.FirstOrDefault(m => m.Mesh == meshName)?.Name;
                return material != null && item.MaterialOptions != null && item.MaterialOptions.TryGetValue(material, out var mo) ? mo.SoftShading : 0f;
            }
            ModelConverter.SoftenNormals(gr2Path, Soft);
        }
        catch (Exception e) { Console.Error.WriteLine($"Soft shading could not be applied to {gr2Path}: {e.Message}"); }

        // Full-colour flat look: every mesh that wears such a material gets two copies in the file, for the
        // green and the blue glow (after the soft shading, so the copies are shaded the same).
        try
        {
            Dictionary<string, string[]> layered;
            lock (_glowLayers)
                layered = materialIds.Where(m => _glowLayers.ContainsKey(m.Value) && (part == null || part.Value.Include(m.Key)))
                    .ToDictionary(m => m.Key, m => _glowLayers[m.Value]);
            if (layered.Count > 0)
            {
                var twins = ModelConverter.CloneMeshes(gr2Path, name => layered.ContainsKey(name) ? GlowLayerSuffixes.Select(s => name + s).ToList() : null);
                materialIds = new Dictionary<string, string>(materialIds);
                foreach (var (mesh, names) in twins)
                    for (var i = 0; i < names.Count && i < layered[mesh].Length; i++) materialIds[names[i]] = layered[mesh][i];
            }
        }
        catch (Exception e) { Console.Error.WriteLine($"The full-colour flat copies could not be added to {gr2Path}: {e.Message}"); }

        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var meshes = root.Meshes ?? new();
        var modelName = root.Models?.FirstOrDefault()?.Name;
        if (string.IsNullOrEmpty(modelName)) modelName = "Dummy_Root";

        var min = new[] { float.MaxValue, float.MaxValue, float.MaxValue };
        var max = new[] { float.MinValue, float.MinValue, float.MinValue };
        foreach (var mesh in meshes)
        {
            foreach (var v in mesh.PrimaryVertexData.Vertices)
            {
                var p = v.Position;
                min[0] = Math.Min(min[0], p.X); min[1] = Math.Min(min[1], p.Y); min[2] = Math.Min(min[2], p.Z);
                max[0] = Math.Max(max[0], p.X); max[1] = Math.Max(max[1], p.Y); max[2] = Math.Max(max[2], p.Z);
            }
        }

        var baseName = Path.GetFileNameWithoutExtension(gr2Rel);
        var noExt = gr2Rel[..^".GR2".Length];
        var res = new Node { Name = "Resource" };
        foreach (var empty in new[]
                 {
                     "AttachBone", "AttachmentSkeletonResource", "BlueprintInstanceResourceID", "ClothColliderResourceID",
                     "HairPresetResourceId", "RemapperSlotId", "ScalpMaterialId", "SkeletonResource", "SkeletonSlot", "SoftbodyResourceID"
                 })
            Set(res, empty, AttributeType.FixedString, "");
        Set(res, "BoundsMax", AttributeType.Vec3, max);
        Set(res, "BoundsMin", AttributeType.Vec3, min);
        Set(res, "HairType", AttributeType.Byte, (byte)0);
        Set(res, "ID", AttributeType.FixedString, part?.Id ?? fit.VisualResourceId);
        Set(res, "MaterialType", AttributeType.Byte, (byte)13);
        Set(res, "Name", AttributeType.LSString, baseName + (part?.Suffix ?? ""));
        Set(res, "NeedsSkeletonRemap", AttributeType.Bool, false);
        Set(res, "Slot", AttributeType.FixedString, part?.Slot ?? VisualSlot(item.Kind));
        Set(res, "SourceFile", AttributeType.LSString, gr2Rel);
        Set(res, "SupportsVertexColorMask", AttributeType.Bool, false);
        Set(res, "Template", AttributeType.FixedString, $"{noExt}.{modelName}.0");

        var waterfall = new Node { Name = "AnimationWaterfall" };
        Set(waterfall, "Object", AttributeType.FixedString, "");
        Add(res, waterfall);
        var baseNode = new Node { Name = "Base" };
        if (item.Kind == ItemKind.Hair || part?.Slot == "Hair")
        {
            // Stock hair carries this tag; helmets use it to know what to hide.
            var tags = new Node { Name = "Tags" };
            Set(tags, "Object", AttributeType.FixedString, "Hair");
            Add(baseNode, tags);
        }
        Add(res, baseNode);

        // Cloth physics: the settings of each physics mesh, and for each drawn mesh that follows one,
        // which physics points every vertex follows. Copied in shape from one of the game's own clothes.
        string ObjectId(string meshName) => $"{baseName}.{meshName}.{meshes.FindIndex(m => m.Name == meshName)}";
        var mapping = new Node { Name = "ClothProxyMapping" };
        // (a part of a body - its hair, say - has a file of its own, so the pairs inside it are its own)
        var links = ModelConverter.ClothLinks(gr2Path);
        if (links.Count > 0 && _game.ClothTemplate() is { } kit)
        {
            var stockValue = kit.Entry.Kids("MapValue").First();
            var stockLeaf = stockValue.Kids("Object").First();
            foreach (var group in links.GroupBy(l => l.Physics))
            {
                var settings = Clone(kit.Params);
                settings.Attributes.Remove("_OriginalFileVersion_");
                SetText(settings, "UUID", ObjectId(group.Key));
                // how this physics mesh moves, where the user set it
                if (item.Physics != null && item.Physics.TryGetValue(group.Key, out var how))
                {
                    void Number(string key, float? value)
                    {
                        if (value is not float v || !settings.Attributes.TryGetValue(key, out var attr)) return;
                        settings.Attributes[key] = new NodeAttribute(attr.Type)
                            { Value = NodeAttribute.ParseFromString(v.ToString(System.Globalization.CultureInfo.InvariantCulture), attr.Type, true) };
                    }
                    Number("AnimDriveSpringForce", how.PullBack);
                    Number("AnimDriveDampingForce", how.Settle);
                    Number("StiffnessMultiplier", how.Stiffness is int pct ? pct / 100f : null);
                    Number("LinearStiffness", how.Stiffness is int lin ? Math.Min(1f, lin / 100f) : null);
                    Number("BendingStiffness", how.Bend is int bend ? Math.Min(1f, bend / 100f) : null);
                    Number("StretchLimit", how.Stretch is float stretch ? Math.Clamp(stretch, 1f, 2f) : null);
                    if (how.Wind is bool wind && settings.Attributes.TryGetValue("AtmosphericWindEnabled", out var windAttr))
                        settings.Attributes["AtmosphericWindEnabled"] = new NodeAttribute(windAttr.Type) { Value = wind };
                }
                Add(res, settings);

                var entry = Shallow(kit.Entry);
                SetText(entry, "MapKey", ObjectId(group.Key));
                var value = Shallow(stockValue);
                foreach (var link in group)
                {
                    var leaf = Shallow(stockLeaf);
                    SetText(leaf, "Name", ObjectId(link.Visible));
                    leaf.Attributes["ClosestVertices"] = new NodeAttribute(stockLeaf.Attributes["ClosestVertices"].Type) { Value = link.Closest };
                    var countType = stockLeaf.Attributes["NbClosestVertices"].Type;
                    leaf.Attributes["NbClosestVertices"] = new NodeAttribute(countType)
                        { Value = NodeAttribute.ParseFromString(link.Count.ToString(), countType, true) };
                    Add(value, leaf);
                }
                Add(entry, value);
                Add(mapping, entry);
            }
        }
        Add(res, mapping);
        for (var i = 0; i < meshes.Count; i++)
        {
            if (part != null && !part.Value.Include(meshes[i].Name)) continue;
            var obj = new Node { Name = "Objects" };
            Set(obj, "LOD", AttributeType.Byte, (byte)0);
            Set(obj, "MaterialID", AttributeType.FixedString, ModelConverter.IsPhysicsMesh(meshes[i].Name)
                ? PhysicsMeshMaterial
                : materialIds.GetValueOrDefault(meshes[i].Name, FallbackMaterial));
            Set(obj, "ObjectID", AttributeType.FixedString, $"{baseName}.{meshes[i].Name}.{i}");
            Add(res, obj);
        }
        return res;
    }

    // ------------------------------------------------------------------ materials & textures

    private static string Normalize(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// One game material per distinct Blender material: three DDS maps converted from the exported images,
    /// TextureBank entries for them, and a MaterialBank entry cloned from a stock material so every
    /// shader parameter is present. Returns mesh name -> material id.
    /// </summary>
    private Dictionary<string, string> BuildMaterials(ModItem item, MeshState fit, string baseName, string gr2Path, string folder,
        string projectDir, Func<string[], string> outPath, Node materialRoot, Node textureRoot, List<string> warnings)
    {
        using var prof_ = Prof.Time("BuildMaterials");
        var meshNames = ModelConverter.MeshNames(gr2Path);
        var infos = fit.Materials;
        var result = new Dictionary<string, string>();
        var byKey = new Dictionary<string, string>();
        var assetDir = $"Generated/Public/{folder}/Assets/{item.StatName}";

        string AddTexture(string name, bool srgb, Func<string, (int W, int H)> write)
        {
            var rel = $"{assetDir}/{name}.DDS";
            var (w, h) = write(outPath(rel.Split('/')));
            // (ids are the same in every build of the same mod, so two builds can be compared file by file)
            var id = StableGuid($"{folder}|texture|{rel}");
            var tex = new Node { Name = "Resource" };
            Set(tex, "Depth", AttributeType.Int, 1);
            Set(tex, "Height", AttributeType.Int, h);
            Set(tex, "ID", AttributeType.FixedString, id);
            Set(tex, "Name", AttributeType.LSString, name);
            Set(tex, "SRGB", AttributeType.Bool, srgb);
            Set(tex, "SourceFile", AttributeType.LSString, rel);
            Set(tex, "Streaming", AttributeType.Bool, true);
            Set(tex, "Template", AttributeType.FixedString, name);
            Set(tex, "Type", AttributeType.Int, 1);
            Set(tex, "Width", AttributeType.Int, w);
            Add(textureRoot, tex);
            return id;
        }


        var templates = _game.MaterialTemplates;
        foreach (var meshName in meshNames)
        {
            if (ModelConverter.IsPhysicsMesh(meshName)) continue; // never drawn, so it needs no material
            var info = infos.FirstOrDefault(m => m.Mesh == meshName)
                       ?? infos.FirstOrDefault(m => Normalize(m.Mesh) == Normalize(meshName))
                       ?? (infos.Count == 1 ? infos[0] : new MeshMaterial { Mesh = meshName, Name = meshName });
            var o = item.MaterialOptions.GetValueOrDefault(info.Name) ?? MaterialOptions.DefaultsFor(info);
            var key = System.Text.Json.JsonSerializer.Serialize(new
            {
                info, o,
                cut = IsMarkedSkin(item, fit, meshName)
            });
            if (byKey.TryGetValue(key, out var existing))
            {
                result[meshName] = existing;
                continue;
            }

            // Shader: each feature needs a stock material on that shader to clone. Glow and two-sided
            // live on different shaders, so glow wins when both are asked for.
            var shader = "CHAR_BASE_AlphaTest";
            // Skin that carries region marks goes on the shader that cuts the regions clothing covers.
            var cut = IsMarkedSkin(item, fit, meshName) && templates.ContainsKey("CHAR_BASE_VertCut");
            if (cut && !o.Glow && !o.DoubleSided && !o.IsFlat) shader = "CHAR_BASE_VertCut";
            // Flat skin with region marks: the one stock shader that both glows and cuts (SkinGlow.cs).
            var skinGlow = cut && o.IsFlat && !o.DoubleSided && templates.ContainsKey(GameData.SkinGlowShader);
            if (skinGlow)
            {
                shader = GameData.SkinGlowShader;
                if (o.Transparency == "cutout") warnings.Add($"“{item.DisplayName}” / {info.Name}: flat skin that hides under clothing has no cutout transparency; the material is opaque.");
            }
            else if (o.IsFlat)
            {
                // The flat look is the material's own colour shown through the glow shader.
                if (templates.ContainsKey("CHAR_BASE_GM")) shader = "CHAR_BASE_GM";
                else warnings.Add($"“{item.DisplayName}” / {info.Name}: no glow material was found in the game data, so the flat look was left off.");
                if (shader == "CHAR_BASE_GM")
                {
                    if (cut) warnings.Add($"“{item.DisplayName}” / {info.Name}: the flat look cannot hide body areas, so this skin is not cut under clothing.");
                    if (o.DoubleSided) warnings.Add($"“{item.DisplayName}” / {info.Name}: the flat look and two-sided cannot be combined; it is one-sided.");
                    if (o.Transparency == "cutout") warnings.Add($"“{item.DisplayName}” / {info.Name}: the flat look has no cutout transparency; the material is opaque.");
                }
            }
            else if (o.Glow)
            {
                if (templates.ContainsKey("CHAR_BASE_GM")) shader = "CHAR_BASE_GM";
                else warnings.Add($"“{item.DisplayName}” / {info.Name}: no glow material was found in the game data, so glow was left off.");
                if (o.DoubleSided && shader == "CHAR_BASE_GM")
                    warnings.Add($"“{item.DisplayName}” / {info.Name}: glow and two-sided cannot be combined; glow was used.");
                if (o.Transparency == "cutout" && shader == "CHAR_BASE_GM")
                    warnings.Add($"“{item.DisplayName}” / {info.Name}: the glow shader has no cutout transparency; the material is opaque.");
            }
            else if (o.DoubleSided)
            {
                if (templates.ContainsKey("CHAR_BASE_AlphaTest_2S_Dither")) shader = "CHAR_BASE_AlphaTest_2S_Dither";
                else warnings.Add($"“{item.DisplayName}” / {info.Name}: no two-sided material was found in the game data, so it is one-sided.");
            }
            if (!templates.TryGetValue(shader, out var template))
                throw new UserError("The game data has no standard character material to base new materials on.");
            var glow = shader == "CHAR_BASE_GM" || skinGlow;

            var n = byKey.Count;
            var prefix = $"{baseName}_{n}";
            // A dye area: only wearable items take dyes, and the flat look shows its own colour whatever the dye.
            var dye = item.Kind is not (ItemKind.Body or ItemKind.Hair or ItemKind.Prop) && GameTextures.IsDyeArea(o.Dye) ? o.Dye : null;
            if (dye != null && o.IsFlat)
            {
                warnings.Add($"“{item.DisplayName}” / {info.Name}: the flat look keeps its own colour, so this material was left undyeable.");
                dye = null;
            }
            float[]? dyeColor = null;
            // The skin glow shader has no base colour or physical map: its lit colour is the pigment texture.
            var bm = skinGlow ? null
                : dye != null
                ? AddTexture(prefix + "_BM", true, p => GameTextures.WriteDyeBase(info, o, projectDir, p, out dyeColor))
                : AddTexture(prefix + "_BM", true, p => GameTextures.WriteBaseColor(info, o, projectDir, p));
            var msk = dye != null ? AddTexture(prefix + "_MSK", false, p => GameTextures.WriteDyeMask(dye, p)) : null;
            var nm = AddTexture(prefix + "_NM", false, p => GameTextures.WriteNormal(info, o, projectDir, p));
            var pm = skinGlow ? null : AddTexture(prefix + "_PM", false, p => GameTextures.WritePhysical(info, o, projectDir, p));
            var flat = glow && o.IsFlat;
            // The game's glow is one colour per material (glow map red x GlowColor), so the flat share is a
            // brightness map plus the material's average colour.
            float[]? glowColor = null;
            var glowGain = 1f;
            var litDimmed = 1f;
            var hmvy = skinGlow ? AddTexture(prefix + "_HMVY", false, p => GameTextures.WriteSkinPigment(info, o, projectDir, p, out litDimmed)) : null;
            var clea = skinGlow ? AddTexture(prefix + "_CLEA", false, p => GameTextures.WriteSkinSurface(info, o, projectDir, p)) : null;
            // Blue of the cancel mask switches the skin pore detail off; black keeps dirt, sheen and make-up maps out.
            var cancel = skinGlow ? AddTexture(prefix + "_Cancel", false, p => GameTextures.WriteSolid(0, 0, 255, 255, p)) : null;
            var none = skinGlow ? AddTexture(prefix + "_None", false, p => GameTextures.WriteSolid(0, 0, 0, 0, p)) : null;
            if (skinGlow && litDimmed < 0.98f)
                warnings.Add($"“{item.DisplayName}” / {info.Name}: the lit part of this skin is brighter than the game's skin shader can show, so it was dimmed to {litDimmed * 100f:0}%. A higher flat share avoids this.");
            var fullColour = flat && o.FlatFullColour;
            var flatShare = Math.Clamp(o.Flat, 0f, 1f);
            if (fullColour) glowColor = new[] { flatShare, 0f, 0f };
            var gm = !glow ? null
                : fullColour ? AddTexture(prefix + "_GM", true, p => GameTextures.WriteFlatGlowChannel(info, o, projectDir, p, 0))
                : flat ? AddTexture(prefix + "_GM", false, p => GameTextures.WriteFlatGlowMask(info, o, projectDir, p, out glowColor, out glowGain))
                : AddTexture(prefix + "_GM", true, p => GameTextures.WriteGlow(info, o, projectDir, p));

            var material = Clone(template);
            var materialId = StableGuid($"{folder}|material|{assetDir}/{prefix}_MAT");
            Set(material, "ID", AttributeType.FixedString, materialId);
            Set(material, "Name", AttributeType.LSString, prefix + "_MAT");
            material.Attributes.Remove("_OriginalFileVersion_");
            foreach (var tex in material.Kids("Texture2DParameters"))
            {
                var parameter = tex.Str("ParameterName");
                if (parameter == "MSKColor")
                {
                    // The stock material's dye mask belongs to some other garment. Left on, the game
                    // paints that garment's dye colours across this mesh. A dyeable material has its own.
                    if (msk != null) Set(tex, "ID", AttributeType.FixedString, msk);
                    Set(tex, "Enabled", AttributeType.Bool, msk != null);
                    continue;
                }
                var id = parameter switch
                {
                    "basecolor" => bm,
                    "normalmap" => nm,
                    "physicalmap" => pm,
                    "Glowmap" => gm,
                    "HMVY" => hmvy,
                    "CLEA" => clea,
                    "CancelMSK" => cancel,
                    "DirtMSK" or "SMSK" or "MakeUpAtlas" => none,
                    _ => null
                };
                if (id == null) continue;
                Set(tex, "ID", AttributeType.FixedString, id);
                Set(tex, "Enabled", AttributeType.Bool, true);
            }
            if (dye != null && dyeColor != null)
            {
                // The area's colour while no dye is on the item: the material's own.
                var found = false;
                foreach (var vector in material.Kids("Vector3Parameters").Where(v => v.Str("ParameterName") == dye))
                {
                    var type = vector.Attributes.TryGetValue("Value", out var old) ? old.Type : AttributeType.Vec3;
                    vector.Attributes["Value"] = new NodeAttribute(type) { Value = dyeColor.ToArray() };
                    vector.Attributes["BaseValue"] = new NodeAttribute(type) { Value = dyeColor.ToArray() };
                    Set(vector, "Enabled", AttributeType.Bool, true);
                    found = true;
                }
                if (!found) warnings.Add($"“{item.DisplayName}” / {info.Name}: the game material it is made from has no “{dye}” colour, so it may show the wrong colour until dyed.");
            }
            if (glow)
            {
                foreach (var scalar in material.Kids("ScalarParameters").Where(s => s.Str("ParameterName") == "GlowMultiplier"))
                {
                    var value = flat ? Math.Max(0f, o.FlatBrightness) * glowGain : Math.Max(0f, o.GlowStrength) * GameTextures.GlowPeak(info);
                    Set(scalar, "Value", AttributeType.Float, value);
                    Set(scalar, "BaseValue", AttributeType.Float, value);
                    Set(scalar, "Enabled", AttributeType.Bool, true);
                }
            }
            if (flat && glowColor != null && !SetColor(material, "Vector3Parameters", "ParameterName", "GlowColor", glowColor))
                warnings.Add($"“{item.DisplayName}” / {info.Name}: the game material it is made from has no glow colour, so the flat look may show the wrong colour.");
            if (skinGlow) ApplySkinPigment(material, materialId);
            Add(materialRoot, material);
            if (fullColour)
            {
                // The same material twice more, glowing the green and the blue part of the texture.
                var layers = new string[2];
                for (var c = 1; c <= 2; c++)
                {
                    var channel = c;
                    var map = AddTexture(prefix + (c == 1 ? "_GMG" : "_GMB"), true, p => GameTextures.WriteFlatGlowChannel(info, o, projectDir, p, channel));
                    var layer = Clone(material);
                    var layerId = StableGuid($"{folder}|material|{assetDir}/{prefix}_MAT_{c}");
                    Set(layer, "ID", AttributeType.FixedString, layerId);
                    Set(layer, "Name", AttributeType.LSString, prefix + (c == 1 ? "_MAT_G" : "_MAT_B"));
                    foreach (var tex in layer.Kids("Texture2DParameters").Where(t => t.Str("ParameterName") == "Glowmap"))
                        Set(tex, "ID", AttributeType.FixedString, map);
                    SetColor(layer, "Vector3Parameters", "ParameterName", "GlowColor", c == 1 ? new[] { 0f, flatShare, 0f } : new[] { 0f, 0f, flatShare });
                    Add(materialRoot, layer);
                    if (skinGlow) lock (_skinGlowMaterials) _skinGlowMaterials.Add(layerId);
                    layers[c - 1] = layerId;
                }
                lock (_glowLayers) _glowLayers[materialId] = layers;
            }
            byKey[key] = materialId;
            result[meshName] = materialId;
        }
        return result;
    }
    /// <summary>
    /// Skin that carries region marks: the body's own meshes, and the head meshes that wear the body skin's
    /// material (the neck piece). They share one shader, so no line shows where they meet.
    /// </summary>
    private static bool IsMarkedSkin(ModItem item, MeshState fit, string meshName) =>
        item.Kind == ItemKind.Body && fit.BodyRegions &&
        (BlenderBridge.IsBodySkinMesh(meshName) || fit.SkinSharedMeshes?.Contains(meshName, StringComparer.OrdinalIgnoreCase) == true);

    private static string VisualSlot(ItemKind kind) => kind switch
    {
        ItemKind.Helmet => "Headwear",
        ItemKind.Gloves => "Gloves",
        ItemKind.Boots => "Footwear",
        ItemKind.Cloak => "Cloak",
        ItemKind.Underwear => "Underwear",
        ItemKind.Hair => "Hair",
        ItemKind.Body => "NakedBody",
        _ => "Body"
    };

    // ------------------------------------------------------------------ spawns

    /// <summary>The icon name of one of the mod maker's helper spells (spawn, mark, voice, voiceown).</summary>
    public static string HelperIcon(ModProject p, string kind) => $"{p.Folder}_Helper_{kind}";

    private void WriteSpawns(ModProject project, List<ModItem> items, List<ModItem> fittedStock, Func<string[], string> outPath,
        List<LocalizedText> loca, List<string> warnings)
    {
        var f = project.Folder;
        var tt = new StringBuilder();

        void Table(string name, IEnumerable<ModItem> entries)
        {
            var list = entries.ToList();
            if (list.Count == 0) return;
            // CanMerge appends to the stock table instead of replacing it.
            tt.AppendLine($"new treasuretable \"{name}\"");
            tt.AppendLine("CanMerge 1");
            foreach (var item in list)
            {
                tt.AppendLine("new subtable \"1,1\"");
                tt.AppendLine($"object category \"I_{item.StatName}\",1,0,0,0,0,0,0,0");
            }
            tt.AppendLine();
        }

        Table("TUT_Chest_Potions", items.Where(i => i.Spawn.TutorialChest));
        foreach (var vendor in items.SelectMany(i => i.Spawn.Vendors).Distinct())
            Table(vendor, items.Where(i => i.Spawn.Vendors.Contains(vendor)));
        if (tt.Length > 0) WriteText(outPath(new[] { "Public", f, "Stats", "Generated", "TreasureTable.txt" }), tt.ToString());

        // In-game items fitted for a race already exist in the game; the debug spell can still hand them over.
        var debug = items.Where(i => i.Spawn.DebugSpell).Concat(fittedStock.Where(i => i.Spawn.DebugSpell)).ToList();
        if (debug.Count == 0) return;

        var spell = DebugSpellName(project);
        var nameHandle = Handles.New();
        var descHandle = Handles.New();
        loca.Add(new LocalizedText { Key = nameHandle, Version = 1, Text = $"Mod Maker: Spawn Test Items ({project.Name})" });
        loca.Add(new LocalizedText
        {
            Key = descHandle, Version = 1,
            Text = "Adds this mod's items to your inventory. Debug helper added by BG3 Mod Maker; turn off Debug spawn before publishing."
        });

        var functors = string.Join(";", debug.Select(i => $"SpawnInInventory({i.StockItem?.TemplateId ?? i.RootTemplateId},1,true,false)"));
        // Inherit from the stock Dash shout so the cast has the animation, cursor, effects and cost the
        // engine needs to actually play it; a bare entry is cancelled the moment it is prepared.
        var shout = new StringBuilder();
        shout.AppendLine($"new entry \"{spell}\"");
        shout.AppendLine("type \"SpellData\"");
        shout.AppendLine("data \"SpellType\" \"Shout\"");
        shout.AppendLine("using \"Shout_Dash\"");
        shout.AppendLine($"data \"SpellProperties\" \"{functors}\"");
        shout.AppendLine("data \"TargetConditions\" \"Self()\"");
        shout.AppendLine($"data \"Icon\" \"{HelperIcon(project, "spawn")}\"");
        shout.AppendLine($"data \"DisplayName\" \"{nameHandle};1\"");
        shout.AppendLine($"data \"Description\" \"{descHandle};1\"");
        shout.AppendLine("data \"TooltipStatusApply\" \"\"");
        shout.AppendLine("data \"AIFlags\" \"CanNotUse\"");
        shout.AppendLine("data \"UseCosts\" \"ActionPoint:1\"");
        shout.AppendLine("data \"SpellFlags\" \"IgnoreSilence\"");
        shout.AppendLine("data \"SpellActionType\" \"\"");
        shout.AppendLine("data \"SpellCategory\" \"\"");
        // A second debug spell: puts a mark in the game log the mod maker reads ("it looked wrong just now").
        var mark = DebugMarkSpellName(project);
        var markName = Handles.New();
        var markText = Handles.New();
        loca.Add(new LocalizedText { Key = markName, Version = 1, Text = "Mod Maker: Mark the Log" });
        loca.Add(new LocalizedText
        {
            Key = markText, Version = 1,
            Text = "Puts a mark in the debug log of the last five minutes (conversations, cutscene animations, spells), which the mod maker shows under Animations. Debug helper added by BG3 Mod Maker."
        });
        shout.AppendLine();
        shout.AppendLine($"new entry \"{mark}\"");
        shout.AppendLine("type \"SpellData\"");
        shout.AppendLine("data \"SpellType\" \"Shout\"");
        shout.AppendLine("using \"Shout_Dash\"");
        shout.AppendLine("data \"SpellProperties\" \"\"");
        shout.AppendLine("data \"TargetConditions\" \"Self()\"");
        shout.AppendLine($"data \"Icon\" \"{HelperIcon(project, "mark")}\"");
        shout.AppendLine($"data \"DisplayName\" \"{markName};1\"");
        shout.AppendLine($"data \"Description\" \"{markText};1\"");
        shout.AppendLine("data \"TooltipStatusApply\" \"\"");
        shout.AppendLine("data \"AIFlags\" \"CanNotUse\"");
        shout.AppendLine("data \"UseCosts\" \"\"");
        shout.AppendLine("data \"SpellFlags\" \"IgnoreSilence\"");
        shout.AppendLine("data \"SpellActionType\" \"\"");
        shout.AppendLine("data \"SpellCategory\" \"\"");
        WriteText(outPath(new[] { "Public", f, "Stats", "Generated", "Data", "Spell_Shout.txt" }), shout.ToString());
        _debugLog = true;

        // Every player character carries the hidden ShortResting passive, so adding the unlock to it
        // reaches existing saves without Script Extender. The stock entry is copied so nothing is lost.
        var stock = _game.FindStat("Passive.txt", "ShortResting");
        if (stock == null)
        {
            warnings.Add("The ShortResting passive was not found in the game data, so the debug spawn spell could not be granted.");
            return;
        }
        var passive = new StringBuilder();
        passive.AppendLine("new entry \"ShortResting\"");
        passive.AppendLine("type \"PassiveData\"");
        if (stock.Using != null) passive.AppendLine($"using \"{stock.Using}\"");
        var boosts = stock.Get("Boosts");
        foreach (var kv in stock.Data.Where(d => d.Key != "Boosts"))
            passive.AppendLine($"data \"{kv.Key}\" \"{kv.Value}\"");
        var unlock = $"UnlockSpell({spell})";
        var unlockMark = $"UnlockSpell({mark})";
        // The entry found may be this mod's own override from the copy installed in the game's Mods
        // folder, which already carries the unlock: adding it again on every build made the line grow
        // until it passed the game's 2,048-character limit for a name, and the game then crashed or
        // hung while loading (2026-11-18, 51 repeats). So: each boost once, the unlock once.
        var parts = (boosts ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(b => !string.Equals(b, unlock, StringComparison.OrdinalIgnoreCase) && !string.Equals(b, unlockMark, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Append(unlock).Append(unlockMark);
        passive.AppendLine($"data \"Boosts\" \"{string.Join(";", parts)}\"");
        WriteText(outPath(new[] { "Public", f, "Stats", "Generated", "Data", "Passive.txt" }), passive.ToString());
        warnings.Add("Debug spawn is on: the mod overrides the hidden ShortResting passive to grant the test spell. Turn Debug spawn off before publishing.");
    }

    // ------------------------------------------------------------------ races

    private static readonly Guid NoGuid = Guid.Empty;

    /// <summary>
    /// Each race is a copy of a stock race under a new id, name and description: its definition (colours,
    /// tags, shared visuals, racial traits), one character-creation preset per body, and its appearance
    /// options. The characters use the base race's templates, so they wear the same bodies and outfits.
    /// </summary>
    private void WriteRaces(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca,
        ResourceConversionParameters conversion, List<string> warnings, List<Node> hairOptions,
        Dictionary<string, RaceBody> raceBodies, Node templatesRoot, Node visualBank, Node characterVisualBank, Node skeletonBank,
        HashSet<string> fittedRaces, List<Node> classProgressions)
    {
        using var prof_ = Prof.Time("WriteRaces");
        var equipmentRaces = NewResource("EquipmentRaces", out var equipmentRoot, "root");
        if (project.Races.Count == 0 && hairOptions.Count == 0 && classProgressions.Count == 0) return;
        var f = project.Folder;
        var races = NewResource("Races", out var raceRoot, "root");
        var presets = NewResource("CharacterCreationPresets", out var presetRoot, "root");
        var visuals = NewResource("CharacterCreationAppearanceVisuals", out var visualRoot, "root");
        var progressions = NewResource("Progressions", out var progressionRoot, "root");
        // Classes and races share the one progressions file a mod has.
        foreach (var entry in classProgressions) Add(progressionRoot, entry);
        var written = 0;
        bool? ownSkinColor = null;

        foreach (var race in project.Races)
        {
            if (race.ImportedId != null) continue; // a race of an adopted mod is changed in the mod's own files
            var definition = _game.RaceDefinition(race.BaseRaceId);
            var basePresets = _game.RacePresets(race.BaseRaceId);
            if (definition == null || basePresets.Count == 0)
            {
                warnings.Add($"Race “{race.DisplayName}”: its base race ({race.BaseRaceName}) was not found in the game data, so it was left out.");
                continue;
            }
            var raceGuid = NodeExtensions.ParseGuid(race.Id);

            var node = Clone(definition);
            Set(node, "UUID", AttributeType.UUID, raceGuid);
            Set(node, "Name", AttributeType.FixedString, race.InternalName);
            Set(node, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = race.NameHandle, Version = 1 });
            Set(node, "Description", AttributeType.TranslatedString, new TranslatedString { Handle = race.DescriptionHandle, Version = 1 });
            if (race.Traits != null) WriteTraits(race, node, progressionRoot, warnings);
            // Flat skin that hides under clothing is written for one set of skin pigment values; a stock
            // skin colour would repaint it, so the race offers the mod's own skin colour only.
            if (raceBodies.TryGetValue(race.Id, out var skinBody) && skinBody.SkinGlow)
            {
                if (ownSkinColor ??= WriteOwnSkinColor(project, outPath, loca, conversion)) UseOwnSkinColor(node, project);
                else warnings.Add($"Race “{race.DisplayName}”: the game's skin colours could not be read, so the skin colour picked in character creation will discolour its flat skin.");
            }
            Add(raceRoot, node);

            // A portrait of its own is an image in the mod, named by the character template's icon.
            string? portraitIcon = null;
            var portraitPng = _projects.PortraitPath(project, race);
            if (race.PortraitVersion != 0 && File.Exists(portraitPng) && raceBodies.ContainsKey(race.Id))
            {
                portraitIcon = $"{StableGuid($"{race.Id}|Portrait")}-_(Icon_{race.InternalName})";
                try { Icons.WritePortraitDds(portraitPng, outPath(new[] { "Mods", f, "GUI", "Assets", "Portraits", portraitIcon + ".DDS" })); }
                catch (Exception e)
                {
                    warnings.Add($"Race “{race.DisplayName}”: its portrait image could not be written ({e.Message}), so the base race's icon is used.");
                    portraitIcon = null;
                }
            }
            if (raceBodies.TryGetValue(race.Id, out var ownBody) &&
                WriteOwnBody(race, ownBody, ownBody.Fit, ownBody.HairVisualId, ownBody.SkeletonRel, raceGuid, presetRoot, visualRoot, templatesRoot, visualBank, characterVisualBank, skeletonBank, warnings,
                    fittedRaces.Contains(race.Id) ? equipmentRoot : null, portraitIcon))
            {
                if (ownBody.HairVisualId != null)
                    loca.Add(new LocalizedText { Key = OwnHairHandle(race), Version = 1, Text = $"{race.DisplayName} hair" });
                if (ownBody.PrivateVisualId != null)
                    loca.Add(new LocalizedText { Key = OwnPrivateHandle(race), Version = 1, Text = race.DisplayName });
                loca.Add(new LocalizedText { Key = race.NameHandle, Version = 1, Text = race.DisplayName });
                loca.Add(new LocalizedText { Key = race.DescriptionHandle, Version = 1, Text = race.Description });
                written++;
                continue;
            }

            // One preset per body option. A base race with sub-races has one per sub-race and body; the
            // new race has no sub-races, so those collapse to one per body.
            var bodies = new HashSet<string>();
            foreach (var preset in basePresets)
            {
                if (!bodies.Add(preset.Str("BodyType") + "/" + preset.Str("BodyShape"))) continue;
                var copy = Clone(preset);
                Set(copy, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{race.Id}|preset|{preset.Str("UUID")}")));
                Set(copy, "RaceUUID", AttributeType.UUID, raceGuid);
                Set(copy, "SubRaceUUID", AttributeType.UUID, NodeExtensions.ParseGuid(NoGuid.ToString()));
                // A size of its own needs a character template of its own: the stock one with a scale.
                var stockTemplateId = preset.Str("RootTemplate");
                if (Math.Abs(race.Scale - 1f) > 0.001f && stockTemplateId != null && _game.CharacterTemplateNode(stockTemplateId) is { } stockTemplate)
                {
                    var sized = Clone(stockTemplate);
                    var sizedId = StableGuid($"{race.Id}|Template|{stockTemplateId}");
                    SetText(sized, "MapKey", sizedId);
                    SetText(sized, "Name", $"{race.InternalName}_Player_{preset.Str("BodyType")}_{preset.Str("BodyShape")}");
                    Set(sized, "Scale", AttributeType.Float, race.Scale);
                    sized.Attributes.Remove("_OriginalFileVersion_");
                    Add(templatesRoot, sized);
                    Set(copy, "RootTemplate", AttributeType.UUID, NodeExtensions.ParseGuid(sizedId));
                }
                Add(presetRoot, copy);
            }

            foreach (var visual in _game.RaceAppearanceVisuals(race.BaseRaceId))
            {
                var copy = Clone(visual);
                Set(copy, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{race.Id}|visual|{visual.Str("UUID")}")));
                Set(copy, "RaceUUID", AttributeType.UUID, raceGuid);
                Add(visualRoot, copy);
            }

            loca.Add(new LocalizedText { Key = race.NameHandle, Version = 1, Text = race.DisplayName });
            loca.Add(new LocalizedText { Key = race.DescriptionHandle, Version = 1, Text = race.Description });
            written++;
        }
        // Hairstyles made in this mod are extra appearance options, for stock races and new ones alike.
        foreach (var option in hairOptions) Add(visualRoot, option);

        if (progressionRoot.Children.Count > 0)
            ResourceUtils.SaveResource(progressions, outPath(new[] { "Public", f, "Progressions", "Progressions.lsx" }), conversion);
        if (equipmentRoot.Children.Count > 0)
        {
            // The game does not add a mod's equipment bodies to its own list: the file has to be the
            // whole stock list with the new ones appended, in the stock file's own (old) format.
            // A lone entry is ignored and the character keeps the base body's equipment.
            var stockPath = new[] { "Mods/SharedDev/EquipmentSettings/EquipmentRaces.lsx", "Mods/Shared/EquipmentSettings/EquipmentRaces.lsx" }
                .FirstOrDefault(_game.Files.Exists);
            var own = new StringBuilder();
            foreach (var node in equipmentRoot.Children.SelectMany(c => c.Value))
            {
                own.Append("            <node id=\"EquipmentRace\">\n");
                own.Append($"              <attribute id=\"Name\" value=\"{System.Security.SecurityElement.Escape(node.Str("Name"))}\" type=\"22\" />\n");
                own.Append($"              <attribute id=\"Guid\" value=\"{node.Str("Guid")}\" type=\"31\" />\n");
                own.Append($"              <attribute id=\"DefaultParent\" value=\"{node.Str("DefaultParent")}\" type=\"31\" />\n");
                own.Append("            </node>\n");
            }
            var target = outPath(new[] { "Mods", f, "EquipmentSettings", "EquipmentRaces.lsx" });
            var stock = stockPath != null ? Encoding.UTF8.GetString(_game.Files.ReadAllBytes(stockPath)).TrimStart('﻿') : null;
            var end = stock?.LastIndexOf("</children>", StringComparison.Ordinal) ?? -1;
            if (stock != null && end >= 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, stock[..end] + own + "          " + stock[end..], new UTF8Encoding(false));
            }
            else
            {
                warnings.Add("The game's list of equipment bodies could not be read, so items fitted for the mod's own races may show the base body's version in game.");
                ResourceUtils.SaveResource(equipmentRaces, target, conversion);
            }
        }
        if (written > 0)
        {
            ResourceUtils.SaveResource(races, outPath(new[] { "Public", f, "Races", "Races.lsx" }), conversion);
            ResourceUtils.SaveResource(presets, outPath(new[] { "Public", f, "CharacterCreationPresets", "CharacterCreationPresets.lsx" }), conversion);
        }
        if (written > 0 || hairOptions.Count > 0)
            ResourceUtils.SaveResource(visuals, outPath(new[] { "Public", f, "CharacterCreation", "CharacterCreationAppearanceVisuals.lsx" }), conversion);
    }

    /// <summary>Set an attribute to a text value, keeping the type the node already uses for it.</summary>
    /// <summary>
    /// The mod's own gods: an entry in the game's list of deities each, with the tag the game puts on
    /// a character who chose it, as every stock god has.
    /// </summary>
    /// <summary>
    /// The mod's own racial traits as passives, written the way the game writes its racial ones
    /// (Halfling_Brave, Tiefling_HellishResistance…): a name, a description, an icon, "Highlighted" so
    /// the trait shows on the character sheet and in character creation, and the effects as boosts.
    /// They go in a stats file of their own; the game reads every file in that folder.
    /// </summary>
    private static void WriteTraitPassives(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca, List<string> warnings)
    {
        if (project.Traits.Count == 0) return;
        var used = project.Races.Where(r => r.CustomTraits && r.Traits != null).SelectMany(r => r.Traits!.Passives)
            .Concat(project.Items.SelectMany(i => i.Passives)).Concat(project.Gear.SelectMany(g => g.Passives))
            .Concat(project.Feats.SelectMany(x => x.Passives))
            .Concat(project.Classes.SelectMany(c => c.Levels).SelectMany(l => l.Passives)).ToHashSet();
        var text = new StringBuilder();
        foreach (var trait in project.Traits)
        {
            if (trait.StatName.Length == 0 || trait.Imported != null) continue; // a trait of an adopted mod is already in its stats
            text.AppendLine($"new entry \"{trait.StatName}\"");
            text.AppendLine("type \"PassiveData\"");
            text.AppendLine($"data \"DisplayName\" \"{trait.NameHandle};1\"");
            text.AppendLine($"data \"Description\" \"{trait.DescriptionHandle};1\"");
            if (trait.Icon.Length > 0) text.AppendLine($"data \"Icon\" \"{trait.Icon}\"");
            text.AppendLine("data \"Properties\" \"Highlighted;ForceShowInCC\"");
            if (trait.Boosts.Length > 0) text.AppendLine($"data \"Boosts\" \"{trait.Boosts}\"");
            text.AppendLine();
            loca.Add(new LocalizedText { Key = trait.NameHandle, Version = 1, Text = trait.DisplayName });
            loca.Add(new LocalizedText { Key = trait.DescriptionHandle, Version = 1, Text = trait.Description });
            if (trait.Boosts.Length == 0) warnings.Add($"Trait “{trait.DisplayName}” has no effects: it will show on the character but do nothing.");
            if (!used.Contains(trait.StatName)) warnings.Add($"Trait “{trait.DisplayName}” is not given by anything yet (add it to a race, a class level, a feat or an item).");
        }
        if (text.Length > 0) // every trait may have come with an adopted mod, which has them in its own stats
            WriteText(outPath(new[] { "Public", project.Folder, "Stats", "Generated", "Data", "Passive_Traits.txt" }), text.ToString());
    }

    private static void WriteGods(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca,
        ResourceConversionParameters conversion)
    {
        if (project.Gods.Count == 0) return;
        var f = project.Folder;
        var gods = NewResource("Gods", out var root, "root");
        foreach (var god in project.Gods)
        {
            var internalName = f + "_" + new string(god.DisplayName.Where(char.IsLetterOrDigit).ToArray());
            var node = new Node { Name = "God" };
            Set(node, "Description", AttributeType.TranslatedString, new TranslatedString { Handle = god.DescriptionHandle, Version = 1 });
            Set(node, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = god.NameHandle, Version = 1 });
            Set(node, "Name", AttributeType.FixedString, internalName);
            Set(node, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(god.Id));
            var tagRef = new Node { Name = "Tags" };
            Set(tagRef, "Object", AttributeType.UUID, NodeExtensions.ParseGuid(god.TagId));
            Add(node, tagRef);
            Add(root, node);
            loca.Add(new LocalizedText { Key = god.NameHandle, Version = 1, Text = god.DisplayName });
            loca.Add(new LocalizedText { Key = god.DescriptionHandle, Version = 1, Text = god.Description });

            var tags = NewResource("Tags", out var tag);
            Set(tag, "Description", AttributeType.LSString, $"|Player or NPC chose {god.DisplayName}.|");
            Set(tag, "DisplayDescription", AttributeType.TranslatedString, new TranslatedString { Handle = "", Version = 0 });
            Set(tag, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = god.NameHandle, Version = 1 });
            Set(tag, "Icon", AttributeType.FixedString, "");
            Set(tag, "Name", AttributeType.FixedString, internalName.ToUpperInvariant());
            Set(tag, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(god.TagId));
            var categories = new Node { Name = "Categories" };
            foreach (var name in new[] { "Dialog", "Deity" })
            {
                var category = new Node { Name = "Category" };
                Set(category, "Name", AttributeType.LSString, name);
                Add(categories, category);
            }
            Add(tag, categories);
            ResourceUtils.SaveResource(tags, outPath(new[] { "Public", f, "Tags", god.TagId + ".lsf" }), conversion);
        }
        ResourceUtils.SaveResource(gods, outPath(new[] { "Public", f, "Gods", "Gods.lsx" }), conversion);
    }

    /// <summary>
    /// A race with traits of its own gets a progression table of its own: the base race's, level by
    /// level, with the first level's passives, boosts and choices replaced. Its excluded gods replace
    /// the base race's.
    /// </summary>
    private void WriteTraits(ModRace race, Node raceNode, Node progressionRoot, List<string> warnings)
    {
        var traits = race.Traits!;
        var baseTable = raceNode.Str("ProgressionTableUUID");
        var levels = baseTable == null ? new List<Node>() : _game.Progressions(baseTable);
        if (levels.Count == 0)
        {
            warnings.Add($"Race “{race.DisplayName}”: its base race has no level table in the game data, so its own traits were left out.");
        }
        else
        {
            var tableId = StableGuid($"{race.Id}|ProgressionTable");
            Set(raceNode, "ProgressionTableUUID", AttributeType.UUID, NodeExtensions.ParseGuid(tableId));
            foreach (var level in levels)
            {
                var copy = Clone(level);
                Set(copy, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{race.Id}|Progression|{level.Str("UUID")}")));
                Set(copy, "TableUUID", AttributeType.UUID, NodeExtensions.ParseGuid(tableId));
                Set(copy, "Name", AttributeType.LSString, race.InternalName);
                copy.Attributes.Remove("_OriginalFileVersion_");
                if (level.Str("Level") == "1")
                {
                    void Text(string id, string value)
                    {
                        if (value.Length > 0) Set(copy, id, AttributeType.LSString, value);
                        else copy.Attributes.Remove(id);
                    }
                    Text("PassivesAdded", string.Join(";", traits.Passives));
                    Text("Boosts", traits.Boosts);
                    Text("Selectors", traits.Selectors);
                }
                Add(progressionRoot, copy);
            }
        }
        raceNode.Children.Remove("ExcludedGods");
        foreach (var god in traits.ExcludedGods)
        {
            var excluded = new Node { Name = "ExcludedGods" };
            Set(excluded, "Object", AttributeType.UUID, NodeExtensions.ParseGuid(god));
            Add(raceNode, excluded);
        }
    }

    private static void SetText(Node node, string id, string value)
    {
        var type = node.Attributes.TryGetValue(id, out var existing) ? existing.Type : AttributeType.FixedString;
        Set(node, id, type, type == AttributeType.UUID ? NodeExtensions.ParseGuid(value) : value);
    }

    /// <summary>
    /// A race with a body of its own (converted from the user's avatar). The avatar is one mesh from
    /// head to toe on a stock skeleton, so the race gets:
    ///   * one character-creation body option, the one whose stock skeleton the avatar was converted onto;
    ///   * its own character template and character visual, whose body mesh is the avatar and which
    ///     carry no underwear or other stock body parts;
    ///   * a single head and a single hair option that keep the stock rig but draw nothing, because
    ///     the avatar brings its own head and hair.
    /// </summary>
    private static string OwnHairHandle(ModRace race) => "h" + StableGuid($"{race.Id}|OwnHairName").Replace('-', 'g');

    /// <summary>What a race body item contributed to the build, for wiring it to its race.</summary>
    private record RaceBody(MeshState Fit, string? HairVisualId, string? SkeletonRel, Node? HeadVisual, string? HeadSkeletonRel,
        string? PrivateVisualId = null, string? HeadRigId = null, bool SkinGlow = false);

    // The story tags the game puts on a character for the private part chosen in character creation.
    private const string PenisTag = "d27831df-2891-42e4-b615-ae555404918b";
    private const string VulvaTag = "a0738fdf-ca0c-446f-a11d-6211ecac3291";
    public static string OwnPrivateHandle(ModRace race) => "h" + StableGuid($"{race.Id}|PrivateName").Replace('-', 'g');

    private bool WriteOwnBody(ModRace race, RaceBody parts, MeshState body, string? ownHairId, string? skeletonRel, object raceGuid, Node presetRoot, Node appearanceRoot,
        Node templatesRoot, Node visualBank, Node characterVisualBank, Node skeletonBank, List<string> warnings, Node? equipmentRoot = null,
        string? portraitIcon = null)
    {
        var found = _game.PresetForBody(body.BodyKey!, race.BaseRaceId);
        var presetTemplateId = found?.Preset.Str("RootTemplate");
        var templateNode = presetTemplateId != null ? _game.CharacterTemplateNode(presetTemplateId) : null;
        var characterVisualId = presetTemplateId != null ? _game.CharacterTemplateValue(presetTemplateId, "CharacterVisualResourceID") : null;
        var characterVisual = _game.BankNode(characterVisualId);
        if (found == null || templateNode == null || characterVisual == null)
        {
            warnings.Add($"Race “{race.DisplayName}”: no stock character uses the {body.BodyLabel} body its own body was converted onto, so it was built with its base race's bodies instead.");
            return false;
        }
        var (preset, presetRaceId) = found.Value;
        var bodyType = preset.Str("BodyType") ?? "0";
        var bodyShape = preset.Str("BodyShape") ?? "0";
        var invisible = _game.InvisibleMaterialId;

        // Stock visuals with every mesh on the invisible material: the rig stays, nothing is drawn.
        string? Hidden(string? stockVisualId, string role)
        {
            var stock = _game.BankNode(stockVisualId);
            if (stock == null) return null;
            var copy = Clone(stock);
            var id = StableGuid($"{race.Id}|{role}");
            SetText(copy, "ID", id);
            SetText(copy, "Name", $"{race.InternalName}_{role}");
            if (copy.Attributes.ContainsKey("ScalpMaterialId")) SetText(copy, "ScalpMaterialId", "");
            copy.Attributes.Remove("_OriginalFileVersion_");
            foreach (var obj in copy.Kids("Objects")) SetText(obj, "MaterialID", invisible);
            Add(visualBank, copy);
            return id;
        }

        var stockHead = characterVisual.Kids("Slots").FirstOrDefault(s => s.Str("Slot") == "Head")?.Str("VisualResource");
        var stockOptions = _game.RaceAppearanceVisuals(presetRaceId);
        string? Option(string slot) =>
            (stockOptions.FirstOrDefault(o => o.Str("SlotName") == slot && o.Str("BodyType") == bodyType && o.Str("BodyShape") == bodyShape)
             ?? stockOptions.FirstOrDefault(o => o.Str("SlotName") == slot))?.Str("VisualResource");
        var stockHair = characterVisual.Kids("Slots").FirstOrDefault(s => s.Str("Slot") == "Hair")?.Str("VisualResource") ?? Option("Hair");
        stockHead ??= Option("Head");
        // The avatar's own head on the face rig (when it has eye bones), else the stock head kept
        // for its rig but drawn with the invisible material.
        string? headId = null;
        var stockHeadNode = _game.BankNode(stockHead);
        // A head part converted onto another head's rig (a face with shape keys) takes that head's rig settings.
        if (parts.HeadVisual != null && parts.HeadRigId != null && _game.BankNode(parts.HeadRigId) is { } rigHead) stockHeadNode = rigHead;
        var stockHeadSkeleton = _game.BankNode(stockHeadNode?.Str("SkeletonResource"));
        if (parts.HeadVisual != null && parts.HeadSkeletonRel != null && stockHeadNode != null && stockHeadSkeleton != null)
        {
            var headSkeletonId = StableGuid($"{race.Id}|HeadSkeleton");
            var headSkeleton = Clone(stockHeadSkeleton);
            SetText(headSkeleton, "ID", headSkeletonId);
            SetText(headSkeleton, "Name", $"{race.InternalName}_Head_Base");
            SetText(headSkeleton, "SourceFile", parts.HeadSkeletonRel);
            SetText(headSkeleton, "Template", $"{parts.HeadSkeletonRel[..^".GR2".Length]}.Dummy_Root.0");
            headSkeleton.Attributes.Remove("_OriginalFileVersion_");
            Add(skeletonBank, headSkeleton);

            // Everything that makes a visual a head (rig, slot, facial animation sets) comes from the stock head.
            var head = parts.HeadVisual;
            foreach (var key in new[] { "SkeletonSlot", "BlueprintInstanceResourceID" })
            {
                if (stockHeadNode.Attributes.TryGetValue(key, out var attr))
                    head.Attributes[key] = new NodeAttribute(attr.Type) { Value = attr.Value };
            }
            SetText(head, "SkeletonResource", headSkeletonId);
            head.Children.Remove("AnimationWaterfall");
            foreach (var kind in new[] { "AnimationSetOverrides", "AnimationWaterfall" })
                foreach (var child in stockHeadNode.Kids(kind)) Add(head, Clone(child));
            Add(visualBank, head);
            headId = head.Str("ID");
        }
        headId ??= Hidden(stockHead, "Head");
        // The avatar's own "hair" mesh is the race's default hairstyle; without one, a hidden stock hair fills the slot.
        var hairId = ownHairId ?? Hidden(stockHair, "Hair");
        if (headId == null)
        {
            warnings.Add($"Race “{race.DisplayName}”: the stock head of the {body.BodyLabel} body was not found, so it was built with its base race's bodies instead.");
            return false;
        }

        // Character visual: the avatar as the body, the hidden head (and hair), nothing else.
        var visualId = StableGuid($"{race.Id}|CharacterVisual");
        var cv = Clone(characterVisual);
        SetText(cv, "ID", visualId);
        SetText(cv, "Name", $"{race.InternalName}_Player");
        SetText(cv, "BodySetVisual", body.VisualResourceId);

        // Own proportions: the race's skeleton is the stock one with offset bones, so it needs its own
        // skeleton resource and its own base visual (the entry that names the skeleton and animations).
        string? baseVisualId = null;
        if (skeletonRel != null)
        {
            var stockBase = _game.BankNode(characterVisual.Str("BaseVisual"));
            var stockSkeleton = _game.BankNode(stockBase?.Str("SkeletonResource"));
            if (stockBase == null || stockSkeleton == null)
            {
                warnings.Add($"Race “{race.DisplayName}”: the stock skeleton entry of the {body.BodyLabel} body was not found, so the race uses the stock skeleton and its body will be pulled to that body's proportions.");
            }
            else
            {
                var skeletonId = StableGuid($"{race.Id}|Skeleton");
                var skeleton = Clone(stockSkeleton);
                SetText(skeleton, "ID", skeletonId);
                SetText(skeleton, "Name", $"{race.InternalName}_Base");
                SetText(skeleton, "SourceFile", skeletonRel);
                SetText(skeleton, "Template", $"{skeletonRel[..^".GR2".Length]}.Dummy_Root.0");
                skeleton.Attributes.Remove("_OriginalFileVersion_");
                Add(skeletonBank, skeleton);

                baseVisualId = StableGuid($"{race.Id}|BaseVisual");
                var baseVisual = Clone(stockBase);
                SetText(baseVisual, "ID", baseVisualId);
                SetText(baseVisual, "Name", $"{race.InternalName}_Base");
                SetText(baseVisual, "SkeletonResource", skeletonId);
                baseVisual.Attributes.Remove("_OriginalFileVersion_");
                Add(visualBank, baseVisual);
                _animationTargets.Add((race, baseVisual, body.BodyKey!));
                SetText(cv, "BaseVisual", baseVisualId);
            }
        }
        cv.Attributes.Remove("_OriginalFileVersion_");
        var slotPattern = cv.Kids("Slots").First();
        cv.Children.Remove("Slots");
        foreach (var (slot, id) in new[] { ("Head", headId), ("Hair", hairId), ("Private Parts", parts.PrivateVisualId) })
        {
            if (id == null) continue;
            var node = Clone(slotPattern);
            SetText(node, "Slot", slot);
            SetText(node, "VisualResource", id);
            Add(cv, node);
        }
        Add(characterVisualBank, cv);

        // Character template: the stock player template of that body, pointing at the new visual.
        var templateId = StableGuid($"{race.Id}|Template");
        var template = Clone(templateNode);
        SetText(template, "MapKey", templateId);
        SetText(template, "Name", $"{race.InternalName}_Player");
        SetText(template, "CharacterVisualResourceID", visualId);
        if (baseVisualId != null) SetText(template, "VisualTemplate", baseVisualId);
        if (equipmentRoot != null)
        {
            // Items fitted for this race are looked up under its own equipment body, which falls back
            // to the base body's so everything else still shows the stock mesh.
            Set(template, "EquipmentRace", AttributeType.UUID, NodeExtensions.ParseGuid(race.EquipmentRaceId));
            var equipment = new Node { Name = "EquipmentRace" };
            Set(equipment, "Name", AttributeType.FixedString, race.InternalName);
            Set(equipment, "Guid", AttributeType.UUID, NodeExtensions.ParseGuid(race.EquipmentRaceId));
            Set(equipment, "CharacterVisual", AttributeType.UUID, NodeExtensions.ParseGuid(visualId));
            Set(equipment, "DefaultParent", AttributeType.UUID, NodeExtensions.ParseGuid(body.BodyKey!));
            Add(equipmentRoot, equipment);
        }
        if (Math.Abs(race.Scale - 1f) > 0.001f) Set(template, "Scale", AttributeType.Float, race.Scale);
        if (portraitIcon != null) SetText(template, "Icon", portraitIcon);
        template.Attributes.Remove("_OriginalFileVersion_");
        Add(templatesRoot, template);

        var presetCopy = Clone(preset);
        Set(presetCopy, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{race.Id}|Preset")));
        Set(presetCopy, "RaceUUID", AttributeType.UUID, raceGuid);
        Set(presetCopy, "SubRaceUUID", AttributeType.UUID, NodeExtensions.ParseGuid(NoGuid.ToString()));
        SetText(presetCopy, "RootTemplate", templateId);
        Add(presetRoot, presetCopy);

        // Appearance options: one head and one hair, both the hidden ones.
        var options = stockOptions;
        foreach (var (slot, id) in new[] { ("Head", headId), ("Hair", hairId) })
        {
            if (id == null) continue;
            var pattern = options.FirstOrDefault(o => o.Str("SlotName") == slot && o.Str("BodyType") == bodyType && o.Str("BodyShape") == bodyShape)
                          ?? options.FirstOrDefault(o => o.Str("SlotName") == slot);
            Node option;
            if (pattern != null) option = Clone(pattern);
            else if (slot == "Hair" && ownHairId != null)
            {
                // The stock race lists no hairstyle to copy the entry from: write one from scratch.
                option = new Node { Name = "CharacterCreationAppearanceVisual" };
                Set(option, "SlotName", AttributeType.FixedString, "Hair");
                Set(option, "VisualResource", AttributeType.UUID, NodeExtensions.ParseGuid(id));
            }
            else continue;
            Set(option, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{race.Id}|Option|{slot}")));
            Set(option, "RaceUUID", AttributeType.UUID, raceGuid);
            Set(option, "BodyType", AttributeType.Byte, byte.Parse(bodyType));
            Set(option, "BodyShape", AttributeType.Byte, byte.Parse(bodyShape));
            SetText(option, "VisualResource", id);
            if (slot == "Hair" && ownHairId != null)
                Set(option, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = OwnHairHandle(race), Version = 1 });
            Add(appearanceRoot, option);
        }
        if (parts.PrivateVisualId != null)
        {
            // The race's one choice of private parts in character creation, and the default.
            var kind = race.PrivateKind is "penis" or "vulva" ? race.PrivateKind : bodyType == "1" ? "vulva" : "penis";
            var option = new Node { Name = "CharacterCreationAppearanceVisual" };
            Set(option, "BodyShape", AttributeType.Byte, byte.Parse(bodyShape));
            Set(option, "BodyType", AttributeType.Byte, byte.Parse(bodyType));
            Set(option, "DefaultForBodyType", AttributeType.Byte, byte.Parse(bodyType));
            Set(option, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = OwnPrivateHandle(race), Version = 1 });
            Set(option, "RaceUUID", AttributeType.UUID, raceGuid);
            Set(option, "SlotName", AttributeType.FixedString, "Private Parts");
            Set(option, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{race.Id}|Option|Private Parts")));
            Set(option, "VisualResource", AttributeType.UUID, NodeExtensions.ParseGuid(parts.PrivateVisualId));
            var tag = new Node { Name = "Tags" };
            Set(tag, "Object", AttributeType.UUID, NodeExtensions.ParseGuid(kind == "vulva" ? VulvaTag : PenisTag));
            Add(option, tag);
            Add(appearanceRoot, option);
        }
        return true;
    }

    /// <summary>
    /// Character-creation entries offering a hairstyle to each chosen race, one per body option. Each
    /// body gets the mesh fitted to its own shape, or the nearest fallback.
    /// </summary>
    private List<Node> BuildHairOptions(ModProject project, ModItem item, List<string> warnings)
    {
        var options = new List<Node>();
        if (item.HairRaces.Count == 0)
            warnings.Add($"“{item.DisplayName}”: no race is chosen for this hair, so nobody can pick it. Choose races in Item Details.");

        foreach (var raceId in item.HairRaces.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // A race made in this mod uses its base race's bodies.
            var own = project.Races.FirstOrDefault(r => r.Id.Equals(raceId, StringComparison.OrdinalIgnoreCase));
            var presets = _game.RacePresets(own?.BaseRaceId ?? raceId);
            if (presets.Count == 0)
            {
                warnings.Add($"“{item.DisplayName}”: one of its races no longer exists in the game data and was skipped.");
                continue;
            }
            var seen = new HashSet<string>();
            foreach (var preset in presets)
            {
                var bodyType = preset.Str("BodyType") ?? "0";
                var bodyShape = preset.Str("BodyShape") ?? "0";
                if (!seen.Add(bodyType + "/" + bodyShape)) continue;
                var template = preset.Str("RootTemplate");
                var equipment = template != null ? _game.EquipmentRaceOfTemplate(template) : null;
                var fitKey = _bridge.ResolveFit(item, equipment ?? "");
                if (fitKey == null) continue;

                var node = new Node { Name = "CharacterCreationAppearanceVisual" };
                Set(node, "BodyShape", AttributeType.Byte, byte.Parse(bodyShape));
                Set(node, "BodyType", AttributeType.Byte, byte.Parse(bodyType));
                Set(node, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = item.NameHandle, Version = 1 });
                Set(node, "RaceUUID", AttributeType.UUID, NodeExtensions.ParseGuid(raceId));
                Set(node, "SlotName", AttributeType.FixedString, "Hair");
                // Saves remember a chosen hairstyle by this id, so it must be the same on every build.
                Set(node, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(StableGuid($"{item.Id}|{raceId}|{bodyType}|{bodyShape}")));
                Set(node, "VisualResource", AttributeType.UUID, NodeExtensions.ParseGuid(item.Fits[fitKey].VisualResourceId));
                options.Add(node);
            }
        }
        return options;
    }

    private static string StableGuid(string seed) =>
        new Guid(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(seed))).ToString();

    // ------------------------------------------------------------------ meta

    private static string MetaLsx(ModProject p)
    {
        static string X(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        var v = GameLauncher.Version64(p.Version);
        return $"""
<?xml version="1.0" encoding="UTF-8"?>
<save>
    <version major="4" minor="8" revision="0" build="500"/>
    <region id="Config">
        <node id="root">
            <children>
                <node id="Conflicts"/>
                <node id="Dependencies"/>
                <node id="ModuleInfo">
                    <attribute id="Author" type="LSString" value="{X(p.Author)}"/>
                    <attribute id="CharacterCreationLevelName" type="FixedString" value=""/>
                    <attribute id="Description" type="LSString" value="{X(p.Description)}"/>
                    <attribute id="FileSize" type="uint64" value="0"/>
                    <attribute id="Folder" type="LSString" value="{X(p.Folder)}"/>
                    <attribute id="LobbyLevelName" type="FixedString" value=""/>
                    <attribute id="MD5" type="LSString" value=""/>
                    <attribute id="MenuLevelName" type="FixedString" value=""/>
                    <attribute id="Name" type="LSString" value="{X(p.Name)}"/>
                    <attribute id="NumPlayers" type="uint8" value="4"/>
                    <attribute id="PhotoBooth" type="FixedString" value=""/>
                    <attribute id="PublishHandle" type="uint64" value="0"/>
                    <attribute id="StartupLevelName" type="FixedString" value=""/>
                    <attribute id="UUID" type="FixedString" value="{p.Id}"/>
                    <attribute id="Version64" type="int64" value="{v}"/>
                    <children>
                        <node id="PublishVersion">
                            <attribute id="Version64" type="int64" value="{v}"/>
                        </node>
                        <node id="Scripts"/>
                    </children>
                </node>
            </children>
        </node>
    </region>
</save>

""";
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// The list the game wants next to a mod's own interface images (Mods/&lt;mod&gt;/GUI/metadata.lsf):
    /// every image under that folder with its size and number of mip levels, named as a .png whatever
    /// the file really is. Without it the game reports "missing texture metadata" when the mod loads.
    /// The layout is the one in the game's own Mods/Gustav/GUI/metadata.lsf.
    /// </summary>
    private static void WriteGuiMetadata(string guiDir)
    {
        var file = Path.Combine(guiDir, "metadata.lsf");
        if (File.Exists(file)) File.Delete(file);
        if (!Directory.Exists(guiDir)) return;
        var images = Directory.GetFiles(guiDir, "*.dds", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        if (images.Count == 0) return;
        var res = NewResource("config", out var root);
        res.Metadata.MinorVersion = 0;
        res.Metadata.Revision = 9;
        res.Metadata.BuildNumber = 330;
        var entries = new Node { Name = "entries" };
        Add(root, entries);
        foreach (var image in images)
        {
            // A DDS header: height at byte 12, width at 16, number of mip levels at 28.
            var head = new byte[32];
            using (var fs = File.OpenRead(image))
            {
                if (fs.Read(head, 0, head.Length) < head.Length || head[0] != 'D' || head[1] != 'D' || head[2] != 'S') continue;
            }
            var height = BitConverter.ToInt32(head, 12);
            var width = BitConverter.ToInt32(head, 16);
            var mips = Math.Max(1, BitConverter.ToInt32(head, 28));
            var obj = new Node { Name = "Object" };
            Set(obj, "MapKey", AttributeType.FixedString, Path.ChangeExtension(Path.GetRelativePath(guiDir, image), ".png").Replace('\\', '/'));
            var size = new Node { Name = "entries" };
            Set(size, "h", AttributeType.Short, (short)height);
            Set(size, "mipcount", AttributeType.Int8, (sbyte)mips);
            Set(size, "w", AttributeType.Short, (short)width);
            Add(obj, size);
            Add(entries, obj);
        }
        ResourceUtils.SaveResource(res, file, ResourceConversionParameters.FromGameVersion(Game.BaldursGate3));
    }

    private static Resource NewResource(string regionName, out Node root, string? rootNodeName = null)
    {
        var res = new Resource();
        res.Metadata.MajorVersion = 4;
        res.Metadata.MinorVersion = 8;
        // Bank and template files name the root node after the region; definition lists call it "root".
        var region = new Region { Name = rootNodeName ?? regionName, RegionName = regionName };
        res.Regions[regionName] = region;
        root = region;
        return res;
    }

    /// <summary>LSLib's LSF writer walks Parent pointers, which Node.AppendChild does not set.</summary>
    private static void Add(Node parent, Node child)
    {
        child.Parent = parent;
        parent.AppendChild(child);
    }

    private static Node AddRegion(Resource res, string regionName)
    {
        var region = new Region { Name = regionName, RegionName = regionName };
        res.Regions[regionName] = region;
        return region;
    }

    private static void Set(Node node, string id, AttributeType type, object value) =>
        node.Attributes[id] = new NodeAttribute(type) { Value = value };

    /// <summary>A copy of a node's own values, without what hangs under it.</summary>
    private static Node Shallow(Node src)
    {
        var copy = new Node { Name = src.Name, KeyAttribute = src.KeyAttribute };
        foreach (var (id, attr) in src.Attributes)
            copy.Attributes[id] = new NodeAttribute(attr.Type) { Value = attr.Value };
        return copy;
    }

    private static Node Clone(Node src)
    {
        var copy = new Node { Name = src.Name, KeyAttribute = src.KeyAttribute };
        foreach (var (id, attr) in src.Attributes)
            copy.Attributes[id] = new NodeAttribute(attr.Type) { Value = attr.Value };
        foreach (var group in src.Children)
            foreach (var child in group.Value)
                Add(copy, Clone(child));
        return copy;
    }

    private static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.ReplaceLineEndings("\r\n"), new UTF8Encoding(false));
    }

    private static void CopyTo(string src, string dst)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.Copy(src, dst, true);
    }
}
