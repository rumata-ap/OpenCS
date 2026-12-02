using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CScore.Fem.Wizards;

/// <summary>
/// JSON параметров мастеров (файл <c>--params</c> консоли, <c>%APPDATA%\OpenCS\wizards.json</c>): camelCase, перечисления
/// строками, неизвестные поля — ошибка с путём, кириллица без экранирования, комментарии и висячие запятые допустимы.
/// </summary>
public static class FemWizardJson
{
    /// <summary>Общие опции.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        o.MakeReadOnly(populateMissingResolver: true);
        return o;
    }

    /// <summary>Параметры из текста; ошибка разбора — <see cref="JsonException"/> с путём.</summary>
    public static T Read<T>(string json) where T : class =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("null");

    /// <summary>Текст параметров.</summary>
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
}

/// <summary>Ключ участка, этажа или оси: число (номер) или строка (all, left, right).</summary>
public sealed class FemWizardSpanConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Number => reader.GetInt32().ToString(CultureInfo.InvariantCulture),
            JsonTokenType.String => reader.GetString()!.Trim(),
            _ => throw new JsonException("ожидается номер или ключ (all, left, right)"),
        };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
