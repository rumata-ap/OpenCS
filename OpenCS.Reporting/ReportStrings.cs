namespace OpenCS.Reporting;

/// <summary>Строки отчёта с русским словарём по умолчанию для автономного экспорта.</summary>
public static class ReportStrings
{
    static readonly Lazy<Dictionary<string, string>> Russian = new(() =>
    {
        const string name = "OpenCS.Reporting.Strings.xaml";
        using var stream = typeof(ReportStrings).Assembly.GetManifestResourceStream(name)!;
        return Utilites.XamlStringDictionaryReader.Read(stream, name);
    });

    public static string Get(string key, Func<string, string>? localize)
    {
        var value = localize?.Invoke(key);
        return value == null || value == key ? Russian.Value[key] : value;
    }
}
