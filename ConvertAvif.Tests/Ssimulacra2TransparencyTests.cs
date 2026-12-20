using System.Diagnostics;
using System.Globalization;
using ImageMagick;
using ImageMagick.Drawing;

namespace ConvertAvif.Tests;

public class Ssimulacra2TransparencyTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"Ssimulacra2TransparencyTests_{Guid.NewGuid():N}");

    public Ssimulacra2TransparencyTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    [Fact]
    public async Task ConvertGeneratedTransparentPng_WithHighQuality_ShouldReceiveHighSsimulacra2Score()
    {
        var sourcePath = Path.Combine(_tempDirectory, "reference.png");
        var inputPath = Path.Combine(_tempDirectory, "sample.png");
        var projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var ssimulacra2Path = Path.Combine(projectRoot, "libjxl", "bin", "ssimulacra2.exe");
        CreateTransparentSample(sourcePath);
        using (var sourceImage = new MagickImage(sourcePath))
        {
            Assert.True(sourceImage.HasAlpha);
        }

        File.Copy(sourcePath, inputPath);

        var converter = new ImageConverter
        {
            Quality = 99,
            EvaluationMode = QualityEvaluationMode.Ssimulacra2,
            Ssimulacra2Path = ssimulacra2Path,
            QualityThreshold = 80
        };

        var results = new List<ConversionResult>();
        await foreach (var result in converter.ConvertFilesToAvifAsync(new[] { inputPath }))
        {
            results.Add(result);
        }

        var outputPath = Path.ChangeExtension(inputPath, ".avif");
        Assert.Single(results);
        Assert.True(results[0].IsSuccess, results[0].ErrorMessage);
        Assert.True(File.Exists(outputPath));

        var originalComparisonPath = Path.Combine(_tempDirectory, "original_comparison.png");
        var convertedComparisonPath = Path.Combine(_tempDirectory, "converted_comparison.png");
        CreateComparisonPng(sourcePath, originalComparisonPath);
        CreateComparisonPng(outputPath, convertedComparisonPath);

        var scoreOutput = await RunSsimulacra2Async(ssimulacra2Path, originalComparisonPath, convertedComparisonPath);
        Assert.True(double.TryParse(scoreOutput.Trim(), CultureInfo.InvariantCulture, out var score), scoreOutput);
        Assert.True(score >= 80, $"Expected a high SSIMULACRA2 score, but got {score:F4}.");
    }

    private static void CreateTransparentSample(string path)
    {
        const uint width = 512;
        const uint height = 512;
        var colors = new[]
        {
            MagickColors.LightGray,
            MagickColors.Silver,
            MagickColors.Gray,
            MagickColors.DarkGray,
            MagickColors.DimGray,
            MagickColors.SlateGray
        };

        using var image = new MagickImage(MagickColors.White, width, height);
        var drawables = new Drawables();
        var random = new Random(531);
        for (var y = 8; y < height - 8; y += 2)
        {
            for (var x = 8; x < width - 8; x += 2)
            {
                drawables.FillColor(colors[random.Next(colors.Length)]).Rectangle(x, y, x + 1, y + 1);
            }
        }

        image.Draw(drawables);
        image.Transparent(MagickColors.White);
        image.ColorType = ColorType.TrueColorAlpha;
        image.Settings.SetDefine(MagickFormat.Png, "compression-level", "0");
        image.Write(path, MagickFormat.Png);
    }

    private static void CreateComparisonPng(string imagePath, string comparisonPath)
    {
        using var image = new MagickImage(imagePath);
        image.ColorSpace = ColorSpace.sRGB;
        image.Alpha(AlphaOption.Remove);
        image.RemoveProfile("icc");
        image.RemoveProfile("icm");
        image.Write(comparisonPath, MagickFormat.Png);
    }

    private static async Task<string> RunSsimulacra2Async(string executablePath, string originalPath, string convertedPath)
    {
        var startInfo = new ProcessStartInfo(executablePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(originalPath);
        startInfo.ArgumentList.Add(convertedPath);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start ssimulacra2.exe.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var error = await errorTask;
        Assert.Equal(0, process.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(error), error);
        return output;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, true);
        }
    }
}