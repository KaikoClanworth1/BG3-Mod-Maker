using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using BCnEncoder.Decoder;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using BCnEncoder.Shared.ImageFiles;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace ModMaker;

public class StockIcon
{
    public string Icon { get; set; } = "";
    /// <summary>Name of a stock item that uses this icon, to search by.</summary>
    public string Name { get; set; } = "";
}

/// <summary>Reads stock item icons out of the game and writes custom ones in the layout the game expects.</summary>
[SupportedOSPlatform("windows")]
public static class Icons
{
    private const string TooltipDir = "Public/Game/GUI/Assets/Tooltips/ItemIcons/";
    private const int CellSize = 64;
    private const int CustomSize = 512;

    public static string TooltipPath(string iconName) => TooltipDir + iconName + ".DDS";

    /// <summary>PNG thumbnail of a stock icon (decoded once, then cached). Null when the game has no such icon.</summary>
    public static string? StockPng(GameFiles files, string iconName)
    {
        // Icon names come from URLs; only plain identifiers can be game icons.
        if (iconName.Length == 0 || iconName.Any(c => !(char.IsLetterOrDigit(c) || c == '_' || c == '-'))) return null;
        var png = Path.Combine(SettingsStore.CacheDir, "icons", iconName + ".png");
        if (File.Exists(png)) return png;
        var game = TooltipPath(iconName);
        if (!files.Exists(game)) return null;

        using var ms = new MemoryStream(files.ReadAllBytes(game));
        var dds = DdsFile.Load(ms);
        var pixels = new BcDecoder().Decode(dds);
        int w = (int)dds.header.dwWidth, h = (int)dds.header.dwHeight;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            bgra[i * 4] = pixels[i].b; bgra[i * 4 + 1] = pixels[i].g; bgra[i * 4 + 2] = pixels[i].r; bgra[i * 4 + 3] = pixels[i].a;
        }
        using var full = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = full.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (var y = 0; y < h; y++) Marshal.Copy(bgra, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
        full.UnlockBits(data);
        using var thumb = Resize(full, 128);
        Directory.CreateDirectory(Path.GetDirectoryName(png)!);
        thumb.Save(png, ImageFormat.Png);
        return png;
    }

