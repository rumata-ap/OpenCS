namespace CSground.Formats.Sld;

/// <summary>Модель бинарного файла модели грунта ЛИРА-ГРУНТ (*.sld).</summary>
public sealed class SoilDocument
{
    public string Header { get; set; } = "Soil-";
    public uint Version { get; set; } = 0x02000002;
    public int NormativeCode { get; set; } = 3; // СП 22.13330 (0x41CD - 0x41CA)
    public float LimitDepth { get; set; } = 7.5f;
    public float F2 { get; set; }
    public float P3e6 { get; set; } = 1.0f;
    public float Lambda { get; set; } = 0.5f;
    public uint U1 { get; set; }
    public uint U2 { get; set; }
    public uint U3 { get; set; }
    public uint U4 { get; set; }
    public ushort UShortVal { get; set; } = 1;

    public List<Drill> Drills { get; set; } = [];
    public List<SoilLoad> Loads { get; set; } = [];
    public List<SoilType> SoilTypes { get; set; } = [];

    /// <summary>Сырой хвост после SoilTypes (3D-триангуляция/сетки ЛИРА) для точного roundtrip.</summary>
    public byte[]? TrailingData { get; set; }
}

/// <summary>Тип грунта (ИГЭ) в формате ЛИРА-ГРУНТ (единицы: тс, м).</summary>
public sealed class SoilType
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public uint Color { get; set; }

    /// <summary>Модуль деформации E (тс/м²).</summary>
    public float E { get; set; }

    /// <summary>Коэффициент Пуассона ν.</summary>
    public float Nu { get; set; }

    /// <summary>Удельный вес γ (тс/м³).</summary>
    public float Gamma { get; set; }

    /// <summary>Сцепление c (тс/м²).</summary>
    public float C { get; set; }

    /// <summary>Угол внутреннего трения φ (град).</summary>
    public float Phi { get; set; }

    /// <summary>Расчётное сопротивление R0 (тс/м²).</summary>
    public float LimitPressure { get; set; }

    /// <summary>Исходный 56-байтный блок параметров для сохранения неиспользуемых полей при roundtrip.</summary>
    public byte[]? RawParams { get; set; }
}

/// <summary>Скважина в формате ЛИРА-ГРУНТ.</summary>
public sealed class Drill
{
    public int Id { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float ZMouth { get; set; }
    public float Depth { get; set; }

    public int Dw0 { get; set; } = 1;
    public int Sk1 { get; set; } = -1;
    public float Fx { get; set; }
    public float Fy { get; set; }
    public int Sk2 { get; set; } = -1;
    public byte Flag { get; set; }
    public byte[]? FlagBytes { get; set; }

    public List<DrillInterface> Interfaces { get; set; } = [];
    public List<DrillStratum> Strata { get; set; } = [];
    public int EndDword { get; set; }
}

/// <summary>Геологическая граница слоёв в скважине ЛИРА.</summary>
public sealed class DrillInterface
{
    public float ElevationZ { get; set; }
    public float F1 { get; set; }
    public int IgeId { get; set; }
    public int Flags { get; set; } = -1;
    public int ExtraCnt { get; set; }
    public List<int> ExtraDwords { get; set; } = [];
}

/// <summary>Пласт грунта в скважине ЛИРА.</summary>
public sealed class DrillStratum
{
    public int IgeId { get; set; }
    public float AbsoluteZ { get; set; }
    public float CumulativeDepth { get; set; }
    public float Thickness { get; set; }
}

/// <summary>Нагрузка / контур фундамента в формате ЛИРА-ГРУНТ (давление в тс/м²).</summary>
public sealed class SoilLoad
{
    public int Id { get; set; }
    public float Pressure { get; set; }
    public float ZBase { get; set; }
    public float Flt0 { get; set; }
    public float Flt1 { get; set; }
    public float Flt2 { get; set; }
    public float Flt3 { get; set; }

    /// <summary>Побитовое целое значение поля Flt3 (в ЛИРА-ГРУНТ: 1 — элементарный КЭ, 0 — обобщённая/ручная область).</summary>
    public uint Flt3Bits
    {
        get => BitConverter.SingleToUInt32Bits(Flt3);
        set => Flt3 = BitConverter.UInt32BitsToSingle(value);
    }

    public float Width { get; set; }
    public float Length { get; set; }

    public float BaseX { get; set; }
    public float BaseY { get; set; }

    public short ShortVal { get; set; }
    public uint U1 { get; set; }
    public uint U2 { get; set; }
    public uint U3 { get; set; }
    public uint U4 { get; set; }
    public uint U5 { get; set; }
    public uint[] FDwords { get; set; } = new uint[3];

    public List<ContourPoint> Points { get; set; } = [];
    public List<int> SubItems { get; set; } = [];

    /// <summary>Вершины контура в глобальной системе координат (BaseX + px, BaseY + py).</summary>
    public IEnumerable<ContourPoint> GlobalPoints =>
        Points.Select(p => new ContourPoint(BaseX + p.X, BaseY + p.Y));
}

/// <summary>Точка контура нагрузки в формате SLD.</summary>
public readonly record struct ContourPoint(float X, float Y);
