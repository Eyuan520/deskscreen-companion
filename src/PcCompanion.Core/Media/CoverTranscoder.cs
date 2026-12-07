using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PcCompanion.Core.Media;

public sealed record TranscodedCover(byte[] Data, int Width, int Height);

public static class CoverTranscoder
{
    public const int MaxDimension = 1024;
    public const int MaxBytes = 512 * 1024;
    private static readonly int[] QualityLevels = { 90, 80, 70, 60, 50, 40, 30, 20, 10 };

    public static byte[]? Transcode(byte[] sourceBytes)
    {
        return TranscodeWithDimensions(sourceBytes)?.Data;
    }

    public static TranscodedCover? TranscodeWithDimensions(byte[] sourceBytes)
    {
        ArgumentNullException.ThrowIfNull(sourceBytes);
        if (sourceBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var input = new MemoryStream(sourceBytes, writable: false);
            using var image = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
            var scale = Math.Min(1.0, (double)MaxDimension / Math.Max(image.Width, image.Height));
            var width = Math.Max(1, (int)Math.Round(image.Width * scale));
            var height = Math.Max(1, (int)Math.Round(image.Height * scale));

            while (true)
            {
                using var resized = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (var graphics = Graphics.FromImage(resized))
                {
                    graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    graphics.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    graphics.DrawImage(image, 0, 0, width, height);
                }

                using var flattened = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                using (var flattenGraphics = Graphics.FromImage(flattened))
                {
                    flattenGraphics.Clear(Color.Black);
                    flattenGraphics.DrawImageUnscaled(resized, 0, 0);
                }

                var encoder = ImageCodecInfo.GetImageEncoders().Single(codec => codec.FormatID == ImageFormat.Jpeg.Guid);
                foreach (var quality in QualityLevels)
                {
                    using var output = new MemoryStream();
                    using var parameters = new EncoderParameters(1);
                    parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
                    flattened.Save(output, encoder, parameters);
                    if (output.Length <= MaxBytes)
                    {
                        return new TranscodedCover(output.ToArray(), width, height);
                    }
                }

                if (width == 1 && height == 1)
                {
                    return null;
                }

                width = Math.Max(1, width * 3 / 4);
                height = Math.Max(1, height * 3 / 4);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ExternalException)
        {
            return null;
        }
    }

    public static (int Width, int Height)? GetDimensions(byte[] imageBytes)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        if (imageBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var input = new MemoryStream(imageBytes, writable: false);
            using var image = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
            return (image.Width, image.Height);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ExternalException)
        {
            return null;
        }
    }
}
