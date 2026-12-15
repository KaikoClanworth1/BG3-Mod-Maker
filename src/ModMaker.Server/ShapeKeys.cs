using LSLib.Granny.Model;
using OpenTK.Mathematics;

namespace ModMaker;

// Shape keys (the game calls them blend shapes; Granny calls them morph targets). The companions'
// heads carry them: each is a short list of vertex changes plus, per vertex of the mesh, the index
// of the change that applies to it. A bone "<name>_bs_driver" under "blendshape_base" sets how far
// the shape "head_blendshape.<name>_bs" is applied.

public static partial class ModelConverter
{
    /// <summary>How a model file stores its shape keys, in full detail (for comparing ours with the game's).</summary>
    public static object ShapeKeyDetails(string gr2Path)
    {
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var bones = root.Skeletons?.FirstOrDefault()?.Bones;
        var baseIndex = bones?.FindIndex(b => b.Name.Equals("blendshape_base", StringComparison.OrdinalIgnoreCase)) ?? -1;
        return new
        {
            meshes = (root.Meshes ?? new()).Where(m => m.MorphTargets is { Count: > 0 }).Select(m => new
            {
                m.Name,
                vertices = m.PrimaryVertexData.Vertices.Count,
                targets = m.MorphTargets.Select(t =>
                {
                    var v = t.VertexData.Vertices;
                    var sets = t.VertexData.VertexAnnotationSets ?? new();
                    var map = sets.FirstOrDefault(s => s.Name == "BlendShapeIndexMapping")?.VertexAnnotations as List<ushort>;
                    var max = sets.FirstOrDefault(s => s.Name == "MaxVertDisplacement")?.VertexAnnotations as List<float>;
                    var f = v.Count > 0 ? v[0].Format : null;
                    var longest = v.Count > 0 ? v.Max(x => x.Position.Length) : 0;
                    var top = v.OrderByDescending(x => x.Position.Length).FirstOrDefault();
                    return new
                    {
                        t.ScalarName,
                        t.DataIsDeltas,
                        deltas = v.Count,
                        format = f == null ? null : $"pos {f.PositionType} normal {f.NormalType} tangent {f.TangentType} binormal {f.BinormalType} uv {f.TextureCoordinates} colors {f.ColorMaps} weights {f.HasBoneWeights}",
                        components = t.VertexData.VertexComponentNames?.Select(c => c.String),
                        maxVertDisplacement = max,
                        longestDelta = longest,
                        largestDelta = top == null ? null : new[] { top.Position.X, top.Position.Y, top.Position.Z },
                        largestNormal = top == null ? null : new[] { top.Normal.X, top.Normal.Y, top.Normal.Z },
                        mapCount = map?.Count,
                        mapMax = map is { Count: > 0 } ? map.Max() : (ushort)0,
                        moved = map?.Count(i => i < v.Count && v[i].Position.Length > 1e-6f),
                        sets = sets.Select(s => new { s.Name, type = s.VertexAnnotations?.GetType().Name, s.IndicesMapFromVertexToAnnotation, indices = s.VertexAnnotationIndices?.Count })
                    };
                })
            }),
            drivers = baseIndex < 0 ? null : bones!.Where(b => b.ParentIndex == baseIndex).Select(b => new
            {
                b.Name,
                position = new[] { b.Transform.Translation.X, b.Transform.Translation.Y, b.Transform.Translation.Z },
                scale = new[] { b.Transform.ScaleShear.M11, b.Transform.ScaleShear.M22, b.Transform.ScaleShear.M33 },
                flags = b.Transform.Flags
            }),
            blendshapeBase = baseIndex < 0 ? null : new
            {
                parent = bones![baseIndex].ParentIndex >= 0 ? bones[bones[baseIndex].ParentIndex].Name : null,
                position = new[] { bones[baseIndex].Transform.Translation.X, bones[baseIndex].Transform.Translation.Y, bones[baseIndex].Transform.Translation.Z }
            }
        };
    }

