using System.IO;
using CScore.Import.Cad;

namespace OpenCS.Services.Cad;

/// <summary>Реализация <see cref="ICadSnapshotReader"/> для DXF поверх <see cref="DxfSnapshotReader"/> (netDxf).</summary>
public sealed class DxfCadSnapshotReader : ICadSnapshotReader
{
    /// <inheritdoc />
    public bool CanRead(string filePath) =>
        string.Equals(Path.GetExtension(filePath), ".dxf", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public CadSnapshot Read(string filePath, CadArcDiscretization arcs, double tolerance) =>
        DxfSnapshotReader.Read(filePath, arcs, tolerance);
}
