using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text;
using Xunit;

namespace ScanStudio.Tests;

public class LocalizationTests
{
    [Theory]
    [InlineData("de-DE", "de", "Scannen", "Farbe")]
    [InlineData("de-CH", "de", "Scannen", "Farbe")]
    [InlineData("de-AT", "de", "Scannen", "Farbe")]
    [InlineData("en-US", "en", "Scan", "Color")]
    [InlineData("en-GB", "en", "Scan", "Color")]
    [InlineData("fr-FR", "en", "Scan", "Color")]
    [InlineData("nl-NL", "en", "Scan", "Color")]
    [InlineData("", "en", "Scan", "Color")]
    public async Task WindowsLanguageSelectsSupportedResourcesIncludingBackgroundTasks(string windows, string language, string scan, string color)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = Text.SelectCulture(CultureInfo.GetCultureInfo(windows));
            Assert.Equal(language, CultureInfo.CurrentUICulture.Name);
            Assert.Equal(scan, Text.Get("ScanTab"));
            Assert.Equal(color, await Task.Run(() => Text.Get("Color")));
            var error = Assert.Throws<ArgumentException>(() => ScannerClient.NormalizeAddress(new Uri("ftp://printer.local")));
            Assert.Equal(language == "de" ? "Bitte nur die Druckeradresse angeben, z. B. http://192.168.1.20."
                : "Please enter only the printer address, for example http://192.168.1.20.", error.Message);
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    [Fact]
    public void LanguageDoesNotReplaceRegionalNumberFormats()
    {
        var previousUi = CultureInfo.CurrentUICulture;
        var previousFormat = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentUICulture = Text.SelectCulture(CultureInfo.GetCultureInfo("en-GB"));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("Ready: 1,5 s · 200 × 300 pixels.", Text.Get("ScanFinished", "Ready", 1.5, 200, 300));
        }
        finally { CultureInfo.CurrentUICulture = previousUi; CultureInfo.CurrentCulture = previousFormat; }
    }

    [Fact]
    public void BothPackagedLanguagesHaveAllKeysAndMatchingFormatArguments()
    {
        var manager = new ResourceManager("ScanStudio.Strings", typeof(App).Assembly);
        var english = manager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        var german = manager.GetResourceSet(CultureInfo.GetCultureInfo("de"), true, false)!;
        var en = english.Cast<DictionaryEntry>().ToDictionary(x => (string)x.Key, x => (string)x.Value!);
        var de = german.Cast<DictionaryEntry>().ToDictionary(x => (string)x.Key, x => (string)x.Value!);
        Assert.Equal(en.Keys.Order(), de.Keys.Order());
        foreach (var (key, value) in en)
        {
            Assert.False(string.IsNullOrWhiteSpace(de[key]), key);
            Assert.Equal(CompositeFormat.Parse(value).MinimumArgumentCount, CompositeFormat.Parse(de[key]).MinimumArgumentCount);
        }
    }
}
