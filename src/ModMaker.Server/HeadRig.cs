using LSLib.Granny.Model;
using OpenTK.Mathematics;

namespace ModMaker;

// A race body's own head part (the "head…" meshes on the game's face rig).

public partial class ModelConverter
{
    /// <summary>
    /// Rebuilds a head part's skeleton on the body's own bones: every bone the face rig shares with
    /// the body (spine, neck, head, shoulders, with their offset bones) is taken from the body's
    /// skeleton exactly, and only the bones the body does not have (face, eyes) stay from the face rig,
    /// kept where they were.
    /// The game poses the shared bones of a head from the body bone by bone, so a face rig with other
    /// proportions (the human one under a halfling-sized avatar) drifts off the body whenever the body
    /// bends: seen in game 2026-11-18 as the face sliding off the neck and hair.
    /// </summary>
    /// <param name="alsoKeep">Body bones the head meshes hang from that the face rig may lack (shoulders under a neck mesh); kept with everything above them.</param>
    public static void GraftHeadSkeleton(string bodySkeletonGr2, string headSkeletonGr2, IEnumerable<string>? alsoKeep = null)
    {
        using var prof_ = Prof.Time("gr2 GraftHeadSkeleton");
        var bodyBones = LSLib.Granny.GR2Utils.LoadModel(bodySkeletonGr2).Skeletons[0].Bones;
        foreach (var b in bodyBones) b.UpdateWorldTransform(bodyBones);
        var root = LSLib.Granny.GR2Utils.LoadModel(headSkeletonGr2);
        var skeleton = root.Skeletons[0];
        var headBones = skeleton.Bones;
        foreach (var b in headBones) b.UpdateWorldTransform(headBones);
        var inHead = new HashSet<string>(headBones.Select(b => b.Name));
        var wanted = new HashSet<string>(alsoKeep ?? Array.Empty<string>());
        var extra = new HashSet<int>();
        for (var i = 0; i < bodyBones.Count; i++)
        {
            if (!wanted.Contains(bodyBones[i].Name)) continue;
            for (var p = i; p >= 0 && extra.Add(p); p = bodyBones[p].ParentIndex) { }
        }
        // the body has plain stand-ins for these; the head part uses the face rig's own
        static bool FaceOnly(string n) => n is "eye_l" or "eye_r" || n.StartsWith("Hair_") || n.StartsWith("Socket_Hair_");
        static string Plain(string n) => n.EndsWith(OffsetSuffix) ? n[..^OffsetSuffix.Length] : n;

        static void SetLocal(Bone bone, Matrix4 local)
        {
            var t = new LSLib.Granny.GR2.Transform();
            t.SetTranslation(local.ExtractTranslation());
            t.SetRotation(local.ExtractRotation());
            var s = local.ExtractScale();
            if ((s - Vector3.One).Length > 1e-3f) t.SetScale(s);
            bone.Transform = t;
        }

        var result = new List<Bone>();
        var index = new Dictionary<string, int>();
        var worlds = new Dictionary<string, Matrix4>();
        var kept = new int[bodyBones.Count];
        for (var i = 0; i < bodyBones.Count; i++)
        {
            var b = bodyBones[i];
            kept[i] = -1;
            if (FaceOnly(Plain(b.Name)) || index.ContainsKey(b.Name)) continue;
            if (!inHead.Contains(Plain(b.Name)) && !extra.Contains(i)) continue;
            var p = b.ParentIndex;
            while (p >= 0 && kept[p] < 0) p = bodyBones[p].ParentIndex;
            var world = b.WorldTransform;
            if (p != b.ParentIndex) SetLocal(b, p < 0 ? world : world * bodyBones[p].WorldTransform.Inverted());
            b.ParentIndex = p < 0 ? -1 : kept[p];
            kept[i] = result.Count;
            index[b.Name] = result.Count;
            worlds[b.Name] = world;
            result.Add(b);
        }
        foreach (var h in headBones)
        {
            if (index.ContainsKey(h.Name)) continue;
            var parent = h.IsRoot ? null : headBones[h.ParentIndex];
            if (parent != null && !index.ContainsKey(parent.Name))
                throw new InvalidOperationException($"the face rig bone {h.Name} hangs from a bone that was not kept");
            var world = h.WorldTransform;
            var parentWorld = parent == null ? Matrix4.Identity : worlds[parent.Name];
            var before = parent == null ? Matrix4.Identity : parent.WorldTransform;
            var same = true;
            for (var r = 0; r < 4 && same; r++)
                for (var c = 0; c < 4 && same; c++)
                    same = MathF.Abs(parentWorld[r, c] - before[r, c]) < 1e-6f;
            if (!same) SetLocal(h, world * parentWorld.Inverted());
            h.ParentIndex = parent == null ? -1 : index[parent.Name];
            index[h.Name] = result.Count;
            worlds[h.Name] = world;
            result.Add(h);
        }
        if (result.Count(b => b.ParentIndex < 0) != 1)
            throw new InvalidOperationException("the body and the face rig do not start from the same bone");

        skeleton.Bones = result;
        skeleton.UpdateWorldTransforms();
        for (var i = 0; i < result.Count; i++) result[i].ExportIndex = i;
        var tmp = headSkeletonGr2 + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, headSkeletonGr2, true);
    }

    /// <summary>
    /// Of every weight a vertex has on one of <paramref name="fromBones"/>, the share <paramref name="keep"/>
    /// (0..1) stays and the rest goes to <paramref name="toBone"/>: the part then follows those bones that
    /// much less. Returns how many vertices changed.
    /// </summary>
    public static int MoveWeightShare(string gr2Path, IReadOnlyCollection<string> fromBones, string toBone, float keep)
    {
        keep = Math.Clamp(keep, 0f, 1f);
        var from = new HashSet<string>(fromBones, StringComparer.OrdinalIgnoreCase);
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var changed = 0;
        foreach (var mesh in root.Meshes ?? new())
        {
            var bindings = mesh.BoneBindings;
            var verts = mesh.PrimaryVertexData?.Vertices;
            if (bindings == null || verts == null || verts.Count == 0 || !verts[0].Format.HasBoneWeights) continue;
            var moving = Enumerable.Range(0, bindings.Count).Where(i => from.Contains(bindings[i].BoneName)).ToHashSet();
            if (moving.Count == 0) continue;
            var target = bindings.FindIndex(b => string.Equals(b.BoneName, toBone, StringComparison.OrdinalIgnoreCase));
            if (target < 0)
            {
                if (bindings.Count >= 255) continue;
                bindings.Add(new BoneBinding { BoneName = toBone, OBBMin = new float[3], OBBMax = new float[3], TriangleIndices = new List<int>() });
                target = bindings.Count - 1;
            }
            foreach (var v in verts)
            {
                var w = v.BoneWeights;
                var ix = v.BoneIndices;
                var moved = 0;
                for (var k = 0; k < Vertex.MaxBoneInfluences; k++)
                {
                    if (w[k] == 0 || !moving.Contains(ix[k])) continue;
                    var left = (byte)MathF.Round(w[k] * keep);
                    moved += w[k] - left;
                    w[k] = left;
                }
                if (moved == 0) continue;
                var slot = -1;
                for (var k = 0; k < Vertex.MaxBoneInfluences && slot < 0; k++)
                    if (w[k] > 0 && ix[k] == target) slot = k;
                for (var k = 0; k < Vertex.MaxBoneInfluences && slot < 0; k++)
                    if (w[k] == 0) slot = k;
                if (slot < 0) continue; // no room on this vertex: left as it was
                w[slot] = (byte)Math.Min(255, w[slot] + moved);
                ix[slot] = (byte)target;
                v.BoneWeights = w;
                v.BoneIndices = ix;
                changed++;
            }
        }
        if (changed == 0) return 0;
        PrepareFramesForSaving(root, null);
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
        try { FixBoneBounds(gr2Path); } catch (Exception e) { Console.Error.WriteLine($"Could not complete the bone bounds of {gr2Path}: {e.Message}"); }
        return changed;
    }

    /// <summary>
    /// Puts the swinging bones of a skeleton where the mesh that hangs from them is. On the game's own body
    /// they are in the right place already; on a body with other proportions the piece can sit a hand's
    /// width away from them and would swing about a point in mid-air. Each chain of swinging bones is moved
    /// (as a whole, keeping its direction) so that it starts at the end of its vertices that is nearest the
    /// pelvis. Returns how many chains were moved.
    /// </summary>
    /// <param name="glb">The piece as exported, skinned to bones of these names.</param>
    public static int MoveSwingBonesToMesh(string skeletonGr2, string glb, IReadOnlyCollection<string> swingBones)
    {
        var root = LSLib.Granny.GR2Utils.LoadModel(skeletonGr2);
        var skeleton = root.Skeletons[0];
        var bones = skeleton.Bones;
        foreach (var b in bones) b.UpdateWorldTransform(bones);
        var swing = new HashSet<string>(swingBones, StringComparer.OrdinalIgnoreCase);
        // the chain each swinging bone belongs to: its topmost swinging ancestor
        string ChainOf(Bone b)
        {
            var top = b;
            for (var p = b.ParentIndex; p >= 0 && swing.Contains(bones[p].Name); p = bones[p].ParentIndex) top = bones[p];
            return top.Name;
        }
        var chains = bones.Where(b => swing.Contains(b.Name)).ToDictionary(b => b.Name, ChainOf, StringComparer.OrdinalIgnoreCase);
        if (chains.Count == 0) return 0;

        // every vertex that swings, by chain
        var points = new Dictionary<string, List<Vector3>>(StringComparer.OrdinalIgnoreCase);
        var (json, bin) = ReadGlb(glb);
        var meshes = json["meshes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray();
        foreach (var node in json["nodes"]?.AsArray() ?? new System.Text.Json.Nodes.JsonArray())
        {
            if ((int?)node?["mesh"] is not { } meshIndex || (int?)node?["skin"] is not { } skinIndex) continue;
            var names = json["skins"]![skinIndex]!["joints"]!.AsArray().Select(j => (string?)json["nodes"]![(int)j!]!["name"] ?? "").ToList();
            foreach (var prim in meshes[meshIndex]!["primitives"]!.AsArray())
            {
                var attrs = prim!["attributes"]!;
                if ((int?)attrs["POSITION"] is not { } pi || (int?)attrs["JOINTS_0"] is not { } ji || (int?)attrs["WEIGHTS_0"] is not { } wi) continue;
                var pos = ReadAccessor(json, bin, pi);
                var joints = ReadAccessor(json, bin, ji);
                var weights = ReadAccessor(json, bin, wi);
                var scale = weights.Length > 0 && weights.Max() > 1.5 ? 1.0 / weights.Max() : 1.0; // weights stored as bytes or shorts
                for (var v = 0; v < pos.Length / 3; v++)
                {
                    var share = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    for (var k = 0; k < 4; k++)
                    {
                        var j = (int)joints[v * 4 + k];
                        if (j < 0 || j >= names.Count || !chains.TryGetValue(names[j], out var chain)) continue;
                        share[chain] = share.GetValueOrDefault(chain) + weights[v * 4 + k] * scale;
                    }
                    foreach (var (chain, w) in share)
                        if (w >= 0.25)
                        {
                            if (!points.TryGetValue(chain, out var list)) points[chain] = list = new List<Vector3>();
                            list.Add(new Vector3((float)pos[v * 3], (float)pos[v * 3 + 1], (float)pos[v * 3 + 2]));
                        }
                }
            }
        }

        var pelvis = bones.FirstOrDefault(b => b.Name == "Root_M")?.WorldTransform.ExtractTranslation();
        var moved = 0;
        foreach (var (chain, list) in points)
        {
            if (list.Count < 4) continue;
            var bone = bones.First(b => b.Name.Equals(chain, StringComparison.OrdinalIgnoreCase));
            var from = pelvis ?? bone.WorldTransform.ExtractTranslation();
            // where the piece is attached: the tenth of its vertices nearest the pelvis
            var near = list.OrderBy(p => (p - from).LengthSquared).Take(Math.Max(4, list.Count / 10)).ToList();
            var pivot = near.Aggregate(Vector3.Zero, (a, p) => a + p) / near.Count;
            var world = bone.WorldTransform;
            if ((world.ExtractTranslation() - pivot).Length < 0.01f) continue; // within a centimetre: leave it
            world.M41 = pivot.X; world.M42 = pivot.Y; world.M43 = pivot.Z;
            var parentWorld = bone.ParentIndex < 0 ? Matrix4.Identity : bones[bone.ParentIndex].WorldTransform;
            var local = world * parentWorld.Inverted();
            var t = new LSLib.Granny.GR2.Transform();
            t.SetTranslation(local.ExtractTranslation());
            t.SetRotation(local.ExtractRotation());
            var s = local.ExtractScale();
            if ((s - Vector3.One).Length > 1e-3f) t.SetScale(s);
            bone.Transform = t;
            moved++;
        }
        if (moved == 0) return 0;
        skeleton.UpdateWorldTransforms();
        var tmp = skeletonGr2 + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, skeletonGr2, true);
        return moved;
    }

    /// <summary>
    /// Makes the eyes follow the game's eye bones only partly: of every weight on an eye bone, the share
    /// <paramref name="keep"/> (0..1) stays and the rest goes to the head bone, so the eyes turn that much
    /// less far. The game aims the eye bones itself and has no limits to set; large flat eyes otherwise
    /// turn into the head. Returns how many vertices changed, and how many eye meshes could not be
    /// changed because they hang rigidly from one bone.
    /// </summary>
    public static (int Changed, int RigidMeshes) LimitEyeMovement(string gr2Path, float keep)
    {
        using var prof_ = Prof.Time("gr2 LimitEyeMovement");
        keep = Math.Clamp(keep, 0f, 1f);
        var root = LSLib.Granny.GR2Utils.LoadModel(gr2Path);
        var changed = 0;
        var rigid = 0;
        foreach (var mesh in root.Meshes ?? new())
        {
            var bindings = mesh.BoneBindings;
            var verts = mesh.PrimaryVertexData?.Vertices;
            if (bindings == null || verts == null || verts.Count == 0) continue;
            var eyes = Enumerable.Range(0, bindings.Count).Where(i => bindings[i].BoneName is "eye_l" or "eye_r").ToHashSet();
            if (eyes.Count == 0) continue;
            if (!verts[0].Format.HasBoneWeights) { rigid++; continue; }
            var head = bindings.FindIndex(b => b.BoneName == "Head_M");
            if (head < 0)
            {
                if (bindings.Count >= 255) continue;
                bindings.Add(new BoneBinding { BoneName = "Head_M", OBBMin = new float[3], OBBMax = new float[3], TriangleIndices = new List<int>() });
                head = bindings.Count - 1;
            }
            foreach (var v in verts)
            {
                var w = v.BoneWeights;
                var ix = v.BoneIndices;
                var moved = 0;
                for (var k = 0; k < Vertex.MaxBoneInfluences; k++)
                {
                    if (w[k] == 0 || !eyes.Contains(ix[k])) continue;
                    var left = (byte)MathF.Round(w[k] * keep);
                    moved += w[k] - left;
                    w[k] = left;
                }
                if (moved == 0) continue;
                var slot = -1;
                for (var k = 0; k < Vertex.MaxBoneInfluences && slot < 0; k++)
                    if (w[k] > 0 && ix[k] == head) slot = k;
                for (var k = 0; k < Vertex.MaxBoneInfluences && slot < 0; k++)
                    if (w[k] == 0) slot = k;
                if (slot < 0) continue; // no room for the head bone on this vertex: left as it was
                w[slot] = (byte)Math.Min(255, w[slot] + moved);
                ix[slot] = (byte)head;
                v.BoneWeights = w;
                v.BoneIndices = ix;
                changed++;
            }
        }
        if (changed == 0) return (0, rigid);
        PrepareFramesForSaving(root, null);
        var tmp = gr2Path + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, gr2Path, true);
        return (changed, rigid);
    }
}

