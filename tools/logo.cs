#:package SkiaSharp@3.119.*
#:package SkiaSharp.NativeAssets.macOS@3.119.*
// Draws the Tessera logo (four mosaic tiles, one lifted out of place) at every size the packages need.
// Run: dotnet run tools/logo.cs -- <output folder>
using SkiaSharp;

string dir = args[0];
Directory.CreateDirectory(dir);

// Android cuts its own shape out of the middle two thirds, so there the tiles are drawn alone and smaller.
static byte[] Draw(int size, bool padded, bool tilesOnly = false)
{
    using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
    var c = surface.Canvas;
    c.Clear(SKColors.Transparent);
    c.Scale(size / 100f);
    if (padded) { c.Translate(10, 10); c.Scale(0.8f); } // macOS icons leave a margin
    if (tilesOnly) { c.Translate(22, 22); c.Scale(0.56f); }
    using var p = new SKPaint { IsAntialias = true };
    p.Shader = SKShader.CreateLinearGradient(new(0, 0), new(100, 100), [SKColor.Parse("#2A3448"), SKColor.Parse("#151B28")], SKShaderTileMode.Clamp);
    if (!tilesOnly) c.DrawRoundRect(0, 0, 100, 100, 23, 23, p);
    p.Shader = null;
    void Tile(float x, float y, string color, float turn = 0)
    {
        c.Save();
        c.RotateDegrees(turn, x + 14, y + 14);
        p.Color = SKColor.Parse(color);
        c.DrawRoundRect(x, y, 28, 28, 5, 5, p);
        c.Restore();
    }
    Tile(20, 20, "#3DB8AF");
    Tile(20, 52, "#FFC145");
    Tile(52, 52, "#E7ECF2");
    Tile(56, 15, "#FF6B4A", 18);
    using var image = surface.Snapshot();
    return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
}

foreach (int s in (int[])[16, 32, 48, 64, 128, 256, 512]) File.WriteAllBytes(Path.Combine(dir, $"tessera-{s}.png"), Draw(s, false));

File.WriteAllBytes(Path.Combine(dir, "android-foreground.png"), Draw(432, false, tilesOnly: true));

// .ico: a directory of PNG images
int[] sizes = [16, 24, 32, 48, 64, 128, 256];
var images = sizes.Select(s => Draw(s, false)).ToList();
using (var w = new BinaryWriter(File.Create(Path.Combine(dir, "tessera.ico"))))
{
    w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
    int offset = 6 + 16 * sizes.Length;
    for (int i = 0; i < sizes.Length; i++)
    {
        w.Write((byte)(sizes[i] % 256)); w.Write((byte)(sizes[i] % 256)); w.Write((short)0); w.Write((short)1); w.Write((short)32);
        w.Write(images[i].Length); w.Write(offset);
        offset += images[i].Length;
    }
    images.ForEach(w.Write);
}

var set = Path.Combine(dir, "tessera.iconset");
Directory.CreateDirectory(set);
foreach (int s in (int[])[16, 32, 128, 256, 512])
{
    File.WriteAllBytes(Path.Combine(set, $"icon_{s}x{s}.png"), Draw(s, true));
    File.WriteAllBytes(Path.Combine(set, $"icon_{s}x{s}@2x.png"), Draw(s * 2, true));
}
