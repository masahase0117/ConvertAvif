using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using ImageMagick;

namespace ConvertAvif.Tests;

public class PngOptimizationTests
{
    [Fact]
    public async Task ConvertFilesToAvifAsync_CompressiblePngWithMetadata_ReplacesWithSmallerLosslessPng()
    {
        using var fixture = new Fixture();
        var original = fixture.CreatePng("image with spaces.png", compressible: true);
        var originalBytes = File.ReadAllBytes(original);
        var metadata = GetTextChunk(originalBytes);
        await fixture.AssertAvifIsNotSmaller(original);

        var result = await fixture.Convert(original, 100);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(File.Exists(original));
        var optimizedBytes = File.ReadAllBytes(original);
        Assert.True(optimizedBytes.Length < originalBytes.Length);
        Assert.Equal(metadata, GetTextChunk(optimizedBytes));
        using var before = new MagickImage(originalBytes);
        using var after = new MagickImage(optimizedBytes);
        Assert.Equal(MagickFormat.Png, after.Format);
        Assert.Equal(before.Width, after.Width);
        Assert.Equal(before.Height, after.Height);
        Assert.Equal(0, before.Compare(after, ErrorMetric.RootMeanSquared));
        Assert.False(File.Exists(Path.ChangeExtension(original, ".avif")));
        Assert.Single(Directory.GetFiles(fixture.DirectoryPath, "*.png"));
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_AlreadyMinimalPng_KeepsOriginal()
    {
        using var fixture = new Fixture();
        var original = fixture.CreatePng("minimal.png", compressible: false);
        var originalBytes = File.ReadAllBytes(original);
        await fixture.AssertAvifIsNotSmaller(original);

        var result = await fixture.Convert(original, 100);

        Assert.False(result.IsSuccess);
        Assert.Equal(originalBytes, File.ReadAllBytes(original));
        Assert.False(File.Exists(Path.ChangeExtension(original, ".avif")));
        Assert.Single(Directory.GetFiles(fixture.DirectoryPath, "*.png"));
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_LossyQualityAndLargerAvif_KeepsOriginalPng()
    {
        using var fixture = new Fixture();
        var original = fixture.CreatePng("image.png", compressible: true);
        var originalBytes = File.ReadAllBytes(original);
        fixture.Converter.Quality = 99;
        await fixture.AssertAvifIsNotSmaller(original);

        var result = await fixture.Convert(original, 99);

        Assert.False(result.IsSuccess);
        Assert.Equal(originalBytes, File.ReadAllBytes(original));
        Assert.False(File.Exists(Path.ChangeExtension(original, ".avif")));
        Assert.Single(Directory.GetFiles(fixture.DirectoryPath, "*.png"));
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_SmallerAvif_ReplacesPngWithAvif()
    {
        using var fixture = new Fixture();
        var original = fixture.CreatePng("image.png", compressible: true);
        using (var stream = new FileStream(original, FileMode.Append))
            stream.Write(new byte[4096]);
        var originalSize = new FileInfo(original).Length;
        var probe = Path.Combine(fixture.DirectoryPath, "probe.avif");
        await fixture.Converter.ConvertToAvifWithAvifEnc(original, probe);
        Assert.True(new FileInfo(probe).Length < originalSize);
        File.Delete(probe);

        var result = await fixture.Convert(original, 100);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.False(File.Exists(original));
        var output = Path.ChangeExtension(original, ".avif");
        Assert.True(File.Exists(output));
        Assert.True(new FileInfo(output).Length < originalSize);
        using var image = new MagickImage(output);
        Assert.Equal(MagickFormat.Avif, image.Format);
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath, "*.png"));
    }

    private static byte[] GetTextChunk(byte[] png)
    {
        for (var offset = 8; offset < png.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            if (Encoding.ASCII.GetString(png, offset + 4, 4) == "tEXt")
                return png.AsSpan(offset + 8, length).ToArray();
            offset += length + 12;
        }

        throw new InvalidOperationException("tEXt チャンクがありません。");
    }

    private static void WriteChunk(Stream stream, string name, byte[] data)
    {
        var type = Encoding.ASCII.GetBytes(name);
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(value, (uint)data.Length);
        stream.Write(value);
        stream.Write(type);
        stream.Write(data);
        var crc = 0xffffffffu;
        foreach (var b in type.Concat(data))
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
        }
        BinaryPrimitives.WriteUInt32BigEndian(value, ~crc);
        stream.Write(value);
    }

    private sealed class Fixture : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), $"png optimization {Guid.NewGuid():N}");
        public Fixture()
        {
            Directory.CreateDirectory(DirectoryPath);
        }

        public ImageConverter Converter { get; } = new()
        {
            AvifEncPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "avifenc_v1.4.2.exe"),
            ConversionEngine = AvifConversionEngine.AvifEnc,
            Quality = 100,
            QualityThreshold = 0
        };

        public string CreatePng(string name, bool compressible)
        {
            var path = Path.Combine(DirectoryPath, name);
            using var stream = File.Create(path);
            stream.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            var header = new byte[13];
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), compressible ? 24u : 1u);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), 1);
            header[8] = 8;
            header[9] = compressible ? (byte)2 : (byte)0;
            WriteChunk(stream, "IHDR", header);
            if (compressible)
                WriteChunk(stream, "tEXt", Encoding.ASCII.GetBytes("Comment\0native integration test"));
            var pixels = new byte[compressible ? 73 : 2];
            if (compressible)
                for (var i = 1; i < pixels.Length; i += 3)
                {
                    pixels[i] = 200;
                    pixels[i + 1] = 30;
                    pixels[i + 2] = 50;
                }
            else
                pixels[1] = 127;
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed,
                       compressible ? CompressionLevel.NoCompression : CompressionLevel.SmallestSize, true))
                zlib.Write(pixels);
            WriteChunk(stream, "IDAT", compressed.ToArray());
            WriteChunk(stream, "IEND", Array.Empty<byte>());
            return path;
        }

        public async Task AssertAvifIsNotSmaller(string input)
        {
            var probe = Path.Combine(DirectoryPath, "probe.avif");
            await Converter.ConvertToAvifWithAvifEnc(input, probe);
            Assert.True(new FileInfo(probe).Length >= new FileInfo(input).Length);
            File.Delete(probe);
        }

        public async Task<ConversionResult> Convert(string input, uint quality)
        {
            Converter.Quality = quality;
            var results = new List<ConversionResult>();
            await foreach (var result in Converter.ConvertFilesToAvifAsync(new[] { input }))
                results.Add(result);
            Assert.Single(results);
            return results[0];
        }


        public void Dispose() => Directory.Delete(DirectoryPath, true);
    }
}