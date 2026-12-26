#:package SkiaSharp@3.119.4
#:package SkiaSharp.NativeAssets.Linux@3.119.4
// Run from the repository root with dotnet run --file eng/assets/GenerateChannelIcons.cs.
// The original ICO already contains an individual SVG export at each Windows
// icon size. Keep those exports intact and paint only independent vector layers.
using System.Buffers.Binary;
using SkiaSharp;

string assets = Path.GetFullPath("src/app/Nexa.Desktop/Assets");
string output = Path.Combine(assets, "Distribution");
int[] sizes = [16, 24, 32, 48, 64, 128, 256];
string[] variants = ["installer", "alpha", "beta", "stable"];
var source = ReadFrames(File.ReadAllBytes(Path.Combine(assets, "icon.ico")), sizes);
var previews = new Dictionary<string, Dictionary<int, byte[]>>();
foreach (string variant in variants)
{
    var frames = variant == "stable" ? source : sizes.ToDictionary(size => size,
        size => Render(variant == "installer" ? source[256] : source[size], variant, size));
    previews.Add(variant, frames);
    if (variant == "stable") continue;
    string folder = variant == "installer" ? output : Path.Combine(output, variant);
    Directory.CreateDirectory(folder);
    byte[] ico = Pack(frames);
    foreach (var (size, frame) in ReadFrames(ico, sizes))
        if (!frame.SequenceEqual(frames[size])) throw new InvalidDataException("ICO frame changed.");
    File.WriteAllBytes(Path.Combine(folder, variant == "installer" ? "installer.ico" : "icon.ico"), ico);
    if (variant == "installer")
    {
        WizardBitmap(Path.Combine(output, "wix-dialog.bmp"), frames[128], 493, 312, 18, 78);
        WizardBitmap(Path.Combine(output, "wix-banner.bmp"), frames[48], 493, 58, 431, 5);
        WizardBitmap(Path.Combine(output, "inno-dialog.bmp"), frames[128], 164, 314, 18, 79);
        WizardBitmap(Path.Combine(output, "inno-banner.bmp"), frames[48], 55, 55, 4, 3);
        continue;
    }
    File.WriteAllBytes(Path.Combine(folder, "icon.png"), frames[256]);
    foreach (string name in new[] { "neon-n-light.png", "neon-n-dark.png" })
    {
        var artwork = File.ReadAllBytes(Path.Combine(assets, "Brand", name));
        File.WriteAllBytes(Path.Combine(folder, name), Render(artwork, variant, 512));
    }
}
if (args is ["--preview", var preview])
{
    Directory.CreateDirectory(preview);
    foreach (var (variant, frames) in previews)
    {
        File.WriteAllBytes(Path.Combine(preview, variant + ".png"), frames[256]);
        foreach (var (size, data) in frames)
            File.WriteAllBytes(Path.Combine(preview, $"{variant}-{size}.png"), data);
    }
}

static Dictionary<int, byte[]> ReadFrames(byte[] data, int[] sizes)
{
    using var reader = new BinaryReader(new MemoryStream(data));
    if (reader.ReadInt32() != 65536 || reader.ReadUInt16() != sizes.Length)
        throw new InvalidDataException("Expected a multi-resolution ICO.");
    var frames = new Dictionary<int, byte[]>();
    foreach (int size in sizes)
    {
        if (reader.ReadByte() != size % 256 || reader.ReadByte() != size % 256)
            throw new InvalidDataException("Unexpected ICO dimensions.");
        reader.ReadUInt16(); reader.ReadUInt16();
        if (reader.ReadUInt16() != 32) throw new InvalidDataException("Expected RGBA.");
        int length = reader.ReadInt32(), offset = reader.ReadInt32();
        byte[] bytes = data.AsSpan(offset, length).ToArray();
        if (BinaryPrimitives.ReadUInt64BigEndian(bytes) != 0x89504E470D0A1A0Aul ||
            BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)) != size ||
            BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)) != size)
            throw new InvalidDataException("Expected a lossless PNG at each size.");
        frames.Add(size, bytes);
    }
    return frames;
}

static byte[] Pack(Dictionary<int, byte[]> frames)
{
    using var file = new MemoryStream();
    using var writer = new BinaryWriter(file);
    writer.Write(65536); writer.Write((ushort)frames.Count);
    int offset = 6 + 16 * frames.Count;
    foreach (var (size, frame) in frames)
    {
        writer.Write((byte)(size % 256)); writer.Write((byte)(size % 256));
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)32);
        writer.Write(frame.Length); writer.Write(offset); offset += frame.Length;
    }
    foreach (var frame in frames.Values) writer.Write(frame);
    return file.ToArray();
}

