using CSground.Calculations.Subgrade;
using CSground.Domain;
using CSground.Interpolation;
using CSground.Geometry;

namespace CSground.Calculations.Sp22;

/// <summary>Параметры слоя, требующие проверки на расчётной вертикали. Отметки в метрах.</summary>
public sealed record SoilInputIssue(string Foundation, Point2d Point, int IgeId, string Layer,
    double Top, double Bottom, string[] Properties);

public sealed class GroundInputException(string key) : Exception(key)
{
    public ContactIssue? ContactError { get; init; }
    internal VirtualLayer? FailedLayer { get; init; }
    internal bool BoundaryOnly { get; init; }
    internal string? FailedProperty { get; init; }
    public IReadOnlyList<SoilInputIssue> SoilIssues { get; internal set; } = [];

    public ValidationIssue Issue { get; } = new(ValidationSeverity.Error, key, key);
}

/// <summary>Модель послойного суммирования осадок.</summary>
public enum SettlementModel
{
    /// <summary>СП 22.13330 (п. 5.6.31, β = 0.8, критерий Hc 50% / 20%).</summary>
    Sp22 = 0,
    /// <summary>В. Г. Федоровский, С. Г. Безволев (2000): структурная прочность pc = R·σzg + Δpc, переменный β(z), Hc 10% или кровля скалы.</summary>
    FedorovskyBezvolev = 1
}

/// <summary>Подтверждённая схема однородной подготовки выбранного фундамента по п. 5.6.7.</summary>
public enum PreparationMaterial { Unspecified, Concrete, CrushedStone }

public sealed record Sp22Options(int Method = 1, bool TabulatedStrength = false, double EeRatio = 5,
    double PitMargin = 0, int Grid = 11, double Step = .2, PasternakSettings? Pasternak = null,
    int? ReactionsFrom = null, SettlementModel SettlementModel = SettlementModel.Sp22,
    SubgradeFormula BedFormula = SubgradeFormula.Pasternak)
{
    /// <summary>Выбранные котлованы площадки. Без выбора действует прямоугольник с отступом.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int[]? PitIds { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? VariantId { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ContactAtPreparation { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public PreparationMaterial Preparation { get; init; }

    /// <summary>Средневзвешенный удельный вес грунта сбоку для R, кН/м³, с учётом воды.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? SideGamma { get; init; }

    /// <summary>Дополнительное давление по контурам обратной засыпки на уровне контакта, кПа.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? BackfillKpa { get; init; }

    /// <summary>Шаг дискретизации в плане, м. Включает автоматический режим вместо ручного q.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? BackfillStep { get; init; }

    /// <summary>Сплошная равномерная нагрузка по п. 5.6.39, кПа.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? UniformKpa { get; init; }
}

/// <summary>Пустые C1, C2 — расчёт по слоям. Пустой E плиты — жёсткий штамп.</summary>
public sealed record PasternakSettings(double? C1 = null, double? C2 = null, double? PlateEMPa = null,
    double PlateNu = .2, double? Thickness = null, double Padding = 6,
    bool AllowLiftOff = true, bool IterateReactions = false, bool CoupledNeighbors = false,
    int BedMode = 2, int MaxIterations = 15, double Tolerance = 1e-3, double Relaxation = .6);

public sealed record PasternakNode(double X, double Y, double Wmm, double? ContactKpa, double ReactionKn,
    double AppliedKn, double Area, double BackgroundMm,
    double? PlateWmm = null, double GapMm = 0, bool InContact = true);
public sealed record PasternakCell(int A, int B, int C, bool Plate, double C1, double C2);
public sealed record PasternakReport(PasternakNode[] Nodes, PasternakCell[] Cells, double AppliedKn,
    double InsideKn, double OutsideKn, double ContactKn, double Balance, double Residual,
    double PaddingM, double DomainChange, double MeanWmm, double TiltX, double TiltY,
    double MomentBalance = 0, double LiftOffRatio = 0, int ContactIterations = 1,
    int OuterIterations = 1, double OuterResidual = 0, bool Converged = true,
    bool LiftOffEnabled = false, int BedMode = 2, bool CoupledSite = false,
    SoilDepthProfileRow[]? DepthProfile = null);

public sealed record StressRow(double Z, double H, double SigmaG, double SigmaP, double SigmaY,
    double E, double Nu, double SiMm, double MeanP);