    /// <summary>
    /// One shape key for a mesh: how far each moved vertex goes (in metres), by vertex index. The file
    /// stores every move as a fraction of one length shared by all shape keys of the mesh
    /// ("MaxVertDisplacement": 5 mm on Karlach's head), so that length is passed in.
    /// </summary>
    public static MorphTarget MakeShapeKey(Mesh mesh, string name, IReadOnlyDictionary<int, Vector3> moves, float maxVertDisplacement)
    {
        var descriptor = new VertexDescriptor { PositionType = PositionType.Word4, NormalType = NormalType.QTangent };
        var count = mesh.PrimaryVertexData.Vertices.Count;
        var map = Enumerable.Repeat((ushort)0, count).ToList();
        var deltas = new List<Vertex>();

        Vertex Delta(Vector3 p)
        {
            var v = descriptor.CreateInstance();
            v.Position = p;
            // the shape moves the surface and leaves its shading alone
            SetNoTurn(v);
            return v;
        }

        deltas.Add(Delta(Vector3.Zero));
        foreach (var (index, move) in moves.OrderBy(m => m.Key))
        {
            if (index < 0 || index >= count || move.Length < 1e-6f) continue;
            if (deltas.Count >= 0xffff) throw new UserError("A shape key can move at most 65,534 vertices.");
            map[index] = (ushort)deltas.Count;
            deltas.Add(Delta(move / maxVertDisplacement));
        }

        return new MorphTarget
        {
            ScalarName = name,
            DataIsDeltas = 1,
            VertexData = new VertexData
            {
                Vertices = deltas,
                VertexComponentNames = new List<LSLib.Granny.GR2.GrannyString> { new("Position"), new("QTangent") },
                VertexAnnotationSets = new List<VertexAnnotationSet>
                {
                    new() { Name = "MaxVertDisplacement", VertexAnnotations = new List<float> { maxVertDisplacement } },
                    new() { Name = "BlendShapeIndexMapping", VertexAnnotations = map }
                }
            }
        };
    }

    /// <summary>A shape key's name as the game file stores it: plain letters only (other characters as their code).</summary>
    public static string ShapeKeyName(string name) =>
        string.Concat((name ?? "").Trim().Select(c => c < 128 && (char.IsLetterOrDigit(c) || c is '_' or '.' or '-') ? c.ToString() : c == ' ' ? "_" : $"u{(int)c:x4}"));

    /// <summary>
    /// Puts the shape keys of a freshly converted file into the game's form. The converter writes each
    /// move in metres and leaves the shared length at zero; the game wants moves as fractions of one
    /// length per mesh. Shape keys that move nothing are dropped. Files without shape keys, or already
    /// in the game's form, are left untouched.
    /// </summary>
    /// <summary>
    /// Drops, from a file going into the game, the shape keys nothing in the game can drive (the model's
    /// own ones, which have no driver bone). In game a face whose shape keys outnumber its driver bones
    /// got an empty weight list (seen 2026-11-18), so none of its shape keys moved. Returns how many were dropped.
    /// </summary>
    public static object FrameTest(string gr2Path, string n, string t, string b)
    {
        Vector3 P(string v) { var a = v.Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(); return new Vector3(a[0], a[1], a[2]); }
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        foreach (var mesh in root.Meshes ?? new())
            foreach (var target in mesh.MorphTargets ?? new())
                foreach (var d in target.VertexData.Vertices) { d.Normal = P(n); d.Tangent = P(t); d.Binormal = P(b); }
        var tmp = Path.Combine(Path.GetTempPath(), "bg3mm-frametest.gr2");
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        var back = LSLib.Granny.GR2Utils.LoadModel(tmp).Meshes.First(m => m.MorphTargets is { Count: > 0 }).MorphTargets[0].VertexData.Vertices[1];
        File.Delete(tmp);
        string F(Vector3 a) => $"{a.X:0.###} {a.Y:0.###} {a.Z:0.###}";
        return new { n = F(back.Normal), t = F(back.Tangent), b = F(back.Binormal) };
    }

    // A shape key stores, per moved vertex, how far the shading frame turns. Read through LSLib, the
    // game's own "does not turn" is tangent (0,1,0), binormal (1,0,0), normal (0,0,1) (Karlach's head).
    // LSLib writes tangent and binormal the other way round than it reads them, so every save of a
    // file swaps the two on its shape keys: what is set here is the swapped form, and shape keys that
    // are only passed through are swapped beforehand so that they come out as they went in.
    // Shape keys written before this was known stored a quarter or half turn on every vertex, which
    // in game changed the lighting of the face as the shape came on.
    /// <summary>
    /// Call right before saving a file that was read with LSLib: LSLib writes a vertex's tangent and
    /// binormal the other way round than it reads them, so without this every save of a model swaps the
    /// two (and flips which way the tangent frame is handed). Found on 2026-11-18: a built file differed
    /// from the converted one by exactly that swap, because it had been saved once more.
    /// </summary>
    internal static void KeepVertexFrames(LSLib.Granny.Model.Root root)
    {
        foreach (var mesh in root.Meshes ?? new())
            foreach (var v in mesh.PrimaryVertexData?.Vertices ?? new())
                (v.Tangent, v.Binormal) = (v.Binormal, v.Tangent);
    }

