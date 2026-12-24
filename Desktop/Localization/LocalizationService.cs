using System.Globalization;
using System.Resources;

namespace SonoLyrics;

internal sealed partial class LocalizationService
{
    private static readonly ResourceManager Resources = new("SonoLyrics.Resources.Strings", typeof(LocalizationService).Assembly);
    internal static IReadOnlyList<string> Supported { get; } = ["zh-Hans", "en"];
    private readonly CultureInfo culture;
    public string Preference { get; }

    internal LocalizationService(string? preference)
    {
        // Older window.json files used "zh" for Simplified Chinese.
        if (preference == "zh") preference = "zh-Hans";
        Preference = preference != null && Supported.Contains(preference) ? preference : "system";
        culture = CultureInfo.GetCultureInfo(Resolve(Preference, CultureInfo.CurrentUICulture.Name));
    }

    internal static string Resolve(string? preference, string systemLanguage)
    {
        if (preference == "zh") return "zh-Hans";
        if (preference != null && Supported.Contains(preference)) return preference;
        var system = CultureInfo.GetCultureInfo(systemLanguage);
        for (var candidate = system; candidate != CultureInfo.InvariantCulture; candidate = candidate.Parent)
            if (Supported.Contains(candidate.Name)) return candidate.Name;
        return system.TwoLetterISOLanguageName == "zh" ? "zh-Hans" : "en";
    }

    // Explicit culture keeps service requests and metadata independent of the UI selection.
    private string Get(string key) => Resources.GetString(key, culture)
        ?? throw new MissingManifestResourceException($"Missing UI resource '{key}'.");

    private string Format(string key, params object[] values) => string.Format(culture, Get(key), values);
}
