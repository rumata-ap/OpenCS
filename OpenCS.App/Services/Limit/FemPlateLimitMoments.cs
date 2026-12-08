using System.Collections.Concurrent;
using CScore;
using CScore.PlateRebar;
using CScore.ShellSimpl;
using CSlimit.Plates;

namespace OpenCS.Services.Limit;

/// <summary>Модель полосы для предельного момента: формулы СП 63 (п. 8.1.8–8.1.14) или НДМ полосы — как в упрощённых
/// проверках пластин ПС1.</summary>
public enum PlateLimitMomentModel { Formulas, Ndm }

/// <summary>
/// Предельные моменты сечения плиты при чистом изгибе (N = 0), кН·м/м, по полосе 1 м: m_x — от арматуры вдоль x слоёв,
/// m_y — вдоль y. Pos — растяжение грани −Z сечения (нижней при нормали вверх), Neg — грани +Z. Ряд грани — слои
/// с z &lt; 0 (низ) и z &gt; 0 (верх) по направлению (Zsx для x, Zsy для y); h₀ и a′ — по центру тяжести площади ряда.
/// Грань без арматуры даёт 0: бетонное сечение без арматуры пластического шарнира не образует.
/// </summary>
public static class FemPlateLimitMoments
{
    public static PlateMoments Compute(PlateSection section, IReadOnlyList<PlateRebarLayer> layers,
        Material concrete, Material rebar, CalcType calc, PlateLimitMomentModel model)
    {
        ArgumentNullException.ThrowIfNull(section);
        double h = section.H;
        var (xBot, xTop) = Rows(layers, l => l.Asx, l => l.Zsx, h);
        var (yBot, yTop) = Rows(layers, l => l.Asy, l => l.Zsy, h);
        var cc = concrete.GetChars(calc) ?? throw new InvalidOperationException($"У бетона «{concrete.Tag}» нет характеристик {calc}.");
        var rc = rebar.GetChars(calc) ?? throw new InvalidOperationException($"У арматуры «{rebar.Tag}» нет характеристик {calc}.");
        StripNdmAdapter? ndm = model == PlateLimitMomentModel.Ndm
            ? StripNdmAdapter.Create(section, concrete, rebar, calc, false, 1, 1, SigmaSCrcMethod.ReleasedConcrete8137)
            : null;

        double M(Row tension, Row compression, bool tensionTop)
        {
            if (tension.As < 1e-12) return 0;
            if (ndm != null)
            {
                Row top = tensionTop ? tension : compression, bot = tensionTop ? compression : tension;
                double zTop = top.As > 0 ? h / 2 - top.Cover : h / 2, zBot = bot.As > 0 ? -(h / 2 - bot.Cover) : -h / 2;
                // момент пластины: +M растягивает верх
                var r = ndm.Uls("", tensionTop ? 1.0 : -1.0, 0, 1.0, tensionTop, zTop, top.As, zBot, bot.As);
                return r.M_ult;
            }
            double aPrime = compression.As > 0 ? compression.Cover : 0;
            return ShellSimplSolver.ComputeStripUls(1.0, 0.0, h, h - tension.Cover, aPrime, tension.As, compression.As, cc, rc).M_ult;
        }

        return new PlateMoments(
            MxPos: M(xBot, xTop, false), MyPos: M(yBot, yTop, false),
            MxNeg: M(xTop, xBot, true), MyNeg: M(yTop, yBot, true));
    }

    /// <summary>Ряд арматуры грани: площадь, м²/м, и расстояние от его центра тяжести до своей грани, м.</summary>
    internal readonly record struct Row(double As, double Cover);

    static (Row Bottom, Row Top) Rows(IReadOnlyList<PlateRebarLayer> layers, Func<PlateRebarLayer, double> area,
        Func<PlateRebarLayer, double> z, double h)
    {
        double ab = 0, sb = 0, at = 0, st = 0;
        foreach (var l in layers)
        {
            double a = area(l);
            if (a <= 0) continue;
            if (z(l) <= 0) { ab += a; sb += a * (h / 2 + z(l)); }
            else { at += a; st += a * (h / 2 - z(l)); }
        }
        return (new Row(ab, ab > 0 ? sb / ab : 0), new Row(at, at > 0 ? st / at : 0));
    }
}

/// <summary>Кэш предельных моментов по отпечатку набора слоёв: на плиту — один расчёт на каждую комбинацию армирования.
/// Потокобезопасен (узоры режима Auto считаются параллельно).</summary>
public sealed class FemPlateLimitMomentCache(Material concrete, Material rebar, CalcType calc, PlateLimitMomentModel model)
{
    readonly ConcurrentDictionary<string, PlateMoments> _cache = new();
    int _computed;

    /// <summary>Число выполненных расчётов (различных комбинаций).</summary>
    public int Computed => _computed;

    public PlateMoments Get(PlateSection section, IReadOnlyList<PlateRebarLayer> layers) =>
        _cache.GetOrAdd($"{section.H:R}|{PlateRebarLayoutFingerprint.Compute(layers)}", _ =>
        {
            Interlocked.Increment(ref _computed);
            return FemPlateLimitMoments.Compute(section, layers, concrete, rebar, calc, model);
        });
}