    /// <summary>Decode a DDS (any block-compressed format) into a square PNG of the given size.</summary>
    public static void DdsToPng(byte[] ddsBytes, string pngPath, int size)
    {
        using var ms = new MemoryStream(ddsBytes);
        var dds = DdsFile.Load(ms);
        var pixels = new BcDecoder().Decode(dds);
        int w = (int)dds.header.dwWidth, h = (int)dds.header.dwHeight;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            bgra[i * 4] = pixels[i].b; bgra[i * 4 + 1] = pixels[i].g; bgra[i * 4 + 2] = pixels[i].r; bgra[i * 4 + 3] = 255;
        }
        using var full = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = full.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (var y = 0; y < h; y++) Marshal.Copy(bgra, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
        full.UnlockBits(data);
        using var scaled = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.Tile); // the texture tiles; keep its edges seamless
            g.DrawImage(full, new Rectangle(0, 0, size, size), 0, 0, w, h, GraphicsUnit.Pixel, attrs);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
        scaled.Save(pngPath, ImageFormat.Png);
    }

    /// <summary>Store an uploaded or captured image as the item's custom icon: square, transparent padding.</summary>
    public static void SaveCustom(byte[] imageBytes, string pngPath)
    {
        using var ms = new MemoryStream(imageBytes);
        Bitmap src;
        try { src = new Bitmap(ms); }
        catch (Exception) { throw new UserError("That file is not an image the icon can be made from (use PNG or JPEG)."); }
        using (src)
        using (var square = Resize(src, CustomSize))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
            square.Save(pngPath, ImageFormat.Png);
        }
    }

    /// <summary>Size of the game's character portrait icons.</summary>
    public const int PortraitSize = 152;

    /// <summary>Store an uploaded or captured image as a race's portrait: cropped to a square, filled edge to edge.</summary>
    public static void SavePortrait(byte[] imageBytes, string pngPath)
    {
        using var ms = new MemoryStream(imageBytes);
        Bitmap src;
        try { src = new Bitmap(ms); }
        catch (Exception) { throw new UserError("That file is not an image a portrait can be made from (use PNG or JPEG)."); }
        using (src)
        using (var square = new Bitmap(PortraitSize * 2, PortraitSize * 2, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(square))
            {
                g.Clear(Color.FromArgb(255, 24, 28, 38));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var side = Math.Min(src.Width, src.Height);
                g.DrawImage(src, new Rectangle(0, 0, square.Width, square.Height),
                    new Rectangle((src.Width - side) / 2, (src.Height - side) / 2, side, side), GraphicsUnit.Pixel);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
            square.Save(pngPath, ImageFormat.Png);
        }
    }

    /// <summary>Write a portrait image as the game stores them: 152 px, DXT1, with mipmaps.</summary>
    public static void WritePortraitDds(string pngPath, string ddsPath)
    {
        using var src = new Bitmap(pngPath);
        using var bmp = new Bitmap(PortraitSize, PortraitSize, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, 0, 0, PortraitSize, PortraitSize);
        }
        var data = bmp.LockBits(new Rectangle(0, 0, PortraitSize, PortraitSize), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var rgba = new byte[PortraitSize * PortraitSize * 4];
        for (var y = 0; y < PortraitSize; y++) Marshal.Copy(data.Scan0 + y * data.Stride, rgba, y * PortraitSize * 4, PortraitSize * 4);
        bmp.UnlockBits(data);
        for (var i = 0; i < rgba.Length; i += 4) { (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]); rgba[i + 3] = 255; }
        var encoder = new BcEncoder();
        encoder.OutputOptions.GenerateMipMaps = true;
        encoder.OutputOptions.Quality = CompressionQuality.Balanced;
        encoder.OutputOptions.Format = CompressionFormat.Bc1;
        encoder.OutputOptions.FileFormat = OutputFileFormat.Dds;
        Directory.CreateDirectory(Path.GetDirectoryName(ddsPath)!);
        using var fs = File.Create(ddsPath);
        encoder.EncodeToStream(rgba, PortraitSize, PortraitSize, BCnEncoder.Encoder.PixelFormat.Rgba32, fs);
    }

    /// <summary>Fit an image into a transparent square of the given size, keeping its proportions.</summary>
    private static Bitmap Resize(Image src, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        var scale = Math.Min((float)size / src.Width, (float)size / src.Height);
        var w = src.Width * scale;
        var h = src.Height * scale;
        g.DrawImage(src, (size - w) / 2f, (size - h) / 2f, w, h);
        return bmp;
    }

    private static void SaveDds(Bitmap bmp, string path)
    {
        int w = bmp.Width, h = bmp.Height;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var rgba = new byte[w * h * 4];
        for (var y = 0; y < h; y++) Marshal.Copy(data.Scan0 + y * data.Stride, rgba, y * w * 4, w * 4);
        bmp.UnlockBits(data);
        for (var i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);

        var encoder = new BcEncoder();
        encoder.OutputOptions.GenerateMipMaps = false; // UI images are drawn at one size
        encoder.OutputOptions.Quality = CompressionQuality.Balanced;
        encoder.OutputOptions.Format = CompressionFormat.Bc3;
        encoder.OutputOptions.FileFormat = OutputFileFormat.Dds;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        encoder.EncodeToStream(rgba, w, h, BCnEncoder.Encoder.PixelFormat.Rgba32, fs);
    }

    /// <summary>
    /// Draws the icon of one of the mod maker's own helper spells: a dark round badge with a coloured rim and a
    /// plain sign. Kinds: spawn (a chest), mark (a star), voice (a speech bubble with sound bars), voiceown (a
    /// speech bubble with an arrow turning back).
    /// </summary>
    public static void DrawHelperIcon(string kind, string pngPath)
    {
        const int S = 256;
        var rim = kind switch { "spawn" => Color.FromArgb(240, 170, 50), "mark" => Color.FromArgb(235, 80, 70), "voiceown" => Color.FromArgb(150, 160, 175), _ => Color.FromArgb(70, 200, 190) };
        using var bmp = new Bitmap(S, S, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(10, 10, S - 20, S - 20);
                using var fill = new PathGradientBrush(path) { CenterColor = Color.FromArgb(58, 62, 78), SurroundColors = new[] { Color.FromArgb(18, 20, 28) } };
                g.FillPath(fill, path);
            }
            using (var ring = new Pen(rim, 12)) g.DrawEllipse(ring, 16, 16, S - 32, S - 32);
            using var ink = new SolidBrush(rim);
            using var dark = new SolidBrush(Color.FromArgb(24, 26, 34));
            using var line = new Pen(rim, 12) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            switch (kind)
            {
                case "spawn":
                    // a chest: a rounded lid over a box, a dark band between them and a lock
                    g.FillPie(ink, 62, 70, 132, 110, 180, 180);
                    g.FillRectangle(ink, 62, 124, 132, 66);
                    g.FillRectangle(dark, 62, 122, 132, 10);
                    g.FillEllipse(dark, 114, 128, 28, 30);
                    g.FillRectangle(ink, 124, 138, 8, 12);
                    break;
                case "mark":
                {
                    // a five-pointed star
                    var points = new PointF[10];
                    for (var i = 0; i < 10; i++)
                    {
                        var r = i % 2 == 0 ? 78f : 32f;
                        var a = -MathF.PI / 2 + i * MathF.PI / 5;
                        points[i] = new PointF(128 + r * MathF.Cos(a), 132 + r * MathF.Sin(a));
                    }
                    g.FillPolygon(ink, points);
                    break;
                }
                default:
                    // a speech bubble with its tail
                    g.FillEllipse(ink, 54, 62, 148, 112);
                    g.FillPolygon(ink, new[] { new PointF(84, 156), new PointF(72, 204), new PointF(126, 168) });
                    if (kind == "voiceown")
                    {
                        // an arrow turning back: the character's own voice again
                        using var back = new Pen(Color.FromArgb(24, 26, 34), 12) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                        g.DrawArc(back, 98, 88, 60, 60, -60, 290);
                        g.FillPolygon(dark, new[] { new PointF(128, 70), new PointF(160, 88), new PointF(128, 106) });
                    }
                    else
                    {
                        // sound bars
                        foreach (var (x, h) in new[] { (92, 28), (116, 60), (140, 40), (164, 22) })
                            g.FillRectangle(dark, x - 6, 118 - h / 2, 12, h);
                    }
                    break;
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
        bmp.Save(pngPath, ImageFormat.Png);
    }

    /// <summary>
    /// Write everything the game needs for custom icons: the tooltip and controller images per icon, one
    /// 64px atlas for the inventory grid, the atlas description, and the texture resource it refers to.
    /// </summary>
    /// <param name="icons">Icon name -> source PNG.</param>
    /// <returns>The TextureBank resource attributes for the atlas (id, name, source file).</returns>
    /// <param name="spells">Names among the icons that are spell icons: the game looks for their large images elsewhere.</param>
    public static (string Id, string Name, string SourceFile)? WriteCustom(
        string folder, IReadOnlyList<(string Name, string Png)> icons, Func<string[], string> outPath, ISet<string>? spells = null)
    {
        if (icons.Count == 0) return null;

        var perRow = (int)Math.Ceiling(Math.Sqrt(icons.Count));
        var atlasSize = 64;
        while (atlasSize < perRow * CellSize) atlasSize *= 2;
        var atlasName = $"{folder}_Icons";
        var atlasRel = $"Assets/Textures/Icons/{atlasName}.dds";
        var atlasId = Guid.NewGuid().ToString();

        var uv = new StringBuilder();
        using (var atlas = new Bitmap(atlasSize, atlasSize, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(atlas))
            {
                g.Clear(Color.Transparent);
                for (var i = 0; i < icons.Count; i++)
                {
                    using var src = new Bitmap(icons[i].Png);
                    int x = i % perRow * CellSize, y = i / perRow * CellSize;
                    using (var cell = Resize(src, CellSize)) g.DrawImage(cell, x, y, CellSize, CellSize);

                    // Half a pixel in from the cell edge, as the stock atlases do, so neighbours never bleed in.
                    string F(float v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                    uv.AppendLine("                <node id=\"IconUV\">");
                    uv.AppendLine($"                    <attribute id=\"MapKey\" type=\"FixedString\" value=\"{icons[i].Name}\"/>");
                    uv.AppendLine($"                    <attribute id=\"U1\" type=\"float\" value=\"{F((x + 0.5f) / atlasSize)}\"/>");
                    uv.AppendLine($"                    <attribute id=\"U2\" type=\"float\" value=\"{F((x + CellSize - 0.5f) / atlasSize)}\"/>");
                    uv.AppendLine($"                    <attribute id=\"V1\" type=\"float\" value=\"{F((y + 0.5f) / atlasSize)}\"/>");
                    uv.AppendLine($"                    <attribute id=\"V2\" type=\"float\" value=\"{F((y + CellSize - 0.5f) / atlasSize)}\"/>");
                    uv.AppendLine("                </node>");

                    // Large images: tooltip (380px) and controller UI (144px), plus the half-size low-res set.
                    var spell = spells != null && spells.Contains(icons[i].Name);
                    foreach (var (dir, size) in spell
                                 ? new[]
                                 {
                                     ("Assets/Tooltips/Icons", 380), ("Assets/ControllerUIIcons/skills_png", 144),
                                     ("AssetsLowRes/Tooltips/Icons", 190), ("AssetsLowRes/ControllerUIIcons/skills_png", 72)
                                 }
                                 : new[]
                             {
                                 ("Assets/Tooltips/ItemIcons", 380), ("Assets/ControllerUIIcons/items_png", 144),
                                 ("AssetsLowRes/Tooltips/ItemIcons", 190), ("AssetsLowRes/ControllerUIIcons/items_png", 72)
                             })
                    {
                        using var img = Resize(src, size);
                        SaveDds(img, outPath(new[] { "Public", "Game", "GUI" }.Concat(dir.Split('/')).Append(icons[i].Name + ".DDS").ToArray()));
                    }
                }
            }
            SaveDds(atlas, outPath(new[] { "Public", folder }.Concat(atlasRel.Split('/')).ToArray()));
        }

        var lsx = $"""
<?xml version="1.0" encoding="UTF-8"?>
<save>
    <version major="4" minor="5" revision="0" build="600"/>
    <region id="IconUVList">
        <node id="root">
            <children>
{uv.ToString().TrimEnd()}
            </children>
        </node>
    </region>
    <region id="TextureAtlasInfo">
        <node id="root">
            <children>
                <node id="TextureAtlasIconSize">
                    <attribute id="Height" type="int32" value="{CellSize}"/>
                    <attribute id="Width" type="int32" value="{CellSize}"/>
                </node>
                <node id="TextureAtlasPath">
                    <attribute id="Path" type="string" value="{atlasRel}"/>
                    <attribute id="UUID" type="FixedString" value="{atlasId}"/>
                </node>
                <node id="TextureAtlasTextureSize">
                    <attribute id="Height" type="int32" value="{atlasSize}"/>
                    <attribute id="Width" type="int32" value="{atlasSize}"/>
                </node>
            </children>
        </node>
    </region>
</save>

""";
        var lsxPath = outPath(new[] { "Public", folder, "GUI", "Icons_Items.lsx" });
        Directory.CreateDirectory(Path.GetDirectoryName(lsxPath)!);
        File.WriteAllText(lsxPath, lsx.ReplaceLineEndings("\r\n"), new UTF8Encoding(false));
        return (atlasId, atlasName, $"Public/{folder}/{atlasRel}");
    }
}
