using System.IO;
using CScore;
using CScore.ParametricRc;
using OpenCS.Services;
using OpenCS.Utilites;

namespace OpenCS.Tests;

/// <summary>
/// Временный проект для тестов подбора продольной арматуры (<c>rebar_design</c>):
/// файл SQLite на диске, материалы B25 и A500 (по четыре типа расчёта) и параметрическое
/// прямоугольное сечение 0,30×0,50 м с контурной раскладкой (углы Φ16, защитный слой 40 мм).
/// </summary>
static class RebarDesignTestProject
{
    /// <summary>Создаёт временный проект; вызывающий освобождает <c>Db</c> и удаляет <c>Path</c>.</summary>
    public static (DatabaseService Db, CrossSection Section, string Path) Create()
    {
        string path = Path.Combine(Path.GetTempPath(), $"opencs-rebar-design-{Guid.NewGuid():N}.db");
        var db = new DatabaseService(path);
        try
        {
            var section = CreateSection(db);
            return (db, section, path);
        }
        catch
        {
            db.Dispose();
            Delete(path);
            throw;
        }
    }

    /// <summary>Создаёт параметрическое сечение в открытом проекте.</summary>
    public static CrossSection CreateSection(DatabaseService db)
    {
        var concrete = Concrete();
        var rebar = Rebar();
        db.AddMaterial(concrete);
        db.AddMaterial(rebar);

        var definition = ParametricRcSectionDefinition.Rectangle(0.30, 0.50) with
        {
            ConcreteMaterialId = concrete.Id,
            LongitudinalMaterialId = rebar.Id,
            PerimeterRebar = new ParametricPerimeterRebar(0.016, 0.016, 0.04, 1, 1),
        };
        var section = new CrossSection();
        var generated = new ParametricRcSectionProjectService(db).GenerateAndSave(section, definition);
        if (generated.Diagnostics.Count != 0)
            throw new InvalidOperationException(string.Join("; ", generated.Diagnostics));
        return section;
    }

    /// <summary>Освобождает пул соединений SQLite и удаляет файл проекта после теста.</summary>
    public static void Delete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(path); } catch (IOException) { }
    }

    /// <summary>Бетон B25: характеристики для C, CL, N, NL — как в паритетных тестах НДМ.</summary>
    static Material Concrete() => new()
    {
        Tag = "B25", Type = MatType.Concrete, E = 30_000_000,
        MaterialChars =
        [
            new MaterialChars { Type = MatType.Concrete, TypeCalc = CalcType.C, Fc = -14500, Ft = 1050,
                E = 30_000_000, Ec1Red = -0.0015, Ec2 = -0.0035, Et1Red = 0.00008, Et2 = 0.00015,
                Ec0 = -0.002, Ec1 = -0.00029, Et0 = 0.0001, Et1 = 0.000021 },
            new MaterialChars { Type = MatType.Concrete, TypeCalc = CalcType.CL, Fc = -13050, Ft = 1050,
                E = 30_000_000, Ec1Red = -0.0015, Ec2 = -0.0035, Et1Red = 0.00008, Et2 = 0.00015,
                Ec0 = -0.002, Ec1 = -0.00029, Et0 = 0.0001, Et1 = 0.000021 },
            new MaterialChars { Type = MatType.Concrete, TypeCalc = CalcType.N, Fc = -18500, Ft = 1550,
                E = 30_000_000, Ec1Red = -0.0015, Ec2 = -0.0035, Et1Red = 0.00008, Et2 = 0.00015,
                Ec0 = -0.002, Ec1 = -0.00029, Et0 = 0.0001, Et1 = 0.000021 },
            new MaterialChars { Type = MatType.Concrete, TypeCalc = CalcType.NL, Fc = -18500, Ft = 1550,
                E = 17_857_142.86, Ec1Red = -0.0024, Ec2 = -0.0042, Et1Red = 0.00019, Et2 = 0.00027,
                Ec0 = -0.002, Ec1 = -0.00029, Et0 = 0.0001, Et1 = 0.000021 },
        ],
    };

    /// <summary>Арматура A500: физический предел текучести, характеристики для C, CL, N, NL.</summary>
    static Material Rebar() => new()
    {
        Tag = "A500", Type = MatType.ReSteelF, E = 200_000_000,
        MaterialChars =
        [
            new MaterialChars { Type = MatType.ReSteelF, TypeCalc = CalcType.C, Fc = -435000, Ft = 435000,
                E = 200_000_000, Ec2 = -0.0035, Et2 = 0.025 },
            new MaterialChars { Type = MatType.ReSteelF, TypeCalc = CalcType.CL, Fc = -435000, Ft = 435000,
                E = 200_000_000, Ec2 = -0.0035, Et2 = 0.025 },
            new MaterialChars { Type = MatType.ReSteelF, TypeCalc = CalcType.N, Fc = -500000, Ft = 500000,
                E = 200_000_000, Ec2 = -0.0035, Et2 = 0.025 },
            new MaterialChars { Type = MatType.ReSteelF, TypeCalc = CalcType.NL, Fc = -500000, Ft = 500000,
                E = 200_000_000, Ec2 = -0.0035, Et2 = 0.025 },
        ],
    };
}
