using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Buffers.Binary;
using System.Text;
using System.Runtime.InteropServices;
using ImageMagick;

namespace ConvertAvif;

/// <summary>
///     変換処理の進捗状況を表します。
/// </summary>
public record ConversionProgress(
    int TotalFiles,
    int ProcessedFiles,
    int SuccessfulFiles,
    int FailedFiles,
    string CurrentFile);

/// <summary>
///     変換結果を表します。
/// </summary>
public record ConversionResult(string InputPath, bool IsSuccess, string? ErrorMessage)
{
    /// <summary>
    /// 画質評価（SSIM / SSIMULACRA2）による失敗かどうかを判定します。
    /// </summary>
    public bool IsQualityEvaluationFailure =>
        !IsSuccess && !string.IsNullOrEmpty(ErrorMessage) &&
        (ErrorMessage.StartsWith("SSIM too low", StringComparison.OrdinalIgnoreCase) ||
         ErrorMessage.StartsWith("SSIMULACRA2 too low", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
///     変換エンジンの種類を表します。
/// </summary>
public enum AvifConversionEngine
{
    /// <summary>
    /// ImageMagick を使用します。
    /// </summary>
    Magick,

    /// <summary>
    /// avifenc を使用します。
    /// </summary>
    AvifEnc
}

/// <summary>
/// 画質評価に使用するエンジン
/// </summary>
public enum QualityEvaluationMode
{
    /// <summary>
    /// SSIM (Structural Similarity) を使用します。
    /// </summary>
    SSIM,

    /// <summary>
    /// SSIMULACRA2 を使用します。
    /// </summary>
    Ssimulacra2
}

public partial class ImageConverter
{
    /// <summary>
    /// 使用する変換エンジン
    /// </summary>
    public AvifConversionEngine ConversionEngine { get; set; } = AvifConversionEngine.Magick;

    /// <summary>
    /// クオリティ (0-100)
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"></exception>
    public uint Quality
    {
        get;
        set
        {
            if (value > 100)
                throw new ArgumentOutOfRangeException(nameof(Quality), "Quality must be between 0 and 100.");
            field = value;
        }
    } = 75;

    /// <summary>
    /// ビット深度 (指定しない場合は元の画像の設定を使用)
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"></exception>
    public uint? BitDepth
    {
        get;
        set
        {
            if (value != 8 && value != 10 && value != 12 && value != null)
                throw new ArgumentOutOfRangeException(nameof(BitDepth), "Bit depth must be 8, 10, or 12.");
            field = value;
        }
    } = null;

    /// <summary>
    /// 速度 (0-10)
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"></exception>
    public uint? Speed
    {
        get;
        set
        {
            if (value > 10)
                throw new ArgumentOutOfRangeException(nameof(Speed), "Speed must be between 0 and 10.");
            field = value;
        }
    } = null;

    /// <summary>
    /// 色空間 または ピクセル形式 ("RGB", "YV12", "YUV444" など、または ColorSpace 列挙型の名前)
    /// </summary>
    /// <exception cref="ArgumentException"></exception>
    public string? ColorSpace
    {
        get;
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                if (value.Equals("YV12", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("YUV444", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("YUV400", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("400", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("420", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("422", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("444", StringComparison.OrdinalIgnoreCase) ||
                    Enum.TryParse<ColorSpace>(value, true, out _))
                {
                    field = value;
                }
                else
                {
                    throw new ArgumentException($"Invalid color space or pixel format: {value}", nameof(value));
                }
            }
            else
            {
                field = value;
            }
        }
    } = null;

    /// <summary>
    /// avifencのパス
    /// </summary>
    public string? AvifEncPath { get; set; }

    /// <summary>
    /// avifencのカスタムオプション
    /// </summary>
    public string? AvifEncCustomOptions { get; set; }

    /// <summary>
    /// avifenc実行時のプロセス優先度
    /// </summary>
    public ProcessPriorityClass AvifEncPriority { get; set; } = ProcessPriorityClass.Idle;

    /// <summary>
    /// 画質評価モード
    /// </summary>
    public QualityEvaluationMode EvaluationMode { get; set; } = QualityEvaluationMode.SSIM;

    /// <summary>
    /// ssimulacra2.exe のパス
    /// </summary>
    public string? Ssimulacra2Path { get; set; }

    /// <summary>
    /// 画質評価のしきい値
    /// </summary>
    public double QualityThreshold { get; set; } = 0.9;


    /// <summary>
    ///     各種画像をAVIF形式に変換します。
    /// </summary>
    /// <param name="inputPath">入力ファイルのパス</param>
    /// <param name="outputPath">出力AVIFファイルのパス</param>
    public void ConvertToAvif(string inputPath, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
            throw new ArgumentException("Input path cannot be null or empty.", nameof(inputPath));
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path cannot be null or empty.", nameof(outputPath));

        using var image = new MagickImage(inputPath);

        if (!string.IsNullOrWhiteSpace(ColorSpace))
        {
            if (ColorSpace.Equals("YV12", StringComparison.OrdinalIgnoreCase))
            {
                image.ColorSpace = ImageMagick.ColorSpace.YUV;
                image.Settings.SetDefine(MagickFormat.Avif, "chroma-subsampling", "4:2:0");
            }
            else if (ColorSpace.Equals("YUV444", StringComparison.OrdinalIgnoreCase))
            {
                image.ColorSpace = ImageMagick.ColorSpace.YUV;
                image.Settings.SetDefine(MagickFormat.Avif, "chroma-subsampling", "4:4:4");
            }
            else if (ColorSpace.Equals("YUV400", StringComparison.OrdinalIgnoreCase) ||
                     ColorSpace.Equals("400", StringComparison.OrdinalIgnoreCase))
            {
                image.ColorSpace = ImageMagick.ColorSpace.Gray;
                image.Settings.SetDefine(MagickFormat.Avif, "chroma-subsampling", "4:0:0");
            }
            else if (Enum.TryParse<ColorSpace>(ColorSpace, true, out var parsedColorSpace))
            {
                image.ColorSpace = parsedColorSpace;
                if (parsedColorSpace is ImageMagick.ColorSpace.Gray or ImageMagick.ColorSpace.LinearGray)
                {
                    image.Settings.SetDefine(MagickFormat.Avif, "chroma-subsampling", "4:0:0");
                }
            }
        }
        else if (IsGrayscaleImage(image))
        {
            if (image.ColorSpace != ImageMagick.ColorSpace.LinearGray)
            {
                image.ColorSpace = ImageMagick.ColorSpace.Gray;
            }

            image.Settings.SetDefine(MagickFormat.Avif, "chroma-subsampling", "4:0:0");
        }

        if (BitDepth.HasValue) image.Depth = BitDepth.Value;
        if (Speed.HasValue) image.Settings.SetDefine(MagickFormat.Avif, "speed", Speed.Value.ToString());

        image.Quality = Quality;
        if (Quality == 100)
        {
            image.Settings.SetDefine(MagickFormat.Avif, "lossless", "true");
            // Workaround for environment-specific AOM encoder issues during lossless conversion
            image.Settings.SetDefine(MagickFormat.Avif, "enable-chroma-deltaq", "false");
            image.Settings.SetDefine("heic:enable-chroma-deltaq", "false");
        }

        image.Write(outputPath, MagickFormat.Avif);
    }

    /// <summary>
    ///     avifenc を利用して各種画像をAVIF形式に変換します。
    /// </summary>
    /// <param name="inputPath">入力ファイルのパス</param>
    /// <param name="outputPath">出力AVIFファイルのパス</param>
    /// <exception cref="InvalidOperationException"></exception>
    /// <exception cref="FileNotFoundException"></exception>
    public async Task ConvertToAvifWithAvifEnc(string inputPath, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
            throw new ArgumentException("Input path cannot be null or empty.", nameof(inputPath));
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path cannot be null or empty.", nameof(outputPath));
        if (string.IsNullOrWhiteSpace(AvifEncPath))
            throw new InvalidOperationException("avifenc path is not set.");
        if (!File.Exists(AvifEncPath))
            throw new FileNotFoundException("avifenc not found.", AvifEncPath);

        var version = GetAvifEncVersion(AvifEncPath);
        var arguments = BuildAvifEncArguments(version, inputPath, outputPath);
        Debug.WriteLine($"avifenc arguments: {arguments}");

        var startInfo = new ProcessStartInfo
        {
            FileName = AvifEncPath,
            Arguments = arguments,
            RedirectStandardOutput = false,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start avifenc.");
        try
        {
            process.PriorityClass = AvifEncPriority;
        }
        catch (Exception ex)
        {
            // 優先度の設定に失敗しても、変換自体は続行を試みる
            Console.WriteLine($"[Warning] Failed to set process priority: {ex.Message}");
        }

        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);

        if (process.ExitCode == 0) return;
        var error = await errorTask.ConfigureAwait(false);
        throw new InvalidOperationException($"avifenc failed with exit code {process.ExitCode}. Error: {error}");
    }

    private static string GetAvifEncVersion(string path)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = path,
            Arguments = "--version",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo) ??
                            throw new InvalidOperationException("Failed to start avifenc to check version.");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        // Version: 1.4.2 (dav1d [dec]:1.5.3-0-gb546257, aom [enc]:3.14.1)
        var match = MyRegex().Match(output);
        return match.Success ? match.Groups[1].Value : "0.0.0";
    }

    private string BuildAvifEncArguments(string version, string inputPath, string outputPath)
    {
        var args = new List<string>();

        // Version comparison
        var v = Version.Parse(version);
        var isV140OrNewer = v >= new Version(1, 4, 0);

        // Quality
        if (Quality == 100)
        {
            args.Add("-l");
        }
        else
        {
            args.Add("-q");
            args.Add(Quality.ToString());
        }

        // Speed
        if (Speed.HasValue)
        {
            args.Add("-s");
            args.Add(Speed.Value.ToString());
        }

        // Bit Depth
        if (BitDepth.HasValue && Quality < 100)
        {
            args.Add("-d");
            args.Add(BitDepth.Value.ToString());
        }

        var isGrayscale = false;
        if (!string.IsNullOrWhiteSpace(ColorSpace))
        {
            if (ColorSpace.Equals("400", StringComparison.OrdinalIgnoreCase) ||
                ColorSpace.Equals("YUV400", StringComparison.OrdinalIgnoreCase) ||
                ColorSpace.Equals("Gray", StringComparison.OrdinalIgnoreCase) ||
                ColorSpace.Equals("LinearGray", StringComparison.OrdinalIgnoreCase))
            {
                isGrayscale = true;
            }
        }
        else
        {
            try
            {
                using var testImage = new MagickImage(inputPath);
                isGrayscale = IsGrayscaleImage(testImage);
            }
            catch
            {
                // 入力画像の読み込みに失敗した場合は無視
            }
        }

        // Color Space / YUV Format
        if (!string.IsNullOrWhiteSpace(ColorSpace) && Quality < 100)
        {
            if (isGrayscale || ColorSpace.Contains("444") ||
                ColorSpace.Equals("RGB", StringComparison.OrdinalIgnoreCase) ||
                ColorSpace.Equals("sRGB", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-y");
                if (ColorSpace.Equals("YV12", StringComparison.OrdinalIgnoreCase))
                {
                    args.Add("420");
                }
                else if (ColorSpace.Equals("YUV444", StringComparison.OrdinalIgnoreCase))
                {
                    args.Add("444");
                }
                else if (ColorSpace.Equals("YUV400", StringComparison.OrdinalIgnoreCase) ||
                         ColorSpace.Equals("Gray", StringComparison.OrdinalIgnoreCase) ||
                         ColorSpace.Equals("LinearGray", StringComparison.OrdinalIgnoreCase))
                {
                    args.Add("400");
                }
                else
                {
                    // avifenc accepts 444, 422, 420, 400
                    if (ColorSpace.Contains("444")) args.Add("444");
                    else if (ColorSpace.Contains("422")) args.Add("422");
                    else if (ColorSpace.Contains("420")) args.Add("420");
                    else if (ColorSpace.Contains("400")) args.Add("400");
                    else args.Add("auto");
                }
            }
        }
        else if (isGrayscale && Quality < 100)
        {
            args.Add("-y");
            args.Add("400");
        }

        // Example of version-specific difference
        // If we wanted to use something like 'iq' tuning which was added later
        if (isV140OrNewer)
        {
            // In 1.4.0+, we might want to default to 'iq' for better quality if not specified
            // but for now we follow the issue description's focus on basic compatibility
        }

        // Custom Options
        if (!string.IsNullOrWhiteSpace(AvifEncCustomOptions))
        {
            args.Add(AvifEncCustomOptions);
        }

        args.Add($"\"{inputPath}\"");
        args.Add($"\"{outputPath}\"");

        return string.Join(" ", args);
    }

    /// <summary>
    ///     指定したファイル群をAVIF形式に一括変換します。
    /// </summary>
    /// <param name="filesToProcess">変換対象のファイルパス一覧</param>
    /// <param name="maxDegreeOfParallelism">並列実行数</param>
    /// <param name="progress">進捗通知用の IProgress インターフェース</param>
    /// <param name="ct">キャンセル申告</param>
    /// <returns>変換結果の非同期ストリーム</returns>
    public async IAsyncEnumerable<ConversionResult> ConvertFilesToAvifAsync(
        IEnumerable<string> filesToProcess,
        int maxDegreeOfParallelism = 4,
        IProgress<ConversionProgress>? progress = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var totalFiles = filesToProcess switch
        {
            IReadOnlyCollection<string> roc => roc.Count,
            ICollection<string> col => col.Count,
            _ => 0
        };
        var processedCount = 0;
        var successCount = 0;
        var failedCount = 0;

        var fileChannel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
            { SingleWriter = true, SingleReader = false });
        var resultChannel = Channel.CreateUnbounded<ConversionResult>(new UnboundedChannelOptions
            { SingleReader = true, SingleWriter = false });

        var producerTask = Task.Run(async () =>
        {
            try
            {
                var discoveredCount = 0;
                foreach (var file in filesToProcess)
                {
                    ct.ThrowIfCancellationRequested();
                    discoveredCount++;
                    await fileChannel.Writer.WriteAsync(file, ct).ConfigureAwait(false);
                }

                Volatile.Write(ref totalFiles, discoveredCount);
                progress?.Report(new ConversionProgress(
                    discoveredCount,
                    Volatile.Read(ref processedCount),
                    Volatile.Read(ref successCount),
                    Volatile.Read(ref failedCount),
                    string.Empty));
            }
            finally
            {
                fileChannel.Writer.Complete();
            }
        }, ct);

        // 検査タスクの管理用コレクション
        var validationTasks = new ConcurrentBag<Task>();

        // 変換ステージ (並列実行数を maxDegreeOfParallelism で制限)
        var workerTasks = Enumerable.Range(0, maxDegreeOfParallelism).Select(_ => Task.Run(async () =>
        {
            await foreach (var inputFile in fileChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                // 1. 変換 (並列実行数の制限対象)
                var (inPath, outPath, tiffCandidatePath, error) =
                    await ConvertFileAsync(inputFile, ConversionEngine, ct).ConfigureAwait(false);

                // 2. 検査 (並列実行数の制限対象外: バックグラウンドで即座に開始)
                var validationTask = Task.Run(async () =>
                {
                    var result = ValidateFile(inPath, outPath, tiffCandidatePath, error, ct);
                    await resultChannel.Writer.WriteAsync(result, ct).ConfigureAwait(false);
                }, CancellationToken.None);

                validationTasks.Add(validationTask);
            }
        }, ct)).ToArray();

        // 完了監視タスク: 全ての変換が完了した後、すべての検査完了を待って resultChannel を Complete する
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.WhenAll(workerTasks).ConfigureAwait(false);
                await Task.WhenAll(validationTasks).ConfigureAwait(false);
                resultChannel.Writer.Complete();
            }
            catch (Exception ex)
            {
                resultChannel.Writer.Complete(ex);
            }
        }, CancellationToken.None);

        // 結果集約ステージ (IAsyncEnumerableとして yield return する)
        await foreach (var result in resultChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            Interlocked.Increment(ref processedCount);
            if (result.IsSuccess) Interlocked.Increment(ref successCount);
            else Interlocked.Increment(ref failedCount);

            var currentTotal = Volatile.Read(ref totalFiles);
            progress?.Report(new ConversionProgress(
                currentTotal,
                Volatile.Read(ref processedCount),
                Volatile.Read(ref successCount),
                Volatile.Read(ref failedCount),
                result.InputPath));

            yield return result;
        }

        await producerTask.ConfigureAwait(false);
    }

    /// <summary>
    ///     指定したフォルダ内の画像をAVIF形式に一括変換します。
    /// </summary>
    /// <param name="directoryPath">対象フォルダのパス</param>
    /// <param name="extensions">対象とする拡張子 (例: ".jpg", ".png")</param>
    /// <param name="maxDegreeOfParallelism">並列実行数</param>
    /// <param name="progress">進捗通知用の IProgress インターフェース</param>
    /// <param name="ct">キャンセル申告</param>
    /// <returns>変換結果の非同期ストリーム</returns>
    public async IAsyncEnumerable<ConversionResult> ConvertDirectoryToAvifAsync(
        string directoryPath,
        string[] extensions,
        int maxDegreeOfParallelism = 4,
        IProgress<ConversionProgress>? progress = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // 探索ステージ (非同期に列挙しながら順次変換)
        var filesToProcess = Directory.EnumerateFiles(directoryPath, "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));

        await foreach (var result in ConvertFilesToAvifAsync(filesToProcess, maxDegreeOfParallelism, progress, ct)
                           .ConfigureAwait(false))
        {
            yield return result;
        }
    }

    private ConversionResult ProcessFile(string inputPath,
        AvifConversionEngine engine,
        CancellationToken ct)
    {
        var (inPath, outPath, tiffCandidatePath, error) =
            ConvertFileAsync(inputPath, engine, ct).GetAwaiter().GetResult();
        return ValidateFile(inPath, outPath, tiffCandidatePath, error, ct);
    }

    private async Task<(string InputPath, string OutputPath, string? TiffCandidatePath, Exception? Error)>
        ConvertFileAsync(
            string inputPath,
            AvifConversionEngine engine,
            CancellationToken ct)
    {
        var outputPath = Path.ChangeExtension(inputPath, ".avif");
        if (string.Equals(Path.GetFullPath(inputPath), Path.GetFullPath(outputPath),
                StringComparison.OrdinalIgnoreCase))
        {
            return (inputPath, outputPath, null,
                new InvalidOperationException("Input and output file paths are identical."));
        }

        string? tiffCandidatePath = null;
        try
        {
            ct.ThrowIfCancellationRequested();

            if (IsBlackAndWhitePng(inputPath))
            {
                var tiffOutputPath = Path.ChangeExtension(inputPath, ".tif");
                if (!File.Exists(tiffOutputPath))
                {
                    tiffCandidatePath = Path.Combine(Path.GetTempPath(), $"ConvertAvif_{Guid.NewGuid():N}.tif");
                    try
                    {
                        using var image = new MagickImage(inputPath);
                        image.ColorType = ColorType.Bilevel;
                        image.Settings.Compression = CompressionMethod.Group4;
                        image.Write(tiffCandidatePath, MagickFormat.Tiff);
                    }
                    catch
                    {
                        DeleteOutputFile(tiffCandidatePath);
                        tiffCandidatePath = null;
                    }
                }
            }

            // 1. 変換
            if (engine == AvifConversionEngine.AvifEnc)
            {
                try
                {
                    await ConvertToAvifWithAvifEnc(inputPath, outputPath).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // avifenc が失敗した場合は Magick.NET にフォールバック
                    Console.WriteLine($"[Info] avifenc failed, falling back to Magick.NET: {ex.Message}");
                    ConvertToAvif(inputPath, outputPath);
                }
            }
            else
            {
                ConvertToAvif(inputPath, outputPath);
            }

            return (inputPath, outputPath, tiffCandidatePath, null);
        }
        catch (Exception ex)
        {
            return (inputPath, outputPath, tiffCandidatePath, ex);
        }
    }

    private static bool IsBlackAndWhitePng(string inputPath)
    {
        if (!inputPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            using var image = new MagickImage(inputPath);
            var isPng = image.Format is MagickFormat.Png or MagickFormat.Png8 or MagickFormat.Png24 or
                MagickFormat.Png32 or MagickFormat.Png48 or MagickFormat.Png64;
            if (!isPng || image.HasAlpha)
                return false;

            var black = MagickColors.Black;
            var white = MagickColors.White;
            using var pixels = image.GetPixels();
            for (var y = 0; y < (int)image.Height; y++)
            {
                for (var x = 0; x < (int)image.Width; x++)
                {
                    var color = pixels.GetPixel(x, y).ToColor();
                    if (color == null)
                        return false;

                    var isBlack = color.R == black.R && color.G == black.G && color.B == black.B;
                    var isWhite = color.R == white.R && color.G == white.G && color.B == white.B;
                    if (!isBlack && !isWhite)
                        return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private ConversionResult ValidateFile(
        string inputPath,
        string outputPath,
        string? tiffCandidatePath,
        Exception? conversionError,
        CancellationToken ct)
    {
        var isIdenticalPath = string.Equals(Path.GetFullPath(inputPath), Path.GetFullPath(outputPath),
            StringComparison.OrdinalIgnoreCase);

        try
        {
            ct.ThrowIfCancellationRequested();

            if (isIdenticalPath)
            {
                if (tiffCandidatePath != null) DeleteOutputFile(tiffCandidatePath);
                return new ConversionResult(inputPath, false, "Input and output file paths are identical.");
            }

            var originalSize = new FileInfo(inputPath).Length;
            string? avifValidationError = conversionError?.Message;
            long? avifSize = null;
            var avifSizeIncreased = false;
            if (avifValidationError == null)
            {
                try
                {
                    var originalBytes = File.ReadAllBytes(inputPath);
                    var convertedBytes = File.ReadAllBytes(outputPath);

                    using var original = new MagickImage(originalBytes);
                    using var converted = new MagickImage(convertedBytes);
                    original.AutoOrient();
                    converted.AutoOrient();
                    if (converted.Format != MagickFormat.Avif)
                    {
                        avifValidationError = "Generated file is not in AVIF format.";
                    }
                    else if (original.Width != converted.Width || original.Height != converted.Height)
                    {
                        avifValidationError =
                            $"Dimension mismatch: Original {original.Width}x{original.Height}, Converted {converted.Width}x{converted.Height}";
                    }
                    else if (original.GetExifProfile() != null && converted.GetExifProfile() == null)
                    {
                        avifValidationError = "Exif profile lost during conversion.";
                    }
                    else if (Quality < 100)
                    {
                        if (EvaluationMode == QualityEvaluationMode.Ssimulacra2)
                        {
                            var score = GetSsimulacra2Score(inputPath, original, converted);
                            if (score < QualityThreshold)
                            {
                                avifValidationError =
                                    $"SSIMULACRA2 too low: {score:F4} (Threshold: {QualityThreshold})";
                            }
                        }
                        else
                        {
                            var ssim = 1.0 - original.Compare(converted, ErrorMetric.StructuralSimilarity);
                            if (ssim < QualityThreshold)
                            {
                                avifValidationError = $"SSIM too low: {ssim:F4} (Threshold: {QualityThreshold})";
                            }
                        }
                    }

                    if (avifValidationError == null)
                    {
                        var convertedSize = new FileInfo(outputPath).Length;
                        if (convertedSize >= originalSize)
                        {
                            avifSizeIncreased = true;
                            avifValidationError =
                                $"File size increased: Original {originalSize}, Converted {convertedSize}";
                        }
                        else
                        {
                            avifSize = convertedSize;
                        }
                    }
                }
                catch (Exception ex)
                {
                    avifValidationError = ex.Message;
                }
            }

            var tiffOutputPath = Path.ChangeExtension(inputPath, ".tif");
            var tiffSize = 0L;
            var isTiffValid = false;
            if (tiffCandidatePath != null && File.Exists(tiffCandidatePath) && !File.Exists(tiffOutputPath))
            {
                try
                {
                    using var original = new MagickImage(inputPath);
                    using var converted = new MagickImage(tiffCandidatePath);
                    if (converted.Format == MagickFormat.Tiff &&
                        original.Width == converted.Width && original.Height == converted.Height &&
                        (original.GetExifProfile() == null || converted.GetExifProfile() != null) &&
                        original.Compare(converted, ErrorMetric.RootMeanSquared) == 0)
                    {
                        tiffSize = new FileInfo(tiffCandidatePath).Length;
                        isTiffValid = tiffSize < originalSize;
                    }
                }
                catch
                {
                    isTiffValid = false;
                }
            }

            string? pngCandidatePath = null;
            if (Quality == 100 && avifSizeIncreased &&
                Path.GetExtension(inputPath).Equals(".png", StringComparison.OrdinalIgnoreCase))
            {
                pngCandidatePath = TryOptimizePng(inputPath, originalSize, ct);
            }

            if (isTiffValid && (avifSize == null || tiffSize < avifSize.Value) &&
                (pngCandidatePath == null || tiffSize < new FileInfo(pngCandidatePath).Length))
            {
                try
                {
                    File.Move(tiffCandidatePath!, tiffOutputPath);
                    if (pngCandidatePath != null) DeleteOutputFile(pngCandidatePath);
                    DeleteOutputFile(outputPath);
                    DeleteOutputFile(inputPath);
                    return new ConversionResult(inputPath, true, null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // TIFF出力先へ移動できない場合は既存ファイルを保護してAVIF候補を使う
                }
            }

            if (tiffCandidatePath != null) DeleteOutputFile(tiffCandidatePath);

            if (pngCandidatePath != null)
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    File.Move(pngCandidatePath, inputPath, true);
                    DeleteOutputFile(outputPath);
                    return new ConversionResult(inputPath, true, null);
                }
                finally
                {
                    DeleteOutputFile(pngCandidatePath);
                }
            }

            if (avifSize.HasValue)
            {
                DeleteOutputFile(inputPath);
                return new ConversionResult(inputPath, true, null);
            }

            DeleteOutputFile(outputPath);
            return new ConversionResult(inputPath, false, avifValidationError ?? "AVIF conversion failed.");
        }
        catch (Exception ex)
        {
            if (!isIdenticalPath)
            {
                DeleteOutputFile(outputPath);
            }

            if (tiffCandidatePath != null) DeleteOutputFile(tiffCandidatePath);
            return new ConversionResult(inputPath, false, ex.Message);
        }
    }

    private string? TryOptimizePng(string inputPath, long originalSize, CancellationToken ct)
    {
        var candidate = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(inputPath))!,
            $".ConvertAvif_{Guid.NewGuid():N}.png");
        var keepCandidate = false;
        try
        {
            var chunks = ReadPngAncillaryChunks(inputPath);
            if (chunks.Any(chunk => chunk.Name is "acTL" or "fcTL" or "fdAT")) return null;

            var names = chunks.Select(chunk => chunk.Name).Distinct().ToArray();
            ct.ThrowIfCancellationRequested();
            var input = File.ReadAllBytes(inputPath);
            var output = IntPtr.Zero;
            try
            {
                var result = OptimizePng(input, (nuint)input.Length, string.Join(",", names), out output, out var outputSize);
                ct.ThrowIfCancellationRequested();
                if (result != 0 || output == IntPtr.Zero || outputSize >= (nuint)originalSize || outputSize > int.MaxValue)
                    return null;
                var bytes = new byte[(int)outputSize];
                Marshal.Copy(output, bytes, 0, bytes.Length);
                File.WriteAllBytes(candidate, bytes);
            }
            finally
            {
                if (output != IntPtr.Zero) FreePng(output);
            }
            var optimizedChunks = ReadPngAncillaryChunks(candidate);
            if (!chunks.SequenceEqual(optimizedChunks)) return null;
            using var original = new MagickImage(inputPath);
            using var optimized = new MagickImage(candidate);
            if (optimized.Format != MagickFormat.Png || original.Width != optimized.Width ||
                original.Height != optimized.Height || original.Compare(optimized, ErrorMetric.RootMeanSquared) != 0)
                return null;
            keepCandidate = true;
            return candidate;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Info] zopflipng failed: {ex.Message}");
            return null;
        }
        finally
        {
            if (!keepCandidate) DeleteOutputFile(candidate);
        }
    }

    [DllImport("ConvertAvifNative", CallingConvention = CallingConvention.Cdecl)]
    private static extern int OptimizePng(byte[] input, nuint inputSize,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string chunks, out IntPtr output, out nuint outputSize);

    [DllImport("ConvertAvifNative", CallingConvention = CallingConvention.Cdecl)]
    private static extern void FreePng(IntPtr data);

    private static List<(string Name, string Data)> ReadPngAncillaryChunks(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("Invalid PNG signature.");
        var chunks = new List<(string Name, string Data)>();
        while (true)
        {
            var lengthBytes = reader.ReadBytes(4);
            if (lengthBytes.Length != 4) throw new InvalidDataException("Invalid PNG chunk length.");
            var length = BinaryPrimitives.ReadUInt32BigEndian(lengthBytes);
            if (length > int.MaxValue || length + 8L > stream.Length - stream.Position)
                throw new InvalidDataException("Invalid PNG chunk length.");
            var nameBytes = reader.ReadBytes(4);
            var name = Encoding.ASCII.GetString(nameBytes);
            if ((nameBytes[0] & 32) != 0)
            {
                var data = reader.ReadBytes((int)length);
                chunks.Add((name, Convert.ToBase64String(data)));
            }
            else
            {
                stream.Seek(length, SeekOrigin.Current);
            }
            reader.ReadBytes(4);
            if (name == "IEND") return chunks;
        }
    }

    private double GetSsimulacra2Score(string originalPath, MagickImage originalImage, MagickImage convertedImage)
    {
        var exePath = Ssimulacra2Path ?? "ssimulacra2.exe";
        var tmpConvertedPath = Path.Combine(Path.GetTempPath(), $"tmp_{Guid.NewGuid():N}.png");
        string? tmpOriginalPath = null;
        using (var img = convertedImage.Clone())
        {
            img.ColorSpace = ImageMagick.ColorSpace.sRGB; // 色空間を sRGB に強制変換
            img.Alpha(AlphaOption.Remove); // アルファチャンネルを削除
            img.RemoveProfile("icc");
            img.RemoveProfile("icm");
            img.Format = MagickFormat.Png;
            img.Write(tmpConvertedPath);
        }

        // 色プロファイル、CMYK、向きの補正が必要な画像は事前にPNGへ変換する
        var compareOriginalPath = originalPath;
        using var originalFileImage = new MagickImage(originalPath);
        var hasColorProfile = originalImage.GetColorProfile() is not null ||
                              originalImage.HasProfile("icc") ||
                              originalImage.HasProfile("icm");
        if (originalImage.HasAlpha || hasColorProfile || IsCmykJpg(originalPath, originalImage) ||
            originalFileImage.Orientation is not (OrientationType.Undefined or OrientationType.TopLeft))
        {
            tmpOriginalPath = Path.Combine(Path.GetTempPath(), $"tmp_orig_{Guid.NewGuid():N}.png");
            using (var origImg = originalImage.Clone())
            {
                origImg.ColorSpace = ImageMagick.ColorSpace.sRGB;
                origImg.Alpha(AlphaOption.Remove);
                origImg.RemoveProfile("icc");
                origImg.RemoveProfile("icm");
                origImg.Format = MagickFormat.Png;
                origImg.Write(tmpOriginalPath);
            }

            compareOriginalPath = tmpOriginalPath;
        }
        else if (IsGrayscaleImage(originalImage))
        {
            // ICCプロファイル付きのグレイスケールPNGはssimulacra2で拒否されるためICCプロファイルを削除した一時PNGを作成する
            tmpOriginalPath = Path.Combine(Path.GetTempPath(), $"tmp_orig_{Guid.NewGuid():N}.png");
            using (var origImg = originalImage.Clone())
            {
                origImg.RemoveProfile("icc");
                origImg.RemoveProfile("icm");
                origImg.Format = MagickFormat.Png;
                origImg.Write(tmpOriginalPath);
            }

            compareOriginalPath = tmpOriginalPath;
        }

        try
        {
            var (exitCode, output, error) = RunSsimulacra2Process(exePath, compareOriginalPath, tmpConvertedPath);

            // "Could not decode original image" で始まるエラーの場合、元画像をPNGに変換して再実行する
            if (exitCode == 1 && error.TrimStart()
                    .StartsWith("Could not decode original image", StringComparison.OrdinalIgnoreCase))
            {
                if (tmpOriginalPath != null)
                {
                    DeleteOutputFile(tmpOriginalPath);
                }

                tmpOriginalPath = Path.Combine(Path.GetTempPath(), $"tmp_orig_{Guid.NewGuid():N}.png");
                using (var origImg = originalImage.Clone())
                {
                    origImg.ColorSpace = ImageMagick.ColorSpace.sRGB;
                    origImg.Alpha(AlphaOption.Remove);
                    origImg.RemoveProfile("icc");
                    origImg.RemoveProfile("icm");
                    origImg.Format = MagickFormat.Png;
                    origImg.Write(tmpOriginalPath);
                }

                compareOriginalPath = tmpOriginalPath;

                (exitCode, output, error) = RunSsimulacra2Process(exePath, compareOriginalPath, tmpConvertedPath);
            }

            if (exitCode != 0)
            {
                throw new Exception($"ssimulacra2.exe failed with exit code {exitCode}: {error}");
            }

            return double.TryParse(output.Trim(), out var score)
                ? score
                : throw new Exception($"Failed to parse ssimulacra2.exe output: {output}");
        }
        finally
        {
            DeleteOutputFile(tmpConvertedPath);
            if (tmpOriginalPath != null)
            {
                DeleteOutputFile(tmpOriginalPath);
            }
        }
    }

    private static (int ExitCode, string Output, string Error) RunSsimulacra2Process(string exePath, string origPath,
        string convertedPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = $"\"{origPath}\" \"{convertedPath}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi) ??
                            throw new InvalidOperationException("Failed to start ssimulacra2.exe");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        return (process.ExitCode, output, error);
    }

    /// <summary>
    ///     画像がICCプロファイル付きのグレイスケールPNG画像であるかを判定します。
    /// </summary>
    /// <param name="filePath">画像のファイルパス</param>
    /// <param name="image">判定対象の画像</param>
    /// <returns>ICCプロファイル付きのグレイスケールPNG画像の場合は true</returns>
    private static bool IsGrayscalePngWithIcc(string filePath, MagickImage image)
    {
        var isPng = image.Format is MagickFormat.Png or MagickFormat.Png8 or MagickFormat.Png24 or MagickFormat.Png32
                        or MagickFormat.Png48 or MagickFormat.Png64 ||
                    filePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

        if (!isPng)
            return false;

        if (!IsGrayscaleImage(image))
            return false;

        var hasIccProfile = image.GetColorProfile() != null ||
                            image.GetProfile("icc") != null ||
                            image.GetProfile("icm") != null;

        return hasIccProfile;
    }

    /// <summary>
    ///     画像がCMYKのJPG画像であるかを判定します。
    /// </summary>
    /// <param name="filePath">画像のファイルパス</param>
    /// <param name="image">判定対象の画像</param>
    /// <returns>CMYKのJPG画像の場合は true</returns>
    private static bool IsCmykJpg(string filePath, MagickImage image)
    {
        var isJpg = image.Format is MagickFormat.Jpg or MagickFormat.Jpeg or MagickFormat.Jpe ||
                    filePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                    filePath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);

        if (!isJpg)
            return false;

        var isCmyk = image.ColorSpace is ImageMagick.ColorSpace.CMYK ||
                     image.ColorType is ColorType.ColorSeparation or ColorType.ColorSeparationAlpha;

        return isCmyk;
    }

    /// <summary>
    ///     画像がグレイスケール画像かどうかを判定します。
    /// </summary>
    /// <param name="image">判定対象の画像</param>
    /// <returns>グレイスケール画像の場合は true</returns>
    private static bool IsGrayscaleImage(MagickImage image)
    {
        if (image.ColorSpace is ImageMagick.ColorSpace.Gray or ImageMagick.ColorSpace.LinearGray)
            return true;
        if (image.ColorType is ColorType.Grayscale or ColorType.GrayscaleAlpha or ColorType.Bilevel)
            return true;
        var detected = image.DetermineColorType();
        return detected is ColorType.Grayscale or ColorType.GrayscaleAlpha or ColorType.Bilevel;
    }

    /// <summary>
    ///     出力ファイルを安全に削除します。一時的なファイルロックに対応するためリトライを行います。
    /// </summary>
    /// <param name="path">削除対象のファイルパス</param>
    private static void DeleteOutputFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        const int maxRetries = 10;
        const int delayMs = 100;

        for (var i = 0; i < maxRetries; i++)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return;
                }

                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                }

                File.Delete(path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i == maxRetries - 1)
                {
                    Console.WriteLine($"[Warning] 出力ファイルの削除に失敗しました: {path} ({ex.Message})");
                }
                else
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    Thread.Sleep(delayMs);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Warning] 出力ファイルの削除中に予期しないエラーが発生しました: {path} ({ex.Message})");
                return;
            }
        }
    }

    [GeneratedRegex(@"Version:\s*(\d+\.\d+\.\d+)")]
    private static partial Regex MyRegex();
}