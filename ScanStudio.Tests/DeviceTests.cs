using System.IO;
using Xunit;

namespace ScanStudio.Tests;

public class DeviceTests
{
    [Fact]
    public void SelectedOfflineDeviceSurvivesRestartAndTakesPrecedenceOverLegacyAddress()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ScanStudioTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "printer.txt"), "http://old-printer.local");
            Assert.Equal(new Uri("http://old-printer.local"), PrinterDevice.Load(directory)!.Address);
            var selected = new PrinterDevice("Bürodrucker", new Uri("http://offline-printer.local:8080"), "device-42");
            selected.Save(directory);
            Assert.Equal(selected, PrinterDevice.Load(directory));
            Assert.False(File.Exists(Path.Combine(directory, "device.json.tmp")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
