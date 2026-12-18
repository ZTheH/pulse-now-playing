using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pulse;

/// <summary>
/// Picks a single accent colour out of album art.
///
/// Strategy: decode a tiny version of the image, average the pixels weighted by
/// how colourful they are (so a washed-out background does not dominate), then
/// force the result into a saturation/lightness band that stays legible on a
/// dark card.
/// </summary>
public static class AccentExtractor
{
    private const int SampleSize = 24;

    public static Color? FromImage(byte[]? imageBytes)
    {
        if (imageBytes == null || imageBytes.Length < 64) return null;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(imageBytes, writable: false);
            bmp.DecodePixelWidth = SampleSize;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.EndInit();
            bmp.Freeze();

            var converted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            converted.Freeze();

            int w = converted.PixelWidth;
            int h = converted.PixelHeight;
            if (w <= 0 || h <= 0) return null;

            int stride = w * 4;
            var pixels = new byte[stride * h];
            converted.CopyPixels(pixels, stride, 0);

            double sumR = 0, sumG = 0, sumB = 0, sumW = 0;

            for (int i = 0; i < pixels.Length; i += 4)
            {
                double b = pixels[i];
                double g = pixels[i + 1];
                double r = pixels[i + 2];
                double a = pixels[i + 3];

                if (a < 32) continue;

                double max = Math.Max(r, Math.Max(g, b));
                double min = Math.Min(r, Math.Min(g, b));

                // Skip near-black and near-white, which carry no hue.
                if (max < 24 || min > 236) continue;

                // Weight by chroma, so vivid pixels steer the result.
                double chroma = (max - min) / 255.0;
                double weight = 0.05 + chroma * chroma * 3.0;

                sumR += r * weight;
                sumG += g * weight;
                sumB += b * weight;
                sumW += weight;
            }

            if (sumW <= 0) return null;

            var avg = Color.FromRgb(
                (byte)Math.Clamp(sumR / sumW, 0, 255),
                (byte)Math.Clamp(sumG / sumW, 0, 255),
                (byte)Math.Clamp(sumB / sumW, 0, 255));

            return Punch(avg);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Nudges a colour into a range that reads well as an accent on dark glass.</summary>
    private static Color Punch(Color c)
    {
        RgbToHsl(c.R, c.G, c.B, out double hue, out double sat, out double light);

        sat = Math.Clamp(Math.Max(sat, 0.55), 0, 1);
        light = Math.Clamp(light, 0.46, 0.66);

        HslToRgb(hue, sat, light, out byte r, out byte g, out byte b);
        return Color.FromRgb(r, g, b);
    }

    private static void RgbToHsl(byte r8, byte g8, byte b8,
        out double h, out double s, out double l)
    {
        double r = r8 / 255.0, g = g8 / 255.0, b = b8 / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;

        l = (max + min) / 2.0;

        if (d < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);

        if (max == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) / 6.0;
        else if (max == g) h = ((b - r) / d + 2.0) / 6.0;
        else h = ((r - g) / d + 4.0) / 6.0;
    }

    private static void HslToRgb(double h, double s, double l,
        out byte r8, out byte g8, out byte b8)
    {
        double r, g, b;

        if (s < 1e-6)
        {
            r = g = b = l;
        }
        else
        {
            double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
            double p = 2.0 * l - q;
            r = HueToChannel(p, q, h + 1.0 / 3.0);
            g = HueToChannel(p, q, h);
            b = HueToChannel(p, q, h - 1.0 / 3.0);
        }

        r8 = (byte)Math.Clamp(Math.Round(r * 255), 0, 255);
        g8 = (byte)Math.Clamp(Math.Round(g * 255), 0, 255);
        b8 = (byte)Math.Clamp(Math.Round(b * 255), 0, 255);
    }

    private static double HueToChannel(double p, double q, double t)
    {
        if (t < 0) t += 1.0;
        if (t > 1) t -= 1.0;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 1.0 / 2.0) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }
}
