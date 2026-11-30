using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ScanStudio;

public partial class MainWindow
{
    private readonly DispatcherTimer ocrTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private CancellationTokenSource? ocrCancellation;
    private (ScanPage Page, OcrBackend Backend, string Language, ImageAdjustments Adjustments)? activeOcr;
    private bool syncingOcr = true;

    private void SyncOcrControls()
    {
        syncingOcr = true;
        var page = PageList.SelectedItem as ScanPage;
        OcrEngineBox.SelectedIndex = page?.OcrBackend == OcrBackend.Paddle ? 1 : 0;
        OcrLanguageBox.SelectedIndex = (page?.OcrLanguage ?? (System.Globalization.CultureInfo.CurrentUICulture.Name == "de" ? "de-DE" : "en-US")) == "de-DE" ? 0 : 1;
        syncingOcr = false;
    }

    private void OcrOptions_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (syncingOcr || session.Busy || PageList.SelectedItem is not ScanPage page) return;
        var backend = OcrEngineBox.SelectedIndex == 1 ? OcrBackend.Paddle : OcrBackend.Windows;
        var language = OcrLanguageBox.SelectedIndex == 0 ? "de-DE" : "en-US";
        page.OcrBackend = backend;
        page.OcrLanguage = language;
        UpdateControls();
        ScheduleOcr();
    }

    private void OcrEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (syncingOcr) return;
        session.Document.OcrEnabled = OcrEnabled.IsChecked == true;
        UpdateControls();
        ScheduleOcr();
    }

    private void CancelOcrPreview()
    {
        ocrTimer.Stop();
        ocrCancellation?.Cancel();
        ocrCancellation = null;
        activeOcr = null;
    }

    private void ScheduleOcr()
    {
        DrawOcrBoxes();
        PdfHintText.Text = Text.Get(OcrEnabled.IsChecked == true ? "PdfOcrHint" : "PdfOrderHint");
        var page = showingPreview ? null : PageList.SelectedItem as ScanPage;
        if (closing || session.Busy || OcrEnabled.IsChecked != true || page is null)
        {
            CancelOcrPreview();
            OcrStatusText.Text = Text.Get(OcrEnabled.IsChecked == true ? "OcrSelectPage" : "OcrOff");
            return;
        }
        if (page.Ocr is { } result)
        {
            CancelOcrPreview();
            OcrStatusText.Text = Text.Get("OcrWordCount", result.Words.Count);
            return;
        }
        if (activeOcr == (page, page.OcrBackend, page.OcrLanguage, page.Adjustments)) return;
        CancelOcrPreview();
        OcrStatusText.Text = Text.Get("OcrRecognizing");
        ocrTimer.Start();
    }

    private async void RecognizePreview(object? sender, EventArgs e)
    {
        ocrTimer.Stop();
        if (closing || session.Busy || showingPreview || OcrEnabled.IsChecked != true || PageList.SelectedItem is not ScanPage page) return;
        using var cancellation = new CancellationTokenSource();
        ocrCancellation = cancellation;
        activeOcr = (page, page.OcrBackend, page.OcrLanguage, page.Adjustments);
        try
        {
            var result = await session.RecognizePreviewAsync(page, cancellation.Token);
            if (cancellation.IsCancellationRequested || closing || !page.SetOcr(result)) return;
            if (ReferenceEquals(PageList.SelectedItem, page) && !showingPreview)
            {
                DrawOcrBoxes();
                OcrStatusText.Text = Text.Get("OcrWordCount", result.Words.Count);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested && !closing) OcrStatusText.Text = Text.Get("OcrFailed", error.Message);
        }
        finally
        {
            if (ReferenceEquals(ocrCancellation, cancellation)) { ocrCancellation = null; activeOcr = null; }
        }
    }

    private void DrawOcrBoxes()
    {
        OcrBoxes.Children.Clear();
        if (OcrEnabled.IsChecked != true || showingPreview || PageList.SelectedItem is not ScanPage { Ocr: { } result } page) return;
        foreach (var word in result.Words)
        {
            var box = new Rectangle
            {
                Width = word.Bounds.Width, Height = word.Bounds.Height,
                Stroke = Brushes.DodgerBlue, StrokeThickness = Math.Max(1, page.PixelWidth / 450.0),
                Fill = new SolidColorBrush(Color.FromArgb(12, 30, 144, 255)),
                ToolTip = new ToolTip { Content = new TextBlock { Text = word.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 } }
            };
            ToolTipService.SetInitialShowDelay(box, 100);
            ToolTipService.SetShowDuration(box, 30000);
            System.Windows.Automation.AutomationProperties.SetName(box, word.Text);
            Canvas.SetLeft(box, word.Bounds.X);
            Canvas.SetTop(box, word.Bounds.Y);
            OcrBoxes.Children.Add(box);
        }
    }
}