// Closing the eyes. The game has no shape for it: its heads close their eyes by turning eyelid bones
// around the eyeball (the middle upper-lid bone by about 48 degrees in the sleeping pose). An avatar's
// eyelids are a blink shape key instead.
//
// How the game weighs a shape (read from ls::Visual::UpdateBlendshapeWeightsFromSkeleton, Patch 8): it
// takes the driver bone's position, expresses it in the frame of the bone blendshape_base, and uses
// the X coordinate there, 1 cm = full. The driver does not have to be a child of blendshape_base.
// So each eye's blink driver is hung on that eye's upper-lid bone instead, at a spot that sits at X = 0
// while the lid is at rest and has risen to X = 1 cm when the lid has made its "closed" turn. The spot
// is chosen straight "below" the lid's pivot as seen along X, so the X coordinate follows 1 - cos(turn):
// flat around rest (the small lid movements of glances and expressions barely show) and rising steeply
// towards the closed turn. Nothing is weighted to the lid bones; they only carry the driver.
// (Tried first, 2026-11-18: weighting the eyelid vertices to the lid bones. The eyes closed, but every
// small lid movement in conversations was magnified into the face and the shading went dark.)
public partial class ModelConverter
{
    private static Matrix4 WorldOf(List<Bone> bones, int index)
    {
        var world = Matrix4.Identity;
        for (var i = index; i >= 0; i = bones[i].ParentIndex) world *= bones[i].Transform.ToMatrix4Composite();
        return world;
    }

