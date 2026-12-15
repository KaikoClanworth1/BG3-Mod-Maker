using System.Diagnostics;
using System.Text.Json;
using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

// A model of the user's own for gear that is not worn on the body: weapons, shields, instruments.
// The gear stays a copy of a game item (stats, sounds, physics, how it is held); only what is drawn
// changes. The model rides on the game item's own little skeleton, whose bones say where the hand
// holds it and how it hangs when put away.

/// <summary>The game item a piece of gear copies, as files: its model, its skeleton and its visual entry.</summary>
public record StockProp(string VisualId, Node Visual, string Gr2, string Glb, string Name);

public partial class GameData
{
    public static bool GearTakesModel(string kind) => kind is "weapon" or "shield" or "instrument";

    /// <summary>A template's own value, or the one it inherits from its parent templates.</summary>
    public string? TemplateValue(string? templateId, string attribute)
    {
        var templates = Templates;
        for (var n = 0; templateId != null && n < 16 && templates.TryGetValue(templateId, out var t); n++)
        {
            var value = t.Str(attribute);
            if (!string.IsNullOrEmpty(value)) return value;
            templateId = t.Str("ParentTemplateId");
        }
        return null;
    }

    private readonly Dictionary<string, Node?> _itemVisuals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The visual entry of an item (not a character piece): looked for in the weapon files first, then in
    /// the rest of the game's content, and remembered.
    /// </summary>
    private Node? ItemVisual(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (_lock)
        {
            if (_itemVisuals.TryGetValue(id, out var known)) return known;
            var files = Files.Find(p => p.Contains("/Content/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.Contains("/Assets/Weapons/", StringComparison.OrdinalIgnoreCase)).ToList();
            Node? found = null;
            foreach (var path in files)
            {
                Resource res;
                try { res = Files.LoadResource(path); }
                catch { continue; }
                if (!res.Regions.TryGetValue("VisualBank", out var region)) continue;
                found = region.Kids("Resource").FirstOrDefault(n => string.Equals(n.Str("ID"), id, StringComparison.OrdinalIgnoreCase));
                if (found != null) break;
            }
            return _itemVisuals[id] = found;
        }
    }

    public StockProp? StockPropOf(string kind, string baseStat)
    {
        var stats = GearStats(kind);
        if (!stats.Entries.TryGetValue(baseStat, out var entry)) return null;
        var visualId = TemplateValue(stats.Resolve(entry, "RootTemplate"), "VisualTemplate");
        var visual = ItemVisual(visualId);
        var source = visual?.Str("SourceFile");
        if (visual == null || string.IsNullOrEmpty(source) || !Files.Exists(source)) return null;
        var gr2 = Extracted(source);
        var name = Path.GetFileNameWithoutExtension(source);
        var glb = CachePath("weapons", name + ".glb");
        lock (_lock)
        {
            if (!File.Exists(glb))
                Convert(() => ModelConverter.Gr2ToGlb(gr2, glb, dropLods: true), "the game item's model");
        }
        return new StockProp(visualId!, visual, gr2, glb, name);
    }

    /// <summary>Blender's export (meshes hung on the game item's skeleton) to a game file on that same skeleton.</summary>
    public List<string> ConvertProp(StockProp stock, string glbIn, string gr2Out, string previewGlb)
    {
        var dir = Path.GetDirectoryName(gr2Out)!;
        Directory.CreateDirectory(dir);
        var source = glbIn;
        try
        {
            // More than two colour layers stop the converter; a weapon uses none.
            var clean = Path.Combine(dir, "clean.glb");
            if (ModelConverter.WithoutColors(glbIn, clean)) source = clean;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not remove the exported vertex colours: {e.Message}");
        }
        var tagged = Path.Combine(dir, "lslib.glb");
        Convert(() =>
        {
            ModelConverter.AddLsLibMetadata(source, stock.Glb, tagged);
            ModelConverter.GlbToGr2(tagged, gr2Out, stock.Gr2);
        }, "the model to the game's GR2 format");
        try { ModelConverter.FixBoneBounds(gr2Out); }
        catch (Exception e) { Console.Error.WriteLine($"Could not complete the bone bounds of {gr2Out}: {e.Message}"); }
        Convert(() => ModelConverter.Gr2ToPreviewGlb(gr2Out, previewGlb), "the model for the preview");
        return ModelConverter.MeshNames(gr2Out);
    }
}

public partial class BlenderBridge
{
    public const string PropKey = "PROP";

    public static ModGear? GearOf(ModProject project, ModItem item) => project.Gear.FirstOrDefault(g => g.ModelItemId == item.Id);

    private BlenderSession LaunchProp(ModProject project, ModItem item, string serverBaseUrl, bool start, string blender, string bootstrap)
    {
        var gear = GearOf(project, item) ?? throw new UserError("This model no longer belongs to an item of the mod.");
        var stock = _game.StockPropOf(gear.Kind, gear.BaseStat)
                    ?? throw new UserError($"The game item “{gear.BaseName}” has no model of its own that could be read. Pick another look for the item.");
        var work = WorkDir(project, item, PropKey);
        Directory.CreateDirectory(work);
        var blend = Path.Combine(work, "model.blend");
        var existing = ReadSession(work);
        var outGlb = Path.Combine(work, "export", "outfit.glb");
        var session = new BlenderSession
        {
            Token = existing?.Token ?? Guid.NewGuid().ToString("N"),
            ProjectId = project.Id,
            ItemId = item.Id,
            ProjectName = project.Name,
            ItemName = gear.DisplayName,
            BodyLabel = gear.BaseName,
            Kind = "prop",
            PropGlb = stock.Glb,
            OutGlb = outGlb,
            BlendPath = blend,
            SubmitUrl = serverBaseUrl.TrimEnd('/') + "/api/blender/submit",
            // No saved Blender file but a model sent earlier: carry on from that.
            SeedGlb = !File.Exists(blend) && File.Exists(outGlb) ? outGlb : null
        };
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

    private string ReceiveProp(ModProject project, ModItem item, BlenderSession session, string work, BlenderSubmit submit)
    {
        var gear = GearOf(project, item) ?? throw new UserError("This model no longer belongs to an item of the mod.");
        var stock = _game.StockPropOf(gear.Kind, gear.BaseStat)
                    ?? throw new UserError($"The game item “{gear.BaseName}” has no model of its own that could be read.");
        var gr2 = Path.Combine(work, "converted", "outfit.GR2");
        var previewGlb = Path.Combine(work, "converted", "preview.glb");
        var meshNames = _game.ConvertProp(stock, session.OutGlb, gr2, previewGlb);
        if (meshNames.Count == 0) throw new UserError("The exported file holds no mesh.");

        var validation = submit.Validation.ToList();
        validation.Add(new ValidationResult { Check = "gr2", Label = "Converted to game format (GR2)", Status = "ok" });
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
        item.Fits.TryGetValue(PropKey, out var previous);
        item.Fits[PropKey] = new MeshState
        {
            VisualResourceId = previous?.VisualResourceId ?? Guid.NewGuid().ToString(),
            BodyLabel = gear.BaseName,
            Materials = materials,
            GlbPath = Path.GetRelativePath(projectDir, previewGlb),
            ReceivedAt = DateTime.UtcNow,
            MeshNames = meshNames,
            Validation = validation
        };
        SyncMesh(item);
        _projects.Save(project);
        _events.Publish("mesh-received", new { projectId = project.Id, itemId = item.Id, bodyKey = "" });
        return $"Received {meshNames.Count} mesh(es) for {gear.DisplayName} at {DateTime.Now:t}";
    }
}

public partial class ModBuilder
{
    /// <summary>
    /// The visual of a weapon, shield or instrument model: ours in shape, the game item's in everything
    /// the game reads from it besides (what kind of thing it is, for sounds and hit effects).
    /// </summary>
    private void BuildPropVisual(ModProject project, ModItem item, Func<string[], string> outPath, string projectDir,
        Node visualRoot, Node materialRoot, Node textureRoot, List<string> warnings)
    {
        var f = project.Folder;
        var fit = item.Fits[BlenderBridge.PropKey];
        var gr2 = _bridge.FitGr2(project, item, BlenderBridge.PropKey);
        var name = item.StatName;
        var rel = $"Generated/Public/{f}/Assets/{item.StatName}/{name}.GR2";
        CopyTo(gr2, outPath(rel.Split('/')));
        var materials = BuildMaterials(item, fit, name, gr2, f, projectDir, outPath, materialRoot, textureRoot, warnings);
        var visual = BuildVisual(item, fit, gr2, rel, materials);
        Set(visual, "Slot", AttributeType.FixedString, "Unassigned");
        var gear = BlenderBridge.GearOf(project, item);
        var stock = gear == null ? null : _game.StockPropOf(gear.Kind, gear.BaseStat);
        if (stock != null && stock.Visual.Attributes.TryGetValue("MaterialType", out var type))
            visual.Attributes["MaterialType"] = new NodeAttribute(type.Type) { Value = type.Value };
        Add(visualRoot, visual);
    }
}
