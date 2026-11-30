using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScanStudio;

#pragma warning disable WPF0001

internal static class LocalizationSmoke
{
    private static string output = "";
    private static T Control<T>(Window window, string name) where T : FrameworkElement => (T)window.FindName(name);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        File.AppendAllText(Path.Combine(output, "localization.log"), "PASS: " + message + "\n");
    }
    private static void Click(Window window, string name) => Control<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(18);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Localized UI did not settle");
            await Task.Delay(30);
        }
    }

    public static async Task Run(App app, string directory, string windowsLanguage)
    {
        output = directory;
        var german = windowsLanguage.StartsWith("de-", StringComparison.Ordinal);
        Check(CultureInfo.CurrentUICulture.Name == (german ? "de" : "en"), $"App startup selects {(german ? "German" : "English")} for {windowsLanguage}");
        var profile = Path.Combine(output, "profile");
        new PrinterDevice("HP DeskJet 2700", new Uri("http://127.0.0.1:1"), "offline").Save(profile);
        app.ThemeMode = ThemeMode.Dark;
        var window = new MainWindow(profile);
        window.Show();
        var offline = german ? "Offline / nicht erreichbar" : "Offline / unreachable";
        await Until(() => Control<TextBlock>(window, "ConnectionStatusText").Text == offline);
        Check((string)Control<Button>(window, "ScanButton").Content == (german ? "+ Seite scannen" : "+ Scan page"), "Static XAML controls use the selected language");
        Check((string)Control<TabItem>(window, "DiagnosticsTab").Header == (german ? "Diagnose" : "Diagnostics"), "Diagnostics tab translated");
        Check(AutomationProperties.GetName(Control<Slider>(window, "BrightnessSlider")) == (german ? "Helligkeit" : "Brightness"), "Accessibility names translated");
        var list = Control<ListBox>(window, "PageList");
        var pages = (ObservableCollection<ScanPage>)list.ItemsSource;
        var page = CreatePage();
        page.Number = 1;
        window.Session.Document.Add(page);
        list.SelectedIndex = 0;
        Check(page.ColorMode == "RGB24" && page.ColorModeLabel == (german ? "Farbe" : "Color"), "Scanner color identity stays language-independent");
        Check(Control<Slider>(window, "SaturationSlider").IsEnabled, "Color correction stays enabled in either language");
        Control<Slider>(window, "BrightnessSlider").Value = 12;
        await Until(() => !ReferenceEquals(page.DisplayPreview, page.Preview));
        Check(Control<TextBlock>(window, "BrightnessLabel").Text == (german ? "Helligkeit · +12" : "Brightness · +12"), "Dynamic correction labels translated");
        Check(page.Detail.Contains(german ? "korrigiert" : "corrected"), "Dynamic thumbnail labels translated");
        Capture(window, "scan-dark.png");
        app.ThemeMode = ThemeMode.Light;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await Task.Delay(200);
        Capture(window, "scan-minimum-light.png");
        window.Width = 1160;
        window.Height = 800;
        Control<TabItem>(window, "DiagnosticsTab").IsSelected = true;
        await Task.Delay(150);
        Capture(window, "diagnostics-light.png");
        Control<TabItem>(window, "ScanTab").IsSelected = true;

        var pdf = Path.Combine(output, "localized-export.pdf");
        var save = Task.Run(() => Program.RespondToSaveDialog(pdf));
        Click(window, "SaveButton");
        await save;
        await Until(() => Control<Button>(window, "SaveButton").IsEnabled);
        Check(File.Exists(pdf) && !window.Title.Contains('•'), "Localized native save dialog exports successfully");
        Check(Control<TextBlock>(window, "StatusText").Text.StartsWith(german ? "1 Seite(n) gespeichert:" : "1 page(s) saved:"), "Save completion message translated");

        using var http = new HttpClient();
        var picker = new DevicePickerWindow(http, false, null) { Owner = window };
        picker.Show();
        await Until(() => Control<Button>(picker, "SearchButton").IsEnabled);
        Check(picker.Title == (german ? "Gerät suchen / wechseln" : "Find / change device"), "Device picker title translated");
        Control<Expander>(picker, "ManualExpander").IsExpanded = true;
        Control<TextBox>(picker, "ManualAddressBox").Text = "ftp://printer.local";
        Click(picker, "ManualButton");
        Check(Control<TextBlock>(picker, "SearchStatusText").Text.StartsWith(german ? "Bitte nur die Druckeradresse" : "Please enter only the printer address"), "Device validation errors translated");
        // Allow the Fluent expander's opening animation to finish before capturing it.
        await Task.Delay(1200);
        Capture(picker, "picker-validation-light.png");
        picker.Close();
        Click(window, "DeleteButton");
        window.Session.NewDocument(true);
        window.Close();
        Check(app.Windows.Count == 0, "Localization check leaves no windows open");
    }

    private static ScanPage CreatePage()
    {
        // Language-neutral synthetic document; no private scans in screenshots.
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 600, 850));
            drawing.DrawRectangle(Brushes.DimGray, null, new Rect(50, 55, 240, 28));
            var colors = new[] { Brushes.IndianRed, Brushes.SeaGreen, Brushes.CornflowerBlue, Brushes.Goldenrod };
            for (var i = 0; i < colors.Length; i++) drawing.DrawRectangle(colors[i], null, new Rect(50 + i * 130, 125, 115, 115));
            for (var i = 0; i < 12; i++) drawing.DrawRectangle(Brushes.Gray, null, new Rect(50, 300 + i * 35, i % 3 == 0 ? 340 : 480, 6));
        }
        var bitmap = new RenderTargetBitmap(600, 850, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return ScanPage.FromJpeg(stream.ToArray(), 150, "RGB24");
    }

    private static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var image = File.Create(Path.Combine(output, name));
        encoder.Save(image);
    }
}
