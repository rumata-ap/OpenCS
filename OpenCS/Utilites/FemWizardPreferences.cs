using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CScore.Fem.Wizards;

namespace OpenCS.Utilites;

/// <summary>
/// Параметры мастеров схем прошлого запуска: файл <c>%APPDATA%\OpenCS\wizards.json</c> (вне проекта — один человек
/// повторяет похожие схемы в разных проектах). Формат — <see cref="FemWizardJson"/>, но лишние поля пропускаются:
/// файл старой версии не должен ломать окно. Битый или недоступный файл — пустые настройки (окно берёт умолчания).
/// </summary>
public sealed class FemWizardPreferences
{
    static readonly JsonSerializerOptions s_options =
        new(FemWizardJson.Options) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip };

    /// <summary>Мастер балки; null — не запускался.</summary>
    [JsonPropertyName("beam")]
    public BeamWizardParams? Beam { get; set; }

    /// <summary>Мастер рамы; null — не запускался.</summary>
    [JsonPropertyName("frame")]
    public FrameWizardParams? Frame { get; set; }

    /// <summary>Мастер фермы; null — не запускался.</summary>
    [JsonPropertyName("truss")]
    public TrussWizardParams? Truss { get; set; }

    /// <summary>Мастер плиты; null — не запускался.</summary>
    [JsonPropertyName("plate")]
    public PlateWizardParams? Plate { get; set; }

    /// <summary>Читает файл, меняет параметры одного мастера и записывает: остальные мастера сохраняются.</summary>
    public static bool Update(Action<FemWizardPreferences> change, string? path = null)
    {
        var prefs = Load(path);
        change(prefs);
        return prefs.Save(path);
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenCS", "wizards.json");

    public static FemWizardPreferences Load(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            if (!File.Exists(path)) return new();
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return new();
            var root = doc.RootElement;
            var plate = Section<PlateWizardParams>(root, "plate");
            return new()
            {
                Beam = Section<BeamWizardParams>(root, "beam"),
                Frame = Section<FrameWizardParams>(root, "frame"),
                Truss = Section<TrussWizardParams>(root, "truss"),
                // раздел плиты старого вида (a × b, без контура) — умолчания
                Plate = plate is { Contour.Hull.Count: >= 3 } ? plate : null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new();
        }
    }

    /// <summary>Раздел мастера: не читается — null (остальные мастера читаются).</summary>
    static T? Section<T>(JsonElement root, string name) where T : class
    {
        if (!root.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.Object) return null;
        try { return e.Deserialize<T>(s_options); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException) { return null; }
    }

    /// <summary>Записывает файл; false — не удалось (папка недоступна).</summary>
    public bool Save(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, s_options));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