public sealed record Resistance(double R, double P, double Min, double Edge, double Max,
    bool MeanOk, bool EdgeOk, bool CornerOk, bool FullContact,
    double Gamma1, double Gamma2, double K, double Kz, double D1, double Db,
    double GammaBelow, double GammaAbove, double Phi, double Cohesion, double Mg, double Mq, double Mc);

/// <summary>Одна вертикаль. Отметки в м, напряжения и модули в кПа. УГВ задаёт гидростатическое приближение.</summary>
public sealed class Sp22Column(VirtualBorehole bore, double fl, double dl, double nl, Sp22Options options)
{
    internal const double Water = 9.81;
    VirtualLayer Layer(double elevation) => bore.Layers.FirstOrDefault(l => l.AbsTop + 1e-7 >= elevation && l.AbsBot + 1e-8 < elevation)
        ?? throw new GroundInputException("GroundCalcDepth");

    static GroundInputException Invalid(VirtualLayer layer, string key, bool boundaryOnly = false) =>
        new("GroundCalcSoil") { FailedLayer = layer, FailedProperty = key, BoundaryOnly = boundaryOnly };

    static double HalfDepth(double width) => width < 10 ? width / 2 : 4 + .1 * width;

    // Неизвестную Hc не подменяем глубиной скважины. За минимумом проверяем только
    // слой, до которого действительно дошёл расчёт, включая проверку E на границе.
    internal IEnumerable<SoilInputIssue> Diagnose(GroundFoundation foundation, Point2d point,
        double width, int? soil, GroundInputException? error)
    {
        bool resistance = soil.HasValue;
        double h = resistance ? HalfDepth(width) : Math.Min(10, HalfDepth(width));
        var baseLayer = bore.Layers.FirstOrDefault(l => l.AbsTop >= fl && l.AbsBot < fl);
        if (error?.FailedLayer is { } original && !bore.Layers.Contains(original) && error.FailedProperty is string property)
            yield return new(foundation.Name, point, original.IgeId, original.Name, original.AbsTop, original.AbsBot, [property]);
        foreach (var layer in bore.Layers)
        {
            bool above = !(resistance && options.SideGamma.HasValue) && layer.AbsTop > fl + 1e-8 && layer.AbsBot < (resistance ? dl : nl) - 1e-8;
            bool below = layer.AbsTop > fl - h + 1e-8 && layer.AbsBot < fl - 1e-8;
            bool failed = layer == error?.FailedLayer;
            if (failed && error?.BoundaryOnly == false && layer.AbsBot < fl - 1e-8) below = true;
            if (!above && !below && !failed) continue;
            bool rock = below && !resistance && options.SettlementModel == SettlementModel.FedorovskyBezvolev &&
                layer.AbsTop < fl - 1e-8 && layer.Props.GetValueOrDefault("E") > 100;
            var keys = new List<string>();
            void Require(string key)
            {
                if (!layer.Props.TryGetValue(key, out double value) || !double.IsFinite(value) ||
                    value < 0 || (key is "RoII" or "E" && value == 0) || (key == "Nu" && value >= .5))
                    keys.Add(key);
            }
            if (above || (below && !rock)) Require("RoII");
            if (below && resistance)
            {
                if (layer == baseLayer && soil is < 1 or > 8) keys.Add("GroundTypeIdx");
                Require("FiII");
                Require("CII");
            }
            else if (below)
            {
                Require("E");
                Require("Nu");
            }
            if (failed && error?.FailedProperty is { } key && !keys.Contains(key)) keys.Add(key);
            if (keys.Count > 0)
                yield return new(string.IsNullOrWhiteSpace(foundation.Name) ? $"#{foundation.Id}" : foundation.Name,
                    point, layer.IgeId, layer.Name, layer.AbsTop, layer.AbsBot, keys.ToArray());
            if (rock) yield break;
        }
    }

    static double Read(VirtualLayer l, string key, bool boundaryOnly = false) =>
        l.Props.TryGetValue(key, out var v) && double.IsFinite(v) ? v : throw Invalid(l, key, boundaryOnly);

    double Integral(double top, double bottom, string key)
    {
        if (top <= bottom) return 0;
        double sum = 0;
        while (top > bottom + 1e-8)
        {
            var l = Layer(top);
            double end = Math.Max(bottom, l.AbsBot);
            double value = Read(l, key);
            if (value < 0 || key == "RoII" && value <= (bore.Wl > end ? Water : 0)) throw Invalid(l, key);
            sum += value * (top - end);
            top = end;
        }
        return sum;
    }

