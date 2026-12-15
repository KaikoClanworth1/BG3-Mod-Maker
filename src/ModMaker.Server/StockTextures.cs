using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using BCnEncoder.Shared.ImageFiles;
using LSLib.VirtualTextures;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace ModMaker;

/// <summary>Plain RGBA pixels, 8 bits per channel.</summary>
public class Pixels
{
    public int W, H;
    public byte[] D = Array.Empty<byte>();

    public Pixels(int w, int h) { W = w; H = h; D = new byte[w * h * 4]; }

    /// <summary>Channel value 0..1 at a position given in 0..1 texture coordinates (nearest pixel).</summary>
    public float At(float u, float v, int channel)
    {
        var x = Math.Clamp((int)(u * W), 0, W - 1);
        var y = Math.Clamp((int)(v * H), 0, H - 1);
        return D[(y * W + x) * 4 + channel] / 255f;
    }

    /// <summary>Halve until neither side is larger than the limit.</summary>
    public Pixels LimitTo(int max)
    {
        var p = this;
        while (p.W > max || p.H > max)
        {
            var q = new Pixels(p.W / 2, p.H / 2);
            for (var y = 0; y < q.H; y++)
            {
                for (var x = 0; x < q.W; x++)
                {
                    var a = (y * 2 * p.W + x * 2) * 4;
                    var b = a + p.W * 4;
                    for (var c = 0; c < 4; c++)
                        q.D[(y * q.W + x) * 4 + c] = (byte)((p.D[a + c] + p.D[a + 4 + c] + p.D[b + c] + p.D[b + 4 + c] + 2) / 4);
                }
            }
            p = q;
        }
        return p;
    }
}

/// <summary>What one stock mesh should look like in Blender and the preview, as ordinary glTF material data.</summary>
public class BakedLook
{
    public bool Hidden;
    public byte[]? BaseColor;
    public string BaseMime = "image/png";
    public byte[]? Normal;
    public string AlphaMode = "OPAQUE";
    public double Roughness = 0.6;
    public bool DoubleSided;
}

/// <summary>
/// Turns the game's character materials into ordinary colour and normal textures. The game computes
/// skin, eye and hair colour in its shaders from mask textures and colour parameters; this does a
/// simplified version of the same so stock bodies, heads and hair look right outside the game.
/// </summary>
[SupportedOSPlatform("windows")]
public partial class GameData
{
    private const int LookVersion = 3;
    private readonly Dictionary<string, (VirtualTileSet Set, List<FourCCTextureMeta> Textures)> _tileSets = new();

    public static Pixels DecodeDds(byte[] ddsBytes)
    {
        using var ms = new MemoryStream(ddsBytes);
        var dds = DdsFile.Load(ms);
        var colors = new BcDecoder().Decode(dds);
        var p = new Pixels((int)dds.header.dwWidth, (int)dds.header.dwHeight);
        for (var i = 0; i < colors.Length; i++)
        {
            p.D[i * 4] = colors[i].r; p.D[i * 4 + 1] = colors[i].g; p.D[i * 4 + 2] = colors[i].b; p.D[i * 4 + 3] = colors[i].a;
        }
        return p;
    }

