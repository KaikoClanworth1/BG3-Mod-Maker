using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace ModMaker;

/// <summary>What Blender's material on one mesh looked like, as exported in the GLB.</summary>
public class MeshMaterial
{
    public string Mesh { get; set; } = "";
    /// <summary>Blender material name; material options are remembered under it.</summary>
    public string Name { get; set; } = "";
    /// <summary>Image paths are relative to the project directory; null when the material had no such texture.</summary>
    public string? BaseColor { get; set; }
    public string? Normal { get; set; }
    /// <summary>glTF packing: G = roughness, B = metalness (R = occlusion when it is the same image).</summary>
    public string? MetalRough { get; set; }
    public string? Occlusion { get; set; }
    public string? Emissive { get; set; }
    public float[] BaseColorFactor { get; set; } = { 0.8f, 0.8f, 0.8f, 1f };
    public float[] EmissiveFactor { get; set; } = { 0f, 0f, 0f };
    public float Metallic { get; set; }
    public float Roughness { get; set; } = 0.8f;
    /// <summary>True when the Blender material used alpha clipping.</summary>
    public bool AlphaClip { get; set; }
}

/// <summary>User choices for how one Blender material becomes a game material.</summary>
public class MaterialOptions
{
    public bool UseBaseColorTexture { get; set; } = true;
    /// <summary>Linear RGB multiplier applied to the base colour.</summary>
    public float[] Tint { get; set; } = { 1f, 1f, 1f };
    public bool UseNormalMap { get; set; } = true;
    public float NormalStrength { get; set; } = 1f;
    /// <summary>For normal maps authored for DirectX rather than OpenGL/Blender.</summary>
    public bool InvertNormalGreen { get; set; }
    /// <summary>
    /// For a material with no normal map in use: make one from its colour texture, treating brighter
    /// as raised, so painted detail (seams, folds, strands) catches the game's light.
    /// </summary>
    public bool AutoNormal { get; set; }
    /// <summary>How deep the made-up relief is (1 = moderate).</summary>
    public float AutoNormalStrength { get; set; } = 1f;
    public bool UseRoughnessTexture { get; set; } = true;
    /// <summary>Null = the value from Blender. With a texture in use it multiplies the texture.</summary>
    public float? Roughness { get; set; }
    public bool UseMetallicTexture { get; set; } = true;
    public float? Metallic { get; set; }
    public bool UseOcclusion { get; set; } = true;
    /// <summary>opaque | cutout (holes where the base colour texture's alpha is low).</summary>
    public string Transparency { get; set; } = "opaque";
    public bool DoubleSided { get; set; }
    public bool Glow { get; set; }
    public float GlowStrength { get; set; } = 1f;
    /// <summary>
    /// The flat, unshaded "anime" look: this share (0-1) of the colour is shown self-lit through the
    /// glow shader, whatever the light, and only the rest is lit by the game.
    /// </summary>
    public float Flat { get; set; }
    /// <summary>How bright the self-lit share is (the glow shader's multiplier).</summary>
    public float FlatBrightness { get; set; } = 1f;
    /// <summary>
    /// The flat share in the texture's own colours. The game's glow is one colour per material; with this the
    /// mesh is drawn three times in the same place, each copy glowing one of red, green and blue from that part
    /// of the texture, which add up to the texture. (Tried first on 2026-11-19; whether the game adds the
    /// three glows is seen in game.)
    /// </summary>
    public bool FlatFullColour { get; set; }
    /// <summary>
    /// Soft shading (0-1): evens out the directions the meshes with this material are lit by, so a
    /// low-polygon face or body is lit in one smooth sweep without facets or creases.
    /// </summary>
    public float SoftShading { get; set; }

    /// <summary>
    /// The dye area this material is ("" = dyes leave it alone): Cloth_Primary, Leather_Secondary,
    /// Metal_Tertiary… A dye then recolours it with its colour for that area.
    /// </summary>
    public string Dye { get; set; } = "";

    public bool IsFlat => Flat > 0.001f && !Glow;
    /// <summary>auto | standard (BC1/BC3, small files) | high (BC7, no colour banding).</summary>
    public string Quality { get; set; } = "auto";
    public int MaxSize { get; set; } = 2048;

    public static MaterialOptions DefaultsFor(MeshMaterial m) => new()
    {
        Transparency = m.AlphaClip ? "cutout" : "opaque",
        Glow = m.Emissive != null || m.EmissiveFactor.Any(v => v > 0.001f)
    };

    public float EffectiveRoughness(MeshMaterial m) => Math.Clamp(Roughness ?? m.Roughness, 0f, 1f);
    public float EffectiveMetallic(MeshMaterial m) => Math.Clamp(Metallic ?? m.Metallic, 0f, 1f);
}

/// <summary>Pulls per-mesh material info and embedded images out of the GLB Blender exported.</summary>
public static class GlbMaterials
{
    public static List<MeshMaterial> Extract(string glbPath, string outDir, string projectDir)
    {
        using var prof_ = Prof.Time("materials Extract");
        var (json, bin) = ModelConverter.ReadGlb(glbPath);
        var result = new List<MeshMaterial>();
        var saved = new Dictionary<int, string?>();
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);

