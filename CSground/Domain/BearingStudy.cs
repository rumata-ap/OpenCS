using System.ComponentModel;

namespace CSground.Domain;

public enum BearingMaterial { Unknown, Sand, SiltySand, StableClay, SoundRock, WeatheredRock, HighlyWeatheredRock }
public enum Motion { Unknown, PlusX, MinusX, PlusY, MinusY }
public enum LoadFrame { Unknown, LocalActions, GlobalActions, LocalReactions, GlobalReactions }
public enum Answer { Unknown, Yes, No }
public enum SoilFamily { Unknown, Clay, Organic, OrganoMineral, Rock, Other }
public enum Combination { Unknown, Basic, Special, Earthquake }
public enum Inclusion { Unknown, Included, Separate, Absent }
public enum StageKind { Unknown, Service, Construction, OpenPit }
public enum ExceptionBasis { Unknown, Variability, StandardProject, Table511 }

/// <summary>Задание первой группы на одно сооружение. Ссылки на опоры по ID площадки.</summary>
public sealed class BearingStudy : INotifyPropertyChanged
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int Structure { get; set; }
    public int? Category { get; set; }
    public string CategorySource { get; set; } = "";
    public string Edition { get; set; } = "";
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Сброс подтверждения должен быть виден и в уже открытой таблице.</summary>
    public Answer UseException
    {
        get;
        set
        {
            if (field==value) return;
            field=value;
            PropertyChanged?.Invoke(this,new(nameof(UseException)));
        }
    }
    public Answer AllPressures { get; set; }
    public ExceptionBasis Basis { get; set; }
    public string Proof { get; set; } = "";
    public List<int> Members { get; set; } = [];
    public List<BearingStage> Stages { get; set; } = [];
    public List<BearingOverride> Overrides { get; set; } = [];
    public List<BearingSoil> Soils { get; set; } = [];
    public List<BearingCase> Cases { get; set; } = [];
    public List<BearingLoad> Loads { get; set; } = [];
}

public class BearingAnswers
{
    public string Stage { get; set; } = "";
    public string Source { get; set; } = "";
    public Answer Significant { get; set; }
    public Answer Slope { get; set; }
    public Answer NearbyPit { get; set; }
    public Answer SlowLayer { get; set; }
    public Answer Rock { get; set; }
    public Answer Reconstruction { get; set; }
    public Answer Weak { get; set; }
    public Answer Unstable { get; set; }
    public string Measures { get; set; } = "";
    public string OtherRule { get; set; } = "";
}

/// <summary>Пустые поля местной строки наследуются от стадии.</summary>
public sealed class BearingOverride : BearingAnswers
{
    public int Member { get; set; }
}

public sealed class BearingStage : BearingAnswers
{
    public StageKind Kind { get; set; }
    public Answer BeforeFill { get; set; }
    public Answer Special { get; set; }
    public Answer Seismic { get; set; }
    public Guid? Variant { get; set; }
    public Answer Natural { get; set; }
    public string Works { get; set; } = "";
    public string Water { get; set; } = "";
    public string Interaction { get; set; } = "";
    public string Contact { get; set; } = "";
    public BearingMaterial Material { get; set; }
    public double? Mu { get; set; }
}

public class BearingCase
{
    public string Stage { get; set; } = "";
    public string Case { get; set; } = "";
    public Combination Combination { get; set; }
    public string Duration { get; set; } = "";
    public string Factors { get; set; } = "";
    public string Source { get; set; } = "";
    public string Axes { get; set; } = "";
    public string Point { get; set; } = "";
    public LoadFrame Frame { get; set; }
    public double? OffsetX { get; set; }
    public double? OffsetY { get; set; }
    public double? Height { get; set; }
    public Answer StaticScheme { get; set; }
    public Inclusion FootWeight { get; set; }
    public Inclusion SoilWeight { get; set; }
    public Inclusion Uplift { get; set; }
    public Inclusion Active { get; set; }
    public Inclusion Passive { get; set; }
    public Inclusion Links { get; set; }
    public string Composition { get; set; } = "";
}

/// <summary>Согласованные действия в кН и кН·м. Complete подтверждает состав и точку приложения без отпора.</summary>
public sealed class BearingLoad : INotifyPropertyChanged
{
    public string Stage { get; set; } = "";
    public int Member { get; set; }
    public string Case { get; set; } = "";
    public double? N { get; set; }
    public double? Qx { get; set; }
    public double? Qy { get; set; }
    public double? Mx { get; set; }
    public double? My { get; set; }
    public double? Mz { get; set; }
    public Motion Direction { get; set; }
    public double? ActiveForce { get; set; }
    public double? ActiveHeight { get; set; }
    public double? PassiveForce { get; set; }
    public double? PassiveHeight { get; set; }
    public string SideSource { get; set; } = "";
    public double? WaterPressure { get; set; }
    public Answer Horizontal { get; set; }
    public double? Phi { get; set; }
    public string PhiSource { get; set; } = "";
    public string PhiReason { get; set; } = "";
    public string Source { get; set; } = "";
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Сброс подтверждения должен быть виден и в уже открытой таблице.</summary>
    public Answer Complete
    {
        get;
        set
        {
            if (field==value) return;
            field=value;
            PropertyChanged?.Invoke(this,new(nameof(Complete)));
        }
    }
}

public sealed class BearingSoil
{
    public string Stage { get; set; } = "";
    public int? Member { get; set; }
    public string Layer { get; set; } = "";
    public SoilFamily Kind { get; set; }
    public double? Top { get; set; }
    public double? Bottom { get; set; }
    public string State { get; set; } = "";
    public string Bound { get; set; } = "";
    public double? Gamma { get; set; }
    public double? Phi { get; set; }
    public double? C { get; set; }
    public double? Cu { get; set; }
    public double? U { get; set; }
    public double? Sr { get; set; }
    public double? Cv { get; set; }
    public Answer Saturated { get; set; }
    public Answer Slow { get; set; }
    public double? Rc { get; set; }
    public string Source { get; set; } = "";
}