static byte[] Render(byte[] original, string variant, int size)
{
    using var sourceImage = SKImage.FromEncodedData(original);
    using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
    SKCanvas canvas = surface.Canvas;
    canvas.Clear(SKColors.Transparent);
    if (variant == "installer")
    {
        canvas.Scale(size / 256f);
        Installer(canvas, sourceImage);
    }
    else
    {
        if (sourceImage.Width != size || sourceImage.Height != size)
            throw new InvalidDataException("Badge artwork must use the original export for this size.");
        canvas.DrawImage(sourceImage, 0, 0);
        Badge(canvas, variant == "alpha", size);
    }
    using var image = surface.Snapshot();
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
}

static void WizardBitmap(string destination, byte[] frame, int width, int height, int x, int y)
{
    // Both native wizards expect conventional, bottom-up 24-bit Windows BMPs.
    using var image = SKImage.FromEncodedData(frame);
    using var bitmap = new SKBitmap(width, height);
    using var canvas = new SKCanvas(bitmap);
    canvas.Clear(SKColors.White);
    if (height > 100)
    {
        using var gradient = SKShader.CreateLinearGradient(new(0, 0), new(164, height),
            new SKColor[] { SKColor.Parse("#ECFAFC"), SKColor.Parse("#DDEBFF") }, null, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = gradient };
        canvas.DrawRect(0, 0, 164, height, paint);
    }
    canvas.DrawImage(image, x, y);
    int stride = (width * 3 + 3) & ~3;
    using var file = new BinaryWriter(File.Create(destination));
    file.Write((ushort)0x4D42); file.Write(54 + stride * height); file.Write(0); file.Write(54);
    file.Write(40); file.Write(width); file.Write(height); file.Write((ushort)1); file.Write((ushort)24);
    file.Write(0); file.Write(stride * height); file.Write(3780); file.Write(3780); file.Write(0); file.Write(0);
    byte[] row = new byte[stride];
    for (int j = height - 1; j >= 0; j--)
    {
        for (int i = 0; i < width; i++)
        {
            SKColor pixel = bitmap.GetPixel(i, j);
            row[i * 3] = pixel.Blue; row[i * 3 + 1] = pixel.Green; row[i * 3 + 2] = pixel.Red;
        }
        file.Write(row);
    }
}

static void Gradient(SKCanvas canvas, string shape, float y1, float y2, string top, string bottom)
{
    using var path = SKPath.ParseSvgPathData(shape);
    using var shader = SKShader.CreateLinearGradient(new(0, y1), new(0, y2),
        [SKColor.Parse(top), SKColor.Parse(bottom)], null, SKShaderTileMode.Clamp);
    using var paint = new SKPaint { IsAntialias = true, Shader = shader };
    canvas.DrawPath(path, paint);
}

static void Installer(SKCanvas canvas, SKImage logo)
{
    // The app card slips into a two-piece anodized tray. The arrow is legible
    // independently of the lettermark even at the smallest shell icon size.
    Gradient(canvas, "M17 165L38 112Q42 102 54 102H202Q214 102 218 112L239 165Z",
        105, 169, "#267DA7", "#103E69");
    canvas.DrawImage(logo, new SKRect(36, -5, 220, 179), new SKSamplingOptions(SKCubicResampler.Mitchell));
    Gradient(canvas, "M15 166Q15 154 28 154H228Q241 154 241 166V212Q241 239 213 239H43Q15 239 15 212Z",
        151, 239, "#4FE2E8", "#053B79");
    Gradient(canvas, "M17 167Q17 158 29 158H227Q239 158 239 167V203Q239 228 212 228H44Q17 228 17 203Z",
        158, 228, "#38BEE8", "#1166BA");
    Gradient(canvas, "M108 126Q108 120 114 120H142Q148 120 148 126V156H167Q177 156 171 166L135 205Q128 213 121 205L85 166Q79 156 89 156H108Z",
        122, 210, "#11436C", "#125BA7");
    Gradient(canvas, "M114 129Q114 126 117 126H139Q142 126 142 129V162H163Q167 162 164 166L131 201Q128 204 125 201L92 166Q89 162 93 162H114Z",
        127, 200, "#FFFFFF", "#D0FBFF");
}

