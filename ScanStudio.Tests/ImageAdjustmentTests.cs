using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace ScanStudio.Tests;

public class ImageAdjustmentTests
{
    [Theory]
    [InlineData(20, 0, 0, 91, 151, 255)]
    [InlineData(-20, 0, 0, 0, 49, 159)]
    [InlineData(0, 100, 0, 0, 73, 255)]
    [InlineData(0, -100, 0, 128, 128, 128)]
    [InlineData(0, 0, -100, 95, 95, 95)]
    [InlineData(0, 0, 100, 0, 105, 255)]
    [InlineData(10, 50, -50, 63, 108, 191)]
    public void CorrectionsUseLuminanceContrastMidpointAndFinalClamping(int brightness, int contrast, int saturation, byte r, byte g, byte b)
    {
        var source = BitmapSource.Create(2, 1, 300, 300, PixelFormats.Rgb24, null, new byte[] { 40, 100, 210, 80, 80, 80 }, 6);
        source.Freeze();
        var result = new ImageAdjustments(brightness, contrast, saturation).Apply(source);
        var pixels = new byte[6];
        result.CopyPixels(pixels, 6, 0);
        Assert.Equal(new byte[] { r, g, b }, pixels[..3]);
        Assert.Equal(pixels[3], pixels[4]);
        Assert.Equal(pixels[4], pixels[5]);
        Assert.Equal(300, result.DpiX);
        source.CopyPixels(pixels, 6, 0);
        Assert.Equal(new byte[] { 40, 100, 210, 80, 80, 80 }, pixels);
    }

    [Fact]
    public async Task EditingKeepsOriginalAndFullResolutionAndResetRestoresOriginalBytes()
    {
        var pixels = Enumerable.Repeat(new byte[] { 40, 100, 210 }, 1501 * 9).SelectMany(x => x).ToArray();
        var source = BitmapSource.Create(1501, 9, 300, 300, PixelFormats.Rgb24, null, pixels, 1501 * 3);
        source.Freeze();
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var input = new MemoryStream();
        encoder.Save(input);
        var original = input.ToArray();
        var page = ScanPage.FromJpeg(original, 300, "Farbe");
        Assert.Same(original, page.GetExportImage());
        Assert.Equal(1400, page.Preview.PixelWidth);
        var originalPixels = DecodeRgb(original);
        page.Adjustments = new(20);
        await page.RefreshPreviewAsync();
        page.Adjustments = new(-20);
        // Export must use current settings, even while the cached preview shows the old ones.
        var corrected = page.GetExportImage();
        using var stream = new MemoryStream(corrected);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(1501, frame.PixelWidth);
        Assert.Equal(9, frame.PixelHeight);
        var output = DecodeRgb(corrected);
        for (var i = 0; i < output.Length; i++) Assert.Equal(Math.Max(0, originalPixels[i] - 51), output[i]);
        Assert.Equal(original, page.Jpeg);
        page.Adjustments = default;
        Assert.Same(original, page.GetExportImage());
        Assert.Same(page.Preview, page.DisplayPreview);
    }

    private static byte[] DecodeRgb(byte[] encoded)
    {
        using var stream = new MemoryStream(encoded);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var rgb = new FormatConvertedBitmap(frame, PixelFormats.Rgb24, null, 0);
        var pixels = new byte[rgb.PixelWidth * rgb.PixelHeight * 3];
        rgb.CopyPixels(pixels, rgb.PixelWidth * 3, 0);
        return pixels;
    }
}
