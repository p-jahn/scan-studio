using System.Text.Json;

namespace ScanStudio;

internal static class ScanTiming
{
    private static readonly JsonElement Profile = Load();

    private static JsonElement Load()
    {
        using var stream = typeof(ScanTiming).Assembly.GetManifestResourceStream("ScanStudio.ScanTimings.json")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }

    public static double? ExpectedSeconds(ScannerCapabilities caps, ScanSettings settings)
    {
        if (caps.Model != Profile.GetProperty("model").GetString() ||
            caps.MaxWidth != Profile.GetProperty("maxWidth").GetInt32() ||
            caps.MaxHeight != Profile.GetProperty("maxHeight").GetInt32()) return null;
        foreach (var sample in Profile.GetProperty("measurements").EnumerateArray())
            if (sample.GetProperty("dpi").GetInt32() == settings.Dpi &&
                sample.GetProperty("colorMode").GetString() == settings.ColorMode &&
                sample.GetProperty("preview").GetBoolean() == settings.Preview &&
                sample.GetProperty("area").GetString() == (settings.A4 ? "A4" : "FullPlaten"))
                return sample.GetProperty("elapsedMilliseconds").GetDouble() / 1000;
        return null;
    }
}
