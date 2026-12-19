using System.Globalization;

namespace CSground.Domain;

/// <summary>Предопределённая палитра цветов ИГЭ и преобразование hex #RRGGBB ↔ Windows COLORREF.</summary>
public static class IgePalette
{
    /// <summary>Набор контрастных геологических оттенков.</summary>
    public static readonly string[] All =
    [
        "#C2B280",
        "#F0E08A",
        "#8B7355",
        "#A8C8A0",
        "#C8B89A",
        "#E8C97A",
        "#A0522D",
        "#6B8E9F",
        "#D4A574",
        "#9ACD32",
        "#BC8F8F",
        "#708090"
    ];

    /// <summary>Цвет по умолчанию.</summary>
    public const string Default = "#C2B280";

    /// <summary>Подбирает цвет по порядковому номеру (1-based).</summary>
    public static string ForNum(int num) =>
        All[Math.Max(0, (num - 1) % All.Length)];

    /// <summary>Возвращает нормализованный цвет либо подбирает его из палитры по индексу.</summary>
    public static string Resolve(string? color, int orderIndex) =>
        string.IsNullOrWhiteSpace(color) ? ForNum(Math.Max(1, orderIndex)) : NormalizeHex(color);

    /// <summary>Приводит строку цвета к формату #RRGGBB (в верхнем регистре); при ошибке возвращает Default.</summary>
    public static string NormalizeHex(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
            return Default;

        var raw = color.Trim();
        if (raw.StartsWith('#'))
            raw = raw[1..];

        if (raw.Length == 3
            && raw.All(Uri.IsHexDigit))
        {
            return string.Create(7, raw.ToUpperInvariant(), static (span, src) =>
            {
                span[0] = '#';
                span[1] = src[0];
                span[2] = src[0];
                span[3] = src[1];
                span[4] = src[1];
                span[5] = src[2];
                span[6] = src[2];
            });
        }

        if (raw.Length == 6 && raw.All(Uri.IsHexDigit))
            return "#" + raw.ToUpperInvariant();

        return Default;
    }

    /// <summary>Преобразует Windows COLORREF (0x00BBGGRR) в строку #RRGGBB.</summary>
    public static string FromColorRef(uint colorRef)
    {
        var r = (byte)(colorRef & 0xFF);
        var g = (byte)((colorRef >> 8) & 0xFF);
        var b = (byte)((colorRef >> 16) & 0xFF);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    /// <summary>Преобразует строку #RRGGBB в Windows COLORREF (0x00BBGGRR).</summary>
    public static uint ToColorRef(string? hex)
    {
        var norm = NormalizeHex(hex);
        var r = byte.Parse(norm.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var g = byte.Parse(norm.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var b = byte.Parse(norm.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (uint)(r | (g << 8) | (b << 16));
    }
}
