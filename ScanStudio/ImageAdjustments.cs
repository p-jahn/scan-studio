using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScanStudio;

public readonly record struct ImageAdjustments(int Brightness = 0, int Contrast = 0, int Saturation = 0)
{
    public BitmapSource Apply(BitmapSource source)
    {
        if (this == default) return source;
        var rgb = new FormatConvertedBitmap(source, PixelFormats.Rgb24, null, 0);
        var stride = rgb.PixelWidth * 3;
        var pixels = new byte[stride * rgb.PixelHeight];
        rgb.CopyPixels(pixels, stride, 0);
        var saturation = 1 + Saturation / 100.0;
        var contrast = 1 + Contrast / 100.0;
        var brightness = Brightness * 255 / 100.0;
        for (var i = 0; i < pixels.Length; i += 3)
        {
            var red = pixels[i];
            var green = pixels[i + 1];
            var blue = pixels[i + 2];
            var luminance = .2126 * red + .7152 * green + .0722 * blue;
            pixels[i] = Adjust(red, luminance);
            pixels[i + 1] = Adjust(green, luminance);
            pixels[i + 2] = Adjust(blue, luminance);
        }
        var result = BitmapSource.Create(rgb.PixelWidth, rgb.PixelHeight, source.DpiX, source.DpiY,
            PixelFormats.Rgb24, null, pixels, stride);
        result.Freeze();
        return result;

        byte Adjust(double value, double luminance) => (byte)Math.Clamp(
            Math.Round(((luminance + (value - luminance) * saturation) - 127.5) * contrast + 127.5 + brightness,
                MidpointRounding.AwayFromZero), 0, 255);
    }
}
