using System.Globalization;
using System.Windows;
using edgeNotes.Models;

namespace edgeNotes.Services;

/// <summary>
/// Ultra-lightweight localization helper reading directly from WPF's active language ResourceDictionary.
/// Keeps memory footprint near zero while supporting live language switching across all windows.
/// </summary>
public static class Loc
{
    private static readonly CultureInfo TrCulture = new("tr-TR");
    private static readonly CultureInfo EnCulture = new("en-US");

    public static AppLanguage CurrentLanguage { get; private set; } = AppLanguage.Turkish;
    public static CultureInfo CurrentCulture => CurrentLanguage == AppLanguage.English ? EnCulture : TrCulture;

    public static event EventHandler? LanguageChanged;

    public static void SetLanguage(AppLanguage language)
    {
        CurrentLanguage = language;

        var app = Application.Current;
        if (app != null && app.Resources.MergedDictionaries.Count >= 2)
        {
            var langUri = language == AppLanguage.English
                ? new Uri("Localization/Strings.en.xaml", UriKind.Relative)
                : new Uri("Localization/Strings.tr.xaml", UriKind.Relative);

            app.Resources.MergedDictionaries[1] = new ResourceDictionary { Source = langUri };
        }

        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key, string fallback = "")
    {
        var app = Application.Current;
        if (app != null && app.TryFindResource(key) is string value)
        {
            return value;
        }
        return fallback;
    }

    public static string Format(string key, params object[] args)
    {
        var template = Get(key);
        if (string.IsNullOrEmpty(template)) return string.Empty;
        return string.Format(CurrentCulture, template, args);
    }
}
