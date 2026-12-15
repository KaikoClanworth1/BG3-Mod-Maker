using LSLib.Granny.Model;
using LSLib.LS;
using LSLib.LS.Enums;

namespace ModMaker;

/// <summary>
/// Read-only view over the game's .pak files (and installed mod paks), resolved by load priority
/// the same way the game does: a file in a higher-priority pak overrides the same path in a lower one.
/// </summary>
public class GameFiles : IDisposable
{
    // Paks that never contain anything a clothing mod needs; skipping them keeps start-up fast.
    private static readonly string[] SkipPrefixes =
    {
        "Textures", "VirtualTextures", "SharedSounds", "SharedSoundBanks", "Gustav_Video", "Gustav_NavCloud",
        "Gustav_Textures", "LowTex", "Effects", "Engine", "EngineShaders", "PsoCache", "DiceSet", "Assets",
        "GamePlatform", "Icons", "Materials", "Voice", "Localization"
    };

    private readonly List<Package> _packages = new();
    private readonly IGameBytes _game;
    private readonly Dictionary<string, GameEntry> _files = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Which pak each resolved file came from, for telling stock content from modded content.</summary>
    private readonly Dictionary<string, string> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _modPaks = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> Paths => _files.Keys;

    public GameFiles(IGameBytes game, string? userModsDir)
    {
        _game = game;
        var paks = new List<(string Path, bool IsMod)>();
        foreach (var pak in game.List("Data").Where(p => p.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)))
        {
            var name = Path.GetFileNameWithoutExtension(pak);
            // "Textures_1.pak" style files are continuation parts of a multi-part archive.
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"_\d+$")) continue;
            if (SkipPrefixes.Any(p => name.Equals(p, StringComparison.OrdinalIgnoreCase) ||
                                      (p == "DiceSet" && name.StartsWith(p, StringComparison.OrdinalIgnoreCase))))
                continue;
            paks.Add((pak, false));
        }
        if (userModsDir != null && Directory.Exists(userModsDir))
        {
            foreach (var pak in Directory.GetFiles(userModsDir, "*.pak")) paks.Add((pak, true));
        }

        // The game's own archives are read through the game's byte source (which may be the user's browser);
        // installed mods are files of this computer and can be of any archive version, so LSLib reads those.
        var loaded = new List<(int Priority, List<GameEntry> Files, bool IsMod, string Path)>();
        foreach (var (path, isMod) in paks)
        {
            try
            {
                if (isMod)
                {
                    var pkg = new PackageReader().Read(path);
                    _packages.Add(pkg);
                    loaded.Add((pkg.Metadata.Priority, pkg.Files.Select(f => (GameEntry)new LslibEntry(f)).ToList(), true, path));
                }
                else
                {
                    var pak = PakFile.Open(game, path);
                    loaded.Add((pak.Priority, pak.Files.Cast<GameEntry>().ToList(), false, path));
                }
            }
            catch (UserError) { throw; } // the game's files could not be fetched: say so instead of reading half a game
            catch (Exception e)
            {
                // A broken third-party pak must not stop the tool from reading the game.
                Console.Error.WriteLine($"Skipping unreadable pak {path}: {e.Message}");
            }
        }

        // Stock paks by header priority, then mod paks on top (mods override the game).
        foreach (var (_, files, isMod, path) in loaded.OrderBy(l => l.IsMod).ThenBy(l => l.Priority))
        {
            if (isMod) _modPaks.Add(path);
            foreach (var file in files)
            {
                if (file.IsDeletion)
                {
                    _files.Remove(file.Name);
                    continue;
                }
                _files[file.Name] = file;
                _sources[file.Name] = path;
            }
        }
    }

    public bool Exists(string path) => _files.ContainsKey(Norm(path));

    /// <summary>True when the winning copy of this file comes from a pak in the user's Mods folder.</summary>
    public bool IsFromMod(string path) => _sources.TryGetValue(Norm(path), out var src) && _modPaks.Contains(src);

    public string SourcePak(string path) => _sources.TryGetValue(Norm(path), out var src) ? Path.GetFileName(src) : "";

    public IEnumerable<string> Find(Func<string, bool> predicate) => _files.Keys.Where(predicate);

    public Stream Open(string path)
    {
        if (!_files.TryGetValue(Norm(path), out var file)) throw new FileNotFoundException($"Not found in game files: {path}");
        return new MemoryStream(file.Read(), false);
    }

    public byte[] ReadAllBytes(string path)
    {
        if (!_files.TryGetValue(Norm(path), out var file)) throw new FileNotFoundException($"Not found in game files: {path}");
        return file.Read();
    }

    public string ReadAllText(string path) => System.Text.Encoding.UTF8.GetString(ReadAllBytes(path)).TrimStart('﻿');

    /// <summary>Load an .lsx or .lsf resource into LSLib's node tree.</summary>
    public Resource LoadResource(string path)
    {
        var format = ResourceUtils.ExtensionToResourceFormat(path);
        // LSF needs a seekable stream; pak streams are forward-only.
        using var ms = new MemoryStream(ReadAllBytes(path));
        return ResourceUtils.LoadResource(ms, format, ResourceLoadParameters.FromGameVersion(Game.BaldursGate3));
    }

    public void ExtractTo(string path, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var src = Open(path);
        using var dst = File.Create(destination);
        src.CopyTo(dst);
    }

    private static string Norm(string path) => path.Replace('\\', '/');

    public void Dispose()
    {
        foreach (var p in _packages) p.Dispose();
    }
}

public static class NodeExtensions
{
    private static readonly NodeSerializationSettings GuidSettings = new();

    /// <summary>GUID attribute value from its textual form, matching how LSLib stores GUIDs in memory.</summary>
    public static object ParseGuid(string text) => NodeAttribute.ParseFromString(text, AttributeType.UUID, true);

    public static string? Str(this Node node, string attribute) =>
        node.Attributes.TryGetValue(attribute, out var a) ? a.Value switch
        {
            null => null,
            TranslatedString ts => ts.Handle,
            // LSLib keeps GUIDs byte-swapped in memory; AsString gives the form the game files show.
            Guid => a.AsString(GuidSettings),
            var v => v.ToString()
        } : null;

    public static IEnumerable<Node> Kids(this Node node, string name) =>
        node.Children.TryGetValue(name, out var list) ? list : Enumerable.Empty<Node>();

    /// <summary>All descendants with the given node name, depth-first.</summary>
    public static IEnumerable<Node> Descendants(this Node node, string name)
    {
        foreach (var group in node.Children)
        {
            foreach (var child in group.Value)
            {
                if (child.Name == name) yield return child;
                foreach (var d in child.Descendants(name)) yield return d;
            }
        }
    }
}

/// <summary>GR2 &lt;-&gt; glTF conversion through LSLib with the settings BG3 expects.</summary>
public static partial class ModelConverter
{
    private static ExporterOptions Bg3Options()
    {
        var o = new ExporterOptions();
        o.LoadGameSettings(Game.BaldursGate3);
        // A triangle whose UVs collapse to a line has no defined tangent. LSLib's own tools skip such
        // triangles by default instead of refusing the whole mesh; do the same.
        o.IgnoreUVNaN = true;
        return o;
    }

    /// <summary>Game GR2 (mesh, skeleton or animation) to GLB for Blender and the 3D preview.</summary>
    /// <param name="skeletonGr2">Skeleton to attach when the source has none (animation-only files).</param>
    /// <param name="dropLods">Leave out the lower-detail copies (meshes named *_LOD1..n) the game stores in the same file.</param>
    public static void Gr2ToGlb(string gr2Path, string glbPath, string? skeletonGr2 = null, bool dropLods = false)
    {
        using var prof_ = Prof.Time("Gr2ToGlb");
        Directory.CreateDirectory(Path.GetDirectoryName(glbPath)!);
        var o = Bg3Options();
        if (dropLods)
        {
            var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
            bool IsLod(Mesh m) => System.Text.RegularExpressions.Regex.IsMatch(m.Name ?? "", @"_LOD\d+$");
            if (root.Meshes != null && root.Meshes.Any(m => !IsLod(m)))
            {
                root.Meshes.RemoveAll(IsLod);
                foreach (var model in root.Models ?? new())
                    model.MeshBindings?.RemoveAll(b => IsLod(b.Mesh));
            }
            o.Input = root;
        }
        else
        {
            o.InputPath = gr2Path;
        }
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = glbPath;
        o.OutputFormat = ExportFormat.GLB;
        if (skeletonGr2 != null)
        {
            o.ConformGR2Path = skeletonGr2;
            o.ConformSkeletonsCopy = true;
            o.ConformModels = false;
            o.ConformMeshBoneBindings = false;
        }
        new Exporter { Options = o }.Export();
    }

    /// <summary>
    /// Blender's GLB to a game-ready GR2. The skeleton is replaced by the game's own so bone
    /// transforms are exactly what the engine animates, whatever Blender did to bone axes.
    /// </summary>
    public static void GlbToGr2(string glbPath, string gr2Path, string skeletonGr2)
    {
        using var prof_ = Prof.Time("GlbToGr2");
        Directory.CreateDirectory(Path.GetDirectoryName(gr2Path)!);
        var o = Bg3Options();
        o.InputPath = glbPath;
        o.InputFormat = ExportFormat.GLB;
        o.OutputPath = gr2Path;
        o.OutputFormat = ExportFormat.GR2;
        o.ConformGR2Path = skeletonGr2;
        o.ConformSkeletonsCopy = true;
        o.ConformModels = false;
        o.ConformMeshBoneBindings = false;
        new Exporter { Options = o }.Export();
        FinishShapeKeys(gr2Path);
    }

