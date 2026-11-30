using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ScanStudio;

#pragma warning disable WPF0001

internal static class OcrSmoke
{
    private static MainWindow window = null!;
    private static string output = "";
    private static T Control<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        File.AppendAllText(System.IO.Path.Combine(output, "ocr.log"), "PASS: " + message + "\n");
    }
    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("OCR UI did not settle: " + Control<TextBlock>("OcrStatusText").Text);
            await Task.Delay(30);
        }
    }
    private static void Click(string name) => Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    public static async Task Run(App app, string directory)
    {
        output = directory;
        var profile = System.IO.Path.Combine(output, "profile");
        new PrinterDevice("Offline OCR test", new Uri("http://127.0.0.1:1"), "offline").Save(profile);
        app.ThemeMode = ThemeMode.Dark;
        window = new MainWindow(profile);
        window.Show();
        await Until(() => Control<TextBlock>("ConnectionStatusText").Text == ScanStudio.Text.Get("Offline"));
        var pages = (ObservableCollection<ScanPage>)Control<ListBox>("PageList").ItemsSource;
        var first = CreatePage();
        first.Number = 1;
        window.Session.Document.Add(first);
        Control<ListBox>("PageList").SelectedIndex = 0;
        Check(Control<CheckBox>("OcrEnabled").IsChecked == true && Control<ComboBox>("OcrEngineBox").SelectedIndex == 0, "Windows OCR enabled by default, even with offline printer");
        await Until(() => first.Ocr is not null);
        Check(first.Ocr!.Words.Any(word => word.Text.Contains("12345")), "Actual Windows engine recognizes synthetic invoice number");
        var invoice = first.Ocr.Words.First(word => word.Text.Contains("12345")).Bounds;
        Check(invoice.X is > 200 and < 350 && invoice.Y is > 220 and < 290, "Windows word coordinates match known synthetic text position");
        Check(Control<Canvas>("OcrBoxes").Children.Count == first.Ocr.Words.Count, "Preview shows a box for each recognized word");
        window.UpdateLayout();
        var box = Control<Canvas>("OcrBoxes").Children.OfType<Rectangle>().First();
        Check(Control<Canvas>("OcrBoxes").InputHitTest(new Point(Canvas.GetLeft(box) + box.Width / 2, Canvas.GetTop(box) + box.Height / 2)) == box,
            "Word interiors are hit-testable for hover");
        var tooltip = (ToolTip)box.ToolTip;
        Check(((TextBlock)tooltip.Content).Text == first.Ocr.Words[0].Text && ToolTipService.GetInitialShowDelay(box) == 100,
            "Hover tooltip contains recognized text with short delay");
        // Anchor the test popup to its box; do not move the user's mouse from the other desktop.
        tooltip.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        tooltip.PlacementTarget = box;
        tooltip.IsOpen = true;
        await Task.Delay(150);
        Check(tooltip.IsOpen && tooltip.IsVisible, "Recognized-text tooltip opens on background desktop");
        Capture("windows-hover-dark.png", tooltip);
        tooltip.IsOpen = false;
        Capture("windows-dark.png");

        var watch = Stopwatch.StartNew();
        Control<ComboBox>("OcrEngineBox").SelectedIndex = 1;
        Check(first.Ocr is null && Control<Canvas>("OcrBoxes").Children.Count == 0, "Engine switch immediately removes stale Windows boxes");
        await Until(() => first.Ocr?.Backend == OcrBackend.Paddle);
        Check(first.Ocr!.Words.Any(word => word.Text.Contains("12345")), "Actual bundled Paddle engine recognizes invoice number");
        invoice = first.Ocr.Words.First(word => word.Text.Contains("12345")).Bounds;
        Check(invoice.X is > 200 and < 350 && invoice.Y is > 220 and < 290, "Paddle word coordinates map back to original image position");
        Check(!Control<ComboBox>("OcrLanguageBox").IsEnabled, "Paddle Latin uses multilingual model instead of Windows language selection");
        File.AppendAllText(System.IO.Path.Combine(output, "ocr.log"), $"Paddle first recognition including initialization: {watch.ElapsedMilliseconds} ms\n");
        app.ThemeMode = ThemeMode.Light;
        await Task.Delay(150);
        Capture("paddle-light.png");
        var result = first.Ocr;
        Click("RotateButton");
        Check(ReferenceEquals(result, first.Ocr) && ((RotateTransform)Control<Grid>("PreviewSurface").LayoutTransform).Angle == 90,
            "Rotation keeps recognition and rotates image and boxes together");
        Capture("paddle-rotated-light.png");
        Control<Slider>("BrightnessSlider").Value = 8;
        Check(first.Ocr is null, "Correction invalidates recognition immediately");
        await Until(() => first.Ocr?.Adjustments.Brightness == 8);
        Check(Control<Canvas>("OcrBoxes").Children.Count == first.Ocr!.Words.Count, "New recognition matches corrected image");

        var second = CreatePage();
        second.Number = 2;
        window.Session.Document.Add(second);
        Control<ListBox>("PageList").SelectedIndex = 1;
        Check(Control<ComboBox>("OcrEngineBox").SelectedIndex == 0, "Each new page defaults to Windows, independently of previous page");
        Control<ComboBox>("OcrLanguageBox").SelectedIndex = 1;
        await Until(() => second.Ocr?.Language == "en-US");
        Control<ComboBox>("OcrEngineBox").SelectedIndex = 1;
        await Task.Delay(400);
        Control<ComboBox>("OcrEngineBox").SelectedIndex = 0;
        Control<ListBox>("PageList").SelectedIndex = 0;
        await Task.Delay(500);
        Check(Control<ComboBox>("OcrEngineBox").SelectedIndex == 1 && Control<Canvas>("OcrBoxes").Children.Count == first.Ocr!.Words.Count,
            "Rapid engine/page changes cannot paint results on another page");
        Control<ListBox>("PageList").SelectedIndex = 1;
        await Until(() => second.Ocr?.Backend == OcrBackend.Windows);
        Control<CheckBox>("OcrEnabled").IsChecked = false;
        Check(Control<Canvas>("OcrBoxes").Children.Count == 0 && !Control<ComboBox>("OcrEngineBox").IsEnabled, "Disabling OCR hides boxes and disables engine control");
        await Save("image-only.pdf");
        Control<CheckBox>("OcrEnabled").IsChecked = true;
        await Save("searchable.pdf");
        Check(first.Ocr?.Backend == OcrBackend.Paddle && second.Ocr?.Backend == OcrBackend.Windows, "Multipage export preserves mixed engines");
        await CompareRenders("image-only.pdf", "searchable.pdf");
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await Task.Delay(150);
        Control<StackPanel>("OcrPanel").BringIntoView();
        await Task.Delay(150);
        Capture("windows-minimum-light.png");
        window.Close();
        Check(app.Windows.Count == 0, "OCR window closes without leftover dialogs");
    }

    private static async Task Save(string name)
    {
        var path = System.IO.Path.Combine(output, name);
        var dialog = Task.Run(() => Program.RespondToSaveDialog(path));
        Click("SaveButton");
        await dialog;
        await Until(() => Control<Button>("SaveButton").IsEnabled);
        Check(File.Exists(path), "Native PDF export: " + name);
    }

    private static async Task CompareRenders(string original, string searchable)
    {
        async Task<List<byte[]>> Render(string file)
        {
            var source = await Windows.Storage.StorageFile.GetFileFromPathAsync(System.IO.Path.Combine(output, file));
            var document = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(source);
            var rendered = new List<byte[]>();
            for (uint i = 0; i < document.PageCount; i++)
            {
                using var page = document.GetPage(i);
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream);
                using var read = stream.AsStreamForRead();
                var image = BitmapDecoder.Create(read, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                var stride = (image.PixelWidth * image.Format.BitsPerPixel + 7) / 8;
                var pixels = new byte[stride * image.PixelHeight];
                image.CopyPixels(pixels, stride, 0);
                rendered.Add(pixels);
            }
            return rendered;
        }
        var before = await Render(original);
        var after = await Render(searchable);
        Check(before.Count == 2 && after.Count == 2 && before.Zip(after).All(pair => pair.First.SequenceEqual(pair.Second)),
            "Windows PDF renderer: OCR adds no visible pixels to either page, including rotated/corrected page");
    }

    internal static ScanPage CreatePage()
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1200, 1600));
            void Line(string text, double y, int size, Brush color) => drawing.DrawText(new FormattedText(text,
                CultureInfo.GetCultureInfo("de-DE"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, color, 1), new Point(95, y));
            Line("Scan Studio OCR", 90, 58, Brushes.SteelBlue);
            Line("Invoice 12345", 230, 42, Brushes.Black);
            Line("Grüße aus Köln", 330, 38, Brushes.Black);
            Line("Total 42.50 EUR", 430, 38, Brushes.Black);
            Line("Synthetic document - no private data", 600, 27, Brushes.DimGray);
        }
        var bitmap = new RenderTargetBitmap(1200, 1600, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return ScanPage.FromJpeg(stream.ToArray(), 150, "RGB24");
    }

    private static void Capture(string name, ToolTip? tooltip = null)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        if (tooltip is not null)
        {
            // Tooltips are separate HWNDs. Composite both actual WPF renders at their real relative screen positions.
            tooltip.UpdateLayout();
            var popup = new RenderTargetBitmap((int)Math.Ceiling(tooltip.ActualWidth), (int)Math.Ceiling(tooltip.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            popup.Render(tooltip);
            var position = window.PointFromScreen(tooltip.PointToScreen(new Point()));
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawImage(bitmap, new Rect(0, 0, bitmap.Width, bitmap.Height));
                drawing.DrawImage(popup, new Rect(position, new Size(popup.Width, popup.Height)));
            }
            bitmap = new RenderTargetBitmap(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(System.IO.Path.Combine(output, name));
        encoder.Save(stream);
    }
}
