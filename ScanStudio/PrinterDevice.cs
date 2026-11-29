using System.IO;
using System.Text.Json;

namespace ScanStudio;

public sealed record PrinterDevice(string Name, Uri Address, string? Uuid = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Text.Get("NetworkPrinter") : Name;

    public static PrinterDevice? Load(string directory)
    {
        try
        {
            var path = Path.Combine(directory, "device.json");
            if (File.Exists(path))
            {
                var device = JsonSerializer.Deserialize<PrinterDevice>(File.ReadAllText(path));
                if (device is not null) ScannerClient.NormalizeAddress(device.Address);
                return device;
            }
            // Preserve the previously selected device when upgrading, even if it is offline.
            var legacy = Path.Combine(directory, "printer.txt");
            if (File.Exists(legacy))
                return new("", ScannerClient.NormalizeAddress(new Uri(File.ReadAllText(legacy).Trim())));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return null;
    }

    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "device.json");
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
