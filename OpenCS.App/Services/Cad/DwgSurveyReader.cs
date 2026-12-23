using CScore.Import.Cad;
using OpenCS.Services.Pdf;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;
using OpenCS.Utilites;

namespace OpenCS.Services.Cad;

/// <summary>Точка вставки в мировой системе чертежа. Высотная отметка читается только из полной числовой подписи.</summary>
public sealed record SurveyLabel(string Kind, string Layer, double X, double Y, double Z, string Text)
{
    /// <summary>Для горизонтали XY лежит на оси линии. Исходная подпись остаётся отдельной строкой.</summary>
    public CadPoint[]? Path { get; init; }
    public double? Level { get; init; }
    public int? SourceId { get; init; }
    [JsonIgnore]
    public double? InsertionZ => Kind == "PDF" || Path != null ? null : Z;

    [JsonIgnore]
    public double? Elevation => Path != null ? Level : double.TryParse(Text.Trim().Replace(',', '.').Replace('−', '-'),
        NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
        out double z) && double.IsFinite(z) ? z : null;
}

/// <summary>Принятая выборка и необязательные исходные данные для повторного редактирования.</summary>
public sealed record SurveyDrawing(string FileName, double? MetersPerUnit, SurveyLabel[] Labels)
{
    public PdfSegment[]? CadLines { get; init; }
    public SurveyLabel[]? SourceLabels { get; init; }
    public int? PageNumber { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public byte[]? PreviewPng { get; init; }
    /// <summary>Сжатая геометрия только выбранного листа для автономной работы с PDF.</summary>
    public byte[]? PdfGeometryV1 { get; init; }
    public DxfCoordTransform? Registration { get; init; }
    /// <summary>Подтверждённые грани в координатах площадки. Без подтверждения интерполяция запрещена.</summary>
    public Ground.SurveyFace[]? CoverageV1 { get; init; }
}

public static class DwgSurveyReader
{
    public static SurveyDrawing FromSnapshot(CadSnapshot snapshot)
    {
        var lines = new List<PdfSegment>();
        foreach (var path in snapshot.Paths)
        {
            var points = path.Points;
            for (int i = 1; i < points.Count + (path.Closed ? 1 : 0); i++)
            {
                var a = points[i - 1];
                var b = points[i % points.Count];
                lines.Add(new(path.Layer, a.X, a.Y, b.X, b.Y));
            }
        }
        return new(snapshot.Source, snapshot.MetersPerUnit, snapshot.Texts.Select((t, i) =>
            new SurveyLabel("CAD", t.Layer, t.X, t.Y, t.Z, t.Text) { SourceId = i + 1 }).ToArray())
            { CadLines = lines.ToArray() };
    }

    const int MaxBytes = 64 * 1024 * 1024;

    [DllImport("opencs_dwg", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr opencs_dwg_labels(byte[] bytes, nuint count, out nuint size);

    [DllImport("opencs_dwg", CallingConvention = CallingConvention.Cdecl)]
    static extern void opencs_dwg_free(IntPtr ptr, nuint size);

    public static SurveyDrawing Read(string path)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException(Loc.S("SurveyPlatform"));
        using var file = File.OpenRead(path);
        if (file.Length > MaxBytes) throw new InvalidDataException(Loc.S("SurveyLimit"));
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        if (bytes.Length < 6 || Encoding.ASCII.GetString(bytes, 0, 6) is not
            ("AC1015" or "AC1021" or "AC1024" or "AC1027" or "AC1032"))
            throw new InvalidDataException(Loc.S("SurveyVersion"));

        IntPtr ptr = opencs_dwg_labels(bytes, (nuint)bytes.Length, out var size);
        if (ptr == IntPtr.Zero) throw new InvalidDataException(Loc.S("SurveyInvalid"));
        byte[] buffer;
        try
        {
            buffer = new byte[checked((int)size)];
            Marshal.Copy(ptr, buffer, 0, buffer.Length);
        }
        finally { opencs_dwg_free(ptr, size); }

        using var reader = new BinaryReader(new MemoryStream(buffer));
        string Utf8() => Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
        double units = reader.ReadDouble();
        var lines = new List<PdfSegment>();
        var labels = new List<SurveyLabel>();
        while (reader.BaseStream.Position < buffer.Length)
        {
            int tag = reader.ReadByte();
            if (tag == 3)
            {
                double x1 = reader.ReadDouble(), y1 = reader.ReadDouble(), x2 = reader.ReadDouble(), y2 = reader.ReadDouble();
                lines.Add(new(Utf8(), x1, y1, x2, y2));
                continue;
            }
            string kind = tag == 1 ? "TEXT" : "MTEXT";
            double x = reader.ReadDouble(), y = reader.ReadDouble(), z = reader.ReadDouble();
            labels.Add(new(kind, Utf8(), x, y, z, Utf8()));
        }
        return new(Path.GetFileName(path), units > 0 ? units : null, labels.ToArray()) { CadLines = lines.ToArray() };
    }
}