    private static void SetNoTurn(Vertex d)
    {
        d.Normal = new Vector3(0, 0, 1);
        d.Tangent = new Vector3(1, 0, 0);
        d.Binormal = new Vector3(0, 1, 0);
    }

    /// <summary>True for a shape key whose every vertex has the same shading turn and it is not "no turn": one of ours from before.</summary>
    private static bool FlatWrongFrame(MorphTarget target)
    {
        var deltas = target.VertexData?.Vertices;
        if (deltas is not { Count: > 0 }) return false;
        var t = deltas[0].Tangent;
        var b = deltas[0].Binormal;
        if ((t - new Vector3(0, 1, 0)).Length < 0.01f && (b - new Vector3(1, 0, 0)).Length < 0.01f) return false;
        return deltas.All(d => (d.Tangent - t).Length < 0.01f && (d.Binormal - b).Length < 0.01f);
    }

    /// <summary>Call right before saving a file read with LSLib: the shape keys in <paramref name="reset"/> get "no turn", all others keep what they had.</summary>
    private static void PrepareFramesForSaving(LSLib.Granny.Model.Root root, ICollection<MorphTarget>? reset, ICollection<MorphTarget>? fresh = null)
    {
        foreach (var mesh in root.Meshes ?? new())
            foreach (var target in mesh.MorphTargets ?? new())
            {
                if (fresh != null && fresh.Contains(target)) continue;
                foreach (var d in target.VertexData?.Vertices ?? new())
                {
                    if (reset != null && reset.Contains(target)) SetNoTurn(d);
                    else (d.Tangent, d.Binormal) = (d.Binormal, d.Tangent);
                }
            }
    }

    /// <summary>
    /// Tunes the shapes the game drives, per character. The game's face poses were made for realistic
    /// faces and are lopsided on purpose (its idle poses squint the left eye only); on a face with large
    /// eyes that reads as a fault. <paramref name="even"/> gives the left and the right shape of every
    /// pair the same content, half of each side, so whatever the game asks of one side shows on both at
    /// half strength; the three strengths (0..1) scale the eye, brow and mouth shapes.
    /// Blink shapes are left alone. Returns how many shapes changed.
    /// </summary>
    public static int TuneExpressions(string gr2Path, bool even, float eyes, float brows, float mouth)
    {
        using var prof_ = Prof.Time("gr2 TuneExpressions");
        const string prefix = "head_blendshape.";
        static float Strength(string driver, float eyes, float brows, float mouth) =>
            driver.StartsWith("blink") ? 1f : driver.StartsWith("brow") ? brows : driver.StartsWith("squint") ? eyes : mouth;
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var changed = 0;
        var fresh = new HashSet<MorphTarget>();
        foreach (var mesh in root.Meshes ?? new())
        {
            if (mesh.MorphTargets is not { Count: > 0 }) continue;
            var count = mesh.PrimaryVertexData.Vertices.Count;
            var shapes = new List<(string Name, Dictionary<int, Vector3> Moves)>();
            foreach (var target in mesh.MorphTargets)
            {
                var deltas = target.VertexData?.Vertices;
                var sets = target.VertexData?.VertexAnnotationSets;
                var map = sets?.FirstOrDefault(s => s.Name == "BlendShapeIndexMapping")?.VertexAnnotations as List<ushort>;
                var length = (sets?.FirstOrDefault(s => s.Name == "MaxVertDisplacement")?.VertexAnnotations as List<float>)?.FirstOrDefault() ?? 0;
                var moves = new Dictionary<int, Vector3>();
                if (deltas != null && map != null && map.Count == count && length > 0)
                    for (var i = 0; i < count; i++)
                        if (map[i] < deltas.Count && deltas[map[i]].Position.Length > 1e-6f) moves[i] = deltas[map[i]].Position * length;
                shapes.Add((target.ScalarName, moves));
            }
            var byName = shapes.ToDictionary(s => s.Name, s => s.Moves, StringComparer.OrdinalIgnoreCase);
            var meshChanged = 0;
            foreach (var name in byName.Keys.ToList())
            {
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith("_bs", StringComparison.OrdinalIgnoreCase)) continue;
                var driver = name[prefix.Length..^"_bs".Length];
                var s = Strength(driver, eyes, brows, mouth);
                if (MathF.Abs(s - 1f) < 1e-3f) continue;
                byName[name] = byName[name].ToDictionary(m => m.Key, m => m.Value * s);
                meshChanged++;
            }
            if (even)
            {
                foreach (var left in byName.Keys.Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && n.EndsWith("_l_bs", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    var right = left[..^"_l_bs".Length] + "_r_bs";
                    if (left[prefix.Length..].StartsWith("blink") || !byName.ContainsKey(right)) continue;
                    var both = new Dictionary<int, Vector3>();
                    foreach (var (i, move) in byName[left]) both[i] = both.GetValueOrDefault(i) + move * 0.5f;
                    foreach (var (i, move) in byName[right]) both[i] = both.GetValueOrDefault(i) + move * 0.5f;
                    byName[left] = both;
                    byName[right] = new Dictionary<int, Vector3>(both);
                    meshChanged += 2;
                }
            }
            if (meshChanged == 0) continue;
            changed += meshChanged;
            var kept = shapes.Select(s => (s.Name, Moves: byName[s.Name])).Where(s => s.Moves.Count > 0).ToList();
            if (kept.Count == 0) { mesh.MorphTargets = null; continue; }
            var longest = kept.SelectMany(s => s.Moves.Values).Max(m => m.Length);
            if (longest < 1e-7f) { mesh.MorphTargets = null; continue; }
            mesh.MorphTargets = kept.Select(s => MakeShapeKey(mesh, s.Name, s.Moves, longest)).ToList();
            fresh.UnionWith(mesh.MorphTargets);
        }
        if (changed == 0) return 0;
        PrepareFramesForSaving(root, null, fresh);
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
        return changed;
    }

