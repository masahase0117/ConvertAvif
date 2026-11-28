using ImageMagick;
using ImageMagick.Drawing;
using System.Reflection;

namespace ConvertAvif.Tests;

public class ExifOrientationTests
{
    [Theory]
    [InlineData(6, true)]
    [InlineData(8, true)]
    [InlineData(3, true)]
    [InlineData(2, true)]
    [InlineData(6, false)]
    public void ValidateFile_RotatedExifImage_ShouldValidateOrientedImage(ushort orientation, bool orientOutput)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ExifOrientationTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var inputPath = Path.Combine(directory, "input.jpg");
            using (var image = new MagickImage(MagickColors.Red, 400, 200))
            {
                image.Draw(new DrawableFillColor(MagickColors.Blue), new DrawableRectangle(0, 0, 100, 100));
                var exif = new ExifProfile();
                exif.SetValue(ExifTag.Orientation, orientation);
                image.SetProfile(exif);
                image.Orientation = (OrientationType)orientation;
                image.Write(inputPath, MagickFormat.Jpeg);
            }

            var outputPath = Path.ChangeExtension(inputPath, ".avif");
            using (var image = new MagickImage(inputPath))
            {
                if (orientOutput)
                    image.AutoOrient();
                Assert.Equal(orientOutput && orientation is 6 or 8 ? 200u : 400u, image.Width);
                image.Quality = 90;
                image.Write(outputPath, MagickFormat.Avif);
            }

            var converter = new ImageConverter { Quality = 90, QualityThreshold = 0.9 };
            var validate = typeof(ImageConverter).GetMethod("ValidateFile", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var result = (ConversionResult)validate.Invoke(converter,
                new object?[] { inputPath, outputPath, null, null, CancellationToken.None })!;
            Assert.True(result.IsSuccess, result.ErrorMessage);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}