    /// <summary>
    /// Load a GR2 and write it again. Vertices that only became identical when the first write
    /// quantised them are merged on the way, which LSLib's glTF exporter needs.
    /// </summary>
    public static void Rewrite(string gr2Path)
    {
        using var prof_ = Prof.Time("gr2 Rewrite");
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        // loaded here rather than by path, so the tangent frames can be kept as they are (see KeepVertexFrames)
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        KeepVertexFrames(root);
        PrepareFramesForSaving(root, null);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
    }

    /// <summary>
    /// GR2 to GLB for the preview, tolerant of meshes that hold identical vertices. LSLib's glTF
    /// exporter merges such vertices but keeps the old triangle indices, which then point past the
    /// end; merging them here first avoids that. The GR2 on disk is left as it is.
    /// </summary>
    /// <param name="lightShapeKeys">Write the shape keys ourselves, each as only the vertices it moves. LSLib's
    /// exporter sets a value for every vertex of every shape key (and their normals and tangents, which in a
    /// game file are not changes at all): on a face with hundreds of shape keys that took most of a conversion
    /// and gave a file of hundreds of megabytes.</param>
    public static void Gr2ToPreviewGlb(string gr2Path, string glbPath, bool lightShapeKeys = true)
    {
        using var prof_ = Prof.Time("Gr2ToPreviewGlb");
        Directory.CreateDirectory(Path.GetDirectoryName(glbPath)!);
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        foreach (var mesh in root.Meshes ?? new())
        {
            var verts = mesh.PrimaryVertexData.Vertices;
            var topology = mesh.PrimaryTopology;
            var indices = topology.Indices ?? topology.Indices16?.Select(i => (int)i).ToList();
            if (indices == null) continue;
            var seen = new Dictionary<(OpenTK.Mathematics.Vector3, OpenTK.Mathematics.Vector3, OpenTK.Mathematics.Vector3,
                OpenTK.Mathematics.Vector2, OpenTK.Mathematics.Vector2, uint, uint), int>();
            var remap = new int[verts.Count];
            var kept = new List<Vertex>(verts.Count);
            for (var i = 0; i < verts.Count; i++)
            {
                var v = verts[i];
                var key = (v.Position, v.Normal, v.Tangent, v.TextureCoordinates0, v.TextureCoordinates1,
                    (uint)(v.BoneWeights.A | v.BoneWeights.B << 8 | v.BoneWeights.C << 16 | v.BoneWeights.D << 24),
                    (uint)(v.BoneIndices.A | v.BoneIndices.B << 8 | v.BoneIndices.C << 16 | v.BoneIndices.D << 24));
                if (!seen.TryGetValue(key, out var at))
                {
                    at = kept.Count;
                    seen[key] = at;
                    kept.Add(v);
                }
                remap[i] = at;
            }
            if (kept.Count == verts.Count) continue;
            // shape keys say, per vertex, which move applies to it: that list follows the merge
            foreach (var target in mesh.MorphTargets ?? new())
            {
                var set = target.VertexData?.VertexAnnotationSets?.FirstOrDefault(s => s.Name == "BlendShapeIndexMapping");
                if (set?.VertexAnnotations is not List<ushort> map || map.Count != verts.Count) continue;
                var merged = new ushort[kept.Count];
                for (var i = verts.Count - 1; i >= 0; i--) merged[remap[i]] = map[i];
                set.VertexAnnotations = merged.ToList();
            }
            mesh.PrimaryVertexData.Vertices = kept;
            topology.Indices = indices.Select(i => remap[i]).ToList();
            topology.Indices16 = null;
        }

        // Shape keys taken out of the model before LSLib writes it, to be written back below.
        var shapes = new Dictionary<string, (List<OpenTK.Mathematics.Vector3> Points, List<(string Name, float Scale, List<(int Vertex, OpenTK.Mathematics.Vector3 Move)> Moves)> Keys)>();
        if (lightShapeKeys)
        {
            foreach (var mesh in root.Meshes ?? new())
            {
                if (mesh.MorphTargets is not { Count: > 0 } targets || string.IsNullOrEmpty(mesh.Name)) continue;
                var verts = mesh.PrimaryVertexData.Vertices;
                var keys = new List<(string, float, List<(int, OpenTK.Mathematics.Vector3)>)>();
                foreach (var target in targets)
                {
                    var sets = target.VertexData?.VertexAnnotationSets;
                    if (target.DataIsDeltas != 1 || sets == null || sets.Count != 2 ||
                        sets[0].VertexAnnotations is not List<float> scale || sets[1].VertexAnnotations is not List<ushort> map || map.Count != verts.Count)
                        throw new InvalidDataException($"Shape key {target.ScalarName} of {mesh.Name} is stored in a way the light preview does not read.");
                    var deltas = target.VertexData!.Vertices;
                    var moves = new List<(int, OpenTK.Mathematics.Vector3)>();
                    for (var i = 0; i < map.Count; i++)
                    {
                        var move = deltas[map[i]].Position;
                        if (move.X != 0f || move.Y != 0f || move.Z != 0f) moves.Add((i, move));
                    }
                    keys.Add((target.ScalarName ?? "", scale.Count > 0 ? scale[0] : 1f, moves));
                }
                if (!shapes.TryAdd(mesh.Name, (verts.Select(v => v.Position).ToList(), keys)))
                    throw new InvalidDataException($"Two meshes are named {mesh.Name}.");
                mesh.MorphTargets = null;
            }
        }

        var o = Bg3Options();
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = glbPath;
        o.OutputFormat = ExportFormat.GLB;
        new Exporter { Options = o }.Export();
        if (shapes.Count > 0) AddShapeKeysToGlb(glbPath, shapes);
    }