    /// <summary>One layer of a virtual texture (0 colour, 1 normal, 2 physical), or null when it cannot be read.</summary>
    public Pixels? VirtualLayer(string gtex, int layer, int maxSize)
    {
        lock (_lock)
        {
            var suffix = "_" + gtex + ".gtp";
            var gtp = Textures.Find(p => p.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            if (gtp == null) return null;
            var dir = gtp[..(gtp.LastIndexOf('/') + 1)];
            var gtpName = gtp[dir.Length..];
            var setName = gtpName[..^suffix.Length];
            var localDir = CachePath("vt");
            var localGts = Path.Combine(localDir, setName + ".gts");
            if (!Textures.ExtractTo(dir + setName + ".gts", localGts)) return null;
            Textures.ExtractTo(gtp, Path.Combine(localDir, gtpName));

            if (!_tileSets.TryGetValue(setName, out var entry))
            {
                var set = new VirtualTileSet(localGts, localDir);
                entry = (set, set.FourCCMetadata.ExtractTextureMetadata());
                _tileSets[setName] = entry;
            }
            var meta = entry.Textures.FirstOrDefault(t => string.Equals(t.Name, gtex, StringComparison.OrdinalIgnoreCase));
            if (meta == null || layer >= entry.Set.TileSetLayers.Length) return null;

            var first = 0;
            while (first < entry.Set.TileSetLevels.Length - 1 && (meta.Width >> first) > maxSize) first++;
            for (var level = first; level < entry.Set.TileSetLevels.Length; level++)
            {
                var image = entry.Set.ExtractTexture(level, layer, meta);
                if (image == null) continue;
                var colors = new BcDecoder().DecodeRaw(image.Data, image.Width, image.Height, CompressionFormat.Bc3);
                var p = new Pixels(image.Width, image.Height);
                for (var i = 0; i < colors.Length; i++)
                {
                    p.D[i * 4] = colors[i].r; p.D[i * 4 + 1] = colors[i].g; p.D[i * 4 + 2] = colors[i].b; p.D[i * 4 + 3] = colors[i].a;
                }
                return p.LimitTo(maxSize);
            }
            return null;
        }
    }

    private Pixels? LoadStock(StockTexture? t, int layer, int maxSize)
    {
        if (t == null) return null;
        try
        {
            if (t.GTex != null) return VirtualLayer(t.GTex, layer, maxSize);
            if (t.Dds == null) return null;
            var dds = Textures.Read(t.Dds);
            return dds == null ? null : DecodeDds(dds).LimitTo(maxSize);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not read stock texture {t.Name}: {e.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------------ colour maths

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    private static byte ToSrgb(float linear)
    {
        linear = Math.Clamp(linear, 0f, 1f);
        var s = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)(s * 255f + 0.5f), 0, 255);
    }

    private static float[] Vec(StockMaterial m, string name, params float[] fallback) =>
        m.Values.TryGetValue(name, out var v) && v.Length >= fallback.Length ? v : fallback;

    /// <summary>Skin colour from the hemoglobin / melanin / vein map and the material's pigment colours.</summary>
    private static Pixels BakeSkin(Pixels hmvy, StockMaterial m)
    {
        var mel = Vec(m, "MelaninColor", 0.058f, 0.017f, 0.009f);
        var hem = Vec(m, "HemoglobinColor", 0.652f, 0.009f, 0.009f);
        var vein = Vec(m, "VeinColor", 0f, 0.267f, 0.586f);
        var melAmt = Vec(m, "MelaninAmount", 0.3f)[0];
        var hemAmt = Vec(m, "HemoglobinAmount", 0.8f)[0];
        var veinAmt = Vec(m, "VeinAmount", 0.5f)[0];
        float[] light = { 0.85f, 0.62f, 0.50f };

        var o = new Pixels(hmvy.W, hmvy.H);
        for (var i = 0; i < hmvy.W * hmvy.H; i++)
        {
            float h = hmvy.D[i * 4] / 255f, me = hmvy.D[i * 4 + 1] / 255f, v = hmvy.D[i * 4 + 2] / 255f;
            for (var c = 0; c < 3; c++)
            {
                var x = Lerp(light[c], mel[c], me * melAmt);
                x = Lerp(x, hem[c], h * h * hemAmt * 0.9f);
                x = Lerp(x, vein[c], v * veinAmt * 0.25f);
                o.D[i * 4 + c] = ToSrgb(x);
            }
            o.D[i * 4 + 3] = 255;
        }
        return o;
    }

    /// <summary>Eyeball colour from the sclera / iris masks and the material's eye colours.</summary>
    private static Pixels BakeEyes(Pixels parts, Pixels? region, StockMaterial m)
    {
        var iris = Vec(m, "Eyes_IrisColour", 0.154f, 0.038f, 0.016f);
        var sclera = Vec(m, "Eyes_ScleraColour", 0.4f, 0.32f, 0.29f);
        var o = new Pixels(parts.W, parts.H);
        for (var y = 0; y < parts.H; y++)
        {
            for (var x = 0; x < parts.W; x++)
            {
                var i = (y * parts.W + x) * 4;
                float pr = parts.D[i] / 255f, pg = parts.D[i + 1] / 255f, pb = parts.D[i + 2] / 255f;
                float u = (x + 0.5f) / parts.W, v = (y + 0.5f) / parts.H;
                var ao = region?.At(u, v, 0) ?? 1f;
                var ring = region != null ? 1f - region.At(u, v, 1) : 0f;
                var pupil = region != null ? 1f - region.At(u, v, 2) : 0f;
                var irisMask = Math.Clamp(Math.Max(ring * 1.6f, pg * 3f), 0f, 1f);
                for (var c = 0; c < 3; c++)
                {
                    var white = sclera[c] * 2.2f * (0.35f + 0.65f * pr);
                    var coloured = iris[c] * (0.5f + 2.2f * pg) * (1f - 0.6f * pb);
                    var value = Lerp(white, coloured, irisMask);
                    value = Lerp(value, 0.003f, pupil);
                    o.D[i + c] = ToSrgb(value * (0.55f + 0.45f * ao));
                }
                o.D[i + 3] = 255;
            }
        }
        return o;
    }

    /// <summary>Hair card colour and transparency from the id / depth / root / alpha map.</summary>
    private static Pixels BakeHair(Pixels mska, float[] colour)
    {
        var o = new Pixels(mska.W, mska.H);
        for (var i = 0; i < mska.W * mska.H; i++)
        {
            float id = mska.D[i * 4] / 255f, depth = mska.D[i * 4 + 1] / 255f;
            var shade = (0.45f + 0.9f * depth) * (0.8f + 0.4f * id);
            for (var c = 0; c < 3; c++) o.D[i * 4 + c] = ToSrgb(colour[c] * shade);
            o.D[i * 4 + 3] = mska.D[i * 4 + 3];
        }
        return o;
    }

    /// <summary>Game normal map (X in alpha or red, Y in green, DirectX style) to a standard glTF one.</summary>
    private static Pixels BakeNormal(Pixels nm)
    {
        long alphaSum = 0;
        for (var i = 3; i < nm.D.Length; i += 4) alphaSum += nm.D[i];
        var xInRed = alphaSum >= 254L * nm.W * nm.H; // two-channel formats decode with a solid alpha
        var o = new Pixels(nm.W, nm.H);
        for (var i = 0; i < nm.W * nm.H; i++)
        {
            var x = nm.D[i * 4 + (xInRed ? 0 : 3)] / 255f * 2f - 1f;
            var y = nm.D[i * 4 + 1] / 255f * 2f - 1f;
            var z = MathF.Sqrt(Math.Max(0f, 1f - x * x - y * y));
            o.D[i * 4] = (byte)Math.Clamp((int)((x * 0.5f + 0.5f) * 255f + 0.5f), 0, 255);
            o.D[i * 4 + 1] = (byte)Math.Clamp((int)((-y * 0.5f + 0.5f) * 255f + 0.5f), 0, 255);
            o.D[i * 4 + 2] = (byte)Math.Clamp((int)((z * 0.5f + 0.5f) * 255f + 0.5f), 0, 255);
            o.D[i * 4 + 3] = 255;
        }
        return o;
    }

    public static byte[] Encode(Pixels p, bool jpeg)
    {
        var bgra = new byte[p.D.Length];
        for (var i = 0; i < p.D.Length; i += 4)
        {
            bgra[i] = p.D[i + 2]; bgra[i + 1] = p.D[i + 1]; bgra[i + 2] = p.D[i]; bgra[i + 3] = p.D[i + 3];
        }
        using var bmp = new Bitmap(p.W, p.H, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, p.W, p.H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (var y = 0; y < p.H; y++) Marshal.Copy(bgra, y * p.W * 4, data.Scan0 + y * data.Stride, p.W * 4);
        bmp.UnlockBits(data);
        using var ms = new MemoryStream();
        if (jpeg)
        {
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var prm = new EncoderParameters(1);
            prm.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
            bmp.Save(ms, codec, prm);
        }
        else bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ per material

    private static readonly float[] DefaultHairColour = { 0.10f, 0.055f, 0.03f };

    /// <summary>The look of one stock mesh. Never throws: a mesh whose textures cannot be read stays plain.</summary>
    public BakedLook? BakeLook(StockMaterial m)
    {
        try
        {
            StockTexture? Tex(params string[] names) =>
                m.Textures.FirstOrDefault(t => names.Any(n => string.Equals(t.Parameter, n, StringComparison.OrdinalIgnoreCase)));

            var shader = m.Shader;
            bool Is(string part) => shader.Contains(part, StringComparison.OrdinalIgnoreCase);
            if (Is("Invisible") || Is("Tearline") || m.Mesh.Contains("Eyeshadow", StringComparison.OrdinalIgnoreCase))
                return new BakedLook { Hidden = true };

            var vt = Tex("virtualtexture");
            var look = new BakedLook();

            if (Is("CHAR_Skin"))
            {
                // Skin virtual textures hold CLEA / normal / HMVY in the colour / normal / physical layers.
                var hmvy = LoadStock(Tex("HMVY"), 0, 2048) ?? LoadStock(vt, 2, 2048);
                if (hmvy != null) look.BaseColor = Encode(BakeSkin(hmvy, m), jpeg: true);
                look.BaseMime = "image/jpeg";
                var nm = LoadStock(Tex("normalmap"), 0, 1024) ?? LoadStock(vt, 1, 1024);
                if (nm != null) look.Normal = Encode(BakeNormal(nm), jpeg: false);
                look.Roughness = 0.55;
            }
            else if (Is("CHAR_Eye"))
            {
                var parts = LoadStock(Tex("ColorsMask"), 0, 1024);
                if (parts != null) look.BaseColor = Encode(BakeEyes(parts, LoadStock(Tex("RegionMask"), 0, 1024), m), jpeg: false);
                look.Roughness = 0.15;
            }
            else if (Tex("ID_Depth_Root_Alpha_MSKA") is { } mska)
            {
                var pixels = LoadStock(mska, 0, 2048);
                var lashes = Is("Lashes");
                if (pixels != null)
                {
                    if (lashes)
                    {
                        // Lash cards: dark strands, transparency in the green channel.
                        for (var i = 0; i < pixels.W * pixels.H; i++)
                        {
                            pixels.D[i * 4 + 3] = pixels.D[i * 4 + 1];
                            pixels.D[i * 4] = 18; pixels.D[i * 4 + 1] = 12; pixels.D[i * 4 + 2] = 10;
                        }
                        look.BaseColor = Encode(pixels, jpeg: false);
                    }
                    else look.BaseColor = Encode(BakeHair(pixels, DefaultHairColour), jpeg: false);
                }
                look.AlphaMode = "MASK";
                look.DoubleSided = true;
                look.Roughness = 0.45;
            }
            else
            {
                var bm = LoadStock(Tex("basecolor"), 0, 2048) ?? LoadStock(vt, 0, 2048);
                if (bm != null)
                {
                    // Clothing is coloured in the shader: a mask says which area a spot belongs to (cloth, leather,
                    // metal: main, second, third...) and the material holds a colour for each area.
                    var mask = LoadStock(Tex("MSKColor"), 0, 2048);
                    if (mask != null) ApplyAreaColours(bm, mask, m.Values);
                    else
                    {
                        // No mask, a grey texture and one colour for every area the material names (leaves, fur): the
                        // whole of it takes that colour.
                        var colours = m.Values.Where(v => MaskAreas.ContainsValue(v.Key) && v.Value.Length >= 3).Select(v => v.Value).ToList();
                        if (colours.Count > 0 && colours.All(c => Math.Abs(c[0] - colours[0][0]) + Math.Abs(c[1] - colours[0][1]) + Math.Abs(c[2] - colours[0][2]) < 0.01f) && IsGrey(bm))
                            ApplyAreaColours(bm, null, new Dictionary<string, float[]> { ["all"] = colours[0] });
                    }
                    // A cut-out material (leaves, lace, fur cards) keeps its holes; everything else is solid.
                    var cutOut = Is("AlphaTest") && HasHoles(bm);
                    if (cutOut)
                    {
                        look.BaseColor = Encode(bm, jpeg: false);
                        look.AlphaMode = "MASK";
                    }
                    else
                    {
                        for (var i = 3; i < bm.D.Length; i += 4) bm.D[i] = 255;
                        look.BaseColor = Encode(bm, jpeg: true);
                        look.BaseMime = "image/jpeg";
                    }
                    look.DoubleSided = Is("_2S");
                }
                var nm = LoadStock(Tex("normalmap"), 0, 1024) ?? LoadStock(vt, 1, 1024);
                if (nm != null) look.Normal = Encode(BakeNormal(nm), jpeg: false);
            }
            return look.BaseColor == null && look.Normal == null ? null : look;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not prepare the look of {m.Mesh}: {e.Message}");
            return null;
        }
    }

    // The colours a clothing mask marks its areas with (each channel off, half or full), and the area they mean.
    private static readonly Dictionary<int, string> MaskAreas = new()
    {
        [210] = "Cloth_Primary", [200] = "Cloth_Secondary", [211] = "Cloth_Tertiary",
        [102] = "Leather_Primary", [2] = "Leather_Secondary", [112] = "Leather_Tertiary",
        [21] = "Metal_Primary", [20] = "Metal_Secondary", [121] = "Metal_Tertiary",
        [201] = "Accent_Color", [12] = "Custom_1", [120] = "Custom_2"
    };

    private static bool IsGrey(Pixels p)
    {
        long spread = 0, count = 0;
        for (var i = 0; i + 3 < p.D.Length; i += 4 * 11)
        {
            if (p.D[i + 3] < 100) continue;
            spread += Math.Max(p.D[i], Math.Max(p.D[i + 1], p.D[i + 2])) - Math.Min(p.D[i], Math.Min(p.D[i + 1], p.D[i + 2]));
            count++;
        }
        return count > 0 && spread / (double)count < 14;
    }

    /// <param name="mask">Null: the whole texture takes the colour given as "all".</param>
    private static void ApplyAreaColours(Pixels colour, Pixels? mask, IReadOnlyDictionary<string, float[]> values)
    {
        static float ToLinear(byte v) => MathF.Pow(v / 255f, 2.2f);
        static byte ToScreen(float v) => (byte)Math.Clamp((int)MathF.Round(MathF.Pow(Math.Clamp(v, 0f, 1f), 1f / 2.2f) * 255f), 0, 255);
        static int Step(float v) => v < 0.25f ? 0 : v < 0.75f ? 1 : 2;
        for (var y = 0; y < colour.H; y++)
        {
            for (var x = 0; x < colour.W; x++)
            {
                var u = (x + 0.5f) / colour.W;
                var v = (y + 0.5f) / colour.H;
                float[]? tint;
                if (mask == null) values.TryGetValue("all", out tint);
                else
                {
                    var code = Step(mask.At(u, v, 0)) * 100 + Step(mask.At(u, v, 1)) * 10 + Step(mask.At(u, v, 2));
                    if (code == 0 || !MaskAreas.TryGetValue(code, out var area) || !values.TryGetValue(area, out tint)) continue;
                }
                if (tint == null || tint.Length < 3) continue;
                var i = (y * colour.W + x) * 4;
                for (var c = 0; c < 3; c++) colour.D[i + c] = ToScreen(ToLinear(colour.D[i + c]) * tint[c]);
            }
        }
    }

    /// <summary>Whether a texture really has see-through parts (some textures leave the channel empty or full).</summary>
    private static bool HasHoles(Pixels p)
    {
        int clear = 0, solid = 0;
        for (var i = 3; i < p.D.Length; i += 4 * 7)
        {
            if (p.D[i] < 100) clear++;
            else if (p.D[i] > 155) solid++;
        }
        return clear > 0 && solid > 0;
    }

    public record LookFiles(string Mesh, string? BaseColor, string? Normal, bool CutOut, bool DoubleSided, bool Hidden);

    /// <summary>
    /// The game's own look of each mesh of a stock model, as texture files in the cache: for showing an in-game
    /// item in the preview as the game draws it, whatever textures came back from Blender.
    /// </summary>
    public List<LookFiles> StockLookFiles(string visualId)
    {
        var result = new List<LookFiles>();
        var dir = CachePath("looks");
        Directory.CreateDirectory(dir);
        foreach (var m in StockMaterials(visualId))
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(m.Mesh, "_LOD[0-9]+$")) continue;
            var stem = Path.Combine(dir, $"{m.MaterialId}_v{LookVersion}");
            var note = stem + ".json";
            lock (_lock)
            {
                if (!File.Exists(note))
                {
                    var look = BakeLook(m);
                    string? colourFile = null, normalFile = null;
                    if (look?.BaseColor != null)
                    {
                        colourFile = stem + (look.BaseMime == "image/jpeg" ? "_colour.jpg" : "_colour.png");
                        File.WriteAllBytes(colourFile, look.BaseColor);
                    }
                    if (look?.Normal != null)
                    {
                        normalFile = stem + "_normal.png";
                        File.WriteAllBytes(normalFile, look.Normal);
                    }
                    File.WriteAllText(note, System.Text.Json.JsonSerializer.Serialize(new LookFiles("", colourFile, normalFile,
                        look?.AlphaMode == "MASK", look?.DoubleSided == true, look?.Hidden == true)));
                }
                var files = System.Text.Json.JsonSerializer.Deserialize<LookFiles>(File.ReadAllText(note));
                if (files != null) result.Add(files with { Mesh = m.Mesh });
            }
        }
        return result;
    }

    /// <summary>
    /// A copy of a converted stock model with the game's own textures applied, made once and cached.
    /// Falls back to the plain model when the textures cannot be read.
    /// </summary>
    private string WithStockLook(string glb, string? visualId)
    {
        if (visualId == null) return glb;
        var textured = Path.ChangeExtension(glb, $".look{LookVersion}.glb");
        var failed = textured + ".failed";
        lock (_lock)
        {
            if (File.Exists(textured)) return textured;
            if (File.Exists(failed)) return glb;
            try
            {
                var looks = new Dictionary<string, BakedLook>(StringComparer.OrdinalIgnoreCase);
                var shared = new Dictionary<string, BakedLook?>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in StockMaterials(visualId))
                {
                    var hidden = m.Mesh.Contains("Eyeshadow", StringComparison.OrdinalIgnoreCase);
                    var key = m.MaterialId + (hidden ? "/hidden" : "");
                    if (!shared.TryGetValue(key, out var look)) shared[key] = look = BakeLook(m);
                    if (look != null) looks[m.Mesh] = look;
                }
                if (looks.Count == 0) throw new InvalidOperationException("no textures found for this model");
                ModelConverter.ApplyLooks(glb, textured, looks);
                return textured;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Could not apply stock textures to {Path.GetFileName(glb)}: {e.Message}");
                File.WriteAllText(failed, e.ToString());
                return glb;
            }
        }
    }
}
