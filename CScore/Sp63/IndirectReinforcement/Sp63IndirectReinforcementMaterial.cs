using System;
using System.Collections.Generic;
using System.Linq;
using CSmath;

namespace CScore.Sp63.IndirectReinforcement;

/// <summary>
/// Построение характеристик и диаграмм деформирования бетона с косвенным армированием
/// по Приложению И СП 63.13330.2018 (двухлинейная L2, трёхлинейная L3, криволинейная SP63).
/// </summary>
public static class Sp63IndirectReinforcementMaterial
{
    /// <summary>
    /// Возвращает клон <see cref="MaterialChars"/> бетона с характеристиками,
    /// пересчитанными по формулам (И.7)–(И.9), (И.11)–(И.12).
    /// Ветвь растяжения и начальный модуль упругости Eb сохраняются от исходного бетона.
    /// </summary>
    public static (MaterialChars Chars, Sp63IndirectReinforcementResult Result) CreateConfinedChars(
        MaterialChars baseConcrete,
        double muXy,
        double rsxyKpa)
    {
        if (baseConcrete is null) throw new ArgumentNullException(nameof(baseConcrete));
        if (baseConcrete.Type != MatType.Concrete)
            throw new ArgumentException("Косвенное армирование по прил. И применимо только к бетону.", nameof(baseConcrete));

        double rb = Math.Abs(baseConcrete.Fc);
        var result = Sp63IndirectReinforcementFormulas.Compute(
            rb, baseConcrete.Ec0, baseConcrete.Ec2, muXy, rsxyKpa);

        var chars = baseConcrete.Clone();
        chars.Tag = string.IsNullOrWhiteSpace(baseConcrete.Tag)
            ? $"Бетон с косвенным армированием (μxy={muXy:0.####})"
            : $"{baseConcrete.Tag} (косв. арм. μxy={muXy:0.####})";

        chars.Fc = -result.RbRed;
        chars.Ec0 = -result.EpsB0Red;
        chars.Ec2 = -result.EpsB2Red;

        // Трёхлинейная (п. 6.1.20): σb1 = 0.6·Rb,red, εb1 = σb1 / Eb.
        chars.Ec1 = baseConcrete.E > 0.0
            ? -(0.6 * result.RbRed / baseConcrete.E)
            : baseConcrete.Ec1 * (result.RbRed / rb);

        // Двухлинейная (п. 6.1.21): сохраняем Eb,red = Rb / εb1,red исходного бетона.
        chars.Ec1Red = baseConcrete.Ec1Red * (result.RbRed / rb);

        return (chars, result);
    }

    /// <summary>
    /// Строит двухлинейную диаграмму L2 бетона с косвенным армированием (п. И.3).
    /// </summary>
    public static Diagramm BuildL2(MaterialChars baseConcrete, double muXy, double rsxyKpa)
    {
        var (chars, _) = CreateConfinedChars(baseConcrete, muXy, rsxyKpa);
        var d = chars.D2L();
        return new Diagramm(
            d.Ic, d.It, DiagrammType.L2, MatType.Concrete,
            "Двухлинейная по прил.И СП63.13330 (бетон с косв. арм.)");
    }

    /// <summary>
    /// Строит трёхлинейную диаграмму L3 бетона с косвенным армированием (п. И.3).
    /// </summary>
    public static Diagramm BuildL3(MaterialChars baseConcrete, double muXy, double rsxyKpa)
    {
        var (chars, _) = CreateConfinedChars(baseConcrete, muXy, rsxyKpa);
        var d = chars.D3L();
        return new Diagramm(
            d.Ic, d.It, DiagrammType.L3, MatType.Concrete,
            "Трехлинейная по прил.И СП63.13330 (бетон с косв. арм.)");
    }

    /// <summary>
    /// Строит криволинейную диаграмму SP63 бетона с косвенным армированием (п. И.4):
    /// σ̂b = −Rb,red, ε̂b = −εb0,red, ν0 = Rb / Rb,red (формула И.13) для восходящей ветви.
    /// </summary>
    public static Diagramm BuildSp63(
        MaterialChars baseConcrete,
        double muXy,
        double rsxyKpa,
        double sp63EtaMin = 0.85)
    {
        var (chars, result) = CreateConfinedChars(baseConcrete, muXy, rsxyKpa);

        var dgr = SP63.DownBranch(chars, 1.0, sp63EtaMin, result.EpsB0Red);
        var xc = dgr[0];
        var yc = dgr[1];
        dgr = SP63.UpBranch(chars, 1.0, result.Nu0, result.EpsB0Red);
        xc.AddRange(dgr[0]);
        yc.AddRange(dgr[1]);

        var combined = xc.Select((x, i) => (x, y: yc[i])).OrderBy(p => p.x).ToList();
        var dedup = new List<(double x, double y)>();
        foreach (var p in combined)
        {
            if (dedup.Count == 0 || Math.Abs(p.x - dedup[^1].x) > 1e-14)
                dedup.Add(p);
        }

        var tens = new LSpline(
            new[] { 0.0, chars.Et1, chars.Et0, chars.Et2 },
            new[] { 0.0, 0.6 * chars.Ft, chars.Ft, chars.Ft });

        return new Diagramm(
            new CSpline(dedup.Select(p => p.x), dedup.Select(p => p.y)),
            tens,
            DiagrammType.SP63,
            MatType.Concrete,
            "Криволинейная по прил.И СП63.13330 (бетон с косв. арм.)");
    }
}
