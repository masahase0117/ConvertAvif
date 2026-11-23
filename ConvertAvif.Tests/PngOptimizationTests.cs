using System.Diagnostics;
using ImageMagick;

namespace ConvertAvif.Tests;

public class PngOptimizationTests
{
    [Fact]
    public async Task ConvertFilesToAvifAsync_LargerAvifAndSuccessfulOptimizer_ReplacesOriginalWithSmallerPng()
    {
        using var fixture = new Fixture("success");
        var original = fixture.CreateImage("image with spaces.png", padding: 8);
        var originalBytes = File.ReadAllBytes(original);
        await fixture.AssertAvifIsNotSmaller(original);

        var result = await fixture.Convert(original, 100);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(File.Exists(fixture.Marker));
        Assert.True(File.Exists(original));
        Assert.True(new FileInfo(original).Length < originalBytes.Length);
        using var before = new MagickImage(originalBytes);
        using var after = new MagickImage(original);
        Assert.Equal(0, before.Compare(after, ErrorMetric.RootMeanSquared));
        Assert.False(File.Exists(Path.ChangeExtension(original, ".avif")));
    }

    [Theory]
    [InlineData("failure")]
    [InlineData("no-output")]
    [InlineData("larger")]
    public async Task ConvertFilesToAvifAsync_OptimizerFailsOrDoesNotShrink_KeepsOriginal(string mode)
    {
        using var fixture = new Fixture(mode);
        var original = fixture.CreateImage("image.png", padding: 8);
        var originalBytes = File.ReadAllBytes(original);
        await fixture.AssertAvifIsNotSmaller(original);

        var result = await fixture.Convert(original, 100);

        Assert.False(result.IsSuccess);
        Assert.True(File.Exists(fixture.Marker));
        Assert.Equal(originalBytes, File.ReadAllBytes(original));
        Assert.False(File.Exists(Path.ChangeExtension(original, ".avif")));
    }

    [Theory]
    [InlineData("image.png", 99u, 8)]
    [InlineData("image.jpg", 100u, 0)]
    [InlineData("image.png", 100u, 4096)]
    public async Task ConvertFilesToAvifAsync_IneligibleImage_DoesNotStartOptimizer(string name, uint quality, int padding)
    {
        using var fixture = new Fixture("success");
        var original = fixture.CreateImage(name, padding);
        if (padding == 4096)
        {
            var probe = Path.Combine(fixture.DirectoryPath, "probe.avif");
            await fixture.Converter.ConvertToAvifWithAvifEnc(original, probe);
            Assert.True(new FileInfo(probe).Length < new FileInfo(original).Length);
            File.Delete(probe);
        }

        await fixture.Convert(original, quality);

        Assert.False(File.Exists(fixture.Marker));
    }

    private sealed class Fixture : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), $"png optimization {Guid.NewGuid():N}");
        public string Marker => Path.Combine(DirectoryPath, "started.txt");

        public Fixture(string mode)
        {
            Directory.CreateDirectory(DirectoryPath);
            try
            {
                Initialize(mode);
            }
            catch
            {
                Directory.Delete(DirectoryPath, true);
                throw;
            }
        }

        public ImageConverter Converter { get; private set; } = null!;

        private void Initialize(string mode)
        {
            var executable = CreateOptimizer(mode);
            Converter = new ImageConverter
            {
                AvifEncPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "avifenc_v1.4.2.exe"),
                ConversionEngine = AvifConversionEngine.AvifEnc,
                Quality = 100,
                QualityThreshold = 0,
                ZopflipngPath = executable
            };
        }

        public string CreateImage(string name, int padding)
        {
            var path = Path.Combine(DirectoryPath, name);
            using var image = new MagickImage(MagickColors.Red, 1, 1);
            image.Strip();
            image.Write(path, name.EndsWith(".png") ? MagickFormat.Png8 : MagickFormat.Jpg);
            if (name.EndsWith(".png"))
                File.Copy(path, Path.Combine(DirectoryPath, "optimized.png"));
            using var stream = new FileStream(path, FileMode.Append);
            stream.Write(new byte[padding]);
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

        private string CreateOptimizer(string mode)
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("このテストは同梱の Windows 版 avifenc を使用します。");

            var source = Path.Combine(DirectoryPath, "optimizer.cs");
            var executable = Path.Combine(DirectoryPath, "optimizer.exe");
            File.WriteAllText(source, $$"""
                using System;
                using System.IO;
                class Program {
                    static int Main(string[] args) {
                        string dir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
                        File.WriteAllText(Path.Combine(dir, "started.txt"), string.Join("\n", args));
                        string mode = "{{mode}}";
                        if (mode == "failure") return 1;
                        if (mode == "no-output") return 0;
                        string output = args[args.Length - 1];
                        File.Copy(Path.Combine(dir, "optimized.png"), output, true);
                        if (mode == "larger")
                            using (var stream = new FileStream(output, FileMode.Append)) stream.Write(new byte[8192], 0, 8192);
                        return 0;
                    }
                }
                """);
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add($"$ErrorActionPreference = 'Stop'; Add-Type -Path '{source.Replace("'", "''")}' -OutputAssembly '{executable.Replace("'", "''")}' -OutputType ConsoleApplication");
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0 && File.Exists(executable), $"テスト用プロセスの生成に失敗しました: {error}");
            return executable;
        }

        public void Dispose() => Directory.Delete(DirectoryPath, true);
    }
}