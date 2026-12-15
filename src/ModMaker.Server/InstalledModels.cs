using LSLib.LS;

namespace ModMaker;

// The models of an installed mod, for the 3D preview: a race as its character is drawn, a whole
// character, a single model, or a model file. A mod's own model files are converted from its unpacked
// copy; pieces it borrows from the game come from the game, with the game's textures.

public partial class GameData
{
    /// <summary>True when the game's own index of character models knows this id (so its textures can be applied).</summary>
    public bool HasVisual(string id) => VisualSources.ContainsKey(id);

    /// <summary>A file of the game on disk, or null when the game has no such file.</summary>
    public string? LocalGameFile(string gamePath) => Files.Exists(gamePath) ? Extracted(gamePath) : null;

    /// <summary>What the model search and the previews leave out, by name and slot.</summary>
    public static bool LeftOut(string? name, string? slot, string? source = null) =>
        slot == "Private Parts" || (name ?? "").Contains("Genital", StringComparison.OrdinalIgnoreCase) ||
        ChildModel.IsMatch(name ?? "") || ChildModel.IsMatch(source ?? "");

    public void ConvertForPreview(string gr2, string glb)
    {
        try
        {
            ModelConverter.Gr2ToGlb(gr2, glb, dropLods: true);
        }
        catch (Exception)
        {
            // Some files hold vertices that only become identical once written out, which trips the
            // converter; the preview's own conversion merges them first.
            if (File.Exists(glb)) File.Delete(glb);
            Convert(() => ModelConverter.Gr2ToPreviewGlb(gr2, glb), "the model");
        }
    }
}

public partial class InstalledMods
{
    private static string CacheUrl(string absolutePath)
    {
        var rel = Path.GetRelativePath(SettingsStore.CacheDir, absolutePath).Replace('\\', '/');
        return "/api/cache/" + string.Join('/', rel.Split('/').Select(Uri.EscapeDataString));
    }

