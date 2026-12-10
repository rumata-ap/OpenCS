using CScore;
using CScore.Design;
using OpenCS.Tasks;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Паритет общего критерия <see cref="NdmStrengthCheck"/> и пакетного обработчика
/// проверки прочности по НДМ: один и тот же алгоритм, одинаковые числа.
/// </summary>
public class NdmStrengthCheckParityTests
{
    static CrossSection BuildSection()
    {
        var c = new Material { Id = 1, Tag = "B25", Type = MatType.Concrete, E = 30_000_000 };
        c.MaterialChars =
        [
            new MaterialChars { Type = MatType.Concrete, TypeCalc = CalcType.C, Fc = -14500, Ft = 1050, E = 30_000_000,
                Ec1Red = -0.0015, Ec2 = -0.0035, Et1Red = 0.00008, Et2 = 0.00015,
                Ec0 = -0.002, Ec1 = -0.00029, Et0 = 0.0001, Et1 = 0.000021 },
            new MaterialChars { Type = MatType.Concrete, TypeCalc = CalcType.CL, Fc = -13050, Ft = 1050, E = 30_000_000,
                Ec1Red = -0.0015, Ec2 = -0.0035, Et1Red = 0.00008, Et2 = 0.00015,
                Ec0 = -0.002, Ec1 = -0.00029, Et0 = 0.0001, Et1 = 0.000021 },
            new MaterialChars { Type = MatType.Concrete, TypeCalc = CalcType.N, Fc = -18500, Ft = 1550, E = 30_000_000,
                Ec1Red = -0.0015, Ec2 = -0.0035, Et1Red = 0.00008, Et2 = 0.00015,
                Ec0 = -0.002, Ec1 = -0.00029, Et0 = 0.0001, Et1 = 0.000021 },
            new MaterialChars { Type = MatType.Concrete, TypeCalc = CalcType.NL, Fc = -18500, Ft = 1550, E = 17_857_142.86,
                Ec1Red = -0.0024, Ec2 = -0.0042, Et1Red = 0.00019, Et2 = 0.00027,
                Ec0 = -0.002, Ec1 = -0.00029, Et0 = 0.0001, Et1 = 0.000021 },
        ];
        var r = new Material { Id = 2, Tag = "A500", Type = MatType.ReSteelF, E = 200_000_000 };
        r.MaterialChars =
        [
            new MaterialChars { Type = MatType.ReSteelF, TypeCalc = CalcType.C, Fc = -435000, Ft = 435000,
                E = 200_000_000, Ec2 = -0.0035, Et2 = 0.025 },
            new MaterialChars { Type = MatType.ReSteelF, TypeCalc = CalcType.CL, Fc = -435000, Ft = 435000,
                E = 200_000_000, Ec2 = -0.0035, Et2 = 0.025 },
            new MaterialChars { Type = MatType.ReSteelF, TypeCalc = CalcType.N, Fc = -500000, Ft = 500000,
                E = 200_000_000, Ec2 = -0.0035, Et2 = 0.025 },
            new MaterialChars { Type = MatType.ReSteelF, TypeCalc = CalcType.NL, Fc = -500000, Ft = 500000,
                E = 200_000_000, Ec2 = -0.0035, Et2 = 0.025 },
        ];
        var concrete = new MaterialArea
        {
            Id = 1, Tag = "concrete", Category = AreaCategory.Region, Material = c, MaterialId = 1,
            DiagrammType = DiagrammType.L2,
            Hull = new Contour([-0.15, 0.15, 0.15, -0.15, -0.15], [-0.25, -0.25, 0.25, 0.25, -0.25], "outer"),
        };
        concrete.SetWKT();
        var bottom = new MaterialArea
        {
            Id = 2, Tag = "bottom", Category = AreaCategory.RebarGroup, Material = r, MaterialId = 2,
            DiagrammType = DiagrammType.L2,
            Fibers = [Fiber.CreatePoint(0.016, -0.1, -0.21), Fiber.CreatePoint(0.016, 0.1, -0.21)],
        };
        var top = new MaterialArea
        {
            Id = 3, Tag = "top", Category = AreaCategory.RebarGroup, Material = r, MaterialId = 2,
            DiagrammType = DiagrammType.L2,
            Fibers = [Fiber.CreatePoint(0.016, -0.1, 0.21), Fiber.CreatePoint(0.016, 0.1, 0.21)],
        };
        var section = new CrossSection { Areas = [concrete, bottom, top] };
        section.ResolveAndBuildDiagramms(0.85, pool: null, rebarDifferentialDiagram: false);
        return section;
    }

    [Fact]
    public void Evaluate_MatchesStrengthNdmBatchHandler()
    {
        var section = BuildSection();
        var item = new LoadItem { N = -500, Mx = -100, My = 0 };
        var settings = CalcSettings.Default;

        var direct = NdmStrengthCheck.Evaluate(section, item, CalcType.C, ten: false,
            settings.NewtonTolerance, settings.NewtonMaxIter, settings.NewtonDeltaH);
        var handler = StrengthNDMBatchHandler.Evaluate(section, item, CalcType.C, ten: false, settings);

        Assert.Equal(direct.Converged, handler.Converged);
        Assert.Equal(direct.StrengthOk, handler.StrengthOk);
        Assert.Equal(direct.ConcreteRatio, handler.ConcreteRatio, 8);
        Assert.Equal(direct.RebarRatio, handler.RebarRatio, 8);
    }
}
