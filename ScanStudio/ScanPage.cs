using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace ScanStudio;

public sealed class ScanPage : INotifyPropertyChanged
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public required byte[] Jpeg { get; init; }
    public required BitmapSource Preview { get; init; }
    public required int PixelWidth { get; init; }
    public required int PixelHeight { get; init; }
    public required int Dpi { get; init; }
    public required string ColorMode { get; init; }
    private int number;
    private int rotation;
    private ImageAdjustments adjustments;
    private BitmapSource? correctedPreview;
    private ImageAdjustments? previewAdjustments;
    private OcrBackend ocrBackend;
    private string ocrLanguage = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de-DE" : "en-US";
    public OcrBackend OcrBackend
    {
        get => ocrBackend;
        set { if (ocrBackend == value) return; ocrBackend = value; Ocr = null; Changed(); }
    }
    public string OcrLanguage
    {
        get => ocrLanguage;
        set { if (ocrLanguage == value) return; ocrLanguage = value; Ocr = null; Changed(); }
    }
    public PageOcr? Ocr { get; private set; }
    public bool SetOcr(PageOcr result)
    {
        if (result.Backend != OcrBackend || result.Language != OcrLanguage || result.Adjustments != Adjustments) return false;
        Ocr = result;
        Changed(nameof(Ocr));
        return true;
    }
    public ImageAdjustments Adjustments
    {
        get => adjustments;
        set
        {
            if (adjustments == value) return;
            adjustments = value;
            Ocr = null;
            Changed(); Changed(nameof(DisplayPreview)); Changed(nameof(Detail));
        }
    }
    public BitmapSource DisplayPreview => Adjustments == default ? Preview : correctedPreview ?? Preview;
    public bool NeedsPreviewRefresh => Adjustments != default && previewAdjustments != Adjustments;
    public int Number { get => number; set { number = value; Changed(); Changed(nameof(Label)); } }
    public int Rotation { get => rotation; set { rotation = value; Changed(); Changed(nameof(Detail)); } }
    public string ColorModeLabel => Text.Get(ColorMode == "RGB24" ? "Color" : "Grayscale");
    public string Label => Text.Get("PageLabel", Number);
    public string Detail => $"{Dpi} DPI · {ColorModeLabel}" + (Rotation == 0 ? "" : $" · {Rotation}°") + (Adjustments == default ? "" : " · " + Text.Get("Corrected"));
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public async Task RefreshPreviewAsync()
    {
        var settings = Adjustments;
        var image = await Task.Run(() => settings.Apply(Preview));
        if (Adjustments != settings) return;
        correctedPreview = image;
        previewAdjustments = settings;
        Changed(nameof(DisplayPreview));
    }

    public byte[] GetExportImage(ImageAdjustments? adjustments = null, int? jpegQuality = null)
    {
        var settings = adjustments ?? Adjustments;
        if (settings == default) return Jpeg;
        using var original = new MemoryStream(Jpeg, writable: false);
        var decoder = BitmapDecoder.Create(original, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapEncoder encoder = jpegQuality is { } quality
            ? new JpegBitmapEncoder { QualityLevel = quality }
            : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(settings.Apply(decoder.Frames[0])));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    public static ScanPage FromJpeg(byte[] jpeg, int dpi, string colorMode)
    {
        using var stream = new MemoryStream(jpeg, writable: false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var width = decoder.Frames[0].PixelWidth;
        var height = decoder.Frames[0].PixelHeight;
        stream.Position = 0;
        var preview = new BitmapImage();
        preview.BeginInit();
        preview.CacheOption = BitmapCacheOption.OnLoad;
        preview.StreamSource = stream;
        if (width > 1400) preview.DecodePixelWidth = 1400;
        preview.EndInit();
        preview.Freeze();
        // Earlier local fixtures used German display labels. Keep their import language-independent.
        var mode = colorMode switch { "Farbe" => "RGB24", "Graustufen" => "Grayscale8", _ => colorMode };
        return new ScanPage { Jpeg = jpeg, Preview = preview, PixelWidth = width, PixelHeight = height, Dpi = dpi, ColorMode = mode };
    }
}