    public static int TrimShapeKeysForGame(string gr2Path)
    {
        using var prof_ = Prof.Time("gr2 TrimShapeKeys");
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var dropped = 0;
        var reframed = false;
        var flat = new HashSet<MorphTarget>();
        foreach (var mesh in root.Meshes ?? new())
        {
            if (mesh.MorphTargets is not { Count: > 0 }) continue;
            var keep = mesh.MorphTargets.Where(t => (t.ScalarName ?? "").StartsWith("head_blendshape.", StringComparison.OrdinalIgnoreCase)).ToList();
            dropped += mesh.MorphTargets.Count - keep.Count;
            mesh.MorphTargets = keep.Count > 0 ? keep : null;
            foreach (var target in keep)
                if (FlatWrongFrame(target)) { reframed = true; flat.Add(target); }
        }
        if (dropped == 0 && !reframed) return 0;
        PrepareFramesForSaving(root, flat);
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
        return dropped;
    }

    public static void FinishShapeKeys(string gr2Path)
    {
        using var prof_ = Prof.Time("gr2 FinishShapeKeys");
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var changed = false;
        var meshPlans = new List<(Mesh Mesh, List<(string Name, Dictionary<int, Vector3> Moves)> Planned)>();
        var fresh = new HashSet<MorphTarget>();
        foreach (var mesh in root.Meshes ?? new())
        {
            if (mesh.MorphTargets is not { Count: > 0 }) continue;
            float Shared(MorphTarget t) => (t.VertexData?.VertexAnnotationSets?.FirstOrDefault(s => s.Name == "MaxVertDisplacement")?.VertexAnnotations as List<float>)?.FirstOrDefault() ?? 0;
            if (mesh.MorphTargets.All(t => Shared(t) > 0)) continue;
            changed = true;
            var count = mesh.PrimaryVertexData.Vertices.Count;
            var planned = new List<(string Name, Dictionary<int, Vector3> Moves)>();
            foreach (var target in mesh.MorphTargets)
            {
                var deltas = target.VertexData?.Vertices;
                var map = target.VertexData?.VertexAnnotationSets?.FirstOrDefault(s => s.Name == "BlendShapeIndexMapping")?.VertexAnnotations as List<ushort>;
                if (deltas == null || map == null || map.Count != count) continue;
                var moves = new Dictionary<int, Vector3>();
                for (var i = 0; i < count; i++)
                    if (map[i] < deltas.Count && deltas[map[i]].Position.Length > 1e-5f) moves[i] = deltas[map[i]].Position;
                if (moves.Count > 0) planned.Add((ShapeKeyName(target.ScalarName), moves));
            }
            if (planned.Count == 0) { mesh.MorphTargets = null; continue; }
            meshPlans.Add((mesh, planned));
        }
        // The shapes the game drives, mixed from the model's own shape keys. Which mix is used is decided
        // over the whole file, so a face split into several meshes agrees with itself; each mesh then
        // takes the parts of the mix it has.
        var drivers = ShapeDrivers.Resolve(meshPlans.SelectMany(m => m.Planned.Select(p => p.Name)).Distinct());
        foreach (var (mesh, own) in meshPlans)
        {
            var byName = own.GroupBy(p => ShapeDrivers.Plain(p.Name)).ToDictionary(g => g.Key, g => g.First().Moves);
            var planned = new List<(string Name, Dictionary<int, Vector3> Moves)>();
            foreach (var driver in drivers)
            {
                var moves = new Dictionary<int, Vector3>();
                foreach (var source in driver.Sources)
                {
                    if (!byName.TryGetValue(ShapeDrivers.Plain(source.Name), out var part)) continue;
                    foreach (var (index, move) in part) moves[index] = moves.GetValueOrDefault(index) + move * source.Weight;
                }
                if (moves.Count > 0) planned.Add((ShapeDrivers.ShapeName(driver.Driver), moves));
            }
            var taken = new HashSet<string>(planned.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            planned.AddRange(own.Where(p => taken.Add(p.Name)));
            var longest = planned.SelectMany(p => p.Moves.Values).Max(m => m.Length);
            mesh.MorphTargets = planned.Select(p => MakeShapeKey(mesh, p.Name, p.Moves, longest)).ToList();
            fresh.UnionWith(mesh.MorphTargets);
        }
        if (!changed) return;
        PrepareFramesForSaving(root, null, fresh);
        // the bones those shapes are driven by, when the file's skeleton does not have them yet
        foreach (var skeleton in root.Skeletons ?? new())
        {
            if (!ShapeDrivers.AddBones(skeleton.Bones)) continue;
            skeleton.UpdateWorldTransforms();
            for (var i = 0; i < skeleton.Bones.Count; i++) skeleton.Bones[i].ExportIndex = i;
        }
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
    }

    /// <summary>
    /// A copy of a head file with test shape keys on one of its meshes: each pushes the surface around
    /// a point outwards, far enough to be unmistakable in game. Returns what was written.
    /// </summary>
    public static object WriteTestShapeKeys(string gr2In, string gr2Out, string meshName, IEnumerable<(string Name, string Where, float Radius, float Push)> shapes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(gr2Out)!);
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2In);
        var mesh = root.Meshes.First(m => m.Name == meshName);
        var verts = mesh.PrimaryVertexData.Vertices;
        var min = new Vector3(verts.Min(v => v.Position.X), verts.Min(v => v.Position.Y), verts.Min(v => v.Position.Z));
        var max = new Vector3(verts.Max(v => v.Position.X), verts.Max(v => v.Position.Y), verts.Max(v => v.Position.Z));
        var report = new List<object>();
        var planned = new List<(string Name, Dictionary<int, Vector3> Moves)>();
        mesh.MorphTargets = new List<MorphTarget>();
        foreach (var (name, where, radius, push) in shapes)
        {
            // the centre: the foremost point of the face (the nose tip), the top of the head, or the chin
            var centre = where switch
            {
                "top" => verts.OrderByDescending(v => v.Position.Y).First().Position,
                "chin" => verts.Where(v => Math.Abs(v.Position.X) < 0.01f && v.Position.Z > (min.Z + max.Z) / 2).OrderBy(v => v.Position.Y).First().Position,
                _ => verts.Where(v => Math.Abs(v.Position.X) < 0.01f).OrderByDescending(v => v.Position.Z).First().Position
            };
            var direction = where switch { "top" => Vector3.UnitY, "chin" => -Vector3.UnitY, _ => Vector3.UnitZ };
            var moves = new Dictionary<int, Vector3>();
            for (var i = 0; i < verts.Count; i++)
            {
                var d = (verts[i].Position - centre).Length;
                if (d >= radius) continue;
                var t = 1 - d / radius;
                moves[i] = direction * (push * t * t * (3 - 2 * t));
            }
            planned.Add((name, moves));
            report.Add(new { name, where, centre = new[] { centre.X, centre.Y, centre.Z }, moved = moves.Count });
        }
        var longest = planned.SelectMany(p => p.Moves.Values).Max(m => m.Length);
        foreach (var (name, moves) in planned) mesh.MorphTargets.Add(MakeShapeKey(mesh, name, moves, longest));
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        o.OutputPath = gr2Out;
        o.OutputFormat = LSLib.Granny.Model.ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        return new { mesh = meshName, vertices = verts.Count, bounds = new { min = new[] { min.X, min.Y, min.Z }, max = new[] { max.X, max.Y, max.Z } }, shapes = report };
    }
}
