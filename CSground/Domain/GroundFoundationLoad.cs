namespace CSground.Domain;

/// <summary>Нагрузка на фундамент в канонических единицах СИ (кН, кН·м, кПа).</summary>
public sealed class GroundFoundationLoad
{
    public int Id { get; set; }
    public int FoundationId { get; set; }
    public int Num { get; set; }
    public string Name { get; set; } = "";

    public double N { get; set; }
    public double Mx { get; set; }
    public double My { get; set; }
    public double Qx { get; set; }
    public double Qy { get; set; }
    public double Q { get; set; }

    public double Nc { get; set; }
    public double Mxc { get; set; }
    public double Myc { get; set; }
    public double Qxc { get; set; }
    public double Qyc { get; set; }

    /// <summary>Признак приложения нагрузки на уровне подошвы фундамента.</summary>
    public bool InFoot { get; set; }

    /// <summary>Признак определяющего сочетания нагрузок для расчёта поля контактных давлений и взаимовлияния.</summary>
    public bool IsGoverning { get; set; }

    /// <summary>Метаданные источника (например, ссылка на узел/элемент и загружение МКЭ).</summary>
    public string SourceMetaJson { get; set; } = "{}";
}
