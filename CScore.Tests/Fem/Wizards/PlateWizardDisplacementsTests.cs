using CScore.Fem;
using CScore.Fem.Fields;
using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

/// <summary>Мастер плиты, подсрез 5: поля заданных смещений — JSON, проверки, замечания, генерация полей.</summary>
public class PlateWizardDisplacementsTests
{
    /// <summary>Плита 6×6, стороны свободны; колонны-стержни 400×400 (H = 3 вниз) в четырёх углах; загружения «Пост.» и «Осадка».</summary>
    static PlateWizardParams Plate(params PlateDisplacementParams[] displacements) => new()
    {
        MeshStepM = 0.5,
        Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = 6, B = 6 }, 0.5),
        ColumnGroups = [new() { Source = PlateColumnSource.Steps, Steps = new() { X0 = 0, Y0 = 0, StepsX = "6", StepsY = "6" }, HeightBelow = 3 }],
        LoadCases = [new() { Tag = "Пост.", Loads = [new() { Q = 5 }] }, new() { Tag = "Осадка", SelfWeight = false }],
        Displacements = [.. displacements],
    };

    static PlateDisplacementParams Settle(params PlateDisplacementPoint[] points) =>
        new() { Name = "Осадка C1", LoadCase = "осадка", Points = [.. points] };

    [Fact]
    public void Displacements_round_trip_in_json()
    {
        var p = Plate(Settle(new PlateDisplacementPoint { X = 0, Y = 0, Uz = -10 }, new() { X = 6, Y = 0, Z = -3, Ux = 1 }));
        p.Displacements[0].Method = PlateDisplacementMethod.Interpolate;
        p.Displacements[0].Origin = "результат: «Рама», «Пост.»";
        string json = FemWizardJson.Write(p);
        Assert.Equal(json, FemWizardJson.Write(FemWizardJson.Read<PlateWizardParams>(json)));
        Assert.Contains("\"displacements\"", json);
        Assert.Contains("\"method\": \"interpolate\"", json);
        var back = FemWizardJson.Read<PlateWizardParams>(json).Displacements[0];
        Assert.Null(back.Points[0].Z);
        Assert.Equal(-3, back.Points[1].Z);
    }

    [Fact]
    public void Validate_name_load_case_points_radius()
    {
        var bad = Settle();
        bad.Name = " ";
        bad.LoadCase = "Нет";
        bad.Radius = 0;
        var dup = Settle(new PlateDisplacementPoint { X = double.NaN });
        var p = Plate(Settle(new PlateDisplacementPoint { X = 0, Y = 0, Uz = -10 }), bad, dup);
        p.Displacements[2].Name = "осадка c1";
        var issues = PlateWizardValidator.Validate(p);
        Assert.DoesNotContain(issues, i => i.Path.StartsWith("displacements[0]", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Path == "displacements[1].name" && i.Key == "WizardErrPlateDispName");
        Assert.Contains(issues, i => i.Path == "displacements[1].loadCase" && i.Key == "WizardErrPlateDispLoadCase");
        Assert.Contains(issues, i => i.Path == "displacements[1].radius");
        Assert.Contains(issues, i => i.Path == "displacements[1].points" && i.Key == "WizardErrPlateDispPoints");
        Assert.Contains(issues, i => i.Path == "displacements[2].name");
        Assert.Contains(issues, i => i.Path == "displacements[2].points");
    }

    [Fact]
    public void Notes_point_without_support_nearby()
    {
        var p = Plate(Settle(new PlateDisplacementPoint { X = 0.1, Y = 0, Uz = -10 }, new() { X = 3, Y = 3, Uz = -5 }, new() { X = 6.3, Y = 5.9 }));
        var note = Assert.Single(PlateWizard.DisplacementNotes(p));
        Assert.Equal("displacements[0]", note.Path);
        Assert.Equal("WizardNotePlateDispNoSupport", note.Key);
        Assert.Equal(["Осадка C1", "2"], note.Args.Select(a => a!.ToString()));
        // опёртая сторона и стена тоже опоры
        p.Sides = PlateContourPresets.RectSides(6, 6, PlateEdgeSupport.Free, PlateEdgeSupport.Free, PlateEdgeSupport.Pinned, PlateEdgeSupport.Free);
        p.Walls = [new() { Lines = [new() { Points = [[3, 2], [3, 4]] }] }];
        Assert.Empty(PlateWizard.DisplacementNotes(p));
    }

    [Fact]
    public void Generate_field_bound_to_model_load_case_z_at_column_bottom()
    {
        var p = Plate(Settle(new PlateDisplacementPoint { X = 0.05, Y = 0, Uz = -10, Ry = 2 }, new() { X = 6, Y = 6, Z = -1, Uz = -4 }));
        p.Displacements[0].ShiftX = -0.05;
        p.Displacements[0].ShiftZ = -2;
        Assert.Empty(PlateWizardValidator.Validate(p));
        var m = PlateWizard.Generate(p);
        var f = Assert.Single(m.Fields);
        Assert.Equal(FemFieldQuantities.Displacement, f.Quantity);
        Assert.Equal("Осадка C1", f.Name);
        Assert.Equal(m.LoadCases.Single(c => c.Tag == "Осадка").Id, f.Definition.LoadCaseId);
        Assert.True(f.HasZ);
        Assert.Equal(new FieldVec3(0, 0, -3), f.Points[0].P);                 // без Z — низ колонны-стержня
        Assert.Equal(new FieldVec3(5.95, 6, -3), f.Points[1].P);              // свой Z + сдвиг
        Assert.Equal([0, 0, -10, 0, 2, 0], f.Points[0].Values);
        Assert.Equal(["ux", "uy", "uz", "rx", "ry", "rz"], f.Definition.Columns.Select(c => c.Component));
        Assert.All(f.Definition.Columns, c => Assert.Equal(1e-3, c.UnitFactor));
        Assert.Equal(FieldMethod.Match, f.Definition.Settings.Method);
        Assert.Equal(0.5, f.Definition.Settings.MatchTolerance);
        Assert.False(f.Definition.Targets.AllNodes);

        p.Displacements[0].Method = PlateDisplacementMethod.Interpolate;
        p.Displacements[0].Radius = 2;
        p.ColumnGroups[0].Kind = PlateColumnKind.Point;
        var idw = Assert.Single(PlateWizard.Generate(p).Fields);
        Assert.Equal(FieldMethod.Idw, idw.Definition.Settings.Method);
        Assert.Equal(2, idw.Definition.Settings.MaxDistance);
        Assert.Equal(0, idw.Points[0].P.Z);                                   // колонна-точка — отметка плиты
    }

    /// <summary>
    /// Опорные точки совмещения: узлы сетки по опёртой стороне в произвольных местах (не кратных шагу сетки) ближе к
    /// точкам стороны, чем на 0,05 м, — невязка совмещения без сдвига мала; свободные стороны точек не дают.
    /// </summary>
    [Fact]
    public void SupportPoints_dense_along_supported_sides()
    {
        var p = Plate();
        p.ColumnGroups.Clear();
        p.MeshStepM = 0.4;
        double[][] c = [[0, 0], [6, 0], [6, 6], [0, 6]];
        p.Sides = [.. Enumerable.Range(0, 4).Select(i => new PlateSideParams
            { X1 = c[i][0], Y1 = c[i][1], X2 = c[(i + 1) % 4][0], Y2 = c[(i + 1) % 4][1], Support = PlateEdgeSupport.Pinned })];
        var pts = PlateWizard.SupportPoints(p);
        var probes = new[] { 0.13, 1.77, 2.95, 4.41, 5.83 }
            .SelectMany(s => new[] { new FieldVec3(s, 0, 0), new FieldVec3(6, s, 0), new FieldVec3(6 - s, 6, 0), new FieldVec3(0, 6 - s, 0) }).ToList();
        foreach (var q in probes)
            Assert.True(pts.Min(s => Math.Sqrt((s.X - q.X) * (s.X - q.X) + (s.Y - q.Y) * (s.Y - q.Y))) <= 0.05);
        var fit = FieldAlignmentFit.ByPoints(new FieldAlignment(), probes, pts, false);
        Assert.True(fit.Median <= 0.05, $"медиана {fit.Median}");
        Assert.True(Math.Abs(fit.Alignment.Dx) < 0.05 && Math.Abs(fit.Alignment.Dy) < 0.05);
        p.Sides = [];
        Assert.Empty(PlateWizard.SupportPoints(p));
    }
}
