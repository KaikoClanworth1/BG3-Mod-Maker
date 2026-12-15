using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

// Flat (self-lit) body skin that still hides under clothing.
//
// Hiding under clothing is done in the vertex shader of the few shaders that take the region table
// (VertexColor_MSK); a self-lit share needs a shader with an emissive pass. Among the game's shaders
// that read ordinary textures (not the virtual texture a mod cannot add to), exactly one has both:
// CHAR_HMVY_CLEA_GM_Detail_MakeUp, the skin shader of Karlach's glowing body. It has no base colour
// texture: its lit colour is worked out from a "pigment" texture (HMVY) and pigment colours. Read off
// its compiled code (deferred pass, DX11), with no blood, dirt, bruises, lips, eyebrows or make-up:
//
//   lit = SkinLitCap * lerp(HemoglobinColor^a, VeinColor, V*VeinAmount) * MelaninColor^b
//                    * lerp(1, YellowingColor, Y*YellowingAmount)
//   a = 1 - exp(-(H*HemoglobinAmount)^2),  b = 1 - exp(-m^2),  m = (1 - M) + MelaninAmount
//       (m as written holds for MelaninDarkThreshold 0.5, MelaninDarkMultiplier 1, removal 0)
//
// With VeinColor (0,1,1), MelaninColor (1,e,1), YellowingColor (1,1,0) and H = 0 the three remaining
// texture channels each take one colour channel down from the cap: red by V, green by M, blue by Y.
// So any colour up to the cap can be written into the pigment texture (GameTextures.WriteSkinPigment).
//
// Its glow, like every glow shader of the game, is one colour: glow map red x GlowColor x GlowMultiplier.
//
// Character creation's skin colour is a set of exactly these pigment values, pushed onto every
// material of the character that has them. A stock skin colour would repaint this material, so a race
// whose body uses it gets one skin colour of its own that carries the same values.

public partial class GameData
{
    public const string SkinGlowShader = "CHAR_HMVY_CLEA_GM_Detail_MakeUp";

