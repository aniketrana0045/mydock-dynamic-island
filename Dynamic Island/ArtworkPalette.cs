using System;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DockIsland
{
    static class ArtworkPalette
    {
        const int HueBands = 12;
        static readonly Color[] Fallback = { Color.FromRgb(172, 218, 255), Colors.White, Color.FromRgb(217, 199, 255) };

        sealed class ColorBand
        {
            public double Weight, Red, Green, Blue;
        }

        public static Color[] For(ImageSource artwork, int count)
        {
            return Interpolate(Extract(artwork as BitmapSource), count);
        }

        public static Color[] ForPlayerWave(ImageSource artwork, int count)
        {
            var palette = Extract(artwork as BitmapSource, true);
            return Interpolate(new[] { palette[0], palette[0], palette[palette.Length - 1] }, count);
        }

        static Color[] Interpolate(Color[] palette, int count)
        {
            var colors = new Color[count];
            for (int i = 0; i < count; i++)
            {
                double point = i * (palette.Length - 1.0) / Math.Max(1, count - 1);
                int first = (int)point;
                colors[i] = Mix(palette[first], palette[Math.Min(first + 1, palette.Length - 1)], point - first);
            }
            return colors;
        }

        static Color[] Extract(BitmapSource artwork, bool preserveArtworkHue = false)
        {
            if (artwork == null) return Fallback;
            double scaleX = Math.Min(1, 32.0 / artwork.PixelWidth), scaleY = Math.Min(1, 32.0 / artwork.PixelHeight);
            var small = scaleX < 1 || scaleY < 1 ? new TransformedBitmap(artwork, new ScaleTransform(scaleX, scaleY)) : artwork;
            var bitmap = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            var bands = Enumerable.Range(0, HueBands).Select(_ => new ColorBand()).ToArray();
            double neutralBrightness = 0;
            int visiblePixels = 0;
            for (int p = 0; p < pixels.Length; p += 4)
            {
                double b = pixels[p] / 255.0, g = pixels[p + 1] / 255.0, r = pixels[p + 2] / 255.0;
                double max = Math.Max(r, Math.Max(g, b)), range = max - Math.Min(r, Math.Min(g, b));
                if (pixels[p + 3] < 128) continue;
                neutralBrightness += max;
                visiblePixels++;
                if (max < .035 || range < .025 || range / max < .15) continue;
                double hue = max == r ? (g - b) / range : max == g ? 2 + (b - r) / range : 4 + (r - g) / range;
                int index = ((int)Math.Floor(hue * 2) + HueBands) % HueBands;
                double weight = range / max * (.35 + .65 * max);
                var band = bands[index];
                band.Weight += weight;
                band.Red += r * weight;
                band.Green += g * weight;
                band.Blue += b * weight;
            }

            int primary = Enumerable.Range(0, HueBands).OrderByDescending(i => bands[i].Weight).First();
            if (bands[primary].Weight == 0)
            {
                if (!preserveArtworkHue || visiblePixels == 0) return Fallback;
                byte neutral = Channel(Math.Max(.47, Math.Min(.92, neutralBrightness / visiblePixels)));
                var gray = Color.FromRgb(neutral, neutral, neutral);
                return new[] { gray, Mix(gray, Colors.White, .16) };
            }
            int secondary = Enumerable.Range(0, HueBands).Where(i => HueDistance(primary, i) > 1)
                .OrderByDescending(i => bands[i].Weight).First();
            var first = preserveArtworkHue ? LiftArtworkColor(bands[primary]) : Brighten(bands[primary]);
            var second = bands[secondary].Weight >= bands[primary].Weight * .12
                ? (preserveArtworkHue ? LiftArtworkColor(bands[secondary]) : Brighten(bands[secondary]))
                : Mix(first, Colors.White, preserveArtworkHue ? .17 : .56);
            return new[] { first, second };
        }

        static int HueDistance(int first, int second)
        {
            int distance = Math.Abs(first - second);
            return Math.Min(distance, HueBands - distance);
        }

        static Color LiftArtworkColor(ColorBand band)
        {
            double peak = Math.Max(band.Red, Math.Max(band.Green, band.Blue)) / band.Weight;
            double scale = Math.Max(1, .77 / peak) / band.Weight;
            double red = band.Red * scale, green = band.Green * scale, blue = band.Blue * scale;
            // Raise the darkest hues slightly while keeping the channel ratios of the cover.
            return Color.FromRgb(Channel(red), Channel(green), Channel(blue));
        }

        static Color Brighten(ColorBand band)
        {
            double brightest = Math.Max(band.Red, Math.Max(band.Green, band.Blue));
            double r = band.Red / brightest, g = band.Green / brightest, b = band.Blue / brightest;
            double luma = .2126 * r + .7152 * g + .0722 * b;
            double lift = Math.Max(.12, (.64 - luma) / (1 - luma));
            return Color.FromRgb(Channel(r + (1 - r) * lift), Channel(g + (1 - g) * lift), Channel(b + (1 - b) * lift));
        }

        static byte Channel(double value) { return (byte)Math.Round(255 * value); }

        static Color Mix(Color a, Color b, double amount)
        {
            double inverse = 1 - amount;
            return Color.FromRgb((byte)Math.Round(a.R * inverse + b.R * amount),
                (byte)Math.Round(a.G * inverse + b.G * amount), (byte)Math.Round(a.B * inverse + b.B * amount));
        }
    }
}