    double Weight(double top, double bottom)
    {
        double wet = bore.Wl is double wl ? Math.Max(0, Math.Min(wl, top) - bottom) : 0;
        double result = Integral(top, bottom, "RoII") - Water * wet;
        if (result < 0) throw new GroundInputException("GroundCalcSoil");
        return result;
    }

    public Resistance Check(GroundFoundation f, GroundStructure structure, double width, int soil,
        double p, double min, double edge, double max, bool lift)
    {
        double depth = dl - fl, h = HalfDepth(width);
        if (depth < 0 || soil is < 1 or > 8) throw new GroundInputException("GroundCalcSoil");
        double below = Weight(fl, fl - h) / h, above = options.SideGamma ?? (depth > 0 ? Weight(dl, fl) / depth : below);
        if (!double.IsFinite(above)) throw new GroundInputException("GeoOverburden");
        double phi = Integral(fl, fl - h, "FiII") / h, c = Integral(fl, fl - h, "CII") / h;
        if (phi > 45 || above <= 0 || below <= 0) throw new GroundInputException("GroundCalcSoil");
        double? ratio = structure.FlexType == 1 ? structure.Length / structure.Height : null;
        if (structure.FlexType == 1 && !(ratio > 0 && double.IsFinite(ratio.Value))) throw new GroundInputException("GroundCalcGeometry");
        var (g1, g2) = Sp22Tables.Conditions(soil, ratio);
        var (mg, mq, mc) = Sp22Tables.M(phi);
        double k = options.TabulatedStrength ? 1.1 : 1, kz = width < 10 ? 1 : 8 / width + .2;
        double db = 0, d1 = depth;
        if (f.Basement)
        {
            if (!(f.Db >= 0)) throw new GroundInputException("GroundCalcGeometry");
            db = Math.Min(2, f.Db.Value);
            if (f.Kind != GroundFoundationKind.Raft)
            {
                if (!(f.Hs >= 0 && f.Hcf >= 0 && f.Ycf > 0)) throw new GroundInputException("GroundCalcGeometry");
                d1 = f.Hs.Value + f.Hcf.Value * f.Ycf.Value / above;
                if (d1 > depth) { d1 = depth; db = 0; }
            }
        }
        double r = g1 * g2 / k * (mg * kz * width * below + mq * d1 * above + (mq - 1) * db * above + mc * c);
        return new(r, p, min, edge, max, p <= r, edge <= 1.2 * r, max <= 1.5 * r, !lift && min >= 0,
            g1, g2, k, kz, d1, db, below, above, phi, c, mg, mq, mc);
    }

