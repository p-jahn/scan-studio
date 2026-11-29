using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace ScanStudio;

public partial class DevicePickerWindow : Window
{
    private readonly HttpClient http;
    private readonly bool autoSelectSingle;
    private CancellationTokenSource? search;
    private bool closed;
    public PrinterDevice? SelectedDevice { get; private set; }

    public DevicePickerWindow(HttpClient http, bool autoSelectSingle, PrinterDevice? current)
    {
        InitializeComponent();
        this.http = http;
        this.autoSelectSingle = autoSelectSingle;
        ManualAddressBox.Text = current?.Address.AbsoluteUri ?? "";
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e) => await SearchAsync();
    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

    private async Task SearchAsync()
    {
        if (search is not null) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        search = timeout;
        SearchButton.IsEnabled = false;
        UseButton.IsEnabled = false;
        DeviceList.ItemsSource = null;
        SearchStatusText.Text = Text.Get("Searching");
        try
        {
            var devices = await PrinterDiscovery.FindAsync(http, timeout.Token);
            if (closed) return;
            DeviceList.ItemsSource = devices;
            SearchStatusText.Text = devices.Count == 0
                ? Text.Get("NoDevicesFound")
                : Text.Get("DevicesFound", devices.Count);
            if (devices.Count == 1)
            {
                DeviceList.SelectedIndex = 0;
                if (autoSelectSingle) { SelectedDevice = devices[0]; DialogResult = true; }
            }
        }
        catch (Exception e)
        {
            if (!closed) SearchStatusText.Text = e is OperationCanceledException
                ? Text.Get("SearchTimeout")
                : Text.Get("SearchFailed", e.Message);
        }
        finally
        {
            search = null;
            if (!closed) SearchButton.IsEnabled = true;
        }
    }

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UseButton.IsEnabled = DeviceList.SelectedItem is PrinterDevice;
    private void Use_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not PrinterDevice device) return;
        SelectedDevice = device;
        DialogResult = true;
    }

    private void Manual_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = ManualAddressBox.Text.Trim();
            if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
            SelectedDevice = new("", ScannerClient.NormalizeAddress(new Uri(text)));
            DialogResult = true;
        }
        catch (ArgumentException error) { SearchStatusText.Text = error.Message; }
        catch (UriFormatException) { SearchStatusText.Text = Text.Get("InvalidAddress"); }
    }

    private void Window_Closing(object? sender, CancelEventArgs e) { closed = true; search?.Cancel(); }
}
