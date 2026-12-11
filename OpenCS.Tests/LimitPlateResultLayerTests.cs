using System.IO;
using System.Windows.Media.Media3D;
using CScore.Fem;
using OpenCS.Services.Limit;
using OpenCS.Utilites;
using OpenCS.ViewModels.FemResult;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Слой «Схема излома» результата МПР: цвета и толщины линий, скрытие мелких, штрих линий пользователя,
/// анимация механизма (закон хода, наибольший прогиб 5 % габарита), итог и пояснения.</summary>
[Collection("Loc language")]
public sealed class LimitPlateResultLayerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), $"opencs_limit_layer_{Guid.NewGuid():N}");

    public LimitPlateResultLayerTests() => Loc.SetLanguage("ru-RU");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    static FemLimitLineSummary Line(int sign, double rot, double share, params double[][] pts) =>
        new() { Sign = sign, MeanRotation = rot, MaxRotation = rot, WorkShare = share, Length = 1, Points = [.. pts] };

    [Fact]
    public void Strokes_ColorThicknessMinorDashed()
    {
        var summary = new FemPlateLimitSummary
        {
            Plates =
            [
                new FemLimitPlateSummary
                {
                    Tag = "P1", Lambda = 2, ReferenceQ = 10,
                    Lines =
                    [
                        Line(1, 0.4, 0.6, [0, 0, 0], [3, 3, 0]),
                        Line(-1, 0.1, 0.3, [0, 6, 0], [6, 6, 0]),
                        Line(1, 0.05, 0.0005, [1, 0, 0], [2, 0, 0]),
                    ],
                    UserLines = [Line(1, 0, 0, [0, 0, 0], [2, 0, 0])],
                    Mechanism = new FemLimitMechanism
                    {
                        Points = [[0, 0, 0], [6, 0, 0], [3, 3, 0]], Triangles = [[0, 1, 2]], W = [0, 0, 1], Down = [0, 0, -1], Span = 6,
                    },
                },
            ],
        };
        var layer = new LimitPlateResultLayer(new FemAnalysis { Tag = "МПР" }, summary);
        Assert.Equal("МПР: Предельная нагрузка 20,0 кПа (λ = 2,00 к эталону), оценка сверху", layer.Headline);
        Assert.Equal(3, layer.Strokes.Count);                                 // мелкая (0,05 %) скрыта
        Assert.Equal(LimitPlateResultLayer.BottomColor, layer.Strokes[0].Color);
        Assert.Equal(LimitPlateResultLayer.MaxThickness, layer.Strokes[0].Thickness);
        Assert.Equal(LimitPlateResultLayer.TopColor, layer.Strokes[1].Color);
        Assert.Equal(1.5 + 4.5 * 0.25, layer.Strokes[1].Thickness, 9);
        Assert.True(layer.Strokes[2].Dashed);
        Assert.Equal(5, layer.Strokes[2].Segments.Count);                      // 2 м → 5 черт
        Assert.Contains("доля работы 60,0 %", layer.Strokes[0].Tip);
        Assert.Contains("Красные — пролётные", layer.Details);

        Assert.Equal(0, LimitPlateResultLayer.Stroke(0), 12);
        Assert.Equal(0.5, LimitPlateResultLayer.Stroke(1), 12);
        Assert.Equal(1, LimitPlateResultLayer.Stroke(2.2), 12);
        Assert.Equal(0.5, LimitPlateResultLayer.Stroke(3.5), 12);             // следующий цикл
        Assert.Equal(-0.3, layer.MechanismPositions(1)[2].Z, 12);              // 5 % от 6 м
        Assert.Equal(-0.15, layer.MechanismPositions(0.5)[2].Z, 12);
        Assert.Equal([0, 1, 2], layer.MechanismIndices().ToArray());
    }

    /// <summary>Линии схемы пользователя — свои цвета (фиолетовые пролётные, зелёные опорные), не как у автопоиска.</summary>
    [Fact]
    public void UserLines_OwnColors()
    {
        var summary = new FemPlateLimitSummary
        {
            Plates =
            [
                new FemLimitPlateSummary
                {
                    Tag = "P1", Lambda = 2, ReferenceQ = 10,
                    Lines = [Line(1, 0.4, 0.6, [0, 0, 0], [3, 3, 0])],
                    UserLines = [Line(1, 0.1, 0.5, [0, 0, 0], [2, 0, 0]), Line(-1, 0.1, 0.5, [0, 6, 0], [6, 6, 0])],
                },
            ],
        };
        var layer = new LimitPlateResultLayer(new FemAnalysis { Tag = "МПР" }, summary);
        var user = layer.Strokes.Where(s => s.Dashed).ToList();
        Assert.Equal(2, user.Count);
        Assert.Contains(user, s => s.Color == LimitPlateResultLayer.UserBottomColor);
        Assert.Contains(user, s => s.Color == LimitPlateResultLayer.UserTopColor);
        Assert.DoesNotContain(user, s => s.Color == LimitPlateResultLayer.BottomColor || s.Color == LimitPlateResultLayer.TopColor);
        Assert.Contains("линия пользователя, опорная", user.Single(s => s.Color == LimitPlateResultLayer.UserTopColor).Tip);
        Assert.Contains("фиолетовые пролётные", layer.Details);
    }

    [Fact]
    public void MechanismPositions_RespectDeformScalePercent()
    {
        var summary = new FemPlateLimitSummary
        {
            Plates =
            [
                new FemLimitPlateSummary
                {
                    Tag = "P1", Lambda = 2, ReferenceQ = 10,
                    Mechanism = new FemLimitMechanism
                    {
                        Points = [[0, 0, 0], [6, 0, 0], [3, 3, 0]], Triangles = [[0, 1, 2]], W = [0, 0, 1], Down = [0, 0, -1], Span = 6,
                    },
                },
            ],
        };
        var layer = new LimitPlateResultLayer(new FemAnalysis { Tag = "МПР" }, summary);

        Assert.Equal(100, layer.DeformScalePercent);
        Assert.Equal(-0.3, layer.MechanismPositions(1)[2].Z, 12);
        layer.DeformScalePercent = 200;
        Assert.Equal(-0.6, layer.MechanismPositions(1)[2].Z, 12);
        Assert.Equal(-0.3, layer.MechanismPositions(0.5)[2].Z, 12);
        layer.DeformScalePercent = 0;
        Assert.Equal(0, layer.MechanismPositions(1)[2].Z, 12);
    }

    /// <summary>Шарнирно опёртый квадрат 6 × 6 м из мастера: конверт — 4 пролётные диагонали, прогиб 0,3 м в центре.</summary>
    [Fact]
    public async Task FromSchema_Envelope()
    {
        var (db, schema, analysis) = await FemPlateLimitBuilderTests.Wizard(_dir, FemPlateLimitBuilderTests.Square("pinned"));
        using var _ = db;
        var data = FemLimitSchemaData.Load(db, schema.Id, analysis);
        var s = FemPlateLimitRunner.Solve(data, analysis, new FemPlateLimitParams { H = 0.5 });
        var layer = new LimitPlateResultLayer(analysis, s);
        Assert.True(layer.HasMechanism);
        Assert.All(layer.Strokes, st => Assert.Equal(LimitPlateResultLayer.BottomColor, st.Color));
        Assert.True(layer.Strokes.Count >= 4, $"линий {layer.Strokes.Count}");
        var pos = layer.MechanismPositions(1);
        double maxDrop = pos.Max(p => -p.Z);
        Assert.Equal(0.05 * 6, maxDrop, 6);
        var lowest = pos.MinBy(p => p.Z);
        Assert.Equal(3, lowest.X, 6);
        Assert.Equal(3, lowest.Y, 6);
    }
}