static void Badge(SKCanvas canvas, bool alpha, int size)
{
    // Small glyphs are snapped to pixel cells. The larger sizes use outlined
    // geometry, independent of platform fonts and installed language packs.
    bool compact = size < 32;
    string word = alpha ? "ALPHA" : "BETA";
    float scale = size / 256f;
    float width = size switch { 16 => 8, 24 => 11, 32 => alpha ? 23 : 20, 48 => alpha ? 30 : 26,
        _ => (alpha ? 140 : 124) * scale };
    float height = size switch { 16 => 8, 24 => 11, 32 => 9, 48 => 12, _ => 56 * scale };
    float end = size <= 24 ? size : size <= 48 ? size - 1 : 250 * scale;
    float bottom = size <= 48 ? end : 247 * scale;
    SKRect box = new(end - width, bottom - height, end, bottom);
    float rim = Math.Max(1, 4 * scale);
    float radius = height * (compact ? .34f : .35f);
    using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White };
    canvas.DrawRoundRect(box, radius, radius, paint);
    SKColor[] colors = alpha ? [SKColor.Parse("#FF4052"), SKColor.Parse("#D30F2E")]
        : [SKColor.Parse("#FFE262"), SKColor.Parse("#FFBA16")];
    using var shader = SKShader.CreateLinearGradient(new(0, box.Top + rim), new(0, box.Bottom - rim),
        colors, null, SKShaderTileMode.Clamp);
    paint.Shader = shader;
    box.Inflate(-rim, -rim);
    canvas.DrawRoundRect(box, radius - rim, radius - rim, paint);
    paint.Shader = null;
    paint.Color = alpha ? SKColors.White : SKColor.Parse("#382706");
    if (size <= 32)
    {
        string letters = compact ? word[..1] : word;
        // Three by five and five by seven are deliberately drawn as pixel art.
        int step = size == 24 ? 6 : 4;
        int x = (int)MathF.Round(box.MidX - (letters.Length * step - 1) / 2f);
        int y = (int)MathF.Round(box.MidY - (size == 24 ? 3.5f : 2.5f));
        paint.IsAntialias = false;
        foreach (char letter in letters)
        {
            string[] grid = (letter, size == 24) switch
            {
                ('A', true) => ["01110", "11011", "11011", "11111", "11011", "11011", "11011"],
                ('B', true) => ["11110", "11011", "11011", "11110", "11011", "11011", "11110"],
                ('A', _) => ["010", "101", "111", "101", "101"],
                ('B', _) => ["110", "101", "110", "101", "110"],
                ('L', _) => ["100", "100", "100", "100", "111"],
                ('P', _) => ["110", "101", "110", "100", "100"],
                ('H', _) => ["101", "101", "111", "101", "101"],
                ('E', _) => ["111", "100", "110", "100", "111"],
                ('T', _) => ["111", "010", "010", "010", "010"],
                _ => throw new InvalidDataException(),
            };
            for (int row = 0; row < grid.Length; row++)
                for (int column = 0; column < grid[row].Length; column++)
                    if (grid[row][column] == '1') canvas.DrawRect(x + column, y + row, 1, 1, paint);
            x += step;
        }
        return;
    }
    canvas.Translate(box.MidX, box.MidY);
    canvas.Scale((box.Width - 2 * height * .16f) / (word.Length * 22 - 3), height * .49f / 24);
    canvas.Translate(-(word.Length * 22 - 3) * .5f, -12);
    foreach (char letter in word)
    {
        using var path = SKPath.ParseSvgPathData(letter switch
        {
            'A' => "M0 24L6.5 0H13L19.5 24H14L12.8 19H6.5L5.2 24ZM7.4 14.5H11.8L9.6 5Z",
            'L' => "M1 0H6.5V19H18V24H1Z",
            'P' => "M1 0H10.5C22 0 22 16 10.5 16H6.5V24H1ZM6.5 5V11H10C14.5 11 14.5 5 10 5Z",
            'H' => "M1 0H6.5V9H13V0H18.5V24H13V14H6.5V24H1Z",
            'B' => "M1 0H10.5C19 0 21 8 15 11.5C22 14 20 24 11 24H1ZM6.5 4.7V9.6H10C14 9.6 14 4.7 10 4.7ZM6.5 14V19.3H10.5C15 19.3 15 14 10.5 14Z",
            'E' => "M1 0H18V5H6.5V9.5H16V14.5H6.5V19H18V24H1Z",
            'T' => "M0 0H19V5H12.3V24H6.7V5H0Z",
            _ => throw new InvalidDataException(),
        });
        path.FillType = SKPathFillType.EvenOdd;
        canvas.DrawPath(path, paint);
        canvas.Translate(22, 0);
    }
}
