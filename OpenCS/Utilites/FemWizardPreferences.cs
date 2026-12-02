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
            return JsonSerializer.Deserialize<FemWizardPreferences>(File.ReadAllText(path), s_options) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new();
        }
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
