using SharpImage.Core;
using SharpImage.Formats;
using SharpImage.Image;

namespace SharpImage.Tests.Formats;

/// <summary>Tests for OpenEXR format coder.</summary>
public class ExrCoderTests
{
    [Test]
    public async Task Exr_CanDecode_ValidMagic()
    {
        byte[] magic = [0x76, 0x2F, 0x31, 0x01, 0x02, 0x00, 0x00, 0x00];
        await Assert.That(ExrCoder.CanDecode(magic)).IsTrue();
    }

    [Test]
    public async Task Exr_CanDecode_InvalidMagic()
    {
        byte[] notExr = [0x89, 0x50, 0x4E, 0x47]; // PNG magic
        await Assert.That(ExrCoder.CanDecode(notExr)).IsFalse();
    }

    [Test]
    public async Task Exr_RoundTrip_SolidColor()
    {
        var frame = CreateSolidFrame(32, 32, 200, 100, 50);
        byte[] encoded = ExrCoder.Encode(frame);
        var decoded = ExrCoder.Decode(encoded);

        await Assert.That(decoded.Columns).IsEqualTo(32u);
        await Assert.That(decoded.Rows).IsEqualTo(32u);

        // EXR uses HALF precision, so allow some tolerance
        var px = decoded.GetPixel(16, 16);
        int r = Quantum.ScaleToByte((ushort)px.Red);
        int g = Quantum.ScaleToByte((ushort)px.Green);
        int b = Quantum.ScaleToByte((ushort)px.Blue);

        await Assert.That(r).IsGreaterThanOrEqualTo(195).And.IsLessThanOrEqualTo(205);
        await Assert.That(g).IsGreaterThanOrEqualTo(95).And.IsLessThanOrEqualTo(105);
        await Assert.That(b).IsGreaterThanOrEqualTo(45).And.IsLessThanOrEqualTo(55);
    }

    [Test]
    public async Task Exr_RoundTrip_WithAlpha()
    {
        var frame = new ImageFrame();
        frame.Initialize(16, 16, ColorspaceType.SRGB, true);
        for (int y = 0; y < 16; y++)
        {
            var row = frame.GetPixelRowForWrite(y);
            for (int x = 0; x < 16; x++)
            {
                int off = x * 4;
                row[off] = Quantum.ScaleFromByte(255);     // R
                row[off + 1] = Quantum.ScaleFromByte(128); // G
                row[off + 2] = Quantum.ScaleFromByte(64);  // B
                row[off + 3] = Quantum.ScaleFromByte(192); // A
            }
        }

        byte[] encoded = ExrCoder.Encode(frame);
        var decoded = ExrCoder.Decode(encoded);

        await Assert.That(decoded.HasAlpha).IsTrue();
        await Assert.That(decoded.Columns).IsEqualTo(16u);

        var px = decoded.GetPixel(8, 8);
        int a = Quantum.ScaleToByte((ushort)px.Alpha);
        await Assert.That(a).IsGreaterThanOrEqualTo(188).And.IsLessThanOrEqualTo(196);
    }

    [Test]
    public async Task Exr_RoundTrip_Gradient()
    {
        var frame = CreateGradientFrame(64, 64);
        byte[] encoded = ExrCoder.Encode(frame);
        var decoded = ExrCoder.Decode(encoded);

        await Assert.That(decoded.Columns).IsEqualTo(64u);
        await Assert.That(decoded.Rows).IsEqualTo(64u);

        // Top-left should be dark
        var topLeft = decoded.GetPixel(0, 0);
        int tlr = Quantum.ScaleToByte((ushort)topLeft.Red);
        await Assert.That(tlr).IsLessThan(10);

        // Bottom-right should be bright
        var bottomRight = decoded.GetPixel(63, 63);
        int brr = Quantum.ScaleToByte((ushort)bottomRight.Red);
        await Assert.That(brr).IsGreaterThan(200);
    }

