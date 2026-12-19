using CScore.Import.Cad;

namespace OpenCS.Services.Cad;

/// <summary>Контракт читателя чертежей CAD в общий снимок <see cref="CadSnapshot"/> (DXF сейчас, DWG через dwg_reader_ffi.dll далее).</summary>
public interface ICadSnapshotReader
{
    /// <summary>Возвращает true, если читатель поддерживает указанный файл.</summary>
    bool CanRead(string filePath);

    /// <summary>Читает файл чертежа в общий снимок <see cref="CadSnapshot"/>.</summary>
    CadSnapshot Read(string filePath, CadArcDiscretization arcs, double tolerance);
}