    /// <summary>The mod's own bank records (models, whole characters, materials…) by id.</summary>
    private Dictionary<string, Node> ModBank(string pak)
    {
        var map = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(FilesDir(pak), "*", SearchOption.AllDirectories).Where(IsDefinitionFile))
        {
            try
            {
                foreach (var node in LoadDefinition(file).Regions.Values.SelectMany(r => r.Descendants("Resource")))
                    if (node.Str("ID") is { Length: > 0 } id) map[id] = node;
            }
            catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {file}: {e.Message}"); }
        }
        return map;
    }

    private Dictionary<string, Node> ModTemplates(string pak)
    {
        var map = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(FilesDir(pak), "*", SearchOption.AllDirectories)
                     .Where(f => IsDefinitionFile(f) && f.Replace('\\', '/').Contains("/RootTemplates/", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                foreach (var node in LoadDefinition(file).Regions.Values.SelectMany(r => r.Descendants("GameObjects")))
                    if (node.Str("MapKey") is { Length: > 0 } key) map[key] = node;
            }
            catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {file}: {e.Message}"); }
        }
        return map;
    }

    /// <summary>A model file as something the preview can show. Converted once per version of the file.</summary>
    private string ModelGlb(string gr2)
    {
        var info = new FileInfo(gr2);
        var key = System.Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
            System.Text.Encoding.UTF8.GetBytes(gr2.ToLowerInvariant() + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks)))[..16];
        var glb = Path.Combine(SettingsStore.CacheDir, "modmodels", $"{Path.GetFileNameWithoutExtension(gr2)}.{key}.glb");
        lock (_lock)
        {
            if (!File.Exists(glb))
            {
                var root = LSLib.Granny.GR2Utils.LoadModel(gr2);
                if (root.Meshes == null || root.Meshes.Count == 0) throw new UserError("That file holds no mesh to show (a skeleton or an animation only).");
                _game.ConvertForPreview(gr2, glb);
            }
        }
        return glb;
    }

    /// <summary>One model (a VisualBank record) by id: the mod's own file, or the game's with its textures. Null when there is nothing to show.</summary>
    private string? VisualGlb(string pak, Dictionary<string, Node> bank, string id)
    {
        var node = bank.GetValueOrDefault(id) ?? _game.BankNode(id);
        var source = node?.Str("SourceFile");
        if (node == null || GameData.LeftOut(node.Str("Name"), node.Str("Slot"), source)) return null;
        if (string.IsNullOrEmpty(source) || !source.EndsWith(".gr2", StringComparison.OrdinalIgnoreCase)) return null;
        var own = Path.Combine(FilesDir(pak), source.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            if (File.Exists(own)) return ModelGlb(own);
            if (_game.HasVisual(id)) return _game.GetVisualGlb(id);
            return _game.LocalGameFile(source) is { } local ? ModelGlb(local) : null;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not prepare the model {node.Str("Name")}: {e.Message}");
            return null;
        }
    }

    /// <summary>The pieces a whole character (a CharacterVisualBank record) is drawn from: its body first.</summary>
    private List<string> CharacterGlbs(string pak, Dictionary<string, Node> bank, string characterVisualId)
    {
        var node = bank.GetValueOrDefault(characterVisualId) ?? _game.BankNode(characterVisualId);
        var parts = new List<string>();
        if (node == null) return parts;
        var ids = new List<string>();
        if (node.Str("BodySetVisual") is { Length: > 0 } body) ids.Add(body);
        ids.AddRange(node.Kids("Slots").Where(s => s.Str("Slot") != "Private Parts").Select(s => s.Str("VisualResource") ?? "").Where(v => v.Length > 0));
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
            if (VisualGlb(pak, bank, id) is { } glb && !parts.Contains(glb)) parts.Add(glb);
        return parts;
    }

    private static PreviewInfo Show(List<string> parts, string nothing)
    {
        if (parts.Count == 0) return new PreviewInfo { Message = nothing };
        var info = new PreviewInfo { BodyUrl = CacheUrl(parts[0]) };
        info.ExtraUrls.AddRange(parts.Skip(1).Select(CacheUrl));
        return info;
    }

    /// <summary>A race of the mod as its character is drawn: the body of its first body option, with a head.</summary>
    public PreviewInfo RacePreview(string pak, string raceId)
    {
        _ = RequireState(pak);
        var bank = ModBank(pak);
        var templates = ModTemplates(pak);
        var root = FilesDir(pak);
        var presets = new List<Node>();
        var looks = new List<Node>();
        foreach (var file in Directory.EnumerateFiles(root, "*.lsx", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith("CharacterCreation", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var resource = LoadDefinition(file);
                presets.AddRange(resource.Regions.Values.SelectMany(r => r.Descendants("CharacterCreationPreset")));
                looks.AddRange(resource.Regions.Values.SelectMany(r => r.Descendants("CharacterCreationAppearanceVisual")));
            }
            catch (Exception e) { Console.Error.WriteLine($"Skipping unreadable {file}: {e.Message}"); }
        }
        bool OfRace(Node n) => string.Equals(n.Str("RaceUUID"), raceId, StringComparison.OrdinalIgnoreCase);
        var preset = presets.Where(OfRace).OrderBy(p => p.Str("BodyType")).ThenBy(p => p.Str("BodyShape")).FirstOrDefault();
        if (preset == null) return new PreviewInfo { Message = "The mod gives this race no body option of its own to show." };

        // the character template of that body option, and through it the character it is drawn as
        string? Template(string? id, string attribute)
        {
            for (var n = 0; id != null && n < 16; n++)
            {
                if (templates.TryGetValue(id, out var own))
                {
                    if (own.Str(attribute) is { Length: > 0 } value) return value;
                    id = own.Str("ParentTemplateId");
                    continue;
                }
                return _game.CharacterTemplateValue(id, attribute);
            }
            return null;
        }
        var characterVisual = Template(preset.Str("RootTemplate"), "CharacterVisualResourceID");
        var parts = characterVisual == null ? new List<string>() : CharacterGlbs(pak, bank, characterVisual);
        // a head, when the body option does not bring one: the first the mod offers this race for that body
        var head = looks.Where(OfRace).FirstOrDefault(l => l.Str("SlotName") == "Head" && l.Str("BodyType") == preset.Str("BodyType") && l.Str("BodyShape") == preset.Str("BodyShape"))
                   ?? looks.Where(OfRace).FirstOrDefault(l => l.Str("SlotName") == "Head");
        if (head?.Str("VisualResource") is { Length: > 0 } headId && VisualGlb(pak, bank, headId) is { } headGlb && !parts.Contains(headGlb)) parts.Add(headGlb);
        return Show(parts, "No model of this race could be read from the mod or the game.");
    }

    /// <summary>The model behind an entry of the mod (a model, or a whole character), or behind a model file of it.</summary>
    public PreviewInfo EntryPreview(string pak, string? id, string? path)
    {
        _ = RequireState(pak);
        if (!string.IsNullOrEmpty(path))
        {
            var file = Resolve(pak, path);
            if (!File.Exists(file) || !file.EndsWith(".gr2", StringComparison.OrdinalIgnoreCase)) throw new UserError("That is not a model file of the mod.");
            if (GameData.LeftOut(Path.GetFileNameWithoutExtension(file), null, path)) return new PreviewInfo { Message = "This model is not shown here." };
            return Show(new List<string> { ModelGlb(file) }, "");
        }
        var parts = (id ?? "").Split('|');
        if (parts.Length < 4 || parts[0] != "rec") return new PreviewInfo { Message = "Nothing to show for this entry." };
        var resource = LoadDefinition(Resolve(pak, parts[1]));
        var index = int.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture);
        var node = Records(resource).FirstOrDefault(r => r.Region == parts[2] && r.Index == index).Node;
        var recordId = node?.Str("ID");
        if (node == null || string.IsNullOrEmpty(recordId)) return new PreviewInfo { Message = "Nothing to show for this entry." };
        var bank = ModBank(pak);
        if (parts[2] == "CharacterVisualBank") return Show(CharacterGlbs(pak, bank, recordId), "None of this character's pieces could be read.");
        if (parts[2] == "VisualBank")
            return Show(VisualGlb(pak, bank, recordId) is { } glb ? new List<string> { glb } : new List<string>(), "This model could not be read, or is not shown here.");
        return new PreviewInfo { Message = "Nothing to show for this entry." };
    }
}