        string? SaveImage(JsonNode? textureRef)
        {
            var texIndex = (int?)textureRef?["index"];
            if (texIndex == null) return null;
            var source = (int?)json["textures"]?[texIndex.Value]?["source"];
            if (source == null) return null;
            if (saved.TryGetValue(source.Value, out var done)) return done;

            var image = json["images"]?[source.Value];
            var view = (int?)image?["bufferView"];
            string? rel = null;
            if (view != null)
            {
                var bv = json["bufferViews"]![view.Value]!;
                var offset = (int?)bv["byteOffset"] ?? 0;
                var length = (int)bv["byteLength"]!;
                var ext = ((string?)image!["mimeType"] ?? "image/png") switch
                {
                    "image/jpeg" => ".jpg",
                    "image/webp" => ".webp",
                    _ => ".png"
                };
                Directory.CreateDirectory(outDir);
                var file = Path.Combine(outDir, $"image{source.Value}{ext}");
                File.WriteAllBytes(file, bin.AsSpan(offset, length).ToArray());
                rel = Path.GetRelativePath(projectDir, file);
            }
            saved[source.Value] = rel;
            return rel;
        }

        var nodes = json["nodes"]?.AsArray() ?? new JsonArray();
        var seen = new HashSet<string>();
        foreach (var node in nodes)
        {
            var meshIndex = (int?)node?["mesh"];
            if (meshIndex == null) continue;
            var mesh = json["meshes"]![meshIndex.Value]!;
            // LSLib names the GR2 mesh after the glTF mesh (Blender's mesh data), which can differ from
            // the object's name when the file holds an older copy of the data under the same name.
            var name = (string?)mesh["name"] ?? (string?)node!["name"] ?? $"mesh{meshIndex}";
            if (!seen.Add(name)) continue;

            var info = new MeshMaterial { Mesh = name, Name = name };
            var matIndex = (int?)mesh["primitives"]?[0]?["material"];
            var mat = matIndex != null ? json["materials"]?[matIndex.Value] : null;
            if (mat != null)
            {
                info.Name = (string?)mat["name"] ?? name;
                var pbr = mat["pbrMetallicRoughness"];
                info.BaseColor = SaveImage(pbr?["baseColorTexture"]);
                info.MetalRough = SaveImage(pbr?["metallicRoughnessTexture"]);
                info.Normal = SaveImage(mat["normalTexture"]);
                info.Occlusion = SaveImage(mat["occlusionTexture"]);
                info.Emissive = SaveImage(mat["emissiveTexture"]);
                // glTF defaults the factors to white / 1 when absent.
                info.BaseColorFactor = pbr?["baseColorFactor"] is JsonArray f && f.Count == 4
                    ? f.Select(v => (float)v!).ToArray()
                    : new[] { 1f, 1f, 1f, 1f };
                info.Metallic = (float?)pbr?["metallicFactor"] ?? 1f;
                info.Roughness = (float?)pbr?["roughnessFactor"] ?? 1f;
                if (mat["emissiveFactor"] is JsonArray e && e.Count == 3)
                {
                    var strength = (float?)mat["extensions"]?["KHR_materials_emissive_strength"]?["emissiveStrength"] ?? 1f;
                    info.EmissiveFactor = e.Select(v => (float)v! * strength).ToArray();
                }
                info.AlphaClip = (string?)mat["alphaMode"] == "MASK";
            }
            result.Add(info);
        }
        return result;
    }
}

/// <summary>Builds the DDS maps a BG3 character material reads, in the channel layout the game expects.</summary>
[SupportedOSPlatform("windows")]
public static class GameTextures
{
    private sealed class Pixels
    {
        public int Width, Height;
        public byte[] Rgba = Array.Empty<byte>();
    }

    private static int PowerOfTwo(int v, int max)
    {
        max = Math.Clamp(max, 64, 4096);
        var p = 4;
        while (p * 2 <= Math.Min(v, max)) p *= 2;
        // Round up when the source is closer to the next size (1500 -> 2048, not 1024).
        if (p * 2 <= max && v - p > p * 2 - v) p *= 2;
        return p;
    }