    /// <summary>Проверка по п. 5.6.25 на кровлях внутри Hc. Напряжения берём на границах расчётных интервалов.</summary>
    internal WeakLayerCheck CheckWeakLayers(GroundFoundation f, GroundStructure structure,
        IReadOnlyList<GroundIge> soils, List<StressRow> rows, double width, double length,
        double force, Func<double, double> ownStress, CancellationToken token)
    {
        var results = new List<WeakLayerRow>();
        var above = new List<(double Phi, double C)>();
        bool unknown = false;
        int index = 0;
        foreach (var layer in bore.Layers)
        {
            token.ThrowIfCancellationRequested();
            if (layer.AbsBot >= fl - 1e-8) continue;
            double z = Math.Max(0, fl - layer.AbsTop);
            if (z >= rows[^1].Z - 1e-8) break;
            bool known = layer.Props.TryGetValue("FiII", out double phi) && phi is >= 0 and <= 45;
            known &= layer.Props.TryGetValue("CII", out double c) && c >= 0 && double.IsFinite(c);
            // Сравниваем со всеми вышележащими слоями. При встречном изменении φ и c
            // вывод о прочности зависит от нормального напряжения и требует оценки инженера.
            bool weaker = known && above.Any(a => a.Phi >= phi && a.C >= c && (a.Phi > phi || a.C > c));
            bool mixed = known && !weaker && above.Any(a => a.Phi > phi || a.C > c);
            if (known) above.Add((phi, c));
            else unknown = true;
            if (z <= 1e-8 || !(weaker || mixed || unknown)) continue;

            while (index < rows.Count && rows[index].Z < z - 1e-8) index++;
            if (index == rows.Count || Math.Abs(rows[index].Z - z) > 1e-8)
                return new(WeakStatus.Missing, results.ToArray());
            var stress = rows[index];
            double local = ownStress(z);
            double total = stress.SigmaP - stress.SigmaY + stress.SigmaG;
            var row = new WeakLayerRow(layer.IgeId, layer.Name, stress.Z, layer.AbsTop, stress.SigmaP,
                stress.SigmaY, stress.SigmaG, local, force, total, null, null, WeakStatus.Missing, null);
            try
            {
                if (!known || (!weaker && unknown)) throw new GroundInputException("GeoWeakStrength");
                double a = (length - width) / 2;
                double bz = Math.Sqrt(force / local + a * a) - a;
                if (!(local > 0 && bz > 0 && double.IsFinite(bz + total)))
                    throw new GroundInputException("GroundCalcLoad");
                row = row with { Bz = bz };
                int group = soils.FirstOrDefault(t => t.Id == layer.IgeId)?.GroundTypeIdx ?? 0;
                // Ручное γ′ относится только к интервалу от DL до контакта. Ниже контакта учитываем проектную колонку.
                double depth = dl - fl;
                if (options.SideGamma is <= 0 ||
                    (depth > 0 && options.SideGamma == null && (options.BackfillStep.HasValue ||
                        options.BackfillKpa.HasValue || dl > bore.ZTop + 1e-7)))
                    throw new GroundInputException("GeoOverburden");
                double side = options.SideGamma is double gamma
                    ? gamma * depth + Weight(fl, layer.AbsTop) : Weight(dl, layer.AbsTop);
                var conditional = new Sp22Column(bore, layer.AbsTop, dl, nl,
                    options with { SideGamma = side / (depth + z) });
                var resistance = conditional.Check(f, structure, bz, group, total, total, total, total, false);
                if (!double.IsFinite(resistance.R)) throw new GroundInputException("GroundCalcSoil");
                // П. 5.6.8. Для рыхлых песков положительный запас по (5.7)
                // сам по себе не подтверждает сопротивление без штамповых испытаний.
                bool loose = group == 5;
                row = row with
                {
                    Rz = resistance.R,
                    Status = mixed ? WeakStatus.Review : !resistance.MeanOk ? WeakStatus.Failed :
                        loose ? WeakStatus.Review : WeakStatus.Passed,
                    Issue = loose ? mixed ? "GeoLooseMixed" : "GeoLooseSand" : null
                };
            }
            catch (GroundInputException ex)
            {
                row = row with { Issue = ex.Message };
            }
            results.Add(row);
        }
        var status = results.Any(r => r.Status == WeakStatus.Failed) ? WeakStatus.Failed :
            results.Any(r => r.Status == WeakStatus.Missing) ? WeakStatus.Missing :
            results.Any(r => r.Status == WeakStatus.Review) ? WeakStatus.Review :
            results.Count == 0 ? WeakStatus.NotApplicable : WeakStatus.Passed;
        return new(status, results.ToArray());
    }

