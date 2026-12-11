using System.Windows.Media.Media3D;
using CScore.Fem;
using CSlimit.Frames;
using OpenCS.Services.Limit;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.FemResult;

/// <summary>Сводка, точки пластических шарниров и деформированная схема механизма в 3D-виде стержневой схемы.
/// Амплитуда деформации нормирована на 5 % диагонали габарита (как прогиб механизма у плит) и умножается
/// на <see cref="DeformScalePercent"/>; ход анимации — <see cref="LimitPlateResultLayer.Stroke"/>.</summary>
public sealed class FrameLimitResultLayer : ViewModelBase
{
    readonly IReadOnlyList<(Point3D Base, Vector3D Displacement)>[] _elements;
    readonly IReadOnlyList<Vector3D> _hingeDisplacements;
    readonly double _scaleBase;
    bool _animate = true;
    double _deformScalePercent = 100;

    public FrameLimitResultLayer(FemAnalysis analysis, FemFrameLimitSummary? summary)
    {
        AnalysisId = analysis.Id;
        ResultId = analysis.ResultId;
        Title = analysis.Tag;
        Report = summary == null ? Loc.S("FemFrameLimitStale") : string.Join(Environment.NewLine, summary.Describe());
        Hinges = summary?.Hinges
            .Select(h => (new Point3D(h.Position.X, h.Position.Y, h.Position.Z), h.Describe())).ToArray() ?? [];
        _hingeDisplacements = summary?.Hinges.Select(h => ToVector(h.Displacement)).ToArray()
            ?? [];
        _elements = summary?.Deformed
            ?.Where(e => e.Points.Count > 1)
            .Select(e => (IReadOnlyList<(Point3D Base, Vector3D Displacement)>)e.Points
                .Select(p => (ToPoint(p.Position), ToVector(p.Displacement))).ToArray())
            .ToArray() ?? [];
        HasDeformation = _elements.Length > 0;
        if (HasDeformation)
        {
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue, maxDisp = 0;
            foreach (var p in _elements.SelectMany(e => e))
            {
                minX = Math.Min(minX, p.Base.X); maxX = Math.Max(maxX, p.Base.X);
                minY = Math.Min(minY, p.Base.Y); maxY = Math.Max(maxY, p.Base.Y);
                minZ = Math.Min(minZ, p.Base.Z); maxZ = Math.Max(maxZ, p.Base.Z);
                maxDisp = Math.Max(maxDisp, p.Displacement.Length);
            }
            double diagonal = Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY) + (maxZ - minZ) * (maxZ - minZ));
            _scaleBase = maxDisp > 0 && diagonal > 0 ? LimitPlateResultLayer.DeformShare * diagonal / maxDisp : 0;
            HasDeformation = _scaleBase > 0;
        }
    }

    public int AnalysisId { get; }
    public int? ResultId { get; }
    public string Title { get; }
    public string Report { get; }
    public IReadOnlyList<(Point3D Point, string Tip)> Hinges { get; }
    /// <summary>Есть ли данные деформированной схемы (результат посчитан с перемещениями механизма).</summary>
    public bool HasDeformation { get; }

    /// <summary>Анимация формы механизма включена (выключена — наибольшая деформация сразу).</summary>
    public bool Animate { get => _animate; set { if (_animate == value) return; _animate = value; OnPropertyChanged(); } }

    /// <summary>Масштаб деформации, % от базовой амплитуды (5 % габарита); 0 — недеформированная схема.</summary>
    public double DeformScalePercent
    {
        get => _deformScalePercent;
        set
        {
            value = Math.Clamp(value, 0, 400);
            if (_deformScalePercent == value) return;
            _deformScalePercent = value;
            OnPropertyChanged();
        }
    }

    double Factor(double stroke) => stroke * (_deformScalePercent / 100) * _scaleBase;

    /// <summary>Точки деформированных ломаных КЭ парами на отрезки для хода <paramref name="stroke"/> (0…1).</summary>
    public Point3DCollection DeformedPoints(double stroke)
    {
        var pts = new Point3DCollection();
        double k = Factor(stroke);
        foreach (var element in _elements)
            for (int i = 1; i < element.Count; i++)
            {
                pts.Add(element[i - 1].Base + k * element[i - 1].Displacement);
                pts.Add(element[i].Base + k * element[i].Displacement);
            }
        return pts;
    }

    /// <summary>Точки шарниров на деформированной схеме для хода <paramref name="stroke"/>.</summary>
    public Point3DCollection HingePoints(double stroke)
    {
        double k = Factor(stroke);
        var pts = new Point3DCollection(Hinges.Count);
        for (int i = 0; i < Hinges.Count; i++)
            pts.Add(Hinges[i].Point + k * _hingeDisplacements[i]);
        return pts;
    }

    static Point3D ToPoint(FrameVector v) => new(v.X, v.Y, v.Z);
    static Vector3D ToVector(FrameVector v) => new(v.X, v.Y, v.Z);
}
