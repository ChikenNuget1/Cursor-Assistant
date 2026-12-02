using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using CursorAssistant.Core.Conversation;
using CursorAssistant.Core.Desktop;

namespace CursorAssistant.Vision;

/// <summary>A screenshot ready to send to a model.</summary>
public sealed record CapturedImage(byte[] Jpeg, int Width, int Height, int SourceWidth, int SourceHeight)
{
    public ImageAttachment ToAttachment() => new("image/jpeg", Convert.ToBase64String(Jpeg));
}

/// <summary>Pixel statistics used to recognize frames that show nothing.</summary>
public sealed record FrameAnalysis(double NearBlackFraction, double LuminanceStdDev)
{
    /// <summary>
    /// Almost entirely black, or a single flat colour: what Windows returns for protected content
    /// (<c>SetWindowDisplayAffinity</c>) and what exclusive-fullscreen games often produce. Sending it
    /// would only invite the model to guess.
    /// </summary>
    public bool IsBlank => NearBlackFraction > 0.97 || LuminanceStdDev < 0.8;
}

/// <summary>GDI screen capture of what the user currently sees in a region.</summary>
public static class ScreenCapture
{
    public static Bitmap Capture(ScreenRect region)
    {
        if (region.Width <= 0 || region.Height <= 0)
        {
            throw new ArgumentException("The capture region is empty.", nameof(region));
        }

        var bitmap = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(region.X, region.Y, 0, 0, new Size(region.Width, region.Height), CopyPixelOperation.SourceCopy);
        return bitmap;
    }
}

public static class ScreenImages
{
    /// <summary>Long-edge and pixel limits that vision models handle without further downscaling.</summary>
    public const int MaxLongEdge = 1568;
    public const long MaxPixels = 1_150_000;

    public static (int Width, int Height) FitWithin(int width, int height, int maxLongEdge = MaxLongEdge, long maxPixels = MaxPixels)
    {
        if (width <= 0 || height <= 0)
        {
            return (0, 0);
        }

        double scale = Math.Min(1.0, maxLongEdge / (double)Math.Max(width, height));
        scale = Math.Min(scale, Math.Sqrt(maxPixels / ((double)width * height)));
        return (Math.Max(1, (int)Math.Floor(width * scale)), Math.Max(1, (int)Math.Floor(height * scale)));
    }

    public static unsafe FrameAnalysis Analyze(Bitmap bitmap)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        BitmapData data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stepX = Math.Max(1, bitmap.Width / 120);
            int stepY = Math.Max(1, bitmap.Height / 120);
            long samples = 0;
            long nearBlack = 0;
            double sum = 0;
            double sumSquares = 0;

            for (int y = 0; y < bitmap.Height; y += stepY)
            {
                byte* row = (byte*)data.Scan0 + ((long)y * data.Stride);
                for (int x = 0; x < bitmap.Width; x += stepX)
                {
                    byte b = row[(x * 4) + 0];
                    byte g = row[(x * 4) + 1];
                    byte r = row[(x * 4) + 2];
                    double luminance = (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
                    sum += luminance;
                    sumSquares += luminance * luminance;
                    if (r < 16 && g < 16 && b < 16)
                    {
                        nearBlack++;
                    }

                    samples++;
                }
            }

            double mean = sum / samples;
            double variance = Math.Max(0, (sumSquares / samples) - (mean * mean));
            return new FrameAnalysis(nearBlack / (double)samples, Math.Sqrt(variance));
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    /// <summary>Downscales (high-quality bicubic) and encodes as JPEG.</summary>
    public static CapturedImage Encode(Bitmap source, long quality = 80)
    {
        (int width, int height) = FitWithin(source.Width, source.Height);
        using var scaled = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(scaled))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.DrawImage(source, new Rectangle(0, 0, width, height));
        }

        ImageCodecInfo jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        using var stream = new MemoryStream();
        scaled.Save(stream, jpeg, parameters);
        return new CapturedImage(stream.ToArray(), width, height, source.Width, source.Height);
    }
}
