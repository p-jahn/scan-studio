using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ScanStudio;

public partial class MainWindow : Window
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly ObservableCollection<ScanPage> pages = [];
    private readonly string settingsDirectory;
    private readonly DispatcherTimer connectionTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer correctionTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private bool syncingCorrections = true;
    private bool renderingCorrection;
    private readonly HashSet<ScanPage> pendingCorrections = [];
    private PrinterDevice? device;
    private Task? connectionCheck;
    private CancellationTokenSource? connectionCancellation;
    private bool choosingDevice;
    private bool closing;
    private ScannerClient? scanner;
    private ScannerCapabilities? capabilities;
    private CancellationTokenSource? operation;
    private ScanPage? quickPreview;
    private bool showingPreview;
    private bool dirty;
    private bool userCanceled;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScanStudio")) { }

    public MainWindow(string settingsDirectory)
    {
        InitializeComponent();
        this.settingsDirectory = settingsDirectory;
        PageList.ItemsSource = pages;
        device = PrinterDevice.Load(settingsDirectory);
        DeviceText.Text = device?.DisplayName ?? Text.Get("NoDevice");
        DeviceAddressText.Text = device?.Address.AbsoluteUri ?? Text.Get("NoDevice");
        connectionTimer.Tick += async (_, _) => await CheckConnectionAsync();
        correctionTimer.Tick += RenderCorrection;
        ocrTimer.Tick += RecognizePreview;
        syncingCorrections = false;
        syncingOcr = false;
        ShowImage();
        UpdateControls();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        connectionTimer.Start();
        if (device is null) await ChooseDeviceAsync(firstStart: true);
        else await CheckConnectionAsync();
    }

    private async void ChooseDevice_Click(object sender, RoutedEventArgs e) => await ChooseDeviceAsync(firstStart: false);

    private async Task ChooseDeviceAsync(bool firstStart)
    {
        if (operation is not null || choosingDevice || closing) return;
        choosingDevice = true;
        connectionCancellation?.Cancel();
        if (connectionCheck is not null) await connectionCheck;
        try
        {
            if (closing) return;
            var picker = new DevicePickerWindow(http, firstStart, device) { Owner = this };
            if (picker.ShowDialog() == true && picker.SelectedDevice is { } selected)
            {
                device = selected;
                SetOffline(Text.Get("CheckingAvailability"));
                DeviceText.Text = selected.DisplayName;
                DeviceAddressText.Text = selected.Address.AbsoluteUri;
                RememberDevice();
            }
        }
        finally { choosingDevice = false; }
        await CheckConnectionAsync();
    }

    private async Task CheckConnectionAsync()
    {
        if (device is null || operation is not null || choosingDevice || closing || connectionCheck is { IsCompleted: false }) return;
        connectionCheck = ProbeDeviceAsync();
        await connectionCheck;
    }

    private async Task ProbeDeviceAsync()
    {
        var selected = device!;
        using var cancellation = new CancellationTokenSource();
        connectionCancellation = cancellation;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var client = new ScannerClient(http, selected.Address);
            var caps = await client.GetCapabilitiesAsync(timeout.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (selected.Uuid is not null && !string.Equals(selected.Uuid, caps.Uuid, StringComparison.OrdinalIgnoreCase))
            {
                SetOffline(Text.Get("WrongDevice"));
                return;
            }
            var reconnecting = capabilities is null;
            scanner = client;
            capabilities = caps;
            device = new(caps.Model, selected.Address, caps.Uuid);
            DeviceText.Text = caps.Model;
            ConnectionStatusText.Text = Text.Get("Connected");
            ConnectionDetailsText.Text = Text.Get("DeviceReachable");
            if (device != selected) RememberDevice();
            if (reconnecting)
            {
                var dpi = DpiBox.SelectedItem;
                var color = ColorBox.SelectedValue;
                DpiBox.ItemsSource = caps.Resolutions;
                DpiBox.SelectedItem = dpi is int resolution && caps.Resolutions.Contains(resolution) ? resolution : caps.Resolutions.Contains(300) ? 300 : caps.Resolutions[0];
                ColorBox.ItemsSource = caps.ColorModes.Select(x => new { Value = x, Label = Text.Get(x == "RGB24" ? "Color" : "Grayscale") }).ToArray();
                ColorBox.SelectedValue = color is string mode && caps.ColorModes.Contains(mode) ? mode : caps.ColorModes.Contains("RGB24") ? "RGB24" : caps.ColorModes[0];
                CapabilitiesText.Text = Text.Get("CapabilitySummary", string.Join(", ", caps.Resolutions), string.Join(", ", caps.ColorModes.Select(x => Text.Get(x == "RGB24" ? "Color" : "Grayscale"))));
                PreviewHint.Text = Text.Get("PreviewHint", PreviewDpi(caps));
                try { await UpdateStatusAsync(timeout.Token); }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Xml.XmlException) { }
            }
        }
        catch (Exception e)
        {
            if (!cancellation.IsCancellationRequested && !closing) SetOffline(e is OperationCanceledException ? Text.Get("DeviceNotResponding") : e.Message);
        }
        finally
        {
            connectionCancellation = null;
            if (!closing) UpdateControls();
        }
    }

    private void RememberDevice()
    {
        try { device!.Save(settingsDirectory); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = Text.Get("SaveDeviceFailed");
        }
    }

    private void SetOffline(string reason)
    {
        capabilities = null;
        scanner = null;
        ConnectionStatusText.Text = Text.Get("Offline");
        ConnectionDetailsText.Text = Text.Get("OfflineDetails", reason);
        PrinterStatusText.Text = ScannerStatusText.Text = InkText.Text = CalibrationText.Text = Text.Get("OfflineNoData");
    }

    private static int PreviewDpi(ScannerCapabilities caps) => caps.Resolutions.Min();
    private async void Preview_Click(object sender, RoutedEventArgs e) => await AcquireAsync(preview: true);
    private async void Scan_Click(object sender, RoutedEventArgs e) => await AcquireAsync(preview: false);

    private async Task AcquireAsync(bool preview)
    {
        if (scanner is null || capabilities is null || operation is not null) return;
        var client = scanner;
        var caps = capabilities;
        var settings = new ScanSettings(preview ? PreviewDpi(caps) : (int)DpiBox.SelectedItem,
            (string)ColorBox.SelectedValue, AreaBox.SelectedIndex == 0, preview);
        var watch = Stopwatch.StartNew();
        await RunAsync(preview ? Text.Get("ScanningPreview") : Text.Get("ScanningPage", settings.Dpi), TimeSpan.FromMinutes(5), async token =>
        {
            var bytes = await client.ScanAsync(caps, settings, token);
            token.ThrowIfCancellationRequested();
            var page = await Task.Run(() => ScanPage.FromJpeg(bytes, settings.Dpi, settings.ColorMode), token);
            token.ThrowIfCancellationRequested();
            if (preview)
            {
                quickPreview = page;
                PageList.SelectedIndex = -1;
                showingPreview = true;
            }
            else
            {
                pages.Add(page);
                Renumber();
                showingPreview = false;
                PageList.SelectedItem = page;
                dirty = true;
            }
            ShowImage();
            StatusText.Text = Text.Get("ScanFinished", preview ? Text.Get("PreviewFinished") : Text.Get("PageAdded", page.Number), watch.Elapsed.TotalSeconds, page.PixelWidth, page.PixelHeight);
        });
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (scanner is null) return;
        await RunAsync(Text.Get("QueryingStatus"), TimeSpan.FromSeconds(20), async token =>
        {
            await UpdateStatusAsync(token);
            StatusText.Text = Text.Get("StatusUpdated", DateTime.Now);
        });
    }

    private async Task UpdateStatusAsync(CancellationToken token)
    {
        var status = await scanner!.GetStatusAsync(token);
        PrinterStatusText.Text = status.Printer == "ready" ? Text.Get("Ready") : status.Printer;
        ScannerStatusText.Text = status.Scanner switch { "Idle" => Text.Get("Idle"), "Processing" => Text.Get("Busy"), _ => status.Scanner };
        InkText.Text = status.Ink;
        CalibrationText.Text = status.Calibration switch
        {
            "CalibrationRequired" => Text.Get("CalibrationRequired"),
            "CalibrationNotRequired" => Text.Get("CalibrationNotRequired"),
            _ => status.Calibration
        };
    }

    private void PageList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        showingPreview = false;
        ShowImage();
        UpdateControls();
    }

    private void ShowImage()
    {
        var page = showingPreview ? quickPreview : PageList.SelectedItem as ScanPage;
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
        if (page is not null)
        {
            if (settings != default) pendingCorrections.Add(page);
            else pendingCorrections.Remove(page);
        }
        correctionTimer.Stop();
        if (pendingCorrections.Count > 0) correctionTimer.Start();
        SyncOcrControls();
        ScheduleOcr();
    }

    private void Correction_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncingCorrections || operation is not null || showingPreview || PageList.SelectedItem is not ScanPage page) return;
        page.Adjustments = new((int)BrightnessSlider.Value, (int)ContrastSlider.Value, (int)SaturationSlider.Value);
        dirty = true;
        ShowImage();
        UpdateControls();
    }

    private void ResetCorrections_Click(object sender, RoutedEventArgs e)
    {
        if (PageList.SelectedItem is not ScanPage page || operation is not null || showingPreview) return;
        page.Adjustments = default;
        dirty = true;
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
                if (!closing && !showingPreview && ReferenceEquals(PageList.SelectedItem, page))
                    PreviewImage.Source = page.DisplayPreview;
            }
        }
        catch (Exception error) { if (!closing) StatusText.Text = Text.Get("ImagePreviewFailed", error.Message); }
        finally { renderingCorrection = false; }
    }

    private void Rotate_Click(object sender, RoutedEventArgs e)
    {
        if (PageList.SelectedItem is not ScanPage page || showingPreview) return;
        page.Rotation = (page.Rotation + 90) % 360;
        dirty = true;
        ShowImage();
        UpdateControls();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MovePage(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MovePage(1);
    private void MovePage(int delta)
    {
        var index = PageList.SelectedIndex;
        var target = index + delta;
        if (index < 0 || target < 0 || target >= pages.Count) return;
        var page = pages[index];
        pages.Move(index, target);
        Renumber();
        PageList.SelectedItem = page;
        dirty = true;
        ShowImage();
        UpdateControls();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var index = PageList.SelectedIndex;
        if (index < 0) return;
        pages.RemoveAt(index);
        Renumber();
        PageList.SelectedIndex = Math.Min(index, pages.Count - 1);
        dirty = pages.Count > 0;
        StatusText.Text = Text.Get("PageRemoved");
        ShowImage();
        UpdateControls();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        pages.Clear();quickPreview = null;showingPreview = false;dirty = false;
        ShowImage();UpdateControls();
        StatusText.Text = Text.Get("NewDocumentHint");
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (pages.Count == 0 || operation is not null) return;
        var dialog = new SaveFileDialog
        {
            Title = Text.Get("SavePdfTitle"), Filter = Text.Get("PdfFilter"),
            DefaultExt = ".pdf", AddExtension = true, FileName = $"Scan-{DateTime.Now:yyyy-MM-dd-HHmm}.pdf",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true) return;
        var snapshot = pages.ToArray();
        var includeOcr = OcrEnabled.IsChecked == true;
        CancelOcrPreview();
        await RunAsync(Text.Get("SavingPdf"), TimeSpan.FromMinutes(10), async token =>
        {
            if (includeOcr)
                foreach (var page in snapshot)
                {
                    token.ThrowIfCancellationRequested();
                    if (page.Ocr is not null) continue;
                    StatusText.Text = Text.Get("OcrSavingPage", page.Number, snapshot.Length);
                    page.SetOcr(await ocrService.RecognizeAsync(page, token));
                }
            token.ThrowIfCancellationRequested();
            CancelButton.Visibility = Visibility.Collapsed;
            StatusText.Text = Text.Get("SavingPdf");
            await Task.Run(() => PdfExporter.Save(snapshot, dialog.FileName, includeOcr));
            dirty = false;
            StatusText.Text = Text.Get("PdfSaved", snapshot.Length, dialog.FileName);
        });
    }

    private void Renumber() { for (var i = 0; i < pages.Count; i++) pages[i].Number = i + 1; }

    private async Task RunAsync(string text, TimeSpan timeout, Func<CancellationToken, Task> action)
    {
        if (operation is not null) return;
        using var source = new CancellationTokenSource(timeout);
        operation = source;
        userCanceled = false;
        StatusText.Text = text;
        BusyProgress.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        UpdateControls();
        try
        {
            connectionCancellation?.Cancel();
            if (connectionCheck is not null) await connectionCheck;
            await action(source.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = Text.Get(userCanceled ? "Canceled" : "OperationTimeout");
        }
        catch (Exception e)
        {
            if (e is HttpRequestException { StatusCode: null }) SetOffline(e.Message);
            StatusText.Text = Text.Get(e is HttpRequestException ? "PrinterOperationFailed" : "OperationFailed", e.Message);
        }
        finally
        {
            operation = null;
            BusyProgress.Visibility = CancelButton.Visibility = Visibility.Collapsed;
            UpdateControls();
            ScheduleOcr();
        }
    }

    private void UpdateControls()
    {
        var idle = operation is null;
        var connected = capabilities is not null;
        ChooseDeviceButton.IsEnabled = idle;
        SettingsPanel.IsEnabled = idle && connected;
        PageList.IsEnabled = idle;
        var selected = PageList.SelectedIndex;
        CorrectionsPanel.IsEnabled = idle && selected >= 0 && !showingPreview;
        SaturationSlider.IsEnabled = PageList.SelectedItem is ScanPage { ColorMode: "RGB24" };
        ResetCorrectionsButton.IsEnabled = CorrectionsPanel.IsEnabled && PageList.SelectedItem is ScanPage { Adjustments: var adjustments } && adjustments != default;
        RotateButton.IsEnabled = DeleteButton.IsEnabled = idle && selected >= 0 && !showingPreview;
        MoveUpButton.IsEnabled = idle && selected > 0 && !showingPreview;
        MoveDownButton.IsEnabled = idle && selected >= 0 && selected < pages.Count - 1 && !showingPreview;
        ClearButton.IsEnabled = idle && (pages.Count > 0 || quickPreview is not null);
        SaveButton.IsEnabled = idle && pages.Count > 0;
        RefreshButton.IsEnabled = idle && scanner is not null;
        OcrPanel.IsEnabled = idle;
        OcrEngineBox.IsEnabled = OcrLanguageBox.IsEnabled = idle && selected >= 0 && !showingPreview && OcrEnabled.IsChecked == true;
        OcrLanguageBox.IsEnabled &= OcrEngineBox.SelectedIndex == 0;
        Title = $"Scan Studio{(dirty ? " •" : "")}";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) { userCanceled = true; operation?.Cancel(); }

    private bool ConfirmDiscard() => !dirty || MessageBox.Show(this,
        Text.Get("ConfirmDiscard"), "Scan Studio",
        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (operation is not null)
        {
            e.Cancel = true;
            StatusText.Text = Text.Get("FinishOperationFirst");
            return;
        }
        if (!ConfirmDiscard()) { e.Cancel = true; return; }
        closing = true;
        connectionTimer.Stop();
        correctionTimer.Stop();
        CancelOcrPreview();
        _ = ocrService.DisposeAsync();
        pendingCorrections.Clear();
        connectionCancellation?.Cancel();
        http.Dispose();
    }
}
