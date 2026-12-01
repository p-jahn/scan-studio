using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ScanStudio;

public partial class MainWindow : Window
{
    private readonly ScanSession session;
    private readonly bool ownsSession;
    private readonly string? windowSettingsPath;
    private bool maximized;
    private sealed record WindowSize(double Width, double Height, bool Maximized);
    private ObservableCollection<ScanPage> pages => session.Document.Pages;
    private readonly DispatcherTimer connectionTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer correctionTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private bool syncingCorrections = true;
    private bool renderingCorrection;
    private readonly HashSet<ScanPage> pendingCorrections = [];
    private bool choosingDevice;
    private bool closing;
    private bool showingPreview;
    private ScannerCapabilities? displayedCapabilities;
    private int displayedCount;
    public bool HideOnClose { get; set; }
    public bool AllowExit { get; set; }
    public ScanSession Session => session;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScanStudio")) { }
    public MainWindow(string settingsDirectory) : this(new ScanSession(settingsDirectory), true, settingsDirectory) { }
    public MainWindow(ScanSession session, bool ownsSession = false, string? settingsDirectory = null)
    {
        this.session = session;
        this.ownsSession = ownsSession;
        windowSettingsPath = settingsDirectory is null ? null : Path.Combine(settingsDirectory, "window.json");
        InitializeComponent();
        RestoreWindowSize();
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized) maximized = WindowState == WindowState.Maximized; };
        PageList.ItemsSource = pages;
        RemovedPageList.ItemsSource = session.Document.RemovedPages;
        connectionTimer.Tick += async (_, _) => await session.CheckConnectionAsync();
        correctionTimer.Tick += RenderCorrection;
        ocrTimer.Tick += RecognizePreview;
        session.Changed += SessionChanged;
        syncingCorrections = false;
        syncingOcr = false;
        if (Application.Current is App app) app.McpChanged += McpChanged;
        RenderMcp();
        RenderSession();
    }

    private void RestoreWindowSize()
    {
        if (windowSettingsPath is null) return;
        try
        {
            var size = JsonSerializer.Deserialize<WindowSize>(File.ReadAllText(windowSettingsPath));
            if (size is null || !double.IsFinite(size.Width) || !double.IsFinite(size.Height) || size.Width <= 0 || size.Height <= 0) return;
            var workArea = SystemParameters.WorkArea;
            Width = Math.Clamp(size.Width, MinWidth, Math.Max(MinWidth, workArea.Width));
            Height = Math.Clamp(size.Height, MinHeight, Math.Max(MinHeight, workArea.Height));
            maximized = size.Maximized;
            if (maximized) WindowState = WindowState.Maximized;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private void SaveWindowSize()
    {
        // An unshown --background window must not replace the user's last visible size.
        if (windowSettingsPath is null || !IsLoaded) return;
        var size = WindowState == WindowState.Normal ? new Size(ActualWidth, ActualHeight) : RestoreBounds.Size;
        var temporary = windowSettingsPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(windowSettingsPath)!);
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(new WindowSize(size.Width, size.Height, maximized)));
                File.Move(temporary, windowSettingsPath, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (ownsSession) connectionTimer.Start();
        if (session.Device is null) await ChooseDeviceAsync(firstStart: true);
        else if (ownsSession) await session.CheckConnectionAsync();
    }

    private void SessionChanged(object? sender, EventArgs e) => RenderSession();

    private void RenderSession()
    {
        if (closing) return;
        var device = session.Device;
        var caps = session.Capabilities;
        DeviceText.Text = device?.DisplayName ?? Text.Get("NoDevice");
        DeviceAddressText.Text = device?.Address.AbsoluteUri ?? Text.Get("NoDevice");
        ConnectionStatusText.Text = Text.Get(caps is null ? device is null ? "NotConnected" : "Offline" : "Connected");
        ConnectionDetailsText.Text = caps is not null ? Text.Get("DeviceReachable") : device is null ? Text.Get("NoDevice") : Text.Get("OfflineDetails", session.ConnectionError);
        if (caps is not null && (displayedCapabilities is null || caps.Model != displayedCapabilities.Model ||
            !caps.Resolutions.SequenceEqual(displayedCapabilities.Resolutions) || !caps.ColorModes.SequenceEqual(displayedCapabilities.ColorModes)))
        {
            var dpi = DpiBox.SelectedItem;
            var color = ColorBox.SelectedValue;
            DpiBox.ItemsSource = caps.Resolutions;
            DpiBox.SelectedItem = dpi is int resolution && caps.Resolutions.Contains(resolution) ? resolution : caps.Resolutions.Contains(300) ? 300 : caps.Resolutions[0];
            ColorBox.ItemsSource = caps.ColorModes.Select(x => new { Value = x, Label = Text.Get(x == "RGB24" ? "Color" : "Grayscale") }).ToArray();
            ColorBox.SelectedValue = color is string mode && caps.ColorModes.Contains(mode) ? mode : caps.ColorModes.Contains("RGB24") ? "RGB24" : caps.ColorModes[0];
            CapabilitiesText.Text = Text.Get("CapabilitySummary", string.Join(", ", caps.Resolutions), string.Join(", ", caps.ColorModes.Select(x => Text.Get(x == "RGB24" ? "Color" : "Grayscale"))));
            PreviewHint.Text = Text.Get("PreviewHint", 75);
        }
        displayedCapabilities = caps;
        var status = session.Status;
        PrinterStatusText.Text = status?.Printer == "ready" ? Text.Get("Ready") : status?.Printer ?? Text.Get("OfflineNoData");
        ScannerStatusText.Text = status?.Scanner switch { "Idle" => Text.Get("Idle"), "Processing" => Text.Get("Busy"), null => Text.Get("OfflineNoData"), _ => status.Scanner };
        InkText.Text = status?.Ink ?? Text.Get("OfflineNoData");
        CalibrationText.Text = status?.Calibration switch { "CalibrationRequired" => Text.Get("CalibrationRequired"), "CalibrationNotRequired" => Text.Get("CalibrationNotRequired"), null => Text.Get("OfflineNoData"), _ => status.Calibration };
        StatusText.Text = session.Message;
        if (session.LatestJob is { Kind: "scan", State: "working", ProgressPercent: { } percent })
            StatusText.Text += " · " + Text.Get("ScanEstimatedProgress", percent);
        else if (session.LatestJob is { Kind: "scan", State: "completed" })
            StatusText.Text += " · 100 %";
        if (session.Busy) CancelOcrPreview();
        syncingOcr = true;
        OcrEnabled.IsChecked = session.Document.OcrEnabled;
        syncingOcr = false;
        if (pages.Count > displayedCount) { showingPreview = false; PageList.SelectedIndex = pages.Count - 1; }
        else if (!showingPreview && PageList.SelectedIndex < 0 && pages.Count > 0) PageList.SelectedIndex = 0;
        displayedCount = pages.Count;
        RemovedPagesExpander.Header = Text.Get("RemovedPagesCount", session.Document.RemovedPages.Count);
        foreach (var page in pages.Where(p => p.NeedsPreviewRefresh)) pendingCorrections.Add(page);
        ShowImage();
        UpdateControls();
    }

    private async void ChooseDevice_Click(object sender, RoutedEventArgs e) => await ChooseDeviceAsync(false);
    private async Task ChooseDeviceAsync(bool firstStart)
    {
        if (session.Busy || choosingDevice || closing) return;
        choosingDevice = true;
        UpdateControls();
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            var picker = new DevicePickerWindow(http, firstStart, session.Device) { Owner = this };
            if (picker.ShowDialog() == true && picker.SelectedDevice is { } selected) await session.SelectDeviceAsync(selected);
        }
        catch (Exception error) { StatusText.Text = Text.Get("OperationFailed", error.Message); }
        finally { choosingDevice = false; UpdateControls(); }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e) => await AcquireAsync(true);
    private async void Scan_Click(object sender, RoutedEventArgs e) => await AcquireAsync(false);
    private async Task AcquireAsync(bool preview)
    {
        if (session.Capabilities is null || session.Busy) return;
        var job = session.Scan(new(preview ? 75 : (int)DpiBox.SelectedItem,
            (string)ColorBox.SelectedValue, AreaBox.SelectedIndex == 0, preview));
        await job.Completion;
        if (job.State == "completed" && preview) { PageList.SelectedIndex = -1; showingPreview = true; ShowImage(); }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        try { await session.RefreshStatusAsync(); }
        catch (Exception error) { StatusText.Text = Text.Get("OperationFailed", error.Message); }
    }

    private void PageList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        showingPreview = false;
        ShowImage();
        UpdateControls();
    }

    private void ShowImage()
    {
        var page = showingPreview ? session.QuickPreview : PageList.SelectedItem as ScanPage;
        PreviewImage.Source = page?.DisplayPreview;
        PreviewSurface.Width = page?.PixelWidth ?? 1;
        PreviewSurface.Height = page?.PixelHeight ?? 1;
        PreviewSurface.LayoutTransform = new RotateTransform(page?.Rotation ?? 0);
        EmptyText.Visibility = page is null ? Visibility.Visible : Visibility.Collapsed;
        PreviewTitle.Text = showingPreview ? Text.Get("PreviewNotInPdf") : page is null ? Text.Get("NoPage") : Text.Get("PageOf", page.Number, pages.Count);
        ImageInfo.Text = page is null ? "" : Text.Get("ImageInfo", page.Dpi, page.ColorModeLabel, page.PixelWidth, page.PixelHeight);
        PageCountText.Text = Text.Get("PdfPages", pages.Count);
        syncingCorrections = true;
        var settings = page?.Adjustments ?? default;
        BrightnessSlider.Value = settings.Brightness;
        ContrastSlider.Value = settings.Contrast;
        SaturationSlider.Value = settings.Saturation;
        BrightnessLabel.Text = Text.Get("CorrectionValue", Text.Get("Brightness"), settings.Brightness);
        ContrastLabel.Text = Text.Get("CorrectionValue", Text.Get("Contrast"), settings.Contrast);
        SaturationLabel.Text = Text.Get("CorrectionValue", Text.Get("Saturation"), settings.Saturation);
        syncingCorrections = false;
        if (page is { NeedsPreviewRefresh: true }) pendingCorrections.Add(page);
        correctionTimer.Stop();
        if (pendingCorrections.Count > 0) correctionTimer.Start();
        SyncOcrControls();
        ScheduleOcr();
    }

    private void Correction_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncingCorrections || session.Busy || showingPreview || PageList.SelectedItem is not ScanPage page) return;
        page.Adjustments = new((int)BrightnessSlider.Value, (int)ContrastSlider.Value, (int)SaturationSlider.Value);
    }

    private void ResetCorrections_Click(object sender, RoutedEventArgs e)
    {
        if (PageList.SelectedItem is not ScanPage page || session.Busy || showingPreview) return;
        page.Adjustments = default;
        pendingCorrections.Remove(page);
        ShowImage();
        UpdateControls();
    }

    private async void RenderCorrection(object? sender, EventArgs e)
    {
        correctionTimer.Stop();
        if (renderingCorrection) return;
        renderingCorrection = true;
        try
        {
            while (pendingCorrections.Count > 0 && !closing)
            {
                var page = pendingCorrections.First();
                pendingCorrections.Remove(page);
                await page.RefreshPreviewAsync();
                if (!closing && !showingPreview && ReferenceEquals(PageList.SelectedItem, page)) PreviewImage.Source = page.DisplayPreview;
            }
        }
        catch (Exception error) { if (!closing) StatusText.Text = Text.Get("ImagePreviewFailed", error.Message); }
        finally { renderingCorrection = false; }
    }

    private void Rotate_Click(object sender, RoutedEventArgs e)
    {
        if (!session.Busy && PageList.SelectedItem is ScanPage page && !showingPreview) page.Rotation = (page.Rotation + 90) % 360;
    }
    private void MoveUp_Click(object sender, RoutedEventArgs e) => MovePage(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MovePage(1);
    private void MovePage(int delta)
    {
        if (session.Busy) return;
        var index = PageList.SelectedIndex;
        var target = index + delta;
        if (index < 0 || target < 0 || target >= pages.Count) return;
        var page = pages[index];
        var ids = pages.Select(p => p.Id).ToList();
        ids.RemoveAt(index); ids.Insert(target, page.Id);
        session.Document.Reorder(ids);
        PageList.SelectedItem = page;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (session.Busy || PageList.SelectedItem is not ScanPage page) return;
        var index = PageList.SelectedIndex;
        session.Document.Remove([page.Id]);
        PageList.SelectedIndex = Math.Min(index, pages.Count - 1);
    }
    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (session.Busy || RemovedPageList.SelectedItem is not ScanPage page) return;
        session.Document.Restore([page.Id]);
        PageList.SelectedItem = page;
    }
    private void RemovedPageList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateControls();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (session.Busy || !ConfirmDiscard()) return;
        pendingCorrections.Clear();
        showingPreview = false;
        session.NewDocument(true);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (pages.Count == 0 || session.Busy) return;
        try
        {
            Directory.CreateDirectory(session.ExportDirectory);
            var dialog = new SaveFileDialog
            {
                Title = Text.Get("SavePdfTitle"), Filter = Text.Get("PdfFilter"), DefaultExt = ".pdf", AddExtension = true,
                FileName = $"Scan-{DateTime.Now:yyyy-MM-dd-HHmmss}.pdf", InitialDirectory = session.ExportDirectory, OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true) return;
            CancelOcrPreview();
            await session.Export(dialog.FileName, session.Document.OcrEnabled, overwrite: true).Completion;
        }
        catch (Exception error) { StatusText.Text = Text.Get("OperationFailed", error.Message); }
    }

    private void UpdateControls()
    {
        if (!IsInitialized) return;
        var idle = !session.Busy && !choosingDevice;
        ChooseDeviceButton.IsEnabled = idle;
        SettingsPanel.IsEnabled = idle && session.Capabilities is not null;
        PreviewButton.IsEnabled = session.Capabilities?.Resolutions.Contains(75) == true;
        PageList.IsEnabled = idle;
        var selected = PageList.SelectedIndex;
        CorrectionsPanel.IsEnabled = idle && selected >= 0 && !showingPreview;
        SaturationSlider.IsEnabled = PageList.SelectedItem is ScanPage { ColorMode: "RGB24" };
        ResetCorrectionsButton.IsEnabled = CorrectionsPanel.IsEnabled && PageList.SelectedItem is ScanPage { Adjustments: var adjustments } && adjustments != default;
        RotateButton.IsEnabled = DeleteButton.IsEnabled = idle && selected >= 0 && !showingPreview;
        MoveUpButton.IsEnabled = idle && selected > 0 && !showingPreview;
        MoveDownButton.IsEnabled = idle && selected >= 0 && selected < pages.Count - 1 && !showingPreview;
        ClearButton.IsEnabled = idle && (session.Document.HasContent || session.QuickPreview is not null);
        SaveButton.IsEnabled = idle && pages.Count > 0;
        RestoreButton.IsEnabled = idle && RemovedPageList.SelectedItem is ScanPage;
        RemovedPageList.IsEnabled = idle;
        RefreshButton.IsEnabled = idle && session.Capabilities is not null;
        OcrPanel.IsEnabled = idle;
        OcrEngineBox.IsEnabled = OcrLanguageBox.IsEnabled = idle && selected >= 0 && !showingPreview && session.Document.OcrEnabled;
        OcrLanguageBox.IsEnabled &= OcrEngineBox.SelectedIndex == 0;
        var progress = session.LatestJob is { Kind: "scan" } job ? job.ProgressPercent : null;
        BusyProgress.IsIndeterminate = progress is null;
        BusyProgress.Value = progress ?? 0;
        BusyProgress.Visibility = session.Busy || session.LatestJob is { Kind: "scan", State: "completed" } ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = session.Busy ? Visibility.Visible : Visibility.Collapsed;
        Title = $"Scan Studio{(session.Document.Dirty ? " •" : "")}";
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => session.CancelCurrent();
    public bool ConfirmDiscard() => !(session.Document.Dirty || session.Document.RemovedPages.Count > 0) || MessageBox.Show(this,
        Text.Get("ConfirmDiscard"), "Scan Studio", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (HideOnClose && !AllowExit) { SaveWindowSize(); e.Cancel = true; Hide(); return; }
        if (session.Busy) { e.Cancel = true; StatusText.Text = Text.Get("FinishOperationFirst"); return; }
        if (!AllowExit && !ConfirmDiscard()) { e.Cancel = true; return; }
        SaveWindowSize();
        closing = true;
        connectionTimer.Stop(); correctionTimer.Stop(); CancelOcrPreview(); pendingCorrections.Clear();
        session.Changed -= SessionChanged;
        if (Application.Current is App app) app.McpChanged -= McpChanged;
        if (ownsSession) await session.DisposeAsync();
    }
}
