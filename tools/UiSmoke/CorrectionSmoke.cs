using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScanStudio;

#pragma warning disable WPF0001

internal static class CorrectionSmoke
{
    private static string output = "";
    private static MainWindow window = null!;
    private static T Control<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        File.AppendAllText(Path.Combine(output, "corrections.log"), "PASS: " + message + "\n");
    }
    private static void Click(string name)
    {
        Check(Control<Button>(name).IsEnabled, name + " enabled");
        Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Correction UI did not settle");
            await Task.Delay(25);
        }
    }
    private static async Task Set(int brightness, int contrast, int saturation)
    {
        var watch = Stopwatch.StartNew();
        var page = (ScanPage)Control<ListBox>("PageList").SelectedItem;
        Control<Slider>("BrightnessSlider").Value = brightness;
        Control<Slider>("ContrastSlider").Value = contrast;
        Control<Slider>("SaturationSlider").Value = saturation;
        var previous = page.DisplayPreview;
        await Until(() => !ReferenceEquals(page.DisplayPreview, previous) &&
            ReferenceEquals(Control<Image>("PreviewImage").Source, page.DisplayPreview));
        File.AppendAllText(Path.Combine(output, "corrections.log"), $"Preview ({brightness}, {contrast}, {saturation}) including debounce: {watch.ElapsedMilliseconds} ms\n");
    }

    public static async Task Run(App app, string directory)
    {
        output = directory;
        var profile = Path.Combine(output, "profile");
        new PrinterDevice("Offline-Entwicklung · kein Scannerzugriff", new Uri("http://127.0.0.1:1"), "offline").Save(profile);
        app.ThemeMode = ThemeMode.Dark;
        window = new MainWindow(profile);
        window.Show();
        await Until(() => Control<TextBlock>("ConnectionStatusText").Text == ScanStudio.Text.Get("Offline"));
        Check(!Control<Grid>("CorrectionsPanel").IsEnabled, "No corrections without a selected PDF page");
        Capture("corrections-empty-dark.png");
        var list = Control<ListBox>("PageList");
        var pages = (ObservableCollection<ScanPage>)list.ItemsSource;

        // Generate fixtures so a clean checkout needs no private scans or physical scanner.
        var grayscalePage = CreateSample(grayscale: true);
        grayscalePage.Number = 1;
        window.Session.Document.Add(grayscalePage);
        var colorFixture = CreateSample();
        colorFixture.Number = 2;
        window.Session.Document.Add(colorFixture);
        list.SelectedIndex = 1;
        var colorPage = (ScanPage)list.SelectedItem;
        var originalHash = SHA256.HashData(colorPage.Jpeg);
        var watch = Stopwatch.StartNew();
        await Set(12, 24, -45);
        File.AppendAllText(Path.Combine(output, "corrections.log"), $"Fixture preview including debounce: {watch.ElapsedMilliseconds} ms\n");
        Check(window.Title.Contains('•'), "Editing marks document unsaved");
        list.SelectedIndex = 0;
        Check(Control<Slider>("BrightnessSlider").Value == 0 && !Control<Slider>("SaturationSlider").IsEnabled,
            "Another page stays neutral; grayscale has no saturation control");
        await Set(-10, 35, 0);
        list.SelectedIndex = 1;
        Check(Control<Slider>("BrightnessSlider").Value == 12 && Control<Slider>("SaturationSlider").Value == -45,
            "Page switching restores independent correction values");
        // Burst updates followed immediately by a different page must never display a stale result.
        var beforeBurst = colorPage.DisplayPreview;
        for (var i = -40; i <= 40; i++) Control<Slider>("BrightnessSlider").Value = i;
        list.SelectedIndex = 0;
        await Until(() => !ReferenceEquals(beforeBurst, colorPage.DisplayPreview));
        Check(colorPage.Adjustments.Brightness == 40, "Deselected page thumbnail still receives the latest correction");
        Check(ReferenceEquals(Control<Image>("PreviewImage").Source, pages[0].DisplayPreview), "Rapid slider changes cannot overwrite another page preview");
        list.SelectedIndex = 1;
        Click("ResetCorrectionsButton");
        Check(colorPage.Adjustments == default && ReferenceEquals(colorPage.GetExportImage(), colorPage.Jpeg), "Reset restores exact original JPEG, not a re-encoded image");
        Check(originalHash.SequenceEqual(SHA256.HashData(colorPage.Jpeg)), "Fixture original stays unchanged");
        await Set(12, 24, -45);
        Click("RotateButton");
        Click("MoveUpButton");
        Check(ReferenceEquals(pages[0], colorPage) && colorPage.Rotation == 90 && colorPage.Adjustments.Brightness == 12,
            "Rotation and reordering retain corrections on the right page");
        await Save("synthetic-multipage-corrected.pdf");
        Check(!window.Title.Contains('•'), "Saving corrected pages clears unsaved marker");
        window.Session.NewDocument(true);

        var sample = CreateSample();
        sample.Number = 1;
        window.Session.Document.Add(sample);
        list.SelectedIndex = 0;
        await Task.Delay(200);
        PdfExporter.Save([sample], Path.Combine(output, "synthetic-original.pdf"));
        Capture("corrections-original-dark.png");
        await Set(-8, 25, -100);
        Capture("corrections-edited-dark.png");
        app.ThemeMode = ThemeMode.Light;
        await Task.Delay(200);
        Capture("corrections-edited-light.png");
        await Save("synthetic-edited.pdf");
        var graySample = CreateSample(grayscale: true);
        graySample.Number = 2;
        window.Session.Document.Add(graySample);
        list.SelectedIndex = 1;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await Task.Delay(200);
        Check(Control<Slider>("BrightnessSlider").IsEnabled && !Control<Slider>("SaturationSlider").IsEnabled, "Offline grayscale page allows brightness and contrast only");
        Capture("corrections-grayscale-minimum-light.png");
        while (pages.Count > 0) { list.SelectedIndex = 0; Click("DeleteButton"); }
        window.Session.NewDocument(true);
        window.Close();
        Check(app.Windows.Count == 0, "Correction window closes without outstanding work or dialogs");
    }

    private static async Task Save(string name)
    {
        var path = Path.Combine(output, name);
        var dialog = Task.Run(() => Program.RespondToSaveDialog(path));
        Click("SaveButton");
        await dialog;
        await Until(() => Control<Button>("SaveButton").IsEnabled);
        Check(File.Exists(path) && new FileInfo(path).Length > 1000, "Native save dialog exports " + name);
    }

    private static ScanPage CreateSample(bool grayscale = false)
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 794, 1123));
            void Text(string text, double x, double y, double size, Brush brush) => drawing.DrawText(
                new FormattedText(text, CultureInfo.GetCultureInfo("de-DE"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, 1), new Point(x, y));
            Text("Scan Studio", 55, 50, 42, Brushes.Black);
            Text("Offline-Testvorlage · keine privaten Dokumente", 55, 112, 19, Brushes.DimGray);
            var colors = new[] { Color.FromRgb(220, 55, 65), Color.FromRgb(30, 155, 105), Color.FromRgb(45, 100, 215), Color.FromRgb(240, 180, 40) };
            for (var i = 0; i < colors.Length; i++) drawing.DrawRectangle(new SolidColorBrush(colors[i]), null, new Rect(55 + i * 174, 200, 160, 145));
            Text("Helligkeit, Kontrast und Farbstärke", 55, 395, 28, Brushes.Black);
            Text("Original erhalten. Jede Seite einzeln bearbeiten.", 55, 450, 21, Brushes.DimGray);
            for (var i = 0; i < 8; i++)
            {
                var gray = (byte)(i * 32);
                drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(gray, gray, gray)), null, new Rect(55 + i * 87, 530, 80, 100));
            }
            for (var i = 0; i < 6; i++) Text("Abc 123 · Scharfer Text in voller Scanauflösung", 55, 700 + i * 40, 14 + i * 2, Brushes.Black);
        }
        var bitmap = new RenderTargetBitmap(2480, 3508, 300, 300, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(grayscale ? new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0) : bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return ScanPage.FromJpeg(stream.ToArray(), 300, grayscale ? "Grayscale8" : "RGB24");
    }

    private static void Capture(string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name));
        encoder.Save(file);
    }
}
