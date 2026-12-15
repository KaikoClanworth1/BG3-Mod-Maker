using System.IO.Compression;
using LSLib.Granny.Model;
using LSLib.LS;

namespace ModMaker;

/// <summary>How freely the vertices of one mesh move with cloth physics, as painted in Blender.</summary>
public class ClothPaint
{
    public string Mesh { get; set; } = "";
    /// <summary>Points in Blender coordinates: x, y, z, weight (0 = stays with the body, 1 = moves freely).</summary>
    public List<float[]> Points { get; set; } = new();
}

/// <summary>One drawn mesh that follows one physics mesh, as the game stores it on a visual.</summary>
public class ClothLink
{
    public string Physics { get; set; } = "";
    public string Visible { get; set; } = "";
    /// <summary>For each vertex of the drawn mesh, up to three physics points it follows (zlib-packed 16-bit numbers).</summary>
    public byte[] Closest { get; set; } = Array.Empty<byte>();
    public int Count { get; set; }
}

/// <summary>
/// Cloth physics the way the game's own clothes have it. A piece of clothing that moves has a second,
/// simple mesh (the physics mesh) that is never drawn: the game simulates that one, and every vertex of
/// the drawn mesh follows the physics points nearest to it. The red vertex colour says how freely a
/// vertex moves (0 keeps it on the body's animation, 255 leaves it to the simulation). Both meshes are
/// flagged as cloth in the mesh file, and the visual lists the simulation settings and, per drawn mesh,
/// which physics points each vertex follows.
/// </summary>
public static partial class ModelConverter
{
    /// <summary>A mesh named "Physics…" is a physics mesh: simulated, never drawn.</summary>
    public static bool IsPhysicsMesh(string? meshName) =>
        (meshName ?? "").TrimStart('_', ' ').StartsWith("physics", StringComparison.OrdinalIgnoreCase);