    /// <summary>A stock material on the skin shader that both glows and hides under clothing, or null.</summary>
    private Node? FindSkinGlowTemplate()
    {
        var banks = Files.Find(p => p.Contains("/Content/Assets/Characters/", StringComparison.OrdinalIgnoreCase) &&
                                    p.EndsWith("/_merged.lsf", StringComparison.OrdinalIgnoreCase) &&
                                    p.Contains("_Body", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Contains("/Tieflings/") ? 0 : 1).ThenBy(p => p, StringComparer.Ordinal).ToList();
        foreach (var path in banks)
        {
            Resource res;
            try { res = Files.LoadResource(path); }
            catch { continue; }
            if (!res.Regions.TryGetValue("MaterialBank", out var bank)) continue;
            foreach (var mat in bank.Kids("Resource"))
            {
                if (!string.Equals(Path.GetFileNameWithoutExtension(mat.Str("SourceFile") ?? ""), SkinGlowShader, StringComparison.OrdinalIgnoreCase)) continue;
                var names = mat.Kids("Texture2DParameters").Select(t => t.Str("ParameterName")).ToHashSet();
                if (names.Contains("VertexColor_MSK") && names.Contains("Glowmap") && names.Contains("HMVY") && names.Contains("CLEA")) return mat;
            }
        }
        return null;
    }

    /// <summary>One of the game's own skin colours (the character-creation entry and its set of pigment values), as patterns.</summary>
    public (Node Color, Node Preset)? StockSkinColor()
    {
        foreach (var color in DefinitionNodes("CharacterCreationPresets/CharacterCreationSkinColors.lsx", "CharacterCreationSkinColor"))
        {
            var presetId = color.Str("MaterialPresetUUID");
            if (presetId == null) continue;
            foreach (var path in Files.Find(p => p.Contains("/Skin Presets/", StringComparison.OrdinalIgnoreCase) &&
                                                 p.EndsWith(".lsf", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                Resource res;
                try { res = Files.LoadResource(path); }
                catch { continue; }
                if (!res.Regions.TryGetValue("MaterialPresetBank", out var region)) continue;
                var preset = region.Kids("Resource").FirstOrDefault(n => string.Equals(n.Str("ID"), presetId, StringComparison.OrdinalIgnoreCase));
                if (preset != null && preset.Kids("Presets").Any(p => p.Kids("Vector3Parameters").Any(v => v.Str("Parameter") == "MelaninColor")))
                    return (color, preset);
            }
        }
        return null;
    }
}

public partial class ModBuilder
{
    // The pigment values the pigment texture is written for (see the top of this file).
    private static readonly Dictionary<string, float> SkinPigmentScalars = new()
    {
        ["HemoglobinAmount"] = 0f, ["VeinAmount"] = 1f, ["YellowingAmount"] = 1f,
        ["MelaninAmount"] = 0f, ["MelaninRemovalAmount"] = 0f, ["MelaninDarkThreshold"] = 0.5f, ["MelaninDarkMultiplier"] = 1f,
    };
    private static readonly Dictionary<string, float[]> SkinPigmentColors = new()
    {
        ["HemoglobinColor"] = new[] { 1f, 1f, 1f }, ["VeinColor"] = new[] { 0f, 1f, 1f },
        ["MelaninColor"] = new[] { 1f, GameTextures.SkinMelaninGreen, 1f }, ["YellowingColor"] = new[] { 1f, 1f, 0f },
    };
    // Looks the shader paints over the pigment result; none of them belongs on this skin.
    private static readonly Dictionary<string, float> SkinGlowOff = new()
    {
        ["LipsMakeupIntensity"] = 0f, ["MakeupIntensity"] = 0f, ["Blood"] = 0f, ["Dirt"] = 0f, ["Bruises"] = 0f, ["Sweat"] = 0f, ["Grime"] = 0f,
    };

    /// <summary>Materials built on the skin glow shader (by id), so the race that wears one gets its own skin colour.</summary>
    private readonly HashSet<string> _skinGlowMaterials = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Full-colour flat look: a material that glows the red part of its texture (by id), with the two materials
    /// that glow the green and the blue part. A mesh wearing the first is drawn twice more with the other two.
    /// </summary>
    private readonly Dictionary<string, string[]> _glowLayers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] GlowLayerSuffixes = { "_FlatG", "_FlatB" };

    private bool UsesSkinGlow(IEnumerable<string> materialIds)
    {
        lock (_skinGlowMaterials) return materialIds.Any(_skinGlowMaterials.Contains);
    }

    private static void SetScalar(Node material, string group, string nameKey, string name, float value)
    {
        foreach (var scalar in material.Kids(group).Where(s => s.Str(nameKey) == name))
        {
            Set(scalar, "Value", AttributeType.Float, value);
            if (scalar.Attributes.ContainsKey("BaseValue")) Set(scalar, "BaseValue", AttributeType.Float, value);
            Set(scalar, "Enabled", AttributeType.Bool, true);
        }
    }

    private static bool SetColor(Node material, string group, string nameKey, string name, float[] rgb)
    {
        var found = false;
        foreach (var vector in material.Kids(group).Where(v => v.Str(nameKey) == name))
        {
            var type = vector.Attributes.TryGetValue("Value", out var old) ? old.Type : AttributeType.Vec3;
            vector.Attributes["Value"] = new NodeAttribute(type) { Value = rgb.ToArray() };
            if (vector.Attributes.ContainsKey("BaseValue")) vector.Attributes["BaseValue"] = new NodeAttribute(type) { Value = rgb.ToArray() };
            Set(vector, "Enabled", AttributeType.Bool, true);
            found = true;
        }
        return found;
    }

    /// <summary>The pigment values on a material of the skin glow shader, and its painted-on looks switched off.</summary>
    private void ApplySkinPigment(Node material, string materialId)
    {
        foreach (var (name, value) in SkinPigmentScalars.Concat(SkinGlowOff)) SetScalar(material, "ScalarParameters", "ParameterName", name, value);
        foreach (var (name, rgb) in SkinPigmentColors) SetColor(material, "Vector3Parameters", "ParameterName", name, rgb);
        lock (_skinGlowMaterials) _skinGlowMaterials.Add(materialId);
    }

    private static string OwnSkinColorId(ModProject project) => StableGuid($"{project.Folder}|OwnSkinColor");
    private static string OwnSkinPresetId(ModProject project) => StableGuid($"{project.Folder}|OwnSkinPreset");
    private static string OwnSkinColorHandle(ModProject project) => "h" + StableGuid($"{project.Folder}|OwnSkinColorName").Replace('-', 'g');

    /// <summary>The race offers one skin colour, the mod's own, in place of its base race's list.</summary>
    private static void UseOwnSkinColor(Node raceNode, ModProject project)
    {
        var pattern = raceNode.Kids("SkinColors").FirstOrDefault();
        raceNode.Children.Remove("SkinColors");
        var entry = pattern != null ? Clone(pattern) : new Node { Name = "SkinColors" };
        Set(entry, "Object", AttributeType.UUID, NodeExtensions.ParseGuid(OwnSkinColorId(project)));
        Add(raceNode, entry);
    }

    /// <summary>
    /// The mod's own skin colour: a character-creation entry and the set of pigment values it applies,
    /// which are the ones the skin glow material is written for.
    /// </summary>
    private bool WriteOwnSkinColor(ModProject project, Func<string[], string> outPath, List<LocalizedText> loca,
        ResourceConversionParameters conversion)
    {
        var stock = _game.StockSkinColor();
        if (stock == null) return false;
        var f = project.Folder;

        var preset = Clone(stock.Value.Preset);
        preset.Attributes.Remove("_OriginalFileVersion_");
        SetText(preset, "ID", OwnSkinPresetId(project));
        SetText(preset, "Name", $"SKIN_{f}_AsModelled");
        foreach (var group in preset.Kids("Presets"))
        {
            foreach (var (name, value) in SkinPigmentScalars) SetScalar(group, "ScalarParameters", "Parameter", name, value);
            foreach (var (name, rgb) in SkinPigmentColors) SetColor(group, "Vector3Parameters", "Parameter", name, rgb);
        }
        var presets = NewResource("MaterialPresetBank", out var presetRoot);
        Add(presetRoot, preset);
        ResourceUtils.SaveResource(presets, outPath(new[] { "Public", f, "Content", "Assets", "Characters", $"[PAK]_{f}_Skin", "_merged.lsf" }), conversion);

        var color = Clone(stock.Value.Color);
        Set(color, "UUID", AttributeType.UUID, NodeExtensions.ParseGuid(OwnSkinColorId(project)));
        Set(color, "MaterialPresetUUID", AttributeType.UUID, NodeExtensions.ParseGuid(OwnSkinPresetId(project)));
        SetText(color, "Name", $"{f}_AsModelled");
        SetText(color, "UIColor", "#FFE8C9B6");
        Set(color, "DisplayName", AttributeType.TranslatedString, new TranslatedString { Handle = OwnSkinColorHandle(project), Version = 1 });
        var colors = NewResource("CharacterCreationSkinColors", out var colorRoot, "root");
        Add(colorRoot, color);
        ResourceUtils.SaveResource(colors, outPath(new[] { "Public", f, "CharacterCreationPresets", "CharacterCreationSkinColors.lsx" }), conversion);
        loca.Add(new LocalizedText { Key = OwnSkinColorHandle(project), Version = 1, Text = "As modelled" });
        return true;
    }
}