    [Test]
    public async Task Exr_RoundTrip_ZipsCompression()
    {
        var frame = CreateSolidFrame(32, 32, 100, 150, 200);
        byte[] encoded = ExrCoder.Encode(frame, compressionType: 2); // ZIPS
        var decoded = ExrCoder.Decode(encoded);

        await Assert.That(decoded.Columns).IsEqualTo(32u);
        var px = decoded.GetPixel(16, 16);
        int g = Quantum.ScaleToByte((ushort)px.Green);
        await Assert.That(g).IsGreaterThanOrEqualTo(145).And.IsLessThanOrEqualTo(155);
    }

    [Test]
    public async Task Exr_RoundTrip_NoCompression()
    {
        var frame = CreateSolidFrame(16, 16, 128, 128, 128);
        byte[] encoded = ExrCoder.Encode(frame, compressionType: 0); // NONE
        var decoded = ExrCoder.Decode(encoded);

        await Assert.That(decoded.Columns).IsEqualTo(16u);
        var px = decoded.GetPixel(8, 8);
        int r = Quantum.ScaleToByte((ushort)px.Red);
        await Assert.That(r).IsGreaterThanOrEqualTo(124).And.IsLessThanOrEqualTo(132);
    }

    [Test]
    public async Task Exr_RoundTrip_RleCompression()
    {
        var frame = CreateSolidFrame(32, 32, 255, 0, 0);
        byte[] encoded = ExrCoder.Encode(frame, compressionType: 1); // RLE
        var decoded = ExrCoder.Decode(encoded);

        await Assert.That(decoded.Columns).IsEqualTo(32u);
        var px = decoded.GetPixel(16, 16);
        int r = Quantum.ScaleToByte((ushort)px.Red);
        await Assert.That(r).IsGreaterThanOrEqualTo(250);
    }

    [Test]
    public async Task Exr_FormatRegistry_DetectsExr()
    {
        var frame = CreateSolidFrame(8, 8, 200, 100, 50);
        byte[] encoded = ExrCoder.Encode(frame);
        var format = FormatRegistry.DetectFormat(encoded);
        await Assert.That(format).IsEqualTo(ImageFileFormat.Exr);
    }

    [Test]
    public async Task Exr_FormatRegistry_ExtensionDetection()
    {
        var format = FormatRegistry.DetectFromExtension("test.exr");
        await Assert.That(format).IsEqualTo(ImageFileFormat.Exr);
    }

    [Test]
    public async Task Exr_LargeImage_RoundTrip()
    {
        // Test with a larger image to exercise multi-block compression
        var frame = CreateGradientFrame(256, 256);
        byte[] encoded = ExrCoder.Encode(frame);
        var decoded = ExrCoder.Decode(encoded);

        await Assert.That(decoded.Columns).IsEqualTo(256u);
        await Assert.That(decoded.Rows).IsEqualTo(256u);

        // Spot check center pixel
        var center = decoded.GetPixel(128, 128);
        int r = Quantum.ScaleToByte((ushort)center.Red);
        // Center of gradient should be around 128
        await Assert.That(r).IsGreaterThan(100).And.IsLessThan(160);
    }

