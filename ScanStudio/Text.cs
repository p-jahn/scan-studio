using System.Globalization;
using System.Resources;
using System.Windows.Markup;

namespace ScanStudio;

// One resource source for XAML, status messages and background operations.
public sealed class Text(string key) : MarkupExtension
{
    private static readonly ResourceManager Resources = new("ScanStudio.Strings", typeof(Text).Assembly);

    public static CultureInfo SelectCulture(CultureInfo windowsLanguage) =>
        CultureInfo.GetCultureInfo(windowsLanguage.TwoLetterISOLanguageName == "de" ? "de" : "en");

    public static string Get(string key, params object[] arguments)
    {
        var value = Resources.GetString(key, CultureInfo.CurrentUICulture)
            ?? throw new MissingManifestResourceException($"Missing translation: {key}");
        return arguments.Length == 0 ? value : string.Format(CultureInfo.CurrentCulture, value, arguments);
    }

    public override object ProvideValue(IServiceProvider serviceProvider) => Get(key);
}
