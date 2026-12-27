using System.Globalization;

namespace ObdLogger;

/// <summary>What the owner reads and hears. The source says it in English; another language is one file in the folder languages.</summary>
public static class Say
{
    static readonly Dictionary<string, string> Czech = Table.Read("languages/cs.tsv").ToDictionary(r => r.From, r => r.To);

    /// <summary>"cs" or "en".</summary>
    public static string Language { get; private set; } = "";
    public static CultureInfo Culture { get; private set; } = CultureInfo.InvariantCulture;

    static Say() => Use(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

    /// <param name="language">Of the device, two letters. Slovaks read Czech too, everybody else gets English.</param>
    public static void Use(string language)
    {
        Language = language is "cs" or "sk" ? "cs" : "en";
        Culture = CultureInfo.GetCultureInfo(Language == "cs" ? "cs-CZ" : "en-GB");
    }

    /// <param name="english">A part after ^ is not said: it tells apart uses that only the other language distinguishes.</param>
    public static string It(string english) => Language == "cs" && Czech.TryGetValue(english, out var czech) ? czech
        : english.LastIndexOf('^') is >= 0 and var mark ? english[..mark] : english;

    /// <summary>The same for a sentence with values in it. It has a name of its own because an interpolated string given to It would arrive there already filled in.</summary>
    public static string With(FormattableString english) => string.Format(Culture, It(english.Format), english.GetArguments());

    /// <summary>All it can say in the other language.</summary>
    public static IReadOnlyDictionary<string, string> Known => Czech;
}

/// <summary>Two columns of an embedded file; \n stands for a new line.</summary>
static class Table
{
    public static IEnumerable<(string From, string To)> Read(string file)
    {
        using var reader = new StreamReader(typeof(Table).Assembly.GetManifestResourceStream(file)!);
        while (reader.ReadLine() is { } line)
            if (line.Split('\t') is [var from, var to]) yield return (from.Replace("\\n", "\n"), to.Replace("\\n", "\n"));
    }
}
