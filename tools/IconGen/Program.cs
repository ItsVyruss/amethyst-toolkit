// Renders the flat Amethyst crystal mark to src/Amethyst.App/Assets (amethyst.ico + PNGs).
// Run: dotnet run --project tools/IconGen -- <repo root>
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

var root = args.Length > 0 ? args[0] : ".";
var assets = Path.Combine(root, "src", "Amethyst.App", "Assets");
Directory.CreateDirectory(assets);

// Facets of the 32x32 mark used on amethystoc.net, with flat fills from the site palette.
(string Path, string Color)[] facets =
[
    ("M16,2 L26,11 L16,30 L6,11 Z", "#5B2BC4"),
    ("M16,2 L21,11 L11,11 Z", "#DDD0FF"),
    ("M16,2 L26,11 L21,11 Z", "#C4A5FF"),
    ("M16,2 L11,11 L6,11 Z", "#7440E8"),
    ("M11,11 L21,11 L16,30 Z", "#8B5CF6"),
    ("M21,11 L26,11 L16,30 Z", "#5B2BC4"),
    ("M6,11 L11,11 L16,30 Z", "#7440E8"),
];

byte[] Render(int size)
{
    var visual = new DrawingVisual();
    using (var dc = visual.RenderOpen())
    {
        dc.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
        foreach (var (path, color) in facets)
            dc.DrawGeometry(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), null, Geometry.Parse(path));
    }
    var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
    bmp.Render(visual);
    var enc = new PngBitmapEncoder();
    enc.Frames.Add(BitmapFrame.Create(bmp));
    using var ms = new MemoryStream();
    enc.Save(ms);
    return ms.ToArray();
}

int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
var images = sizes.Select(s => (s, Render(s))).ToList();
File.WriteAllBytes(Path.Combine(assets, "amethyst-256.png"), images.Last().Item2);

using var ico = new BinaryWriter(File.Create(Path.Combine(assets, "amethyst.ico")));
ico.Write((short)0); ico.Write((short)1); ico.Write((short)images.Count);
var offset = 6 + 16 * images.Count;
foreach (var (s, png) in images)
{
    ico.Write((byte)(s >= 256 ? 0 : s)); ico.Write((byte)(s >= 256 ? 0 : s));
    ico.Write((byte)0); ico.Write((byte)0); ico.Write((short)1); ico.Write((short)32);
    ico.Write(png.Length); ico.Write(offset);
    offset += png.Length;
}
foreach (var (_, png) in images) ico.Write(png);
Console.WriteLine("Wrote " + assets);
