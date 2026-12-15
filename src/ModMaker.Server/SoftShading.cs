using LSLib.Granny.Model;
using OpenTK.Mathematics;

namespace ModMaker;

// Soft shading for stylised models. A low-polygon anime face is drawn for flat, unlit colour; under the
// game's lights every facet and crease of it shows. Here the directions a mesh's surface is lit by
// (its vertex normals) are evened out over the neighbourhood of each vertex, so the light falls across
// the part in one smooth sweep. The shape itself does not change.
public partial class ModelConverter
{
    /// <summary>
    /// Evens out the normals of the meshes that <paramref name="strengthOf"/> gives a strength above 0
    /// (0..1: how far the evening-out reaches, from just the nearest neighbours to most of the part).
    /// Vertices at the same place share one normal, also across the softened meshes of the file, so no
    /// seam is left between them. Returns how many vertices changed.
    /// </summary>
    public static int SoftenNormals(string gr2Path, Func<string, float> strengthOf)
    {
        using var prof_ = Prof.Time("gr2 SoftenNormals");
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var chosen = (root.Meshes ?? new()).Select(m => (Mesh: m, Strength: Math.Clamp(strengthOf(m.Name ?? ""), 0f, 1f)))
            .Where(x => x.Strength > 0.001f && x.Mesh.PrimaryVertexData?.Vertices is { Count: > 0 }).ToList();
        if (chosen.Count == 0) return 0;

        // one point per place in space, shared by every vertex there
        var places = new Dictionary<(int, int, int), int>();
        var normal = new List<Vector3>();
        var reach = new List<float>();
        var links = new List<HashSet<int>>();
        var placeOf = new List<int[]>();
        foreach (var (mesh, strength) in chosen)
        {
            var verts = mesh.PrimaryVertexData.Vertices;
            var mine = new int[verts.Count];
            for (var i = 0; i < verts.Count; i++)
            {
                var p = verts[i].Position;
                var key = ((int)MathF.Round(p.X * 20000f), (int)MathF.Round(p.Y * 20000f), (int)MathF.Round(p.Z * 20000f));
                if (!places.TryGetValue(key, out var at))
                {
                    at = normal.Count;
                    places[key] = at;
                    normal.Add(Vector3.Zero);
                    reach.Add(0f);
                    links.Add(new HashSet<int>());
                }
                normal[at] += verts[i].Normal;
                reach[at] = Math.Max(reach[at], strength);
                mine[i] = at;
            }
            placeOf.Add(mine);
            var indices = mesh.PrimaryTopology?.Indices ?? mesh.PrimaryTopology?.Indices16?.Select(i => (int)i).ToList() ?? new List<int>();
            for (var t = 0; t + 2 < indices.Count; t += 3)
            {
                int a = mine[indices[t]], b = mine[indices[t + 1]], c = mine[indices[t + 2]];
                if (a != b) { links[a].Add(b); links[b].Add(a); }
                if (b != c) { links[b].Add(c); links[c].Add(b); }
                if (a != c) { links[a].Add(c); links[c].Add(a); }
            }
        }
        for (var i = 0; i < normal.Count; i++) normal[i] = normal[i].LengthSquared > 1e-12f ? normal[i].Normalized() : Vector3.UnitY;

        // Each round every point takes the average of itself and its neighbours; a point keeps taking
        // part for as many rounds as its strength allows (full strength: 40 rounds).
        const int Rounds = 40;
        var next = new Vector3[normal.Count];
        for (var round = 0; round < Rounds; round++)
        {
            for (var i = 0; i < normal.Count; i++)
            {
                if (round >= reach[i] * Rounds) { next[i] = normal[i]; continue; }
                var sum = normal[i];
                foreach (var j in links[i]) sum += normal[j];
                next[i] = sum.LengthSquared > 1e-12f ? sum.Normalized() : normal[i];
            }
            for (var i = 0; i < normal.Count; i++) normal[i] = next[i];
        }

        var changed = 0;
        for (var m = 0; m < chosen.Count; m++)
        {
            var verts = chosen[m].Mesh.PrimaryVertexData.Vertices;
            for (var i = 0; i < verts.Count; i++)
            {
                var v = verts[i];
                var n = normal[placeOf[m][i]];
                if ((n - v.Normal).LengthSquared < 1e-8f) continue;
                // the rest of the shading frame is stood back up on the new normal, keeping its handedness
                var hand = Vector3.Dot(Vector3.Cross(v.Tangent, v.Binormal), v.Normal) < 0f ? -1f : 1f;
                var t = v.Tangent - n * Vector3.Dot(v.Tangent, n);
                if (t.LengthSquared < 1e-10f) t = Vector3.Cross(n, MathF.Abs(n.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
                t.Normalize();
                v.Normal = n;
                v.Tangent = t;
                v.Binormal = Vector3.Cross(t, n) * -hand;
                if (Vector3.Dot(Vector3.Cross(v.Tangent, v.Binormal), n) * hand < 0f) v.Binormal = -v.Binormal;
                changed++;
            }
        }
        if (changed == 0) return 0;
        KeepVertexFrames(root);
        PrepareFramesForSaving(root, null);
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
        return changed;
    }
}