    public List<StressRow> Settle(double width, double p, Func<double, double> stress, Func<double, double> pit,
        Action<BaseStress>? captureBase = null)
    {
        if (!(width > 0 && options.Step > 0 && options.EeRatio > 0 && nl >= fl && dl >= fl))
            throw new GroundInputException("GroundCalcGeometry");
        bool fbModel = options.SettlementModel == SettlementModel.FedorovskyBezvolev;
        double minimum = Math.Min(10, HalfDepth(width));
        var original = bore.NaturalColumn is { } source ? new Sp22Column(source, fl, dl, nl, options) : this;
        double removed = original.Weight(Math.Min(dl, nl), fl);
        double z = 0, prevP = stress(0), prevY = pit(0) * removed, prevG = original.Weight(nl, fl);
        captureBase?.Invoke(new(fl, prevG, prevP, prevY));
        double pRef = Math.Max(1e-6, Math.Max(p, prevP));
        var rows = new List<StressRow>();
        double? weakBottom = null;
        while (true)
        {
            var l = Layer(fl - z);
            double eMpa = Read(l, "E");
            double e = eMpa * 1000, nu = Read(l, "Nu");
            if (e <= 0 || nu < 0 || nu >= .5) throw Invalid(l, e <= 0 ? "E" : "Nu");
            // В модели Федоровского–Безволева (с. 279) сжимаемая толща ограничивается кровлей скалы (E > 100 МПа).
            if (fbModel && eMpa > 100 && rows.Count > 0) return rows;

            double bottom = fl - l.AbsBot;
            double end = Math.Min(bottom, z + Math.Min(options.Step, .4 * width));
            if (z < minimum) end = Math.Min(end, minimum);
            if (bottom - end < 1e-8) end = bottom;
            if (end <= z || rows.Count >= 100000) throw new GroundInputException("GroundCalcDepth");
            double g = original.Weight(nl, fl - end), sp = stress(end);
            bool stop = false;
            if (fbModel)
            {
                if (end >= minimum && sp <= .1 * g)
                {
                    if (z >= minimum && prevP > .1 * prevG && sp <= .1 * g)
                    {
                        double low = z, high = end;
                        for (int i = 0; i < 18; i++)
                        {
                            double mid = (low + high) / 2;
                            if (stress(mid) > .1 * original.Weight(nl, fl - mid)) low = mid; else high = mid;
                        }
                        end = high; g = original.Weight(nl, fl - end); sp = stress(end);
                    }
                    stop = true;
                }
            }
            else if (end >= minimum && (weakBottom != null || sp <= .5 * g))
            {
                double criterion = weakBottom == null ? .5 : .2;
                if (z >= minimum && prevP > criterion * prevG && sp <= criterion * g)
                {
                    double low = z, high = end;
                    for (int i = 0; i < 18; i++)
                    {
                        double mid = (low + high) / 2;
                        if (stress(mid) > criterion * original.Weight(nl, fl - mid)) low = mid; else high = mid;
                    }
                    end = high; g = original.Weight(nl, fl - end); sp = stress(end);
                }
                if (weakBottom == null)
                {
                    var atLimit = bottom - end < 1e-8 ? Layer(fl - end) : l;
                    if (Read(atLimit, "E", boundaryOnly: true) <= 7) weakBottom = fl - atLimit.AbsBot;
                }
                stop = weakBottom == null || end >= weakBottom || sp <= .2 * g;
            }

            double sy = removed * pit(end), h = end - z, mean = (prevP + sp) / 2, unload = (prevY + sy) / 2;
            double siMm;
            if (fbModel)
            {
                // Федоровский–Безволев (2000), ф. (4)–(8): переменный β(z) и билинейная структурная прочность pc = R·σzg + Δpc.
                double gMid = 0.5 * (prevG + g);
                double deltaPc = l.Props.TryGetValue("DeltaPc", out var dpc) && double.IsFinite(dpc) && dpc >= 0 ? dpc : 0.0;
                double structR = l.Props.TryGetValue("StructuralR", out var sr) && double.IsFinite(sr) && sr > 0 ? sr : 1.0;
                double pc = structR * gMid + deltaPc;
                double sigma0 = Math.Max(0.0, gMid - unload);
                double sigmaZ = sigma0 + mean;
                double mu = 1.0 / options.EeRatio;
                double strain = sigmaZ <= pc
                    ? mu * mean
                    : sigma0 >= pc
                        ? mean
                        : (sigmaZ - pc) + mu * (pc - sigma0);
                double betaC = (1 - 2 * nu) * (1 + nu) / (1 - nu);
                double betaU = 1 + nu * (1 - 2 * nu) / 3.0;
                double alpha = Math.Clamp(mean / pRef, 0.0, 1.0);
                double beta = betaC + Math.Sqrt(Math.Max(0.0, 1.0 - alpha * alpha)) * (betaU - betaC);
                siMm = 1000.0 * beta * h * strain / e;
            }
            else
            {
                double strain = p <= removed || mean <= unload ? mean / options.EeRatio : mean - unload + unload / options.EeRatio;
                siMm = 800 * h * strain / e;
            }
            rows.Add(new(end, h, g, sp, sy, e, nu, siMm, mean));
            if (stop) return rows;
            z = end; prevP = sp; prevY = sy; prevG = g;
        }
    }

    public static double Tilt(IReadOnlyList<StressRow> rows, double moment, double side, double other)
    {
        double d = rows.Sum(r => r.MeanP * r.H * (1 - r.Nu * r.Nu) / r.E) / rows.Sum(r => r.MeanP * r.H);
        return d * Sp22Tables.Ke(Math.Max(side / other, other / side), side >= other) * moment / Math.Pow(side / 2, 3);
    }
}