    /// <summary>
    /// Shape keys written into a .glb the way LSLib writes them (targets on the mesh, their names in the mesh's
    /// extras, each one's scale as its weight), but each as glTF "sparse" data: only the vertices it moves.
    /// </summary>
    private static void AddShapeKeysToGlb(string glbPath,
        Dictionary<string, (List<OpenTK.Mathematics.Vector3> Points, List<(string Name, float Scale, List<(int Vertex, OpenTK.Mathematics.Vector3 Move)> Moves)> Keys)> shapes)
    {
        using var prof_ = Prof.Time("glb AddShapeKeys");
        var (json, bin) = ReadGlb(glbPath);
        var accessors = json["accessors"]!.AsArray();
        var views = json["bufferViews"]!.AsArray();
        using var output = new MemoryStream();
        output.Write(bin, 0, bin.Length);
        void Pad() { while (output.Length % 4 != 0) output.WriteByte(0); }
        var done = 0;
        foreach (var mesh in json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            var name = (string?)mesh?["name"] ?? "";
            if (!shapes.TryGetValue(name, out var shape)) continue;
            var prims = mesh!["primitives"]!.AsArray();
            if (prims.Count != 1 || (int?)prims[0]?["attributes"]?["POSITION"] is not { } posIndex)
                throw new InvalidDataException($"{name} was written in more than one piece.");
            // The exported vertices have to be the model's own, in the same order, or the moves would land on other vertices.
            var pos = ReadAccessor(json, bin, posIndex);
            if (pos.Length != shape.Points.Count * 3) throw new InvalidDataException($"{name}: {pos.Length / 3} vertices written, {shape.Points.Count} in the model.");
            for (var i = 0; i < shape.Points.Count; i++)
            {
                var q = shape.Points[i];
                if (Math.Abs(pos[i * 3] - q.X) > 1e-4 || Math.Abs(pos[i * 3 + 1] - q.Y) > 1e-4 || Math.Abs(pos[i * 3 + 2] - q.Z) > 1e-4)
                    throw new InvalidDataException($"{name}: vertex {i} was written somewhere else than it is in the model.");
            }

            var targets = new System.Text.Json.Nodes.JsonArray();
            var names = new System.Text.Json.Nodes.JsonArray();
            var weights = new System.Text.Json.Nodes.JsonArray();
            foreach (var (keyName, scale, moves) in shape.Keys)
            {
                float[] min = { 0f, 0f, 0f }, max = { 0f, 0f, 0f }; // the vertices that do not move count too
                foreach (var (_, m) in moves)
                {
                    min[0] = Math.Min(min[0], m.X); min[1] = Math.Min(min[1], m.Y); min[2] = Math.Min(min[2], m.Z);
                    max[0] = Math.Max(max[0], m.X); max[1] = Math.Max(max[1], m.Y); max[2] = Math.Max(max[2], m.Z);
                }
                var accessor = new System.Text.Json.Nodes.JsonObject
                {
                    ["componentType"] = 5126, ["count"] = shape.Points.Count, ["type"] = "VEC3",
                    ["min"] = new System.Text.Json.Nodes.JsonArray(min[0], min[1], min[2]),
                    ["max"] = new System.Text.Json.Nodes.JsonArray(max[0], max[1], max[2]),
                };
                if (moves.Count > 0)
                {
                    Pad();
                    var at = (int)output.Length;
                    foreach (var (vertex, _) in moves) output.Write(BitConverter.GetBytes((uint)vertex));
                    views.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = at, ["byteLength"] = moves.Count * 4 });
                    var indexView = views.Count - 1;
                    at = (int)output.Length;
                    foreach (var (_, m) in moves)
                    {
                        output.Write(BitConverter.GetBytes(m.X));
                        output.Write(BitConverter.GetBytes(m.Y));
                        output.Write(BitConverter.GetBytes(m.Z));
                    }
                    views.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = at, ["byteLength"] = moves.Count * 12 });
                    accessor["sparse"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["count"] = moves.Count,
                        ["indices"] = new System.Text.Json.Nodes.JsonObject { ["bufferView"] = indexView, ["componentType"] = 5125 },
                        ["values"] = new System.Text.Json.Nodes.JsonObject { ["bufferView"] = views.Count - 1 },
                    };
                }
                accessors.Add(accessor);
                targets.Add(new System.Text.Json.Nodes.JsonObject { ["POSITION"] = accessors.Count - 1 });
                names.Add(keyName);
                weights.Add(scale);
            }
            prims[0]!["targets"] = targets;
            mesh["weights"] = weights;
            var extras = mesh["extras"] as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
            extras["targetNames"] = names;
            mesh["extras"] = extras;
            done++;
        }
        if (done != shapes.Count) throw new InvalidDataException("A mesh with shape keys is missing from the written file.");
        Pad();
        json["buffers"]![0]!["byteLength"] = (int)output.Length;
        WriteGlb(glbPath, json, output.ToArray());
    }

    /// <summary>
    /// Write a copy of a GR2 that holds only some of its meshes. The game draws every mesh of the file
    /// a visual points at, in order, so parts that are separate visuals need separate files.
    /// </summary>
    public static void CopyMeshes(string gr2Path, string outPath, Func<string, bool> keep)
    {
        using var prof_ = Prof.Time("gr2 CopyMeshes");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        root.Meshes?.RemoveAll(m => !keep(m.Name ?? ""));
        foreach (var model in root.Models ?? new())
            model.MeshBindings?.RemoveAll(b => !keep(b.Mesh?.Name ?? ""));
        var o = Bg3Options();
        KeepVertexFrames(root);
        PrepareFramesForSaving(root, null);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = outPath;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
    }

    /// <summary>
    /// Adds copies of meshes to a GR2 under other names: the same vertices, triangles, bones and shape keys,
    /// in the same place. Each copy can then wear a material of its own. Cloth meshes are left alone (a copy
    /// would not be part of the cloth). Returns, per mesh, the names of its copies that are in the file.
    /// </summary>
    public static Dictionary<string, List<string>> CloneMeshes(string gr2Path, Func<string, IReadOnlyList<string>?> copiesOf)
    {
        var made = new Dictionary<string, List<string>>();
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var meshes = root.Meshes ?? new();
        var cloth = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try { foreach (var link in ClothLinks(gr2Path)) { cloth.Add(link.Visible); cloth.Add(link.Physics); } }
        catch (Exception e) { Console.Error.WriteLine($"Could not read the cloth pairs of {gr2Path}: {e.Message}"); }
        var shallow = typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        VertexData Own(VertexData data)
        {
            // its own vertices: steps that walk every mesh of a file must not meet the same vertex twice
            var copy = (VertexData)shallow.Invoke(data, null)!;
            copy.Vertices = data.Vertices.Select(v => v.Clone()).ToList();
            copy.Deduplicator = null;
            return copy;
        }
        var added = false;
        foreach (var mesh in meshes.ToList())
        {
            var name = mesh.Name ?? "";
            var names = copiesOf(name);
            if (names == null || names.Count == 0 || IsPhysicsMesh(name) || cloth.Contains(name)) continue;
            var list = made[name] = new List<string>();
            foreach (var twinName in names)
            {
                list.Add(twinName);
                if (meshes.Any(m => m.Name == twinName)) continue; // the file was prepared before
                var twin = (Mesh)shallow.Invoke(mesh, null)!;
                twin.Name = twinName;
                twin.PrimaryVertexData = Own(mesh.PrimaryVertexData);
                twin.MorphTargets = mesh.MorphTargets?.Select(t =>
                {
                    var target = (MorphTarget)shallow.Invoke(t, null)!;
                    target.VertexData = Own(t.VertexData);
                    return target;
                }).ToList();
                meshes.Add(twin);
                foreach (var model in root.Models ?? new())
                    if (model.MeshBindings?.Any(b => b.Mesh == mesh) == true) model.MeshBindings.Add(new MeshBinding { Mesh = twin });
                added = true;
            }
        }
        if (!added) return made;
        root.Meshes = meshes;
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        PrepareFramesForSaving(root, null);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
        return made;
    }

    /// <summary>
    /// Copy a GLB keeping only some of its meshes (the others stay in the file's buffers but are no
    /// longer attached to any node, so importers skip them).
    /// </summary>
    public static int KeepMeshes(string glbIn, string glbOut, Func<string, bool> keep)
    {
        using var prof_ = Prof.Time("glb KeepMeshes");
        var (json, bin) = ReadGlb(glbIn);
        var meshes = json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray();
        var kept = 0;
        var nodes = json["nodes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray();
        var dropped = new HashSet<int>();
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] is not System.Text.Json.Nodes.JsonObject o || (int?)o["mesh"] is not { } index) continue;
            var name = (string?)meshes[index]?["name"] ?? (string?)o["name"] ?? "";
            if (keep(name)) { kept++; continue; }
            o.Remove("mesh");
            o.Remove("skin");
            // An empty leftover node next to the bones confuses the converter's search for the root
            // bone, so a node with nothing under it is unhooked from the scene altogether.
            if (o["children"] is not System.Text.Json.Nodes.JsonArray { Count: > 0 }) dropped.Add(i);
        }
        if (dropped.Count > 0)
        {
            void Unhook(System.Text.Json.Nodes.JsonArray? list)
            {
                if (list == null) return;
                for (var i = list.Count - 1; i >= 0; i--)
                    if ((int?)list[i] is { } n && dropped.Contains(n)) list.RemoveAt(i);
            }
            foreach (var node in nodes) Unhook(node?["children"]?.AsArray());
            foreach (var scene in json["scenes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray()) Unhook(scene?["nodes"]?.AsArray());
        }
        WriteGlb(glbOut, json, bin);
        return kept;
    }

    /// <summary>
    /// Mark each vertex of a race's own body with the body region it belongs to (torso, thighs, hands…),
    /// copied from the nearest point of the stock base body. The game keeps this number in the green
    /// vertex colour and cuts the regions a worn item covers, so skin does not poke through clothes.
    /// A vertex is first carried bone by bone from the race's skeleton to the stock one, so a body with
    /// other proportions still lands on the right part of the stock body.
    /// </summary>
    /// <returns>How many vertices were marked; 0 when the stock file carries no regions.</returns>
    /// <param name="chosen">Areas set by hand in Blender: points (Blender x, y, z, region). When given, each
    /// vertex takes the region of the nearest of these instead of the stock body's.</param>
    /// <param name="whole">For a mesh that is one area as a whole (a private part): its mark, else null.</param>
    public static int PaintBodyRegions(string glbIn, string stockGlb, string glbOut, Func<string, bool> paint,
        IReadOnlyList<float[]>? chosen = null, Func<string, byte?>? whole = null)
    {
        using var prof_ = Prof.Time("glb PaintBodyRegions");
        // Blender is Z-up, the file Y-up: (x, y, z) -> (x, z, -y).
        var chosenPoints = chosen?.Where(c => c.Length >= 4).Select(c => new System.Numerics.Vector3(c[0], c[2], -c[1])).ToList();
        var chosenRegions = chosen?.Where(c => c.Length >= 4).Select(c => (byte)Math.Clamp((int)Math.Round(c[3]), 0, 255)).ToList();
        var byHand = chosenPoints is { Count: > 0 };
        static System.Numerics.Matrix4x4 Matrix(double[] f, int at) => new(
            (float)f[at], (float)f[at + 1], (float)f[at + 2], (float)f[at + 3],
            (float)f[at + 4], (float)f[at + 5], (float)f[at + 6], (float)f[at + 7],
            (float)f[at + 8], (float)f[at + 9], (float)f[at + 10], (float)f[at + 11],
            (float)f[at + 12], (float)f[at + 13], (float)f[at + 14], (float)f[at + 15]);

        // Where each stock bone sits, and every stock vertex with its region.
        var (sj, sb) = ReadGlb(stockGlb);
        var stockWorld = new Dictionary<string, System.Numerics.Matrix4x4>(StringComparer.OrdinalIgnoreCase);
        foreach (var skin in sj["skins"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            if ((int?)skin?["inverseBindMatrices"] is not { } ibmIndex) continue;
            var ibm = ReadAccessor(sj, sb, ibmIndex);
            var joints = skin!["joints"]!.AsArray();
            for (var k = 0; k < joints.Count; k++)
            {
                var name = (string?)sj["nodes"]![(int)joints[k]!]!["name"] ?? "";
                if (System.Numerics.Matrix4x4.Invert(Matrix(ibm, k * 16), out var world)) stockWorld.TryAdd(name, world);
            }
        }
        var stockPoints = new List<System.Numerics.Vector3>();
        var stockRegions = new List<byte>();
        foreach (var mesh in sj["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            foreach (var prim in mesh?["primitives"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            {
                var attrs = prim?["attributes"];
                if ((int?)attrs?["POSITION"] is not { } posIndex || (int?)attrs?["COLOR_0"] is not { } colIndex) continue;
                var pos = ReadAccessor(sj, sb, posIndex);
                var col = ReadAccessor(sj, sb, colIndex);
                var count = pos.Length / 3;
                var comps = count > 0 ? col.Length / count : 0;
                if (comps < 2) continue;
                for (var i = 0; i < count; i++)
                {
                    stockPoints.Add(new System.Numerics.Vector3((float)pos[i * 3], (float)pos[i * 3 + 1], (float)pos[i * 3 + 2]));
                    stockRegions.Add((byte)Math.Clamp((int)Math.Round(col[i * comps + 1] * 255.0), 0, 255));
                }
            }
        }
        if (!byHand && (stockPoints.Count == 0 || stockRegions.All(r => r == 0))) return 0;
        if (byHand)
        {
            stockPoints = chosenPoints!;
            stockRegions = chosenRegions!;
        }

        var (json, bin) = ReadGlb(glbIn);
        var bytes = new List<byte>(bin);
        var views = json["bufferViews"]!.AsArray();
        var accessors = json["accessors"]!.AsArray();
        var meshes = json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray();
        var done = new HashSet<int>();
        var marked = 0;

        void Pad()
        {
            while (bytes.Count % 4 != 0) bytes.Add(0);
        }

        // A copy of one vertex attribute with its values in a new order (and some of them repeated).
        int Reorder(int accessorIndex, List<int> order)
        {
            var accessor = accessors[accessorIndex]!;
            var view = views[(int)accessor["bufferView"]!]!;
            var comps = (string)accessor["type"]! switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => 1 };
            var size = (int)accessor["componentType"]! switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
            var element = size * comps;
            var stride = (int?)view["byteStride"] ?? element;
            var begin = ((int?)view["byteOffset"] ?? 0) + ((int?)accessor["byteOffset"] ?? 0);
            Pad();
            var at = bytes.Count;
            foreach (var from in order)
                for (var b = 0; b < element; b++)
                    bytes.Add(bin[begin + from * stride + b]);
            views.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = at, ["byteLength"] = bytes.Count - at });
            var copy = accessor.DeepClone().AsObject();
            copy["bufferView"] = views.Count - 1;
            copy.Remove("byteOffset");
            copy["count"] = order.Count;
            accessors.Add(copy);
            return accessors.Count - 1;
        }
        foreach (var node in json["nodes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            if ((int?)node?["mesh"] is not { } meshIndex || (int?)node?["skin"] is not { } skinIndex) continue;
            var meshName = (string?)meshes[meshIndex]?["name"] ?? (string?)node!["name"] ?? "";
            if (!paint(meshName) || !done.Add(meshIndex)) continue;
            var skin = json["skins"]![skinIndex]!;
            if ((int?)skin["inverseBindMatrices"] is not { } ibmIndex) continue;
            var ibm = ReadAccessor(json, bin, ibmIndex);
            var jointNames = skin["joints"]!.AsArray().Select(j => (string?)json["nodes"]![(int)j!]!["name"] ?? "").ToList();
            foreach (var prim in meshes[meshIndex]!["primitives"]!.AsArray())
            {
                var attrs = prim!["attributes"]!.AsObject();
                if ((int?)attrs["POSITION"] is not { } posIndex || (int?)attrs["JOINTS_0"] is not { } jointIndex ||
                    (int?)attrs["WEIGHTS_0"] is not { } weightIndex) continue;
                var pos = ReadAccessor(json, bin, posIndex);
                var joints = ReadAccessor(json, bin, jointIndex);
                var weights = ReadAccessor(json, bin, weightIndex);
                var count = pos.Length / 3;
                var regions = new byte[count];
                for (var i = 0; i < count; i++)
                {
                    var p = new System.Numerics.Vector3((float)pos[i * 3], (float)pos[i * 3 + 1], (float)pos[i * 3 + 2]);
                    var sum = System.Numerics.Vector3.Zero;
                    var total = 0f;
                    for (var k = 0; k < 4; k++)
                    {
                        var w = (float)weights[i * 4 + k];
                        var j = (int)joints[i * 4 + k];
                        if (w <= 0f || j < 0 || j >= jointNames.Count || !stockWorld.TryGetValue(jointNames[j], out var world)) continue;
                        var local = System.Numerics.Vector3.Transform(p, Matrix(ibm, j * 16));
                        sum += System.Numerics.Vector3.Transform(local, world) * w;
                        total += w;
                    }
                    // Areas chosen by hand are given where the vertices are; the stock body's are looked up
                    // where the vertex would sit on the stock skeleton.
                    var q = byHand ? p : total > 0f ? sum / total : p;
                    var best = 0;
                    var bestDistance = float.MaxValue;
                    for (var s = 0; s < stockPoints.Count; s++)
                    {
                        var d = System.Numerics.Vector3.DistanceSquared(q, stockPoints[s]);
                        if (d < bestDistance) { bestDistance = d; best = s; }
                    }
                    regions[i] = stockRegions[best];
                    marked++;
                }
                if (whole?.Invoke(meshName) is { } one) Array.Fill(regions, one);

                // The game hides an area by collapsing its vertices onto one point. A triangle with corners
                // in two areas would be stretched to that point as a spike, so, as on the game's own bodies,
                // every triangle has to lie in one area: where areas meet, the vertices are doubled, one
                // copy for each side.
                var source = Enumerable.Range(0, count).ToList(); // each vertex of the result -> the one it copies
                var marks = regions.ToList();
                if ((int?)prim["indices"] is { } indexAccessor && ((int?)prim["mode"] ?? 4) == 4)
                {
                    var index = ReadAccessor(json, bin, indexAccessor).Select(v => (int)v).ToArray();
                    var copies = new Dictionary<(int Vertex, byte Mark), int>();
                    var split = false;
                    for (var t = 0; t + 2 < index.Length; t += 3)
                    {
                        byte a = regions[index[t]], b = regions[index[t + 1]], c = regions[index[t + 2]];
                        if (a == b && b == c) continue;
                        // Every triangle on a border goes to the same side of it, so the border is the clean
                        // line of the edge loop rather than a zigzag: the side that is further out on the
                        // body, which is also the one more likely to stay visible.
                        var mark = BorderRank(a) <= BorderRank(b) ? a : b;
                        if (BorderRank(c) < BorderRank(mark)) mark = c;
                        for (var k = 0; k < 3; k++)
                        {
                            var v = index[t + k];
                            if (regions[v] == mark) continue;
                            if (!copies.TryGetValue((v, mark), out var copy))
                            {
                                copy = source.Count;
                                source.Add(v);
                                marks.Add(mark);
                                copies[(v, mark)] = copy;
                            }
                            index[t + k] = copy;
                            split = true;
                        }
                    }
                    if (split)
                    {
                        foreach (var key in attrs.Select(x => x.Key).Where(k => !k.StartsWith("COLOR_")).ToList())
                            attrs[key] = Reorder((int)attrs[key]!, source);
                        // Shape keys hold one value per vertex too: a doubled vertex needs its copy in each of
                        // them, or the file no longer adds up and cannot be converted.
                        foreach (var target in prim["targets"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
                        {
                            if (target is not System.Text.Json.Nodes.JsonObject shape) continue;
                            foreach (var key in shape.Select(x => x.Key).ToList())
                                if ((int?)shape[key] is { } shapeAccessor && accessors[shapeAccessor]?["bufferView"] != null)
                                    shape[key] = Reorder(shapeAccessor, source);
                        }
                        Pad();
                        var indexStart = bytes.Count;
                        foreach (var v in index) bytes.AddRange(BitConverter.GetBytes((uint)v));
                        views.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = indexStart, ["byteLength"] = bytes.Count - indexStart });
                        accessors.Add(new System.Text.Json.Nodes.JsonObject
                        {
                            ["bufferView"] = views.Count - 1, ["componentType"] = 5125, ["count"] = index.Length, ["type"] = "SCALAR"
                        });
                        prim["indices"] = accessors.Count - 1;
                    }
                }

                Pad();
                var start = bytes.Count;
                foreach (var mark in marks)
                {
                    bytes.AddRange(BitConverter.GetBytes(0f));
                    bytes.AddRange(BitConverter.GetBytes(mark / 255f));
                    bytes.AddRange(BitConverter.GetBytes(0f));
                    bytes.AddRange(BitConverter.GetBytes(1f));
                }
                views.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = bytes.Count - start });
                accessors.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["bufferView"] = views.Count - 1, ["componentType"] = 5126, ["count"] = marks.Count, ["type"] = "VEC4"
                });
                foreach (var key in attrs.Select(a => a.Key).Where(k => k.StartsWith("COLOR_")).ToList()) attrs.Remove(key);
                attrs["COLOR_0"] = accessors.Count - 1;
            }
        }
        if (marked == 0) return 0;
        json["buffers"]![0]!["byteLength"] = bytes.Count;
        WriteGlb(glbOut, json, bytes.ToArray());
        return marked;
    }

    // Body areas from the ones that are rarely hidden and furthest out (no area, hands, feet) inwards to
    // the torso, by their mark in the game's table. A triangle on a border belongs to the first of its
    // corners' areas in this order.
    private static readonly byte[] BorderOrder = { 0, 95, 150, 58, 36, 15, 80, 65, 185, 30, 130, 110, 50 };

    private static int BorderRank(byte mark)
    {
        var at = Array.IndexOf(BorderOrder, mark);
        return at >= 0 ? at : BorderOrder.Length + mark;
    }

    /// <summary>
    /// The body areas a marked body file carries, as points in Blender's axes: x, y, z, mark. The add-on
    /// matches them to the body it has loaded to show what an item hides.
    /// </summary>
    public static List<float[]> ReadRegionPoints(string glb)
    {
        using var prof_ = Prof.Time("glb ReadRegionPoints");
        var (json, bin) = ReadGlb(glb);
        var points = new List<float[]>();
        foreach (var mesh in json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            foreach (var prim in mesh?["primitives"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            {
                var attrs = prim?["attributes"];
                if ((int?)attrs?["POSITION"] is not { } posIndex || (int?)attrs?["COLOR_0"] is not { } colIndex) continue;
                var pos = ReadAccessor(json, bin, posIndex);
                var col = ReadAccessor(json, bin, colIndex);
                var count = pos.Length / 3;
                var comps = count > 0 ? col.Length / count : 0;
                if (comps < 2) continue;
                for (var i = 0; i < count; i++)
                {
                    // The file is Y-up, Blender Z-up: (x, y, z) -> (x, -z, y).
                    points.Add(new[]
                    {
                        (float)pos[i * 3], -(float)pos[i * 3 + 2], (float)pos[i * 3 + 1],
                        (float)Math.Round(col[i * comps + 1] * 255.0)
                    });
                }
            }
        }
        return points;
    }

    /// <summary>
    /// A copy of a GLB without the vertex colours Blender exported. In the game's mesh files vertex
    /// colour is not colour: it holds the body-area marks and the cloth weights, which this app writes
    /// itself. Colour layers that come along from a model (painted colours, baked light, helper
    /// layers) would be read as such marks, and more layers than the game's format has room for stop
    /// the conversion altogether ("numCols").
    /// </summary>
    /// <returns>True when a copy was written; false when the file had no vertex colours.</returns>
    public static bool WithoutColors(string glbIn, string glbOut)
    {
        var (json, bin) = ReadGlb(glbIn);
        var removed = false;
        foreach (var mesh in json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            foreach (var prim in mesh?["primitives"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
                if (prim?["attributes"] is System.Text.Json.Nodes.JsonObject attrs)
                    foreach (var key in attrs.Select(a => a.Key).Where(k => k.StartsWith("COLOR_")).ToList())
                        removed |= attrs.Remove(key);
        if (!removed) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(glbOut)!);
        WriteGlb(glbOut, json, bin);
        return true;
    }

    /// <summary>Drop vertex colours from a GLB in place: they are shader data and only tint a preview.</summary>
    public static void StripColors(string glb)
    {
        using var prof_ = Prof.Time("glb StripColors");
        var (json, bin) = ReadGlb(glb);
        var removed = false;
        foreach (var mesh in json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            foreach (var prim in mesh?["primitives"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
                if (prim?["attributes"] is System.Text.Json.Nodes.JsonObject attrs)
                    foreach (var key in attrs.Select(a => a.Key).Where(k => k.StartsWith("COLOR_")).ToList())
                        removed |= attrs.Remove(key);
        if (removed) WriteGlb(glb, json, bin);
    }

    /// <summary>
    /// Give every bone a mesh hangs from the box of the vertices it moves. The game decides from these
    /// boxes whether a mesh is on screen. The converter leaves them empty for a mesh that follows one
    /// bone only (a face, eyes: no weights are stored), and such a mesh then vanishes whenever that
    /// bone's own position is outside the picture, as in a cutscene close-up of the head.
    /// </summary>
    public static int FixBoneBounds(string gr2Path)
    {
        using var prof_ = Prof.Time("gr2 FixBoneBounds");
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var skeleton = root.Skeletons?.FirstOrDefault();
        if (skeleton == null) return 0;
        var repaired = 0;
        foreach (var mesh in root.Meshes ?? new())
        {
            var bindings = mesh.BoneBindings;
            var verts = mesh.PrimaryVertexData?.Vertices;
            if (bindings == null || bindings.Count == 0 || verts == null || verts.Count == 0) continue;
            for (var i = 0; i < bindings.Count; i++)
            {
                var b = bindings[i];
                var empty = b.OBBMin == null || b.OBBMax == null || b.OBBMin.Zip(b.OBBMax).All(p => Math.Abs(p.First - p.Second) < 1e-6f);
                if (!empty) continue;
                var bone = skeleton.GetBoneByName(b.BoneName);
                if (bone?.InverseWorldTransform == null) continue;
                var m = bone.InverseWorldTransform;
                var inverse = new OpenTK.Mathematics.Matrix4(
                    m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
                var min = new OpenTK.Mathematics.Vector3(float.MaxValue);
                var max = new OpenTK.Mathematics.Vector3(float.MinValue);
                var count = 0;
                foreach (var v in verts)
                {
                    var moved = bindings.Count == 1;
                    for (var k = 0; k < Vertex.MaxBoneInfluences && !moved; k++)
                        moved = v.BoneWeights[k] > 0 && v.BoneIndices[k] == i;
                    if (!moved) continue;
                    var p = OpenTK.Mathematics.Vector3.TransformPosition(v.Position, inverse);
                    min = OpenTK.Mathematics.Vector3.ComponentMin(min, p);
                    max = OpenTK.Mathematics.Vector3.ComponentMax(max, p);
                    count++;
                }
                if (count == 0) continue;
                b.OBBMin = new[] { min.X, min.Y, min.Z };
                b.OBBMax = new[] { max.X, max.Y, max.Z };
                repaired++;
            }
            // A bone the mesh names but no vertex follows (its weights were too small to survive) keeps a box of
            // no size, which the game's own meshes never have. Seen on a hoodie that broke up into huge polygons in
            // some cutscenes while the shorts in the same file, without such bones, were fine (2026-12-01). Such
            // bones are taken off the mesh's list, and the vertices' bone numbers follow.
            if (bindings.Count > 1)
            {
                var used = new bool[bindings.Count];
                foreach (var v in verts)
                    for (var k = 0; k < Vertex.MaxBoneInfluences; k++)
                        if (v.BoneWeights[k] > 0 && v.BoneIndices[k] < used.Length) used[v.BoneIndices[k]] = true;
                if (used.Any(u => !u) && used.Any(u => u))
                {
                    var number = new int[bindings.Count];
                    var kept = new List<BoneBinding>();
                    for (var i = 0; i < bindings.Count; i++)
                    {
                        number[i] = kept.Count;
                        if (used[i]) kept.Add(bindings[i]);
                    }
                    foreach (var v in verts)
                    {
                        var first = -1;
                        for (var k = 0; k < Vertex.MaxBoneInfluences; k++)
                        {
                            if (v.BoneWeights[k] == 0) continue;
                            v.BoneIndices[k] = (byte)number[v.BoneIndices[k]];
                            if (first < 0) first = v.BoneIndices[k];
                        }
                        // an influence without weight names the vertex's first bone, as LSLib's own importer has it
                        for (var k = 0; k < Vertex.MaxBoneInfluences; k++)
                            if (v.BoneWeights[k] == 0) v.BoneIndices[k] = (byte)Math.Max(first, 0);
                    }
                    mesh.BoneBindings = kept;
                    repaired += bindings.Count - kept.Count;
                }
            }
        }
        if (repaired == 0) return 0;
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        PrepareFramesForSaving(root, null);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
        return repaired;
    }

    /// <summary>Move every vertex of a GR2's meshes by the same amount (the skeleton is left alone).</summary>
    public static void TranslateMeshes(string gr2Path, float x, float y, float z)
    {
        using var prof_ = Prof.Time("gr2 TranslateMeshes");
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var d = new OpenTK.Mathematics.Vector3(x, y, z);
        foreach (var mesh in root.Meshes ?? new())
            foreach (var v in mesh.PrimaryVertexData.Vertices) v.Position += d;
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        PrepareFramesForSaving(root, null);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
    }

    /// <summary>World position of a bone in a skeleton file's rest pose, or null.</summary>
    public static float[]? BonePosition(string gr2Path, string boneName)
    {
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var bones = root.Skeletons?.FirstOrDefault()?.Bones;
        if (bones == null) return null;
        foreach (var b in bones) b.UpdateWorldTransform(bones);
        var bone = bones.FirstOrDefault(b => b.Name == boneName);
        return bone == null ? null : new[] { bone.WorldTransform.M41, bone.WorldTransform.M42, bone.WorldTransform.M43 };
    }

    public const string OffsetSuffix = "_Offset";
    /// <summary>In front of a bone name in the joints: the numbers are a change (shift x, y, z and a turn w, x, y, z), not a place.</summary>
    public const string RelativePrefix = "+";

    /// <summary>
    /// A copy of a stock skeleton whose joints sit where a differently proportioned character has them,
    /// in a way stock animations respect. The game's animations carry a fixed position for every bone
    /// (the stock bone lengths), so simply moving a joint would be undone the moment an animation plays.
    /// Instead each moved bone gets a new parent, an "offset" bone no animation knows about: it stays
    /// at its rest position and shifts everything below it by the difference. Rotations still come from
    /// the animation; the spacing of the joints comes from this skeleton.
    /// </summary>
    /// <param name="joints">World position (GR2 space) wanted for each named bone; others keep their place relative to their parent.
    /// An entry named "+Bone" instead shifts and turns that bone from where it is (see RelativePrefix): used
    /// for the marker bones weapons hang from.</param>
    /// <returns>Number of offset bones added.</returns>
    public static int BuildOffsetSkeleton(string stockSkeletonGr2, IReadOnlyDictionary<string, float[]> joints, string outGr2)
    {
        var root = LSLib.Granny.GR2Utils.LoadModel(stockSkeletonGr2);
        var skeleton = root.Skeletons[0];
        var bones = skeleton.Bones;
        foreach (var b in bones) b.UpdateWorldTransform(bones);

        // Limbs the game solves with IK must stay direct parent-child chains (a solver that walks up
        // from the ankle expects the knee and then the hip, not an offset bone in between). So the
        // middle and end joints of a limb get no offset bone; the limb's first joint gets one that
        // also scales the whole limb to the wanted length.
        var limbScale = new Dictionary<string, float>();
        var limbInner = new HashSet<string>();
        float Dist(float[] a, float[] b) => MathF.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2]));
        float[]? Stock(string name)
        {
            var b = bones.FirstOrDefault(x => x.Name == name);
            return b == null ? null : new[] { b.WorldTransform.M41, b.WorldTransform.M42, b.WorldTransform.M43 };
        }
        foreach (var side in new[] { "L", "R" })
        {
            foreach (var names in new[] { new[] { "Hip", "Knee", "Ankle" }, new[] { "Shoulder", "Elbow", "Wrist" } })
            {
                var r = $"{names[0]}_{side}"; var m = $"{names[1]}_{side}"; var e = $"{names[2]}_{side}";
                var sr = Stock(r); var sm = Stock(m); var se = Stock(e);
                if (sr == null || sm == null || se == null) continue;
                if (!joints.TryGetValue(r, out var jr) || !joints.TryGetValue(m, out var jm) || !joints.TryGetValue(e, out var je)) continue;
                var stockLength = Dist(sr, sm) + Dist(sm, se);
                if (stockLength < 1e-5f) continue;
                limbScale[r] = (Dist(jr, jm) + Dist(jm, je)) / stockLength;
                limbInner.Add(m);
                limbInner.Add(e);
            }
        }

        // New world transform per bone, parents first (stock skeletons list parents before children).
        var world = new OpenTK.Mathematics.Matrix4[bones.Count];
        var offsets = new Dictionary<int, OpenTK.Mathematics.Vector3>();
        var turned = new Dictionary<int, OpenTK.Mathematics.Matrix4>();
        var scales = new Dictionary<int, float>();
        for (var i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            var local = bone.Transform.ToMatrix4Composite();
            var parentWorld = bone.IsRoot ? OpenTK.Mathematics.Matrix4.Identity : world[bone.ParentIndex];
            var kept = local * parentWorld;
            // A marker bone moved by hand is given as a change ("+" in front of its name): so far along each
            // axis and turned so much, from wherever this skeleton has it.
            if (joints.TryGetValue(RelativePrefix + bone.Name, out var change) && change.Length >= 7)
            {
                var turnedWorld = kept;
                turnedWorld.Row3 = new OpenTK.Mathematics.Vector4(0f, 0f, 0f, 1f);
                turnedWorld *= OpenTK.Mathematics.Matrix4.CreateFromQuaternion(
                    new OpenTK.Mathematics.Quaternion(change[4], change[5], change[6], change[3]));
                turnedWorld.Row3 = new OpenTK.Mathematics.Vector4(kept.M41 + change[0], kept.M42 + change[1], kept.M43 + change[2], 1f);
                world[i] = turnedWorld;
                turned[i] = local.Inverted() * turnedWorld * parentWorld.Inverted();
                offsets[i] = turned[i].ExtractTranslation();
                continue;
            }
            if (limbInner.Contains(bone.Name) || !joints.TryGetValue(bone.Name, out var p) || p.Length < 3)
            {
                world[i] = kept;
                continue;
            }
            // Same orientation (and inherited scale) as it would have had, new position.
            var moved = kept;
            moved.Row3 = new OpenTK.Mathematics.Vector4(p[0], p[1], p[2], 1f);
            if (limbScale.TryGetValue(bone.Name, out var limb) && MathF.Abs(limb - 1f) > 1e-4f)
            {
                scales[i] = limb;
                moved = OpenTK.Mathematics.Matrix4.CreateScale(limb) * moved;
            }
            world[i] = moved;
            // What the parent has to be shifted by, in the parent's own frame.
            var delta = (new OpenTK.Mathematics.Vector4(p[0], p[1], p[2], 1f) - kept.Row3) * parentWorld.Inverted();
            // (a direction: the w component is 0 after the subtraction, so only rotation applies)
            var d = new OpenTK.Mathematics.Vector3(delta.X, delta.Y, delta.Z);
            if (d.Length > 1e-5f || scales.ContainsKey(i)) offsets[i] = d;
        }

        // Rebuild the list with an offset bone in front of every moved bone, parents still first.
        var result = new List<LSLib.Granny.Model.Bone>();
        var newIndex = new int[bones.Count];
        for (var i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            var parent = bone.IsRoot ? -1 : newIndex[bone.ParentIndex];
            if (offsets.TryGetValue(i, out var d))
            {
                var t = new LSLib.Granny.GR2.Transform();
                t.SetTranslation(d);
                if (turned.TryGetValue(i, out var whole)) t.SetRotation(whole.ExtractRotation());
                if (scales.TryGetValue(i, out var s)) t.SetScale(new OpenTK.Mathematics.Vector3(s, s, s));
                result.Add(new LSLib.Granny.Model.Bone
                {
                    Name = bone.Name + OffsetSuffix,
                    ParentIndex = parent,
                    Transform = t,
                    LODError = bone.LODError,
                    ExtendedData = bone.ExtendedData
                });
                parent = result.Count - 1;
            }
            bone.ParentIndex = parent;
            newIndex[i] = result.Count;
            result.Add(bone);
        }
        // Joints this skeleton has no bone for (the face rig's eye bones, when this is a body skeleton)
        // become plain bones under the head, so meshes weighted to them still convert and preview.
        var headIndex = result.FindIndex(b => b.Name == "Head_M");
        if (headIndex >= 0)
        {
            var known = new HashSet<string>(result.Select(b => b.Name));
            var headWorld = world[bones.FindIndex(b => b.Name == "Head_M")];
            // Only bones that belong under the head; a face rig simply lacks the limbs and must not gain them.
            static bool UnderHead(string n) => n is "eye_l" or "eye_r" || n.StartsWith("Hair_") || n.StartsWith("Socket_Hair_");
            foreach (var (name, p) in joints.Where(j => !known.Contains(j.Key) && UnderHead(j.Key) && j.Value.Length >= 3).OrderBy(j => j.Key))
            {
                var d = (new OpenTK.Mathematics.Vector4(p[0], p[1], p[2], 1f) - headWorld.Row3) * headWorld.Inverted();
                var t = new LSLib.Granny.GR2.Transform();
                t.SetTranslation(new OpenTK.Mathematics.Vector3(d.X, d.Y, d.Z));
                result.Add(new LSLib.Granny.Model.Bone
                {
                    Name = name,
                    ParentIndex = headIndex,
                    Transform = t,
                    LODError = result[headIndex].LODError,
                    ExtendedData = result[headIndex].ExtendedData
                });
            }
        }
        // The bones the game's face animations drive shape keys with (a model without shape keys ignores them).
        ShapeDrivers.AddBones(result);
        skeleton.Bones = result;
        skeleton.UpdateWorldTransforms();
        for (var i = 0; i < result.Count; i++) result[i].ExportIndex = i;

        Directory.CreateDirectory(Path.GetDirectoryName(outGr2)!);
        var o = Bg3Options();
        KeepVertexFrames(root);
        PrepareFramesForSaving(root, null);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = outGr2;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        return offsets.Count;
    }

    /// <summary>Names of the bones a GR2's meshes are skinned to.</summary>
    public static HashSet<string> BoundBones(string gr2Path)
    {
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        return (root.Meshes ?? new()).SelectMany(m => m.BoneBindings ?? new()).Select(b => b.BoneName).ToHashSet();
    }

    /// <summary>Height of a bone's joint above the ground in the skeleton's rest pose, or null if it has no such bone.</summary>
    public static float? BoneHeight(string gr2Path, string boneName)
    {
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var bone = (root.Skeletons ?? new()).SelectMany(s => s.Bones).FirstOrDefault(b => b.Name == boneName);
        var m = bone?.InverseWorldTransform;
        if (m == null || m.Length < 16) return null;
        var inverse = new System.Numerics.Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
        return System.Numerics.Matrix4x4.Invert(inverse, out var world) ? world.Translation.Y : null;
    }

    public static HashSet<string> SkeletonBones(string gr2Path)
    {
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        return (root.Skeletons ?? new()).SelectMany(s => s.Bones).Select(b => b.Name).ToHashSet();
    }

    /// <summary>
    /// Animation-only GR2 to GLB on the given skeleton. Tracks for bones that skeleton does not have
    /// (a rig borrowed from a similar body can carry a few extra helper bones) are dropped.
    /// </summary>
    public static void AnimationToGlb(string animGr2, string glbPath, string skeletonGr2)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(glbPath)!);
        var bones = SkeletonBones(skeletonGr2);
        var root = LSLib.Granny.GR2Utils.LoadModel(animGr2);
        foreach (var group in root.TrackGroups ?? new())
            group.TransformTracks?.RemoveAll(t => !bones.Contains(t.Name));

        var o = Bg3Options();
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = glbPath;
        o.OutputFormat = ExportFormat.GLB;
        o.ConformGR2Path = skeletonGr2;
        o.ConformSkeletonsCopy = true;
        o.ConformModels = false;
        o.ConformMeshBoneBindings = false;
        new Exporter { Options = o }.Export();
    }

    private const string LsLibExtension = "EXT_lslib_profile";

    /// <summary>
    /// LSLib's glTF importer requires its scene metadata (bone order etc.), which Blender's exporter does
    /// not write. Copy it from the LSLib-made body GLB the mesh was fitted to, so bones match exactly and
    /// Blender's extra armature node is not mistaken for a bone.
    /// </summary>
    public static void AddLsLibMetadata(string glbIn, string referenceGlb, string glbOut)
    {
        using var prof_ = Prof.Time("glb AddLsLibMetadata");
        var (refJson, _) = ReadGlb(referenceGlb);
        var profile = refJson["scenes"]?[0]?["extensions"]?[LsLibExtension]?.DeepClone()
                      ?? throw new UserError("The base body file has no LSLib metadata. Clear the cache folder and try again.");
        profile["ModelName"] = ""; // let the model take the root bone's name, as stock files do

        var (json, bin) = ReadGlb(glbIn);
        var scene = json["scenes"]?[0]?.AsObject() ?? throw new UserError("The exported file contains no scene.");
        var ext = scene["extensions"] as System.Text.Json.Nodes.JsonObject;
        if (ext == null)
        {
            ext = new System.Text.Json.Nodes.JsonObject();
            scene["extensions"] = ext;
        }
        // LSLib only reads the bones the profile lists. A race body can carry bones the stock body
        // lacks (the face rig's eye bones); list those too, after the stock ones.
        if (profile["BoneOrder"] is System.Text.Json.Nodes.JsonObject order)
        {
            var next = order.Select(o => (int?)o.Value ?? 0).DefaultIfEmpty(0).Max() + 1;
            var nodes = json["nodes"]?.AsArray();
            foreach (var skin in json["skins"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            {
                foreach (var joint in skin?["joints"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
                {
                    var name = (string?)nodes?[(int)joint!]?["name"];
                    if (name != null && !order.ContainsKey(name)) order[name] = next++;
                }
            }
        }
        ext[LsLibExtension] = profile;
        var used = json["extensionsUsed"] as System.Text.Json.Nodes.JsonArray;
        if (used == null)
        {
            used = new System.Text.Json.Nodes.JsonArray();
            json["extensionsUsed"] = used;
        }
        if (!used.Any(u => (string?)u == LsLibExtension)) used.Add(LsLibExtension);

        // Larian's own files flag a mesh as Rigid when it rides on a single bone (hats, circlets, most
        // helmets on Head_M). Without the flag such a mesh does not follow its bone in game.
        foreach (var mesh in json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            if (mesh == null || !IsSingleBone(json, bin, mesh)) continue;
            var meshExt = mesh["extensions"] as System.Text.Json.Nodes.JsonObject;
            if (meshExt == null)
            {
                meshExt = new System.Text.Json.Nodes.JsonObject();
                mesh["extensions"] = meshExt;
            }
            var profile2 = meshExt[LsLibExtension] as System.Text.Json.Nodes.JsonObject;
            if (profile2 == null)
            {
                profile2 = new System.Text.Json.Nodes.JsonObject();
                meshExt[LsLibExtension] = profile2;
            }
            profile2["Rigid"] = true;
        }
        WriteGlb(glbOut, json, bin);
    }

    /// <summary>True when every vertex of the mesh is weighted to one and the same joint.</summary>
    private static bool IsSingleBone(System.Text.Json.Nodes.JsonNode json, byte[] bin, System.Text.Json.Nodes.JsonNode mesh)
    {
        int? only = null;
        var any = false;
        foreach (var prim in mesh["primitives"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            var joints = (int?)prim?["attributes"]?["JOINTS_0"];
            var weights = (int?)prim?["attributes"]?["WEIGHTS_0"];
            if (joints == null || weights == null) return false;
            var j = ReadAccessor(json, bin, joints.Value);
            var w = ReadAccessor(json, bin, weights.Value);
            if (j.Length != w.Length || j.Length == 0) return false;
            for (var i = 0; i < j.Length; i++)
            {
                if (w[i] <= 1e-4) continue;
                any = true;
                var joint = (int)j[i];
                if (only == null) only = joint;
                else if (only != joint) return false;
            }
        }
        return any;
    }

    /// <summary>All components of an accessor as doubles (normalised integers are scaled to 0..1).</summary>
    private static double[] ReadAccessor(System.Text.Json.Nodes.JsonNode json, byte[] bin, int index)
    {
        var acc = json["accessors"]![index]!;
        var view = json["bufferViews"]![(int)acc["bufferView"]!]!;
        var type = (int)acc["componentType"]!;
        var comps = (string)acc["type"]! switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => 1 };
        var size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
        var count = (int)acc["count"]!;
        var stride = (int?)view["byteStride"] ?? size * comps;
        var start = ((int?)view["byteOffset"] ?? 0) + ((int?)acc["byteOffset"] ?? 0);
        var normalized = (bool?)acc["normalized"] ?? false;
        var result = new double[count * comps];
        for (var i = 0; i < count; i++)
        {
            for (var c = 0; c < comps; c++)
            {
                var at = start + i * stride + c * size;
                double v = type switch
                {
                    5121 => bin[at],
                    5123 => BitConverter.ToUInt16(bin, at),
                    5125 => BitConverter.ToUInt32(bin, at),
                    5126 => BitConverter.ToSingle(bin, at),
                    _ => 0
                };
                if (normalized) v /= type == 5121 ? 255.0 : 65535.0;
                result[i * comps + c] = v;
            }
        }
        return result;
    }

    /// <summary>
    /// A smaller copy of a preview file for the browser. A shape key is stored as a movement for every
    /// vertex of its mesh although most move only a few (an avatar with hundreds of them comes to 150 MB,
    /// nearly all zeros); here each shape key keeps only the vertices it moves (glTF "sparse" data, which
    /// the viewer reads the same). Nothing else changes. Returns false when there is nothing to gain.
    /// </summary>
    public static bool PackPreviewGlb(string src, string dst)
    {
        using var prof_ = Prof.Time("glb PackPreviewGlb");
        var (json, bin) = ReadGlb(src);
        var accessors = json["accessors"]?.AsArray();
        var views = json["bufferViews"]?.AsArray();
        if (accessors == null || views == null) return false;
        // A model read back from the game's format carries, as each shape key's "change of normal" and
        // "change of tangent", a whole direction for every vertex (mostly the game's own neutral value), not
        // a change at all. The viewer would add that to the shading; it is two thirds of the data. Left out
        // wherever every shape key of a mesh is stored that way.
        var dropped = false;
        foreach (var mesh in json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            foreach (var prim in mesh?["primitives"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            {
                var targets = prim?["targets"]?.AsArray();
                if (targets == null || targets.Count == 0) continue;
                foreach (var key in new[] { "NORMAL", "TANGENT" })
                {
                    bool Constant(System.Text.Json.Nodes.JsonNode? target)
                    {
                        if ((int?)target?[key] is not { } index || accessors[index]?["bufferView"] == null) return false;
                        // A real change is zero for most vertices; a direction stored whole is not zero anywhere.
                        var v = ReadAccessor(json, bin, index);
                        var whole = 0;
                        for (var i = 0; i + 2 < v.Length; i += 3)
                            if (v[i] * v[i] + v[i + 1] * v[i + 1] + v[i + 2] * v[i + 2] > 0.25) whole++;
                        return whole * 10L > v.Length / 3 * 9L;
                    }
                    if (!targets.All(Constant)) continue;
                    foreach (var target in targets) target!.AsObject().Remove(key);
                    dropped = true;
                }
            }

        var shapes = new HashSet<int>();
        foreach (var mesh in json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            foreach (var prim in mesh?["primitives"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
                foreach (var target in prim?["targets"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
                    foreach (var entry in target?.AsObject() ?? new System.Text.Json.Nodes.JsonObject())
                        if ((int?)entry.Value is { } index) shapes.Add(index);
        if (shapes.Count == 0 && !dropped) return false;

        var sparse = new List<(int Accessor, List<uint> Indices, List<float> Values)>();
        foreach (var index in shapes)
        {
            var accessor = accessors[index]!.AsObject();
            if (accessor["bufferView"] == null || accessor["sparse"] != null) continue;
            if ((int?)accessor["componentType"] != 5126 || (string?)accessor["type"] != "VEC3") continue;
            var values = ReadAccessor(json, bin, index);
            var count = values.Length / 3;
            var moved = new List<uint>();
            var kept = new List<float>();
            for (var i = 0; i < count; i++)
            {
                float x = (float)values[i * 3], y = (float)values[i * 3 + 1], z = (float)values[i * 3 + 2];
                if (x == 0f && y == 0f && z == 0f) continue;
                moved.Add((uint)i);
                kept.Add(x); kept.Add(y); kept.Add(z);
            }
            if (moved.Count * 16L >= count * 12L * 3 / 4) continue; // moves most of the mesh: leave it as it is
            accessor.Remove("bufferView");
            accessor.Remove("byteOffset");
            if (moved.Count > 0) sparse.Add((index, moved, kept)); // with none, an accessor without data is all zeros
        }
        if (!dropped && sparse.Count == 0 && !shapes.Any(i => accessors[i]!["bufferView"] == null)) return false;

        // Which data is still used by anything. The file keeps many values in a few shared blocks, so each
        // used set of values is copied out on its own; what nothing uses any more is left behind.
        var needed = new HashSet<int>();
        void Need(System.Text.Json.Nodes.JsonNode? n) { if ((int?)n is { } i) needed.Add(i); }
        foreach (var mesh in json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            foreach (var prim in mesh?["primitives"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            {
                Need(prim?["indices"]);
                foreach (var entry in prim?["attributes"]?.AsObject() ?? new System.Text.Json.Nodes.JsonObject()) Need(entry.Value);
                foreach (var target in prim?["targets"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
                    foreach (var entry in target?.AsObject() ?? new System.Text.Json.Nodes.JsonObject()) Need(entry.Value);
            }
        foreach (var skin in json["skins"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray()) Need(skin?["inverseBindMatrices"]);
        foreach (var animation in json["animations"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            foreach (var sampler in animation?["samplers"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            {
                Need(sampler?["input"]);
                Need(sampler?["output"]);
            }

        using var output = new MemoryStream();
        void Pad() { while (output.Length % 4 != 0) output.WriteByte(0); }
        var newViews = new System.Text.Json.Nodes.JsonArray();
        for (var index = 0; index < accessors.Count; index++)
        {
            var accessor = accessors[index]!.AsObject();
            if (accessor["sparse"] != null) return false; // already packed some other way: leave the file alone
            if ((int?)accessor["bufferView"] is not { } viewIndex) continue;
            if (!needed.Contains(index))
            {
                accessor.Remove("bufferView");
                accessor.Remove("byteOffset");
                continue;
            }
            var view = views[viewIndex]!;
            var comps = (string)accessor["type"]! switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16, _ => 1 };
            var size = (int)accessor["componentType"]! switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
            var element = comps * size;
            var stride = (int?)view["byteStride"] ?? element;
            var begin = ((int?)view["byteOffset"] ?? 0) + ((int?)accessor["byteOffset"] ?? 0);
            var count = (int)accessor["count"]!;
            Pad();
            var at = (int)output.Length;
            if (stride == element) output.Write(bin, begin, count * element);
            else for (var i = 0; i < count; i++) output.Write(bin, begin + i * stride, element);
            var copy = new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = at, ["byteLength"] = count * element };
            if ((int?)view["target"] is { } kind) copy["target"] = kind;
            newViews.Add(copy);
            accessor["bufferView"] = newViews.Count - 1;
            accessor.Remove("byteOffset");
        }
        foreach (var image in json["images"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            if ((int?)image?["bufferView"] is not { } v) continue;
            var view = views[v]!;
            Pad();
            var at = (int)output.Length;
            output.Write(bin, (int?)view["byteOffset"] ?? 0, (int)view["byteLength"]!);
            newViews.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = at, ["byteLength"] = (int)view["byteLength"]! });
            image!["bufferView"] = newViews.Count - 1;
        }
        foreach (var (index, moved, kept) in sparse)
        {
            Pad();
            var at = (int)output.Length;
            foreach (var i in moved) output.Write(BitConverter.GetBytes(i));
            newViews.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = at, ["byteLength"] = moved.Count * 4 });
            var indexView = newViews.Count - 1;
            at = (int)output.Length;
            foreach (var f in kept) output.Write(BitConverter.GetBytes(f));
            newViews.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = at, ["byteLength"] = kept.Count * 4 });
            accessors[index]!["sparse"] = new System.Text.Json.Nodes.JsonObject
            {
                ["count"] = moved.Count,
                ["indices"] = new System.Text.Json.Nodes.JsonObject { ["bufferView"] = indexView, ["componentType"] = 5125 },
                ["values"] = new System.Text.Json.Nodes.JsonObject { ["bufferView"] = newViews.Count - 1 },
            };
        }
        Pad();
        if (output.Length >= bin.Length * 9L / 10) return false; // not worth a second copy on disk
        json["bufferViews"] = newViews;
        json["buffers"]![0]!["byteLength"] = (int)output.Length;
        var part = dst + ".part";
        WriteGlb(part, json, output.ToArray());
        File.Move(part, dst, true);
        return true;
    }

    /// <summary>Which material each mesh of a .glb wears (by name; the first when a mesh has several).</summary>
    public static Dictionary<string, string> GlbMeshMaterials(string glbPath)
    {
        var (json, _) = ReadGlb(glbPath);
        var materials = json["materials"]?.AsArray();
        var meshes = json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray();
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in json["nodes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            if ((int?)node?["mesh"] is not { } meshIndex) continue;
            var name = (string?)meshes[meshIndex]?["name"] ?? (string?)node!["name"] ?? "";
            var material = (int?)meshes[meshIndex]?["primitives"]?[0]?["material"];
            var materialName = material is { } m && materials != null && m < materials.Count ? (string?)materials[m]?["name"] : null;
            if (name.Length > 0 && !string.IsNullOrEmpty(materialName)) result.TryAdd(name, materialName);
        }
        return result;
    }

    public static (System.Text.Json.Nodes.JsonNode Json, byte[] Bin) ReadGlb(string path)
    {
        using var prof_ = Prof.Time("glb read");
        var data = File.ReadAllBytes(path);
        if (data.Length < 20 || BitConverter.ToUInt32(data, 0) != 0x46546C67) throw new UserError($"{Path.GetFileName(path)} is not a GLB file.");
        var jsonLen = BitConverter.ToInt32(data, 12);
        var json = System.Text.Json.Nodes.JsonNode.Parse(data.AsSpan(20, jsonLen))!;
        var bin = Array.Empty<byte>();
        var binStart = 20 + jsonLen;
        if (binStart + 8 <= data.Length)
        {
            var binLen = BitConverter.ToInt32(data, binStart);
            bin = data.AsSpan(binStart + 8, binLen).ToArray();
        }
        return (json, bin);
    }

    private static void WriteGlb(string path, System.Text.Json.Nodes.JsonNode json, byte[] bin)
    {
        using var prof_ = Prof.Time("glb write");
        var jsonBytes = System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()).ToList();
        while (jsonBytes.Count % 4 != 0) jsonBytes.Add((byte)' ');
        var binPadded = bin.ToList();
        while (binPadded.Count % 4 != 0) binPadded.Add(0);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var w = new BinaryWriter(File.Create(path));
        var total = 12 + 8 + jsonBytes.Count + (binPadded.Count > 0 ? 8 + binPadded.Count : 0);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)total);
        w.Write((uint)jsonBytes.Count); w.Write(0x4E4F534Au); w.Write(jsonBytes.ToArray());
        if (binPadded.Count > 0)
        {
            w.Write((uint)binPadded.Count); w.Write(0x004E4942u); w.Write(binPadded.ToArray());
        }
    }

    /// <summary>
    /// Copy a GLB, giving each named mesh a material with the supplied textures embedded. Meshes with
    /// no entry keep their material; hidden ones become fully transparent.
    /// </summary>
    public static void ApplyLooks(string glbIn, string glbOut, IReadOnlyDictionary<string, BakedLook> looks)
    {
        var (json, bin) = ReadGlb(glbIn);
        var data = new MemoryStream();
        data.Write(bin);
        System.Text.Json.Nodes.JsonArray Arr(string name)
        {
            if (json[name] is System.Text.Json.Nodes.JsonArray a) return a;
            a = new System.Text.Json.Nodes.JsonArray();
            json[name] = a;
            return a;
        }
        var views = Arr("bufferViews");
        var images = Arr("images");
        var textures = Arr("textures");
        var samplers = Arr("samplers");
        var materials = Arr("materials");
        samplers.Add(new System.Text.Json.Nodes.JsonObject { ["magFilter"] = 9729, ["minFilter"] = 9987, ["wrapS"] = 10497, ["wrapT"] = 10497 });
        var sampler = samplers.Count - 1;

        int AddTexture(byte[] bytes, string mime)
        {
            while (data.Length % 4 != 0) data.WriteByte(0);
            views.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = data.Length, ["byteLength"] = bytes.Length });
            data.Write(bytes);
            images.Add(new System.Text.Json.Nodes.JsonObject { ["bufferView"] = views.Count - 1, ["mimeType"] = mime });
            textures.Add(new System.Text.Json.Nodes.JsonObject { ["sampler"] = sampler, ["source"] = images.Count - 1 });
            return textures.Count - 1;
        }

        var made = new Dictionary<BakedLook, int>();
        foreach (var mesh in json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            var name = (string?)mesh?["name"];
            if (name == null || !looks.TryGetValue(name, out var look)) continue;
            if (!made.TryGetValue(look, out var index))
            {
                var pbr = new System.Text.Json.Nodes.JsonObject { ["metallicFactor"] = 0, ["roughnessFactor"] = look.Roughness };
                var mat = new System.Text.Json.Nodes.JsonObject { ["name"] = "BG3_" + name.Replace("_Mesh", ""), ["pbrMetallicRoughness"] = pbr };
                if (look.Hidden)
                {
                    pbr["baseColorFactor"] = new System.Text.Json.Nodes.JsonArray(1, 1, 1, 0);
                    mat["alphaMode"] = "BLEND";
                    mat["name"] = "BG3_Hidden";
                }
                else
                {
                    if (look.BaseColor != null)
                        pbr["baseColorTexture"] = new System.Text.Json.Nodes.JsonObject { ["index"] = AddTexture(look.BaseColor, look.BaseMime) };
                    if (look.Normal != null)
                        mat["normalTexture"] = new System.Text.Json.Nodes.JsonObject { ["index"] = AddTexture(look.Normal, "image/png") };
                    if (look.AlphaMode != "OPAQUE")
                    {
                        mat["alphaMode"] = look.AlphaMode;
                        if (look.AlphaMode == "MASK") mat["alphaCutoff"] = 0.35;
                    }
                    if (look.DoubleSided) mat["doubleSided"] = true;
                }
                materials.Add(mat);
                made[look] = index = materials.Count - 1;
            }
            foreach (var prim in mesh!["primitives"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
            {
                if (prim == null) continue;
                prim["material"] = index;
                // Vertex colours on stock meshes are shader masks; viewers would multiply them into the colour.
                if (prim["attributes"] is System.Text.Json.Nodes.JsonObject attrs)
                {
                    foreach (var key in attrs.Select(a => a.Key).Where(k => k.StartsWith("COLOR_")).ToList()) attrs.Remove(key);
                }
            }
        }
        while (data.Length % 4 != 0) data.WriteByte(0);
        var buffers = Arr("buffers");
        if (buffers.Count == 0) buffers.Add(new System.Text.Json.Nodes.JsonObject());
        buffers[0]!["byteLength"] = data.Length;
        WriteGlb(glbOut, json, data.ToArray());
    }

    public static List<string> MeshNames(string gr2Path)
    {
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        return (root.Meshes ?? new List<Mesh>()).Select(m => m.Name).ToList();
    }
}
