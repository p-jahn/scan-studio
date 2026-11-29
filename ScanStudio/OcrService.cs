using System.IO;
using System.Windows;
using RapidOcrNet;
using SkiaSharp;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ScanStudio;

public enum OcrBackend { Windows, Paddle }
public sealed record RecognizedWord(string Text, Rect Bounds);
public sealed record PageOcr(OcrBackend Backend, string Language, ImageAdjustments Adjustments, IReadOnlyList<RecognizedWord> Words);

// Both engines are local. Serialize inference so rapid page/engine changes cannot multiply memory use.
public sealed class OcrService : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private RapidOcr? paddle;

    public async Task<PageOcr> RecognizeAsync(ScanPage page, CancellationToken token)
    {
        var backend = page.OcrBackend;
        var language = page.OcrLanguage;
        var adjustments = page.Adjustments;
        await gate.WaitAsync(token);
        try
        {
            return await Task.Run(async () =>
            {
                token.ThrowIfCancellationRequested();
                var bytes = page.GetExportImage(adjustments);
                var words = backend == OcrBackend.Windows
                    ? await WindowsAsync(bytes, language, token)
                    : await PaddleAsync(bytes, token);
                token.ThrowIfCancellationRequested();
                return new PageOcr(backend, language, adjustments, words);
            }, token);
        }
        finally { gate.Release(); }
    }

    private static async Task<IReadOnlyList<RecognizedWord>> WindowsAsync(byte[] bytes, string language, CancellationToken token)
    {
        var engine = OcrEngine.TryCreateFromLanguage(new Language(language))
            ?? throw new InvalidOperationException(Text.Get("OcrLanguageMissing", language));
        using var stream = new MemoryStream(bytes, writable: false).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token);
        var scale = Math.Min(1.0, OcrEngine.MaxImageDimension / (double)Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1, (uint)(decoder.PixelHeight * scale))
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(token);
        var result = await engine.RecognizeAsync(bitmap).AsTask(token);
        var sx = decoder.PixelWidth / (double)bitmap.PixelWidth;
        var sy = decoder.PixelHeight / (double)bitmap.PixelHeight;
        return result.Lines.SelectMany(line => line.Words).Select(word => new RecognizedWord(word.Text,
            new Rect(word.BoundingRect.X * sx, word.BoundingRect.Y * sy, word.BoundingRect.Width * sx, word.BoundingRect.Height * sy))).ToArray();
    }

    private async Task<IReadOnlyList<RecognizedWord>> PaddleAsync(byte[] bytes, CancellationToken token)
    {
        if (paddle is null)
        {
            var engine = new RapidOcr();
            try
            {
                var models = Path.Combine(AppContext.BaseDirectory, "models", "v5");
                engine.InitModels(Path.Combine(models, "ch_PP-OCRv5_mobile_det.onnx"),
                    Path.Combine(models, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
                    Path.Combine(models, "latin_PP-OCRv5_rec_mobile_infer.onnx"), Path.Combine(models, "ppocrv5_latin_dict.txt"));
                paddle = engine;
            }
            catch { engine.Dispose(); throw; }
        }
        using var image = SKBitmap.Decode(bytes);
        var result = await paddle.DetectAsync(image, RapidOcrOptions.Default with { ImgResize = 2048, ReturnWordBox = true }, cancellationToken: token);
        return result.TextBlocks.SelectMany(block => block.WordResults ?? []).Select(word =>
        {
            var left = Math.Clamp(word.BoxPoints.Min(p => p.X), 0, image.Width);
            var top = Math.Clamp(word.BoxPoints.Min(p => p.Y), 0, image.Height);
            var right = Math.Clamp(word.BoxPoints.Max(p => p.X), left, image.Width);
            var bottom = Math.Clamp(word.BoxPoints.Max(p => p.Y), top, image.Height);
            return new RecognizedWord(word.Text, new Rect(left, top, right - left, bottom - top));
        }).Where(word => word.Bounds.Width > 0 && word.Bounds.Height > 0).ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try { paddle?.Dispose(); paddle = null; }
        finally { gate.Release(); }
    }
}