    private static string Plain(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// Write the painted weights into the red vertex colour of the meshes they were painted on, and flag
    /// those meshes as cloth (the physics meshes as the simulated ones).
    /// </summary>
    /// <returns>The names of the meshes that were painted.</returns>
    public static List<string> PaintCloth(string glbIn, string glbOut, IReadOnlyList<ClothPaint> paints)
    {
        using var prof_ = Prof.Time("glb PaintCloth");
        var (json, bin) = ReadGlb(glbIn);
        var bytes = new List<byte>(bin);
        var views = json["bufferViews"]!.AsArray();
        var accessors = json["accessors"]!.AsArray();
        var meshes = json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray();
        var painted = new List<string>();
        for (var m = 0; m < meshes.Count; m++)
        {
            var mesh = meshes[m]!;
            var name = (string?)mesh["name"] ?? "";
            if (name.Length == 0)
                name = (string?)(json["nodes"]?.AsArray().FirstOrDefault(n => (int?)n?["mesh"] == m)?["name"]) ?? "";
            var paint = paints.FirstOrDefault(p => p.Mesh == name) ?? paints.FirstOrDefault(p => Plain(p.Mesh) == Plain(name));
            if (paint == null || paint.Points.Count == 0) continue;

            // Blender is Z-up, the file Y-up: (x, y, z) -> (x, z, -y).
            var points = paint.Points.Where(p => p.Length >= 4)
                .Select(p => (Position: new System.Numerics.Vector3(p[0], p[2], -p[1]), Weight: Math.Clamp(p[3], 0f, 1f))).ToList();
            static (int, int, int) Key(System.Numerics.Vector3 p) =>
                ((int)MathF.Round(p.X * 10000f), (int)MathF.Round(p.Y * 10000f), (int)MathF.Round(p.Z * 10000f));
            var exact = new Dictionary<(int, int, int), float>();
            foreach (var p in points) exact[Key(p.Position)] = p.Weight;

            foreach (var prim in mesh["primitives"]!.AsArray())
            {
                var attrs = prim!["attributes"]!.AsObject();
                if ((int?)attrs["POSITION"] is not { } posIndex) continue;
                var pos = ReadAccessor(json, bin, posIndex);
                var count = pos.Length / 3;
                // Another mark already in the colour (a body area in green) is kept.
                double[]? old = (int?)attrs["COLOR_0"] is { } colIndex ? ReadAccessor(json, bin, colIndex) : null;
                var comps = old != null && count > 0 ? old.Length / count : 0;
                while (bytes.Count % 4 != 0) bytes.Add(0);
                var start = bytes.Count;
                for (var i = 0; i < count; i++)
                {
                    var p = new System.Numerics.Vector3((float)pos[i * 3], (float)pos[i * 3 + 1], (float)pos[i * 3 + 2]);
                    if (!exact.TryGetValue(Key(p), out var weight))
                    {
                        var best = float.MaxValue;
                        foreach (var q in points)
                        {
                            var d = System.Numerics.Vector3.DistanceSquared(p, q.Position);
                            if (d < best) { best = d; weight = q.Weight; }
                        }
                    }
                    bytes.AddRange(BitConverter.GetBytes(weight));
                    bytes.AddRange(BitConverter.GetBytes(comps >= 2 ? (float)old![i * comps + 1] : 0f));
                    bytes.AddRange(BitConverter.GetBytes(0f));
                    bytes.AddRange(BitConverter.GetBytes(1f));
                }
                views.Add(new System.Text.Json.Nodes.JsonObject { ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = bytes.Count - start });
                accessors.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["bufferView"] = views.Count - 1, ["componentType"] = 5126, ["count"] = count, ["type"] = "VEC4"
                });
                foreach (var key in attrs.Select(a => a.Key).Where(k => k.StartsWith("COLOR_")).ToList()) attrs.Remove(key);
                attrs["COLOR_0"] = accessors.Count - 1;
            }

            var ext = mesh["extensions"] as System.Text.Json.Nodes.JsonObject;
            if (ext == null)
            {
                ext = new System.Text.Json.Nodes.JsonObject();
                mesh["extensions"] = ext;
            }
            var profile = ext[LsLibExtension] as System.Text.Json.Nodes.JsonObject;
            if (profile == null)
            {
                profile = new System.Text.Json.Nodes.JsonObject();
                ext[LsLibExtension] = profile;
            }
            profile["Cloth"] = true;
            if (IsPhysicsMesh(name)) profile["ClothPhysics"] = true;
            painted.Add(name);
        }
        if (painted.Count == 0) return painted;
        // Cloth needs both halves: a physics mesh to simulate and a drawn mesh to follow it. A drawn mesh
        // marked as cloth with nothing to follow (an in-game item brought in with its Physics group, whose
        // simulation mesh is not part of what was sent) makes the game run out of memory and die the
        // moment a character wearing it is shown. So with a half missing, nothing is marked at all.
        if (!painted.Any(IsPhysicsMesh) || painted.All(IsPhysicsMesh)) return new List<string>();
        json["buffers"]![0]!["byteLength"] = bytes.Count;
        WriteGlb(glbOut, json, bytes.ToArray());
        return painted;
    }

    /// <summary>
    /// A mesh brought in from one of the game's own items keeps that item's marks through Blender,
    /// "this is cloth" among them, while the game's simulation mesh for it is not part of what is sent.
    /// A drawn mesh marked as cloth with no physics mesh in the file makes the game run out of memory
    /// and die the moment a character wearing it is shown, so the marks are taken off unless the file
    /// has both halves. Returns the meshes that were cleared; nothing is written when there are none.
    /// </summary>
    public static List<string> ClearOrphanCloth(string glbIn, string glbOut)
    {
        using var prof_ = Prof.Time("glb ClearOrphanCloth");
        var (json, bin) = ReadGlb(glbIn);
        var meshes = json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray();
        var marked = new List<(string Name, System.Text.Json.Nodes.JsonObject Profile)>();
        for (var m = 0; m < meshes.Count; m++)
        {
            var mesh = meshes[m]!;
            var name = (string?)mesh["name"] ?? "";
            if (name.Length == 0)
                name = (string?)(json["nodes"]?.AsArray().FirstOrDefault(n => (int?)n?["mesh"] == m)?["name"]) ?? "";
            if (mesh["extensions"]?[LsLibExtension] is not System.Text.Json.Nodes.JsonObject profile) continue;
            bool On(string key) => profile[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<bool>(out var b) && b;
            if (On("Cloth") || On("ClothPhysics") || On("Cloth01") || On("Cloth02") || On("Cloth04")) marked.Add((name, profile));
        }
        var physics = marked.Any(x => IsPhysicsMesh(x.Name));
        var following = marked.Any(x => !IsPhysicsMesh(x.Name));
        if (marked.Count == 0 || (physics && following)) return new List<string>();
        foreach (var (_, profile) in marked)
            foreach (var key in new[] { "Cloth", "ClothPhysics", "Cloth01", "Cloth02", "Cloth04" })
                if (profile.ContainsKey(key)) profile[key] = false;
        WriteGlb(glbOut, json, bin);
        return marked.Select(x => x.Name).ToList();
    }

    /// <summary>
    /// A mesh brought in from one of the game's own items also keeps how far away that item's top
    /// detail level is shown (7 to 10 metres, say) before a simpler copy takes over. The simpler copies
    /// are not part of what is sent, so past that distance the game has nothing to draw and the clothing
    /// vanishes. Every mesh is made the only detail level, shown at any distance. Returns the meshes
    /// that were changed; nothing is written when there are none.
    /// </summary>
    public static List<string> ClearDetailLevels(string glbIn, string glbOut)
    {
        using var prof_ = Prof.Time("glb ClearDetailLevels");
        var (json, bin) = ReadGlb(glbIn);
        var meshes = json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray();
        var changed = new List<string>();
        for (var m = 0; m < meshes.Count; m++)
        {
            var mesh = meshes[m]!;
            if (mesh["extensions"]?[LsLibExtension] is not System.Text.Json.Nodes.JsonObject profile) continue;
            double Number(string key) => profile[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;
            if (Number("LODDistance") == 0 && Number("LOD") == 0) continue;
            // 0 is how the converter writes "no limit"
            profile["LODDistance"] = 0;
            profile["LOD"] = 0;
            var name = (string?)mesh["name"] ?? "";
            if (name.Length == 0)
                name = (string?)(json["nodes"]?.AsArray().FirstOrDefault(n => (int?)n?["mesh"] == m)?["name"]) ?? "";
            changed.Add(name);
        }
        if (changed.Count > 0) WriteGlb(glbOut, json, bin);
        return changed;
    }

    private static bool IsCloth(Mesh mesh) =>
        mesh.ExtendedData?.UserMeshProperties is { } p && (p.MeshFlags & DivinityModelFlag.Cloth) != 0;

    /// <summary>The simulated mesh of a cloth pair: named "Physics…" here, flagged as such in the game's own files.</summary>
    private static bool IsSimulated(Mesh mesh) =>
        IsPhysicsMesh(mesh.Name) || (mesh.ExtendedData?.UserMeshProperties?.ClothFlags.ToString() ?? "").Contains("ClothPhysics");

    private static List<int> Triangles(Mesh mesh) =>
        mesh.PrimaryTopology.Indices ?? mesh.PrimaryTopology.Indices16?.Select(i => (int)i).ToList() ?? new List<int>();

    /// <summary>
    /// The points the game simulates for a physics mesh, in the game's own numbering: vertices at the
    /// same place are one point, points are numbered in the order the triangles first use them, and a
    /// point on a single triangle whose corners are all pinned is left out. (Worked out from the game's
    /// own clothes, whose stored numbers this reproduces.)
    /// </summary>
    public static List<OpenTK.Mathematics.Vector3> ClothPoints(Mesh mesh)
    {
        var verts = mesh.PrimaryVertexData.Vertices;
        var index = Triangles(mesh);
        var ids = new Dictionary<(int, int, int), int>();
        var positions = new List<OpenTK.Mathematics.Vector3>();
        var pinned = new List<bool>();
        var corner = new int[index.Count];
        for (var i = 0; i < index.Count; i++)
        {
            var v = verts[index[i]];
            var key = ((int)MathF.Round(v.Position.X * 100000f), (int)MathF.Round(v.Position.Y * 100000f), (int)MathF.Round(v.Position.Z * 100000f));
            if (!ids.TryGetValue(key, out var id))
            {
                id = positions.Count;
                ids[key] = id;
                positions.Add(v.Position);
                pinned.Add(true);
            }
            if (Math.Round(v.Color0.X * 255f) > 0) pinned[id] = false;
            corner[i] = id;
        }
        var uses = new int[positions.Count];
        var onlyPinned = new bool[positions.Count];
        Array.Fill(onlyPinned, true);
        for (var t = 0; t + 2 < corner.Length; t += 3)
        {
            var all = pinned[corner[t]] && pinned[corner[t + 1]] && pinned[corner[t + 2]];
            for (var k = 0; k < 3; k++)
            {
                uses[corner[t + k]]++;
                if (!all) onlyPinned[corner[t + k]] = false;
            }
        }
        return positions.Where((_, i) => !(uses[i] == 1 && onlyPinned[i])).ToList();
    }

    /// <summary>
    /// For every drawn cloth mesh of a mesh file: the physics mesh it follows and, per vertex, the
    /// physics points it follows (nearest first; a second and third only while they are not much
    /// further away than the nearest).
    /// </summary>
    public static List<ClothLink> ClothLinks(string gr2Path)
    {
        using var prof_ = Prof.Time("gr2 ClothLinks");
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var meshes = root.Meshes ?? new();
        var physics = meshes.Where(m => IsSimulated(m) && IsCloth(m))
            .Select(m => (Mesh: m, Points: ClothPoints(m))).Where(p => p.Points.Count is > 0 and < 65535).ToList();
        var links = new List<ClothLink>();
        if (physics.Count == 0) return links;
        foreach (var mesh in meshes.Where(m => !IsSimulated(m) && IsCloth(m)))
        {
            var verts = mesh.PrimaryVertexData.Vertices;
            if (verts.Count == 0) continue;
            // The physics mesh it follows is the one its moving vertices lie closest to.
            var moving = verts.Where(v => v.Color0.X > 0.002f).ToList();
            if (moving.Count == 0) continue;
            var step = Math.Max(1, moving.Count / 200);
            var sample = moving.Where((_, i) => i % step == 0).ToList();
            var owner = physics.OrderBy(p => sample.Average(v => p.Points.Min(q => (q - v.Position).LengthSquared))).First();
            var points = owner.Points;

            using var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.SmallestSize, true))
            {
                var buffer = new byte[6];
                foreach (var v in verts)
                {
                    int a = -1, b = -1, c = -1;
                    float da = float.MaxValue, db = float.MaxValue, dc = float.MaxValue;
                    for (var i = 0; i < points.Count; i++)
                    {
                        var d = (points[i] - v.Position).LengthSquared;
                        if (d < da) { c = b; dc = db; b = a; db = da; a = i; da = d; }
                        else if (d < db) { c = b; dc = db; b = i; db = d; }
                        else if (d < dc) { c = i; dc = d; }
                    }
                    // Further points count only while they are within about two and a half times the
                    // nearest one's distance, as in the game's own files.
                    var limit = Math.Max(MathF.Sqrt(da), 1e-5f) * 2.6f;
                    if (b >= 0 && MathF.Sqrt(db) > limit) { b = -1; c = -1; }
                    if (c >= 0 && MathF.Sqrt(dc) > limit) c = -1;
                    BitConverter.TryWriteBytes(buffer.AsSpan(0, 2), (ushort)a);
                    BitConverter.TryWriteBytes(buffer.AsSpan(2, 2), b >= 0 ? (ushort)b : ushort.MaxValue);
                    BitConverter.TryWriteBytes(buffer.AsSpan(4, 2), c >= 0 ? (ushort)c : ushort.MaxValue);
                    z.Write(buffer, 0, 6);
                }
            }
            links.Add(new ClothLink { Physics = owner.Mesh.Name, Visible = mesh.Name, Closest = packed.ToArray(), Count = verts.Count * 3 });
        }
        return links;
    }

    /// <summary>What a mesh file holds for cloth physics, in a line for the check list (null when nothing).</summary>
    public static (string Status, string Message)? ClothSummary(string gr2Path, IReadOnlyCollection<string> painted)
    {
        using var prof_ = Prof.Time("gr2 ClothSummary");
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var meshes = root.Meshes ?? new();
        var physics = meshes.Where(m => IsPhysicsMesh(m.Name)).ToList();
        var following = meshes.Where(m => !IsPhysicsMesh(m.Name) && IsCloth(m)).ToList();
        if (physics.Count == 0 && following.Count == 0) return null;
        if (physics.Count == 0)
            return ("warning", $"{string.Join(", ", following.Select(m => m.Name))} has a Physics vertex group, but there is no physics mesh (a simple mesh named “Physics…”) for it to follow. It will not move.");
        var unpainted = physics.Where(m => !IsCloth(m)).Select(m => m.Name).ToList();
        if (unpainted.Count > 0)
            return ("warning", $"The physics mesh {string.Join(", ", unpainted)} has no Physics vertex group, so nothing says where it is held. It was left out of the simulation.");
        if (following.Count == 0)
            return ("warning", $"There is a physics mesh ({string.Join(", ", physics.Select(m => m.Name))}) but no drawn mesh has a Physics vertex group, so nothing follows it.");
        var loose = physics.Where(m => m.PrimaryVertexData.Vertices.All(v => v.Color0.X > 0.002f)).Select(m => m.Name).ToList();
        if (loose.Count > 0)
            return ("warning", $"No part of the physics mesh {string.Join(", ", loose)} is held (weight 0 in its Physics group), so the cloth would fall off the character.");
        var links = ClothLinks(gr2Path);
        return ("ok", string.Join(" ", links.Select(l => $"{l.Visible} moves with {l.Physics} ({ClothPoints(meshes.First(m => m.Name == l.Physics)).Count} physics points).")));
    }
}
