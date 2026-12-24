namespace CSground.Domain;

/// <summary>Метаданные импортированного файла ЛИРА-ГРУНТ (.sld) для максимально точного обратного экспорта.</summary>
public sealed class SldSiteMeta
{
    /// <summary>Сигнатура файла (обычно "Soil-").</summary>
    public string Header { get; set; } = "Soil-";

    /// <summary>Версия бинарного формата SLD.</summary>
    public uint Version { get; set; } = 0x02000002;

    /// <summary>Код нормативного документа (3 — СП 22.13330).</summary>
    public int NormativeCode { get; set; } = 3;

    /// <summary>Предельная глубина сжимаемой толщи (м).</summary>
    public float LimitDepth { get; set; } = 7.5f;

    /// <summary>Служебное поле заголовка F2.</summary>
    public float F2 { get; set; }

    /// <summary>Служебное поле заголовка P3e6.</summary>
    public float P3e6 { get; set; } = 1.0f;

    /// <summary>Коэффициент ограничения сжимаемой толщи λ.</summary>
    public float Lambda { get; set; } = 0.5f;

    public uint U1 { get; set; }
    public uint U2 { get; set; }
    public uint U3 { get; set; }
    public uint U4 { get; set; }
    public ushort UShortVal { get; set; } = 1;

    /// <summary>Сырой хвост 3D-триангуляции ЛИРА в base64.</summary>
    public string? TrailingDataBase64 { get; set; }

    /// <summary>SHA-256 отпечаток геометрии скважин и состава ИГЭ на момент импорта.</summary>
    public string? GeometryFingerprint { get; set; }
}

/// <summary>Строительная площадка — корневой объект дерева вкладки «Грунт».</summary>
public sealed class GroundSite
{
    /// <summary>Идентификатор записи в БД.</summary>
    public int Id { get; set; }

    /// <summary>Порядковый номер площадки.</summary>
    public int Num { get; set; }

    /// <summary>Наименование площадки.</summary>
    public string Name { get; set; } = "";

    /// <summary>Описание площадки.</summary>
    public string Description { get; set; } = "";

    /// <summary>Стратегия интерполяции геологии (по умолчанию S2).</summary>
    public GroundInterpStrategy InterpStrategy { get; set; } = GroundInterpStrategy.S2;

    /// <summary>Показатель степени IDW-интерполяции.</summary>
    public double IdwPower { get; set; } = 2.0;

    /// <summary>Шаг вертикальной дискретизации стратегии S3 (м).</summary>
    public double S3Dz { get; set; } = 0.1;

    /// <summary>Согласовать геологию с рельефом площадки при расчёте.</summary>
    public bool UseTerrain { get; set; } = true;

    /// <summary>Смещение DXF/DWG подложки по X (м).</summary>
    public double DxfOffsetX { get; set; }

    /// <summary>Смещение DXF/DWG подложки по Y (м).</summary>
    public double DxfOffsetY { get; set; }

    /// <summary>Масштаб DXF/DWG подложки.</summary>
    public double DxfScale { get; set; } = 1.0;

    /// <summary>Угол поворота DXF/DWG подложки (град).</summary>
    public double DxfRotation { get; set; }

    /// <summary>Сериализованные метаданные ЛИРА .sld (<see cref="SldSiteMeta"/>).</summary>
    public string SldMetaJson { get; set; } = "{}";
}
