using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Markup;
using LocalBackup.Core;

namespace LocalBackup.App;

/// <summary>
/// Translations. The German text is the key; Languages\xx.json holds the other languages.
/// <c>T("...")</c> is for plain text, <c>F($"...")</c> for text with values, <c>{l:T '...'}</c> for XAML.
/// </summary>
public static class L
{
    public static readonly string[] Languages = ["de", "en", "es", "fr", "it", "pt-BR"];
    private static Dictionary<string, string> _texts = [];

    /// <summary>For numbers, dates and times: the user's own region if it speaks the chosen language.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("de-DE");
    public static string Language { get; private set; } = "de";

    public static void Start(string? forced = null)
    {
        var wanted = CultureInfo.GetCultureInfo(forced ?? CultureInfo.CurrentUICulture.Name);
        Language = Languages.FirstOrDefault(l => l[..2] == wanted.TwoLetterISOLanguageName) ?? "en";
        Culture = CultureInfo.CurrentCulture.TwoLetterISOLanguageName == Language[..2] ? CultureInfo.CurrentCulture
            : CultureInfo.GetCultureInfo(Language switch { "de" => "de-DE", "en" => "en-US", "es" => "es-ES", "fr" => "fr-FR", "it" => "it-IT", _ => Language });
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(Language);
        _texts = Load(Language);
        Words.Translate = T;
        Words.German = Language == "de";
    }

    private static Dictionary<string, string> Load(string language)
    {
        if (language == "de") return [];
        using var s = typeof(L).Assembly.GetManifestResourceStream($"Languages.{language}.json") ?? throw new FileNotFoundException(language);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s)!;
    }

    public static string T(string german) => _texts.GetValueOrDefault(german, german);
    public static string F(FormattableString german) => string.Format(Culture, T(german.Format), german.GetArguments());
    public static string Number(int n) => n.ToString("N0", Culture);
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider provider) => L.T(text);
}
