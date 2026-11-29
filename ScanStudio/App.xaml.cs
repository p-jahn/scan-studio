using System.Globalization;
using System.Windows;

namespace ScanStudio;

public partial class App : Application
{
    public App()
    {
        // CurrentUICulture starts with the user's Windows display language, not regional formats.
        var language = Text.SelectCulture(CultureInfo.CurrentUICulture);
        CultureInfo.CurrentUICulture = language;
        CultureInfo.DefaultThreadCurrentUICulture = language;
    }
}