    /// <summary>
    /// Hangs the blink_l / blink_r shape drivers of a head part's skeleton (changed in place) on the game's
    /// upper eyelid bones. Returns how many eyes were set up (0 when the skeleton lacks the bones or the
    /// pose does not close the lids).
    /// </summary>
    public static int HangBlinkOnEyelids(string headSkeletonGr2, string stockRigGr2, string sleepingPoseGr2)
    {
        var stock = LSLib.Granny.GR2Utils.LoadModel(stockRigGr2).Skeletons[0].Bones;
        var pose = LSLib.Granny.GR2Utils.LoadModel(sleepingPoseGr2);
        var root = LSLib.Granny.GR2Utils.LoadModel(headSkeletonGr2);
        var skeleton = root.Skeletons[0];
        var bones = skeleton.Bones;
        var done = 0;
        foreach (var side in new[] { "l", "r" })
        {
            var lidName = $"eye_{side}_upperlid_02";
            var driverName = ShapeDrivers.BoneName("blink_" + side);
            var lid = bones.FindIndex(b => b.Name == lidName);
            var baseIndex = bones.FindIndex(b => b.Name == "blendshape_base");
            if (lid < 0 || baseIndex < 0 || bones.FindIndex(b => b.Name == driverName) < 0) continue;
            var track = (pose.TrackGroups ?? new()).SelectMany(g => g.TransformTracks ?? new()).FirstOrDefault(t => t.Name == lidName);
            if (track?.OrientationCurve?.CurveData is not LSLib.Granny.Model.CurveData.D4Constant32f q || q.Controls is not { Length: >= 4 }) continue;
            // The face animations put the lid bone at the stock rig's own rest whenever it is not turning,
            // which is a hair off what the rebuilt skeleton holds; the stock value is the one that counts.
            if (stock.FirstOrDefault(b => b.Name == lidName) is { } stockLid) bones[lid].Transform = stockLid.Transform;
            var restLocal = bones[lid].Transform.ToMatrix4Composite();
            var closedLocal = new LSLib.Granny.GR2.Transform();
            closedLocal.SetTranslation(bones[lid].Transform.Translation);
            closedLocal.SetRotation(new Quaternion(q.Controls[0], q.Controls[1], q.Controls[2], q.Controls[3]));
            var turn = restLocal.Inverted() * closedLocal.ToMatrix4Composite(); // in the frame the lid bone hangs in
            var parentWorld = bones[lid].IsRoot ? Matrix4.Identity : WorldOf(bones, bones[lid].ParentIndex);
            var worldTurn = parentWorld.Inverted() * turn * parentWorld;
            var angle = MathF.Acos(Math.Clamp((worldTurn.M11 + worldTurn.M22 + worldTurn.M33 - 1f) / 2f, -1f, 1f));
            var axis = new Vector3(worldTurn.M23 - worldTurn.M32, worldTurn.M31 - worldTurn.M13, worldTurn.M12 - worldTurn.M21);
            if (angle < 0.2f || axis.Length < 1e-5f) continue;
            axis.Normalize();

            var baseWorld = WorldOf(bones, baseIndex);
            var along = baseWorld.Row0.Xyz.Normalized();   // the direction the game reads the weight along
            var origin = baseWorld.Row3.Xyz;
            var across = along - axis * Vector3.Dot(along, axis); // that direction, within the plane the lid turns in
            if (across.Length < 0.3f) continue;
            var share = across.Length;
            across.Normalize();
            // a little of sin(turn) on top of 1 - cos(turn): a lid lowered slightly (a glance down) closes the
            // eye a little, and a lid raised (surprise, fear, a glance up) opens it a touch instead of closing it
            const float lean = 0.2f;
            var reach = 0.01f / (share * (1f - MathF.Cos(angle) + lean * MathF.Sin(angle)));

            // the lid's pivot goes to the height (along that direction) where the driver, hanging "reach"
            // below it, sits exactly at 0
            var pivot = (restLocal * parentWorld).Row3.Xyz;
            var shift = along * (reach * share - Vector3.Dot(pivot - origin, along));
            var offset = new LSLib.Granny.GR2.Transform();
            offset.SetTranslation(Vector3.TransformVector(shift, parentWorld.Inverted()));
            var hangsIn = offset.ToMatrix4Composite() * parentWorld;
            var lidWorld = restLocal * hangsIn;
            // check with the real matrices before changing anything: 0 at rest, 1 cm when closed
            // (which way the lean goes depends on which way the lid turns: the right one passes)
            Vector3? found = null;
            foreach (var way in new[] { 1f, -1f })
            {
                var candidate = pivot + shift - across * reach + Vector3.Cross(axis, across) * (way * lean * reach);
                var closedSpot = Vector3.TransformPosition(candidate, hangsIn.Inverted() * turn * hangsIn);
                var atRest = Vector3.Dot(candidate - origin, along);
                var atClosed = Vector3.Dot(closedSpot - origin, along);
                if (MathF.Abs(atRest) <= 2e-4f && MathF.Abs(atClosed - 0.01f) <= 1e-3f) { found = candidate; break; }
            }
            if (found is not { } spot) continue;

            // a bone in front of the lid bone moves its pivot there
            bones.Insert(lid, new Bone
            {
                Name = lidName + OffsetSuffix,
                ParentIndex = bones[lid].ParentIndex,
                Transform = offset,
                LODError = bones[lid].LODError,
                ExtendedData = bones[lid].ExtendedData
            });
            for (var i = 0; i < bones.Count; i++)
                if (i != lid && bones[i].ParentIndex >= lid) bones[i].ParentIndex++;
            bones[lid + 1].ParentIndex = lid;

            // move the driver bone to just behind the lid bone in the list (parents come first) and hang it there
            var driver = bones.FindIndex(b => b.Name == driverName);
            var bone = bones[driver];
            bones.RemoveAt(driver);
            foreach (var b in bones) if (b.ParentIndex > driver) b.ParentIndex--;
            lid = bones.FindIndex(b => b.Name == lidName);
            bones.Insert(lid + 1, bone);
            for (var i = 0; i < bones.Count; i++)
                if (i != lid + 1 && bones[i].ParentIndex > lid) bones[i].ParentIndex++;
            bone.ParentIndex = lid;
            var local = new LSLib.Granny.GR2.Transform();
            local.SetTranslation(Vector3.TransformPosition(spot, lidWorld.Inverted()));
            bone.Transform = local;
            done++;
        }
        if (done == 0) return 0;
        skeleton.UpdateWorldTransforms();
        for (var i = 0; i < bones.Count; i++) bones[i].ExportIndex = i;
        var tmp = headSkeletonGr2 + ".tmp";
        var o = Bg3Options();
        KeepVertexFrames(root);
        o.Input = root;
        o.InputFormat = ExportFormat.GR2;
        o.OutputPath = tmp;
        o.OutputFormat = ExportFormat.GR2;
        new Exporter { Options = o }.Export();
        File.Move(tmp, headSkeletonGr2, true);
        return done;
    }
}
