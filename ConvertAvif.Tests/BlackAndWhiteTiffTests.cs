using ImageMagick;
using ImageMagick.Drawing;

namespace ConvertAvif.Tests;

public class BlackAndWhiteTiffTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"BlackAndWhiteTiffTests_{Guid.NewGuid():N}");

    public BlackAndWhiteTiffTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_BlackAndWhitePng_ShouldSelectSmallestValidCandidate()
    {
        var inputPath = Path.Combine(_tempDirectory, "black_white.png");
        var referenceTiffPath = Path.Combine(_tempDirectory, "reference.tif");
        var referenceAvifPath = Path.Combine(_tempDirectory, "reference.avif");
        CreateSolidBlackPng(inputPath, 1024, 1024);

        using (var tiffImage = new MagickImage(inputPath))
        {
            tiffImage.ColorType = ColorType.Bilevel;
            tiffImage.Settings.Compression = CompressionMethod.Group4;
            tiffImage.Write(referenceTiffPath, MagickFormat.Tiff);
        }

        var converter = new ImageConverter { Quality = 99 };
        converter.ConvertToAvif(inputPath, referenceAvifPath);
        var originalSize = new FileInfo(inputPath).Length;
        var tiffSize = new FileInfo(referenceTiffPath).Length;
        var avifSize = new FileInfo(referenceAvifPath).Length;
        Assert.True(originalSize > Math.Min(tiffSize, avifSize));
        Assert.True(tiffSize < avifSize, $"TIFF size: {tiffSize}, AVIF size: {avifSize}");

        var results = new List<ConversionResult>();
        await foreach (var result in converter.ConvertFilesToAvifAsync(new[] { inputPath }))
        {
            results.Add(result);
        }

        var expectedPath = Path.ChangeExtension(inputPath, ".tif");
        var otherPath = Path.ChangeExtension(inputPath, ".avif");

        Assert.Single(results);
        Assert.True(results[0].IsSuccess, results[0].ErrorMessage);
        Assert.False(File.Exists(inputPath));
        Assert.True(File.Exists(expectedPath));
        Assert.False(File.Exists(otherPath));
        Assert.Equal(tiffSize, new FileInfo(expectedPath).Length);
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_WhenAvifIsSmallerThanTiff_ShouldSelectAvif()
    {
        var inputPath = Path.Combine(_tempDirectory, "checkerboard.png");
        var referenceTiffPath = Path.Combine(_tempDirectory, "checkerboard_reference.tif");
        var referenceAvifPath = Path.Combine(_tempDirectory, "checkerboard_reference.avif");
        CreateCheckerboardPng(inputPath, 256, 256);

        using (var tiffImage = new MagickImage(inputPath))
        {
            tiffImage.ColorType = ColorType.Bilevel;
            tiffImage.Settings.Compression = CompressionMethod.Group4;
            tiffImage.Write(referenceTiffPath, MagickFormat.Tiff);
        }

        var converter = new ImageConverter { Quality = 90, QualityThreshold = 0 };
        converter.ConvertToAvif(inputPath, referenceAvifPath);
        var originalSize = new FileInfo(inputPath).Length;
        var tiffSize = new FileInfo(referenceTiffPath).Length;
        var avifSize = new FileInfo(referenceAvifPath).Length;
        Assert.True(originalSize > avifSize);
        Assert.True(avifSize < tiffSize, $"AVIF size: {avifSize}, TIFF size: {tiffSize}");

        var results = new List<ConversionResult>();
        await foreach (var result in converter.ConvertFilesToAvifAsync(new[] { inputPath }))
        {
            results.Add(result);
        }

        Assert.Single(results);
        Assert.True(results[0].IsSuccess, results[0].ErrorMessage);
        Assert.False(File.Exists(inputPath));
        Assert.True(File.Exists(Path.ChangeExtension(inputPath, ".avif")));
        Assert.False(File.Exists(Path.ChangeExtension(inputPath, ".tif")));
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_WhenOriginalPngIsSmallest_ShouldKeepOriginal()
    {
        var inputPath = Path.Combine(_tempDirectory, "tiny.png");
        var referenceTiffPath = Path.Combine(_tempDirectory, "tiny_reference.tif");
        var referenceAvifPath = Path.Combine(_tempDirectory, "tiny_reference.avif");
        using (var image = new MagickImage(MagickColors.Black, 1, 1))
        {
            image.ColorType = ColorType.Bilevel;
            image.Strip();
            image.Settings.SetDefine(MagickFormat.Png, "compression-level", "9");
            image.Write(inputPath, MagickFormat.Png);
        }

        using (var tiffImage = new MagickImage(inputPath))
        {
            tiffImage.ColorType = ColorType.Bilevel;
            tiffImage.Settings.Compression = CompressionMethod.Group4;
            tiffImage.Write(referenceTiffPath, MagickFormat.Tiff);
        }

        var converter = new ImageConverter { Quality = 90 };
        converter.ConvertToAvif(inputPath, referenceAvifPath);
        var originalSize = new FileInfo(inputPath).Length;
        Assert.True(originalSize < new FileInfo(referenceTiffPath).Length);
        Assert.True(originalSize < new FileInfo(referenceAvifPath).Length);

        var results = new List<ConversionResult>();
        await foreach (var result in converter.ConvertFilesToAvifAsync(new[] { inputPath }))
        {
            results.Add(result);
        }

        Assert.Single(results);
        Assert.False(results[0].IsSuccess);
        Assert.True(File.Exists(inputPath));
        Assert.False(File.Exists(Path.ChangeExtension(inputPath, ".avif")));
        Assert.False(File.Exists(Path.ChangeExtension(inputPath, ".tif")));
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_NonBlackAndWhitePng_ShouldNotCreateTiffCandidate()
    {
        var inputPath = Path.Combine(_tempDirectory, "color.png");
        using (var image = new MagickImage(MagickColors.Red, 32, 32))
        {
            image.Write(inputPath, MagickFormat.Png);
        }

        await foreach (var _ in new ImageConverter { Quality = 90 }.ConvertFilesToAvifAsync(new[] { inputPath }))
        {
        }

        Assert.False(File.Exists(Path.ChangeExtension(inputPath, ".tif")));
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_TransparentPng_ShouldNotCreateTiffCandidate()
    {
        var inputPath = Path.Combine(_tempDirectory, "transparent.png");
        using (var image = new MagickImage(MagickColors.Transparent, 32, 32))
        {
            image.Draw(new Drawables().FillColor(MagickColors.White).Rectangle(0, 0, 15, 31));
            image.Write(inputPath, MagickFormat.Png);
        }

        await foreach (var _ in new ImageConverter { Quality = 90 }.ConvertFilesToAvifAsync(new[] { inputPath }))
        {
        }

        Assert.False(File.Exists(Path.ChangeExtension(inputPath, ".tif")));
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_WhenTiffAlreadyExists_ShouldPreserveIt()
    {
        var inputPath = Path.Combine(_tempDirectory, "existing_tiff.png");
        var tiffPath = Path.ChangeExtension(inputPath, ".tif");
        var existingTiff = new byte[] { 1, 2, 3, 4 };
        CreateBlackAndWhitePng(inputPath, 1024, 1024, uncompressed: true);
        File.WriteAllBytes(tiffPath, existingTiff);

        await foreach (var _ in new ImageConverter { Quality = 90 }.ConvertFilesToAvifAsync(new[] { inputPath }))
        {
        }

        Assert.Equal(existingTiff, File.ReadAllBytes(tiffPath));
    }

    [Fact]
    public async Task ConvertFilesToAvifAsync_WhenAvifConversionFails_ShouldAdoptSmallerTiff()
    {
        var inputPath = Path.Combine(_tempDirectory, "avif_failure.png");
        CreateBlackAndWhitePng(inputPath, 1024, 1024, uncompressed: true);
        Directory.CreateDirectory(Path.ChangeExtension(inputPath, ".avif"));

        var results = new List<ConversionResult>();
        await foreach (var result in new ImageConverter { Quality = 90 }.ConvertFilesToAvifAsync(new[] { inputPath }))
        {
            results.Add(result);
        }

        Assert.Single(results);
        Assert.True(results[0].IsSuccess, results[0].ErrorMessage);
        Assert.False(File.Exists(inputPath));
        Assert.True(File.Exists(Path.ChangeExtension(inputPath, ".tif")));
    }

    private static void CreateBlackAndWhitePng(string path, uint width, uint height, bool uncompressed = false)
    {
        using var image = new MagickImage(MagickColors.Black, width, height);
        if (height > 1)
        {
            image.Draw(new Drawables().FillColor(MagickColors.White).Rectangle(0, 0, width - 1, height / 2 - 1));
        }

        image.ColorType = ColorType.Bilevel;
        if (uncompressed)
        {
            image.Settings.SetDefine(MagickFormat.Png, "compression-level", "0");
        }

        image.Write(path, MagickFormat.Png);
    }

    private static void CreateCheckerboardPng(string path, int width, int height)
    {
        using var image = new MagickImage(MagickColors.Black, (uint)width, (uint)height);
        var drawables = new Drawables();
        for (var y = 0; y < height; y += 4)
        {
            for (var x = 0; x < width; x += 4)
            {
                if ((x / 4 + y / 4) % 2 == 0)
                    drawables.FillColor(MagickColors.White).Rectangle(x, y, x + 3, y + 3);
            }
        }

        image.Draw(drawables);
        image.ColorType = ColorType.Bilevel;
        image.Settings.SetDefine(MagickFormat.Png, "compression-level", "0");
        image.Write(path, MagickFormat.Png);
    }

    private static void CreateSolidBlackPng(string path, uint width, uint height)
    {
        using var image = new MagickImage(MagickColors.Black, width, height);
        image.ColorType = ColorType.Bilevel;
        image.Settings.SetDefine(MagickFormat.Png, "compression-level", "0");
        image.Write(path, MagickFormat.Png);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, true);
        }
    }
}