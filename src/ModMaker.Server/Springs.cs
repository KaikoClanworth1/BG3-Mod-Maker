using System.Text;

namespace ModMaker;

/// <summary>The game's own private-part piece for a body: the small skeleton it hangs on and that skeleton's swinging bones.</summary>
public record PrivateRigInfo(string VisualId, string Name, string SkeletonId, string SkeletonGr2, List<string> Bones, List<string> SpringBones);

/// <summary>
/// Private parts do not use cloth physics. The game hangs the piece on a small skeleton of its own
/// (hips and pelvis shared with the body, plus a few extra bones) and a physics file makes those extra
/// bones swing, the way hair bones do. A mesh that should swing therefore has to be weighted to those
/// bones and shipped on that skeleton; the visual then names the skeleton and the game does the rest.
/// </summary>
public partial class GameData
{
    private readonly Dictionary<string, PrivateRigInfo?> _privateRigs = new();

    /// <summary>The private-part skeleton the game uses for a body, or null when that body's piece has no swinging bones.</summary>
    public PrivateRigInfo? PrivateRig(string bodyKey, string? raceId)
    {
        var cacheKey = bodyKey + "|" + raceId;
        lock (_lock)
        {
            if (_privateRigs.TryGetValue(cacheKey, out var known)) return known;
        }
        PrivateRigInfo? rig = null;
        try
        {
            var visualId = DefaultSlotVisual(bodyKey, raceId, "Private Parts");
            var visual = BankNode(visualId);
            var skeletonId = visual?.Str("SkeletonResource");
            var skeleton = BankNode(skeletonId);
            var file = skeleton?.Str("SourceFile");
            var springId = skeleton?.Str("SpringResourceID");
            if (visualId != null && visual != null && skeletonId != null && !string.IsNullOrEmpty(file) && Files.Exists(file)
                && !string.IsNullOrEmpty(springId) && !springId.StartsWith("00000000"))
            {
                var local = Extracted(file);
                var bones = ModelConverter.SkeletonBones(local).ToList();
                var body = ModelConverter.SkeletonBones(GetSkeletonGr2(bodyKey));
                // The swinging bones are the ones the body itself does not have (the end markers move nothing).
                var extra = bones.Where(b => !body.Contains(b) && !b.EndsWith("endBone", StringComparison.OrdinalIgnoreCase)).OrderBy(b => b).ToList();
                var physicsFile = BankNode(springId)?.Str("SourceFile");
                if (!string.IsNullOrEmpty(physicsFile) && Files.Exists(physicsFile))
                {
                    var text = Encoding.Latin1.GetString(Files.ReadAllBytes(physicsFile));
                    var named = extra.Where(b => text.Contains(b)).ToList();
                    if (named.Count > 0) extra = named;
                }
                if (extra.Count > 0)
                    rig = new PrivateRigInfo(visualId, visual.Str("Name") ?? visualId, skeletonId, local, bones, extra);
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not read the private-part skeleton for {bodyKey}: {e.Message}");
        }
        lock (_lock) _privateRigs[cacheKey] = rig;
        return rig;
    }

    /// <summary>
    /// A weapon of the game's own for each place a character carries one (the skeleton's marker bones),
    /// to look at while the markers are moved in Blender: by marker bone, the model's file name.
    /// </summary>
    private static readonly (string Bone, string File)[] MarkerWeapons =
    {
        ("Dummy_R_Hand", "WPN_HUM_Longsword_A_0"),
        ("Dummy_L_Hand", "WPN_HUM_Dagger_A_0"),
        ("Dummy_Sheath_Hip_L", "WPN_HUM_Longsword_A_0"),
        ("Dummy_Sheath_Hip_R", "WPN_HUM_Shortsword_A_0"),
        ("Dummy_Sheath_Upper_L", "WPN_HUM_Longsword_A_0"),
        ("Dummy_Sheath_Upper_R", "WPN_HUM_Greatsword_A_0"),
        ("Dummy_Sheath_Lower_L", "WPN_HUM_Dagger_A_0"),
        ("Dummy_Sheath_Lower_R", "WPN_HUM_Dagger_A_0"),
        ("Dummy_Sheath_Ranged", "WPN_HUM_Longbow_A_0"),
        ("Dummy_Sheath_Shield", "WPN_HUM_Shield_A_0"),
        // No instrument: lined up the same way, the game's lute (MUSIC_GEN_Guitar_Lute_A) ends up sticking
        // straight out of the back, so instruments must be carried by some rule not worked out yet.
    };

    /// <summary>Marker bone -> a GLB of the game weapon shown there. Weapons that cannot be read are left out.</summary>
    public Dictionary<string, string> MarkerWeaponGlbs()
    {
        var result = new Dictionary<string, string>();
        var byFile = new Dictionary<string, string?>();
        foreach (var (bone, file) in MarkerWeapons)
        {
            if (!byFile.TryGetValue(file, out var glb))
            {
                glb = null;
                try
                {
                    var source = Files.Find(p => p.EndsWith("/" + file + ".GR2", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                    if (source != null)
                    {
                        var visual = VisualIdForFile(source);
                        if (visual != null) glb = GetVisualGlb(visual);
                        else
                        {
                            glb = CachePath("weapons", file + ".glb");
                            if (!File.Exists(glb)) ModelConverter.Gr2ToGlb(Extracted(source), glb, dropLods: true);
                        }
                    }
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"Could not prepare the weapon {file}: {e.Message}");
                    glb = null;
                }
                byFile[file] = glb;
            }
            if (glb != null && File.Exists(glb)) result[bone] = glb;
        }
        return result;
    }

    /// <summary>What a swinging bone is called in Blender: a plain word for the ones the game's humanoids have.</summary>
    /// <summary>
    /// A copy of one of the game's spring files (a PhysX collection, "SEBD") with its joints changed. Each
    /// joint lets its bone turn freely within a range (a twist limit and a swing limit, about 5 degrees) and
    /// has a spring and a damper that act beyond it. Read from HUM_M_Genitals_Spring.bin: every joint's data
    /// block starts 0x1E4 bytes before its name ("…_Constraint") and holds, from its start:
    ///   +0xDC twist spring, +0xE0 twist damper, +0xE8 / +0xEC twist range (up, down)
    ///   +0x114 swing spring, +0x118 swing damper, +0x120..+0x12C swing range (y down, y up, z down, z up)
    /// Only those numbers change. Throws when the file is not laid out that way.
    /// </summary>
    public static byte[] PatchSpringFile(byte[] source, float range, float stiffness, float damping)
    {
        var data = (byte[])source.Clone();
        if (data.Length < 0x200 || data[0] != (byte)'S' || data[1] != (byte)'E' || data[2] != (byte)'B' || data[3] != (byte)'D')
            throw new InvalidDataException("not a spring file of the kind this reads");
        var marker = Encoding.ASCII.GetBytes("_Constraint");
        float F(int at) => BitConverter.ToSingle(data, at);
        void Scale(int at, float by, float low, float high)
        {
            var v = F(at);
            if (v == 0f) return; // 0 = "no spring": left alone
            BitConverter.GetBytes(Math.Clamp(Math.Abs(v) * by, low, high) * Math.Sign(v)).CopyTo(data, at);
        }
        var joints = 0;
        for (var i = 0x1E4; i + marker.Length <= data.Length; i++)
        {
            var hit = true;
            for (var k = 0; k < marker.Length && hit; k++) hit = data[i + k] == marker[k];
            if (!hit) continue;
            // the name starts after its length; walk back to it
            var start = i;
            while (start > 4 && data[start - 1] >= 0x20 && data[start - 1] < 0x7F) start--;
            var block = start - 0x1E4;
            if (block < 0 || BitConverter.ToInt32(data, start - 4) != i + marker.Length - start + 1) continue;
            // what a joint block looks like: four 1.0 at its start, 0.01 where the two limits keep their margin
            if (F(block) != 1f || F(block + 4) != 1f || F(block + 8) != 1f || F(block + 12) != 1f) continue;
            if (Math.Abs(F(block + 0xE4) - 0.01f) > 1e-6f || Math.Abs(F(block + 0x11C) - 0.01f) > 1e-6f) continue;
            foreach (var at in new[] { 0xDC, 0x114 }) Scale(block + at, stiffness, 1e-3f, 1e7f);
            foreach (var at in new[] { 0xE0, 0x118 }) Scale(block + at, damping, 1e-3f, 1e7f);
            foreach (var at in new[] { 0xE8, 0xEC, 0x120, 0x124, 0x128, 0x12C }) Scale(block + at, range, 0.002f, 1.5f);
            joints++;
        }
        if (joints == 0) throw new InvalidDataException("no joint was found where this expects one");
        return data;
    }

    public static string SpringLabel(string bone) => bone switch
    {
        "Penis1_M" => "Shaft",
        "Penis2_M" => "Tip",
        "Scrotum1_M" => "Scrotum",
        _ => bone.EndsWith("_M") ? bone[..^2] : bone
    };

    /// <summary>
    /// The private-part file Blender exported on the game's private-part skeleton, converted for the
    /// game. It gets the "private parts" area mark, so clothing that hides that area hides it.
    /// </summary>
    /// <param name="skeletonGr2">The skeleton to put it on when it is not the game's own: that skeleton rebuilt on the race's bones.</param>
    public void ConvertPrivatePart(string bodyKey, PrivateRigInfo rig, string glbIn, string gr2Out, string? skeletonGr2 = null)
    {
        var dir = Path.GetDirectoryName(gr2Out)!;
        Directory.CreateDirectory(dir);
        var reference = GetVisualGlb(rig.VisualId);
        var source = glbIn;
        try
        {
            var clean = Path.Combine(dir, "private_clean.glb");
            if (ModelConverter.WithoutColors(glbIn, clean)) source = clean;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not remove the exported vertex colours: {e.Message}");
        }
        glbIn = source;
        try
        {
            var prefix = GetBody(bodyKey).AssetPrefix!;
            GetBodyGlb(bodyKey);
            var mark = (byte)BodyRegionValues.GetValueOrDefault("Private_Parts", 40);
            var marked = Path.Combine(dir, "private_marked.glb");
            if (ModelConverter.PaintBodyRegions(glbIn, CachePath("bodies", prefix + ".glb"), marked, _ => true, null, _ => mark) > 0) source = marked;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"The private part could not be given its area mark: {e.Message}");
        }
        var tagged = Path.Combine(dir, "private_lslib.glb");
        ModelConverter.AddLsLibMetadata(source, reference, tagged);
        ModelConverter.GlbToGr2(tagged, gr2Out, skeletonGr2 ?? rig.SkeletonGr2);
        try { ModelConverter.FixBoneBounds(gr2Out); }
        catch (Exception e) { Console.Error.WriteLine($"Could not complete the bone bounds of {gr2Out}: {e.Message}"); }
    }
}