    private static Pixels Load(string path, int maxSize, int? width = null, int? height = null)
    {
        using var prof_ = Prof.Time("texture load+resize");
        using var src = new Bitmap(path);
        var w = width ?? PowerOfTwo(src.Width, maxSize);
        var h = height ?? PowerOfTwo(src.Height, maxSize);
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY); // no dark fringe at the borders
            g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
        }
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var bgra = new byte[w * h * 4];
        for (var y = 0; y < h; y++) Marshal.Copy(data.Scan0 + y * data.Stride, bgra, y * w * 4, w * 4);
        bmp.UnlockBits(data);
        for (var i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
        return new Pixels { Width = w, Height = h, Rgba = bgra };
    }

    private static Pixels Solid(byte r, byte g, byte b, byte a, int size = 64)
    {
        var px = new Pixels { Width = size, Height = size, Rgba = new byte[size * size * 4] };
        for (var i = 0; i < px.Rgba.Length; i += 4)
        {
            px.Rgba[i] = r; px.Rgba[i + 1] = g; px.Rgba[i + 2] = b; px.Rgba[i + 3] = a;
        }
        return px;
    }

    /// <summary>
    /// Encoding is by far the slowest part of a build, and most textures are the same from one build to the
    /// next. Each encoded file is kept under a key made of its pixels, size and format, so an unchanged
    /// texture is copied instead of encoded again.
    /// </summary>
    private static readonly string EncodedCache = Path.Combine(SettingsStore.CacheDir, "dds");
    private static int _pruned;

    private static (int Width, int Height) Save(Pixels px, string path, CompressionFormat format)
    {
        using var prof_ = Prof.Time("texture encode");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string? cached = null;
        try
        {
            using var hashProf = Prof.Time("texture key (hash)");
            using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            sha.AppendData(System.Text.Encoding.ASCII.GetBytes($"v1|{px.Width}x{px.Height}|{format}|Balanced|mips|"));
            sha.AppendData(px.Rgba);
            Directory.CreateDirectory(EncodedCache);
            cached = Path.Combine(EncodedCache, System.Convert.ToHexString(sha.GetHashAndReset(), 0, 20) + ".dds");
            if (File.Exists(cached) && new FileInfo(cached).Length > 128)
            {
                File.Copy(cached, path, true);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                try { File.SetLastAccessTimeUtc(cached, DateTime.UtcNow); } catch (IOException) { }
                return (px.Width, px.Height);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            cached = null; // the cache is a convenience: without it the texture is simply encoded
        }

        using var encodeProf = Prof.Time("texture encode (not cached)");
        var encoder = new BcEncoder();
        encoder.OutputOptions.GenerateMipMaps = true;
        encoder.OutputOptions.Quality = CompressionQuality.Balanced;
        encoder.OutputOptions.Format = format;
        encoder.OutputOptions.FileFormat = OutputFileFormat.Dds;
        using (var fs = File.Create(path))
            encoder.EncodeToStream(px.Rgba, px.Width, px.Height, BCnEncoder.Encoder.PixelFormat.Rgba32, fs);
        if (cached != null)
        {
            try
            {
                var part = cached + "." + Guid.NewGuid().ToString("N") + ".part";
                File.Copy(path, part, true);
                File.Move(part, cached, true);
                if (Interlocked.Exchange(ref _pruned, 1) == 0) PruneEncodedCache();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return (px.Width, px.Height);
    }

    /// <summary>Keeps the cache of encoded textures under 3 GB by dropping the ones not used for longest (once per run).</summary>
    private static void PruneEncodedCache()
    {
        try
        {
            var files = new DirectoryInfo(EncodedCache).GetFiles("*.dds").OrderByDescending(f => f.LastAccessTimeUtc).ToList();
            long total = 0;
            foreach (var f in files)
            {
                total += f.Length;
                if (total > 3L * 1024 * 1024 * 1024) f.Delete();
            }
            foreach (var stale in new DirectoryInfo(EncodedCache).GetFiles("*.part").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1))) stale.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
    private static byte LinearToSrgb(float v)
    {
        v = Math.Clamp(v, 0f, 1f);
        return ToByte(v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1f / 2.4f) - 0.055f);
    }

    private static float SrgbToLinear(byte b)
    {
        var v = b / 255f;
        return v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
    }

    /// <summary>
    /// Colour maps: BC7 keeps colours exact; BC1/BC3 store colour in 5:6:5 bits, which turns greys
    /// greenish and bands gradients, most visibly on small textures. "auto" uses BC7 up to 1024px.
    /// </summary>
    private static CompressionFormat ColourFormat(MaterialOptions o, Pixels px, bool needsAlpha)
    {
        var high = o.Quality == "high" || (o.Quality != "standard" && Math.Max(px.Width, px.Height) <= 1024);
        if (high) return CompressionFormat.Bc7;
        return needsAlpha ? CompressionFormat.Bc3 : CompressionFormat.Bc1;
    }

    /// <summary>Base colour (sRGB). Alpha is kept only for cutout materials.</summary>
    public static (int, int) WriteBaseColor(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath)
    {
        var cutout = o.Transparency == "cutout";
        // With the flat look only part of the colour is left for the game to light.
        var lit = o.IsFlat ? 1f - Math.Clamp(o.Flat, 0f, 1f) : 1f;
        var tint = new[] { m.BaseColorFactor[0] * o.Tint[0] * lit, m.BaseColorFactor[1] * o.Tint[1] * lit, m.BaseColorFactor[2] * o.Tint[2] * lit };
        Pixels px;
        if (m.BaseColor != null && o.UseBaseColorTexture)
        {
            px = Load(Path.Combine(projectDir, m.BaseColor), o.MaxSize);
            var tinted = tint.Any(t => MathF.Abs(t - 1f) > 0.002f);
            for (var i = 0; i < px.Rgba.Length; i += 4)
            {
                if (tinted)
                {
                    // The tint is a linear-light multiplier; the texture bytes are sRGB.
                    for (var c = 0; c < 3; c++) px.Rgba[i + c] = LinearToSrgb(SrgbToLinear(px.Rgba[i + c]) * tint[c]);
                }
                if (!cutout) px.Rgba[i + 3] = 255;
            }
        }
        else
        {
            px = Solid(LinearToSrgb(tint[0]), LinearToSrgb(tint[1]), LinearToSrgb(tint[2]), 255);
        }
        return Save(px, ddsPath, ColourFormat(o, px, cutout));
    }

    /// <summary>
    /// The colour the game's dye mask uses for each dye area. A mask pixel of that colour says "this
    /// part takes the dye's colour for that area" (read off the game's own masks, e.g. the chain shirt's).
    /// </summary>
    public static readonly Dictionary<string, (byte R, byte G, byte B)> DyeMaskColors = new()
    {
        ["Cloth_Primary"] = (255, 127, 0), ["Cloth_Secondary"] = (255, 0, 0), ["Cloth_Tertiary"] = (255, 127, 127),
        ["Leather_Primary"] = (127, 0, 255), ["Leather_Secondary"] = (0, 0, 255), ["Leather_Tertiary"] = (127, 127, 255),
        ["Metal_Primary"] = (0, 255, 127), ["Metal_Secondary"] = (0, 255, 0), ["Metal_Tertiary"] = (127, 255, 127),
    };

    public static bool IsDyeArea(string? name) => !string.IsNullOrEmpty(name) && DyeMaskColors.ContainsKey(name);

    /// <summary>The dye mask of a material that is one dye area all over: that area's colour, everywhere.</summary>
    public static (int, int) WriteDyeMask(string area, string ddsPath)
    {
        var c = DyeMaskColors[area];
        return Save(Solid(c.R, c.G, c.B, 255, 16), ddsPath, CompressionFormat.Bc7);
    }

    /// <summary>
    /// Base colour of a dyeable material. In a dye area the game multiplies the base colour by the
    /// area's colour, so the game's own dyeable textures are light greys there: only shading, no hue.
    /// This writes the texture's shading the same way and returns the colour that, multiplied back in,
    /// gives the material its own look when no dye is on it.
    /// </summary>
    public static (int, int) WriteDyeBase(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath, out float[] areaColor)
    {
        var cutout = o.Transparency == "cutout";
        var tint = new[] { m.BaseColorFactor[0] * o.Tint[0], m.BaseColorFactor[1] * o.Tint[1], m.BaseColorFactor[2] * o.Tint[2] };
        if (m.BaseColor == null || !o.UseBaseColorTexture)
        {
            areaColor = tint.Select(t => Math.Clamp(t, 0f, 1f)).ToArray();
            return Save(Solid(255, 255, 255, 255), ddsPath, CompressionFormat.Bc7);
        }
        var px = Load(Path.Combine(projectDir, m.BaseColor), o.MaxSize);
        var count = px.Rgba.Length / 4;
        var light = new float[count];
        var sum = new double[3];
        double lightSum = 0;
        var used = 0;
        var histogram = new int[1024];
        for (var i = 0; i < count; i++)
        {
            var r = SrgbToLinear(px.Rgba[i * 4]) * tint[0];
            var g = SrgbToLinear(px.Rgba[i * 4 + 1]) * tint[1];
            var b = SrgbToLinear(px.Rgba[i * 4 + 2]) * tint[2];
            var l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            light[i] = l;
            if (cutout && px.Rgba[i * 4 + 3] < 128) continue; // holes say nothing about the colour
            sum[0] += r; sum[1] += g; sum[2] += b;
            lightSum += l;
            used++;
            histogram[Math.Clamp((int)(l * 1023f), 0, 1023)]++;
        }
        if (used == 0 || lightSum <= 1e-6)
        {
            areaColor = new[] { 0f, 0f, 0f };
            for (var i = 0; i < count; i++) { px.Rgba[i * 4] = px.Rgba[i * 4 + 1] = px.Rgba[i * 4 + 2] = 255; if (!cutout) px.Rgba[i * 4 + 3] = 255; }
            return Save(px, ddsPath, ColourFormat(o, px, cutout));
        }
        // The brightest the shading goes (leaving out the top 2% as highlights) becomes white.
        var limit = (int)(used * 0.98);
        var seen = 0;
        var top = 1023;
        for (var i = 0; i < histogram.Length; i++)
        {
            seen += histogram[i];
            if (seen >= limit) { top = i; break; }
        }
        var white = Math.Max((top + 1) / 1024f, 1e-4f);
        var meanLight = (float)(lightSum / used);
        var color = new[] { (float)(sum[0] / used), (float)(sum[1] / used), (float)(sum[2] / used) };
        // shading x colour = the original, on average
        var gain = white / Math.Max(meanLight, 1e-6f);
        var peak = Math.Max(color.Max() * gain, 1e-6f);
        if (peak > 1f) gain /= peak;
        areaColor = color.Select(c => Math.Clamp(c * gain, 0f, 1f)).ToArray();
        for (var i = 0; i < count; i++)
        {
            var v = LinearToSrgb(light[i] / white);
            px.Rgba[i * 4] = px.Rgba[i * 4 + 1] = px.Rgba[i * 4 + 2] = v;
            if (!cutout) px.Rgba[i * 4 + 3] = 255;
        }
        return Save(px, ddsPath, ColourFormat(o, px, cutout));
    }

    /// <summary>Normal map in the game's layout: R = 0, G = Y (DirectX), B = Z, A = X. BC3.</summary>
    public static (int, int) WriteNormal(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath)
    {
        Pixels px;
        if (m.Normal != null && o.UseNormalMap && o.NormalStrength > 0.001f)
        {
            px = Load(Path.Combine(projectDir, m.Normal), o.MaxSize);
            var s = o.NormalStrength;
            for (var i = 0; i < px.Rgba.Length; i += 4)
            {
                var x = (px.Rgba[i] / 255f - 0.5f) * s;
                var y = (px.Rgba[i + 1] / 255f - 0.5f) * s;
                // Blender/glTF normals are OpenGL style (green up); the game wants DirectX (green down).
                if (!o.InvertNormalGreen) y = -y;
                px.Rgba[i] = 0;
                px.Rgba[i + 1] = ToByte(y + 0.5f);
                px.Rgba[i + 3] = ToByte(x + 0.5f);
            }
        }
        else if (o.AutoNormal && o.AutoNormalStrength > 0.001f && m.BaseColor != null)
        {
            px = ReliefFromColour(Load(Path.Combine(projectDir, m.BaseColor), o.MaxSize), o.AutoNormalStrength);
        }
        else
        {
            px = Solid(0, 128, 255, 128); // flat
        }
        return Save(px, ddsPath, CompressionFormat.Bc3);
    }

    /// <summary>
    /// A normal map made from a colour texture: its brightness is read as height (lightly blurred, so
    /// compression noise does not become grain), and the slope of that height tilts the normal.
    /// Written in the game's layout (R = 0, G = Y pointing down the image, B = 255, A = X). The texture
    /// is taken to repeat at its edges.
    /// </summary>
    private const float HardEdge = 0.35f;   // a brightness step of about a tenth of the range across one pixel

    private static Pixels ReliefFromColour(Pixels colour, float strength)
    {
        int w = colour.Width, h = colour.Height;
        var height = new float[w * h];
        for (var i = 0; i < w * h; i++)
            height[i] = (0.2126f * colour.Rgba[i * 4] + 0.7152f * colour.Rgba[i * 4 + 1] + 0.0722f * colour.Rgba[i * 4 + 2]) / 255f;
        var soft = new float[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var sum = 0f;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                        sum += height[((y + dy + h) % h) * w + (x + dx + w) % w];
                soft[y * w + x] = sum / 9f;
            }
        }
        float At(int x, int y) => soft[((y + h) % h) * w + (x + w) % w];
        // The unused part of a texture is one plain colour (whatever most of its border is). Relief is
        // left out there and for a few pixels around it: the rim of the used area is where the model's
        // seams sample, and a made-up slope there would show as a ridge along every seam.
        var empty = new bool[w * h];
        var border = new Dictionary<int, int>();
        void Count(int x, int y)
        {
            var i = (y * w + x) * 4;
            var key = colour.Rgba[i] << 16 | colour.Rgba[i + 1] << 8 | colour.Rgba[i + 2];
            border[key] = border.GetValueOrDefault(key) + 1;
        }
        for (var x = 0; x < w; x++) { Count(x, 0); Count(x, h - 1); }
        for (var y = 0; y < h; y++) { Count(0, y); Count(w - 1, y); }
        var most = border.OrderByDescending(b => b.Value).First();
        if (most.Value >= 0.6f * (2 * w + 2 * h))
        {
            int br = most.Key >> 16, bg = (most.Key >> 8) & 255, bb = most.Key & 255;
            for (var i = 0; i < w * h; i++)
                empty[i] = Math.Abs(colour.Rgba[i * 4] - br) <= 4 && Math.Abs(colour.Rgba[i * 4 + 1] - bg) <= 4 && Math.Abs(colour.Rgba[i * 4 + 2] - bb) <= 4;
        }
        bool NearEmpty(int x, int y)
        {
            for (var dy = -3; dy <= 3; dy++)
                for (var dx = -3; dx <= 3; dx++)
                    if (empty[((y + dy + h) % h) * w + (x + dx + w) % w]) return true;
            return false;
        }
        var px = new Pixels { Width = w, Height = h, Rgba = new byte[w * h * 4] };
        int used = 0, sloped = 0;
        // the same painted detail should look equally deep on a small and on a large texture
        var scale = strength * 2f * Math.Max(w, h) / 1024f;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var gx = (At(x + 1, y - 1) + 2 * At(x + 1, y) + At(x + 1, y + 1)) - (At(x - 1, y - 1) + 2 * At(x - 1, y) + At(x - 1, y + 1));
                var gy = (At(x - 1, y + 1) + 2 * At(x, y + 1) + At(x + 1, y + 1)) - (At(x - 1, y - 1) + 2 * At(x, y - 1) + At(x + 1, y - 1));
                // A sudden jump in brightness is a border, not a bump: the edge of a colour swatch, of a
                // painted outline, or of the texture's used area against its empty background. Left in,
                // those would show in game as raised rims along every seam of the model.
                if (MathF.Abs(gx) > HardEdge || MathF.Abs(gy) > HardEdge || NearEmpty(x, y)) gx = gy = 0f;
                if (!empty[y * w + x])
                {
                    used++;
                    if (MathF.Abs(gx) > 0.004f || MathF.Abs(gy) > 0.004f) sloped++;
                }
                // the normal leans away from rising height; Y is the game's (down the image)
                var nx = -gx * scale;
                var ny = -gy * scale;
                var len = MathF.Sqrt(nx * nx + ny * ny + 1f);
                var i = (y * w + x) * 4;
                px.Rgba[i] = 0;
                px.Rgba[i + 1] = ToByte(ny / len * 0.5f + 0.5f);
                px.Rgba[i + 2] = 255;
                px.Rgba[i + 3] = ToByte(nx / len * 0.5f + 0.5f);
            }
        }
        // A texture of plain colour swatches (a palette) has nothing painted to read as relief: only the
        // borders between swatches would come out, as lines across the model. It stays flat.
        if (used == 0 || sloped < 0.15f * used) return Solid(0, 128, 255, 128);
        return px;
    }

    /// <summary>Physical map: R = metalness, G = roughness, B = ambient occlusion. BC1.</summary>
    public static (int, int) WritePhysical(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath)
    {
        var rough = o.EffectiveRoughness(m);
        var metal = o.EffectiveMetallic(m);
        var useRoughTex = m.MetalRough != null && o.UseRoughnessTexture;
        var useMetalTex = m.MetalRough != null && o.UseMetallicTexture;
        var aoPath = o.UseOcclusion ? m.Occlusion : null;

        if (!useRoughTex && !useMetalTex && aoPath == null)
            return Save(Solid(ToByte(metal), ToByte(rough), 255, 255), ddsPath, CompressionFormat.Bc1);

        var basePath = useRoughTex || useMetalTex ? m.MetalRough! : aoPath!;
        var px = Load(Path.Combine(projectDir, basePath), o.MaxSize);
        var mr = useRoughTex || useMetalTex ? px : null;
        var ao = aoPath == null ? null
            : aoPath == basePath ? px
            : Load(Path.Combine(projectDir, aoPath), o.MaxSize, px.Width, px.Height);
        for (var i = 0; i < px.Rgba.Length; i += 4)
        {
            var occlusion = ao != null ? ao.Rgba[i] : (byte)255;
            var r = useRoughTex ? (byte)(mr!.Rgba[i + 1] * rough) : ToByte(rough);
            var mt = useMetalTex ? (byte)(mr!.Rgba[i + 2] * metal) : ToByte(metal);
            px.Rgba[i] = mt; px.Rgba[i + 1] = r; px.Rgba[i + 2] = occlusion; px.Rgba[i + 3] = 255;
        }
        return Save(px, ddsPath, CompressionFormat.Bc1);
    }

    /// <summary>Glow map (sRGB colour of the emitted light).</summary>
    public static (int, int) WriteGlow(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath)
    {
        var f = m.EmissiveFactor.Any(v => v > 0.001f) ? m.EmissiveFactor : new[] { 1f, 1f, 1f };
        var peak = Math.Max(1f, f.Max()); // strength above 1 goes into the material's glow multiplier
        Pixels px;
        if (m.Emissive != null)
        {
            px = Load(Path.Combine(projectDir, m.Emissive), o.MaxSize);
            for (var i = 0; i < px.Rgba.Length; i += 4)
            {
                for (var c = 0; c < 3; c++) px.Rgba[i + c] = LinearToSrgb(SrgbToLinear(px.Rgba[i + c]) * f[c] / peak);
                px.Rgba[i + 3] = 255;
            }
        }
        else
        {
            px = Solid(LinearToSrgb(f[0] / peak), LinearToSrgb(f[1] / peak), LinearToSrgb(f[2] / peak), 255);
        }
        return Save(px, ddsPath, ColourFormat(o, px, false));
    }

    /// <summary>Glow map for the flat look: the material's own colour, to be shown self-lit.</summary>
    public static (int, int) WriteFlatGlow(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath)
    {
        var share = Math.Clamp(o.Flat, 0f, 1f);
        var tint = new[] { m.BaseColorFactor[0] * o.Tint[0] * share, m.BaseColorFactor[1] * o.Tint[1] * share, m.BaseColorFactor[2] * o.Tint[2] * share };
        Pixels px;
        if (m.BaseColor != null && o.UseBaseColorTexture)
        {
            px = Load(Path.Combine(projectDir, m.BaseColor), o.MaxSize);
            for (var i = 0; i < px.Rgba.Length; i += 4)
            {
                for (var c = 0; c < 3; c++) px.Rgba[i + c] = LinearToSrgb(SrgbToLinear(px.Rgba[i + c]) * tint[c]);
                px.Rgba[i + 3] = 255;
            }
        }
        else
        {
            px = Solid(LinearToSrgb(tint[0]), LinearToSrgb(tint[1]), LinearToSrgb(tint[2]), 255);
        }
        return Save(px, ddsPath, ColourFormat(o, px, false));
    }

    // ---- The flat look's self-lit share, and flat skin that still hides under clothing (see SkinGlow.cs) ----

    /// <summary>The skin shader's built-in tint: the brightest its lit colour can be, per channel.</summary>
    public static readonly float[] SkinLitCap = { 0.95222f, 0.744098f, 0.595243f };
    /// <summary>Green of the pigment colour the lit green channel is written through.</summary>
    public const float SkinMelaninGreen = 0.0005f;
    // How far the shader's pigment curve goes (1 - exp(-1)), kept a little short of its end.
    private const float PigmentReach = 0.62f;

    /// <summary>
    /// Glow map for the flat look. The game's glow is one colour per material: the glow map's red
    /// channel x the material's GlowColor x its GlowMultiplier. So the self-lit share is split into the
    /// material's average colour (returned, for GlowColor) and how bright each pixel is against it
    /// (written, linear). Where the texture strays from that colour the self-lit share shows the
    /// average hue. A colour brighter than 1 comes back as 1 with the rest in <paramref name="gain"/>.
    /// </summary>
    /// <summary>
    /// One of the three glow maps of the full-colour flat look: the red, green or blue part of the base colour
    /// (with tint), as a grey image in the texture's own (sRGB) encoding. The material's glow colour is that
    /// primary colour, so the three copies of the mesh together glow the texture's colours.
    /// </summary>
    public static (int, int) WriteFlatGlowChannel(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath, int channel)
    {
        var tint = m.BaseColorFactor[channel] * o.Tint[channel];
        if (m.BaseColor == null || !o.UseBaseColorTexture)
        {
            var solid = LinearToSrgb(Math.Clamp(tint, 0f, 1f));
            return Save(Solid(solid, solid, solid, 255), ddsPath, CompressionFormat.Bc7);
        }
        var px = Load(Path.Combine(projectDir, m.BaseColor), o.MaxSize);
        var cutout = o.Transparency == "cutout";
        for (var i = 0; i < px.Rgba.Length; i += 4)
        {
            var v = cutout && px.Rgba[i + 3] < 128 ? (byte)0 : LinearToSrgb(Math.Clamp(SrgbToLinear(px.Rgba[i + channel]) * tint, 0f, 1f));
            px.Rgba[i] = px.Rgba[i + 1] = px.Rgba[i + 2] = v;
            px.Rgba[i + 3] = 255;
        }
        return Save(px, ddsPath, CompressionFormat.Bc7);
    }

    public static (int, int) WriteFlatGlowMask(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath,
        out float[] glowColor, out float gain)
    {
        var share = Math.Clamp(o.Flat, 0f, 1f);
        var tint = new[] { m.BaseColorFactor[0] * o.Tint[0] * share, m.BaseColorFactor[1] * o.Tint[1] * share, m.BaseColorFactor[2] * o.Tint[2] * share };
        gain = 1f;
        Pixels px;
        float[] color;
        if (m.BaseColor != null && o.UseBaseColorTexture)
        {
            px = Load(Path.Combine(projectDir, m.BaseColor), o.MaxSize);
            var count = px.Rgba.Length / 4;
            var cutout = o.Transparency == "cutout";
            var sum = new double[3];
            var used = 0;
            for (var i = 0; i < count; i++)
            {
                if (cutout && px.Rgba[i * 4 + 3] < 128) continue;
                for (var c = 0; c < 3; c++) sum[c] += SrgbToLinear(px.Rgba[i * 4 + c]) * tint[c];
                used++;
            }
            color = used > 0 ? sum.Select(v => (float)(v / used)).ToArray() : new[] { 0f, 0f, 0f };
            var norm = color[0] * color[0] + color[1] * color[1] + color[2] * color[2];
            var level = new float[count];
            var top = 0f;
            for (var i = 0; i < count; i++)
            {
                if (norm > 1e-9f)
                {
                    // the brightness that brings the average colour closest to this pixel
                    var dot = 0f;
                    for (var c = 0; c < 3; c++) dot += SrgbToLinear(px.Rgba[i * 4 + c]) * tint[c] * color[c];
                    level[i] = Math.Max(0f, dot / norm);
                }
                top = Math.Max(top, level[i]);
            }
            if (top < 1e-6f) top = 1f;
            for (var i = 0; i < count; i++)
            {
                var v = ToByte(level[i] / top);
                px.Rgba[i * 4] = px.Rgba[i * 4 + 1] = px.Rgba[i * 4 + 2] = v;
                px.Rgba[i * 4 + 3] = 255;
            }
            color = color.Select(c => c * top).ToArray();
        }
        else
        {
            px = Solid(255, 255, 255, 255);
            color = tint.Select(t => Math.Max(0f, t)).ToArray();
        }
        var peak = color.Max();
        if (peak > 1f)
        {
            gain = peak;
            color = color.Select(c => c / peak).ToArray();
        }
        glowColor = color;
        return Save(px, ddsPath, ColourFormat(o, px, false));
    }

    /// <summary>
    /// The lit share of a flat skin, written as the skin shader's pigment texture (HMVY): R = 0,
    /// G takes green down, B takes red down, A takes blue down, each from the shader's cap
    /// (SkinLitCap). A colour above the cap dims the whole texture by <paramref name="dimmed"/> (1 = as is)
    /// so hues stay as they are. BC7, at most 1024 px: the four channels are unrelated numbers.
    /// </summary>
    public static (int, int) WriteSkinPigment(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath, out float dimmed)
    {
        var lit = 1f - Math.Clamp(o.Flat, 0f, 1f);
        var tint = new[] { m.BaseColorFactor[0] * o.Tint[0] * lit, m.BaseColorFactor[1] * o.Tint[1] * lit, m.BaseColorFactor[2] * o.Tint[2] * lit };
        var hasTexture = m.BaseColor != null && o.UseBaseColorTexture;
        var px = hasTexture ? Load(Path.Combine(projectDir, m.BaseColor!), Math.Min(o.MaxSize, 1024)) : Solid(255, 255, 255, 255, 16);
        var over = 1f;
        for (var i = 0; i < px.Rgba.Length; i += 4)
            for (var c = 0; c < 3; c++)
                over = Math.Max(over, SrgbToLinear(px.Rgba[i + c]) * tint[c] / SkinLitCap[c]);
        dimmed = 1f / over;
        var logGreen = MathF.Log(SkinMelaninGreen);
        var floor = MathF.Pow(SkinMelaninGreen, PigmentReach);
        for (var i = 0; i < px.Rgba.Length; i += 4)
        {
            var r = Math.Clamp(SrgbToLinear(px.Rgba[i]) * tint[0] * dimmed / SkinLitCap[0], 0f, 1f);
            var g = Math.Clamp(SrgbToLinear(px.Rgba[i + 1]) * tint[1] * dimmed / SkinLitCap[1], floor, 1f);
            var b = Math.Clamp(SrgbToLinear(px.Rgba[i + 2]) * tint[2] * dimmed / SkinLitCap[2], 0f, 1f);
            // green = SkinMelaninGreen ^ (1 - exp(-density^2)), density = 1 - G
            var power = MathF.Log(g) / logGreen;
            var density = MathF.Sqrt(-MathF.Log(1f - power));
            px.Rgba[i] = 0;
            px.Rgba[i + 1] = ToByte(1f - density);
            px.Rgba[i + 2] = ToByte(1f - r);
            px.Rgba[i + 3] = ToByte(1f - b);
        }
        return Save(px, ddsPath, CompressionFormat.Bc7);
    }

    /// <summary>The skin shader's surface map (CLEA): R = smoothness (1 - roughness), G and B = 0 (no eyebrow, no lips), A = ambient occlusion.</summary>
    public static (int, int) WriteSkinSurface(MeshMaterial m, MaterialOptions o, string projectDir, string ddsPath)
    {
        var rough = o.EffectiveRoughness(m);
        var useRoughTex = m.MetalRough != null && o.UseRoughnessTexture;
        var aoPath = o.UseOcclusion ? m.Occlusion : null;
        if (!useRoughTex && aoPath == null)
            return Save(Solid(ToByte(1f - rough), 0, 0, 255, 16), ddsPath, CompressionFormat.Bc7);
        var basePath = useRoughTex ? m.MetalRough! : aoPath!;
        var px = Load(Path.Combine(projectDir, basePath), o.MaxSize);
        var ao = aoPath == null ? null
            : aoPath == basePath ? px
            : Load(Path.Combine(projectDir, aoPath), o.MaxSize, px.Width, px.Height);
        for (var i = 0; i < px.Rgba.Length; i += 4)
        {
            var occlusion = ao != null ? ao.Rgba[i] : (byte)255;
            var r = useRoughTex ? px.Rgba[i + 1] / 255f * rough : rough;
            px.Rgba[i] = ToByte(1f - r); px.Rgba[i + 1] = 0; px.Rgba[i + 2] = 0; px.Rgba[i + 3] = occlusion;
        }
        return Save(px, ddsPath, ColourFormat(o, px, true));
    }

    /// <summary>A small texture of one value, for the shader inputs that are to do nothing.</summary>
    public static (int, int) WriteSolid(byte r, byte g, byte b, byte a, string ddsPath) =>
        Save(Solid(r, g, b, a, 16), ddsPath, CompressionFormat.Bc7);

    /// <summary>Brightness the glow map was scaled down by, to be restored through the glow multiplier.</summary>
    public static float GlowPeak(MeshMaterial m) => Math.Max(1f, m.EmissiveFactor.Max());
}