    // Files ffmpeg's exr encoder (an OpenEXR writer of its own) made from the same 64×48 pattern (see PatternAt), fed
    // to it as planar floats: RLE, ZIP1 and ZIP16, half and float. ffmpeg premultiplies colour by alpha, as OpenEXR
    // defines RGBA, so the RGBA files hold the pattern's colour times its alpha. (Godot's own tinyexr reads what
    // SharpImage writes; it writes PIZ, which SharpImage doesn't read.)
    [Test]
    [Arguments("ffmpeg_zip16_float_rgba.exr", true, 1)]
    [Arguments("ffmpeg_rle_float_rgba.exr", true, 1)]
    [Arguments("ffmpeg_rle_half_rgba.exr", true, 33)]
    [Arguments("ffmpeg_zip1_half_rgb.exr", false, 33)]
    public async Task Exr_ReadsFfmpegFiles(string name, bool alpha, int tolerance)
    {
        var decoded = ExrCoder.Decode(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestAssets", "exr_interop", name)));

        await Assert.That(decoded.Columns).IsEqualTo((uint)PatternWidth);
        await Assert.That(decoded.Rows).IsEqualTo((uint)PatternHeight);
        await Assert.That(decoded.HasAlpha).IsEqualTo(alpha);
        await Assert.That(WorstDifferenceFromPattern(decoded, premultiplied: alpha)).IsLessThanOrEqualTo(tolerance);
    }

    // Float keeps every 16-bit level exactly, whichever compression; half keeps about 11 bits.
    [Test]
    [Arguments((byte)0, ExrPixelType.Float, 0)]
    [Arguments((byte)1, ExrPixelType.Float, 0)]
    [Arguments((byte)2, ExrPixelType.Float, 0)]
    [Arguments((byte)3, ExrPixelType.Float, 0)]
    [Arguments((byte)1, ExrPixelType.Half, 33)]
    [Arguments((byte)3, ExrPixelType.Half, 33)]
    public async Task Exr_RoundTrip_Pattern(byte compression, ExrPixelType pixelType, int tolerance)
    {
        var decoded = ExrCoder.Decode(ExrCoder.Encode(Pattern(), compression, pixelType));
        await Assert.That(decoded.HasAlpha).IsTrue();
        await Assert.That(WorstDifferenceFromPattern(decoded)).IsLessThanOrEqualTo(tolerance);
    }

    [Test]
    public async Task Exr_Float_IsDeclaredAndBiggerThanHalf()
    {
        var frame = Pattern();
        byte[] half = ExrCoder.Encode(frame, 0, ExrPixelType.Half);
        byte[] full = ExrCoder.Encode(frame, 0, ExrPixelType.Float);
        // The first channel's type follows its name "A\0" in the chlist: 2 is FLOAT.
        int at = IndexOf(full, "chlist"u8) + "chlist\0"u8.Length + 4 + 2;
        await Assert.That(BitConverter.ToInt32(full, at)).IsEqualTo(2);
        await Assert.That(full.Length - half.Length).IsEqualTo(PatternWidth * PatternHeight * 4 * 2);
    }

    // OpenEXR's ZIP blocks are zlib streams; the first block of a compressed file starts with a zlib header.
    [Test]
    public async Task Exr_Zip_WritesZlibStreams()
    {
        byte[] encoded = ExrCoder.Encode(CreateGradientFrame(64, 64), compressionType: 3);
        int headerEnd = IndexOf(encoded, "screenWindowWidth"u8) + "screenWindowWidth\0float\0"u8.Length + 4 + 4 + 1;
        long firstBlock = BitConverter.ToInt64(encoded, headerEnd);
        int size = BitConverter.ToInt32(encoded, (int)firstBlock + 4);
        await Assert.That(size).IsLessThan(64 * 16 * 3 * 2);
        await Assert.That(encoded[firstBlock + 8]).IsEqualTo((byte)0x78);
        await Assert.That((encoded[firstBlock + 8] * 256 + encoded[firstBlock + 9]) % 31).IsEqualTo(0);
    }

    // Noise doesn't compress: such blocks are stored as they are, which readers know by their size.
    [Test]
    [Arguments((byte)1)]
    [Arguments((byte)2)]
    [Arguments((byte)3)]
    public async Task Exr_IncompressibleBlocks_RoundTrip(byte compression)
    {
        var random = new Random(7);
        var frame = new ImageFrame();
        frame.Initialize(40, 20, ColorspaceType.SRGB, false);
        for (int y = 0; y < 20; y++)
        {
            var row = frame.GetPixelRowForWrite(y);
            for (int i = 0; i < row.Length; i++)
                row[i] = (ushort)random.Next(65536);
        }

        var decoded = ExrCoder.Decode(ExrCoder.Encode(frame, compression, ExrPixelType.Float));
        int worst = 0;
        for (int y = 0; y < 20; y++)
        {
            var a = frame.GetPixelRow(y);
            var b = decoded.GetPixelRow(y);
            for (int i = 0; i < a.Length; i++)
                worst = Math.Max(worst, Math.Abs(a[i] - b[i]));
        }
        await Assert.That(worst).IsEqualTo(0);
    }

    #region Helpers

    private const int PatternWidth = 64, PatternHeight = 48;

    // The 16-bit levels of the interop pattern; the Godot and ffmpeg fixtures were made from the same numbers.
    private static int[] PatternAt(int x, int y) =>
    [
        (int)Math.Round(65535.0 * x / (PatternWidth - 1), MidpointRounding.AwayFromZero),
        (int)Math.Round(65535.0 * y / (PatternHeight - 1), MidpointRounding.AwayFromZero),
        (x * 7919 + y * 104729) % 65536,
        (x + y) % 2 == 0 ? 16384 : 49151,
    ];

    private static ImageFrame Pattern()
    {
        var frame = new ImageFrame();
        frame.Initialize(PatternWidth, PatternHeight, ColorspaceType.SRGB, true);
        for (int y = 0; y < PatternHeight; y++)
        {
            var row = frame.GetPixelRowForWrite(y);
            for (int x = 0; x < PatternWidth; x++)
            {
                var levels = PatternAt(x, y);
                for (int c = 0; c < 4; c++)
                    row[x * 4 + c] = (ushort)levels[c];
            }
        }
        return frame;
    }

    private static int WorstDifferenceFromPattern(ImageFrame frame, bool premultiplied = false)
    {
        int channels = frame.HasAlpha ? 4 : 3, worst = 0;
        for (int y = 0; y < PatternHeight; y++)
        {
            var row = frame.GetPixelRow(y);
            for (int x = 0; x < PatternWidth; x++)
            {
                var levels = PatternAt(x, y);
                for (int c = 0; c < channels; c++)
                {
                    double want = premultiplied && c < 3 ? levels[c] * (levels[3] / 65535.0) : levels[c];
                    worst = Math.Max(worst, (int)Math.Ceiling(Math.Abs(row[x * channels + c] - want)));
                }
            }
        }
        return worst;
    }

    private static int IndexOf(byte[] data, ReadOnlySpan<byte> what) => data.AsSpan().IndexOf(what);

    private static ImageFrame CreateSolidFrame(int w, int h, byte r, byte g, byte b, byte a = 255)
    {
        bool hasAlpha = a < 255;
        var frame = new ImageFrame();
        frame.Initialize(w, h, ColorspaceType.SRGB, hasAlpha);
        int ch = hasAlpha ? 4 : 3;
        ushort sr = Quantum.ScaleFromByte(r);
        ushort sg = Quantum.ScaleFromByte(g);
        ushort sb = Quantum.ScaleFromByte(b);
        ushort sa = Quantum.ScaleFromByte(a);
        for (int y = 0; y < h; y++)
        {
            var row = frame.GetPixelRowForWrite(y);
            for (int x = 0; x < w; x++)
            {
                int off = x * ch;
                row[off] = sr;
                row[off + 1] = sg;
                row[off + 2] = sb;
                if (hasAlpha) row[off + 3] = sa;
            }
        }
        return frame;
    }

    private static ImageFrame CreateGradientFrame(int w, int h)
    {
        var frame = new ImageFrame();
        frame.Initialize(w, h, ColorspaceType.SRGB, false);
        for (int y = 0; y < h; y++)
        {
            var row = frame.GetPixelRowForWrite(y);
            for (int x = 0; x < w; x++)
            {
                int off = x * 3;
                byte val = (byte)((x + y) * 255 / (w + h - 2));
                row[off] = Quantum.ScaleFromByte(val);
                row[off + 1] = Quantum.ScaleFromByte((byte)(val / 2));
                row[off + 2] = Quantum.ScaleFromByte((byte)(255 - val));
            }
        }
        return frame;
    }

    #endregion
}
