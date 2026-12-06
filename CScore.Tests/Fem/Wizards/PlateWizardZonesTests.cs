using CScore.Fem;
using CScore.Fem.Wizards;
using Xunit;

namespace CScore.Tests.Fem.Wizards;

/// <summary>Мастер плиты, подсрез 4: зоны и линии нагрузок — JSON, проверки, замечания, генерация.</summary>
public class PlateWizardZonesTests
{
    static PlateWizardParams Plate(params PlateLoadParams[] loads) => new()
    {
        MeshStepM = 0.5,
        Contour = PlateContourPresets.Build(new() { Kind = PlateContourPresetKind.Rect, A = 6, B = 4 }, 0.5),
        Sides = PlateContourPresets.RectSides(6, 4, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned, PlateEdgeSupport.Pinned),
        Zones =
        [
            new() { Name = "Склад", Points = [[0, 0], [3, 0], [3, 2], [0, 2]] },
            new() { Name = "Перегородка", Kind = PlateZoneKind.Line, Points = [[1, 3], [5, 3]] },
        ],
        LoadCases = [new() { Tag = "Полезная", Loads = [.. loads] }],
    };

    [Fact]
    public void Zones_round_trip_in_json()
    {
        var p = Plate(new() { Kind = PlateLoadKind.Zone, Zone = "Склад", Q = 5 }, new() { Kind = PlateLoadKind.Line, Zone = "Перегородка", Q = 3 });
        string json = FemWizardJson.Write(p);
        Assert.Equal(json, FemWizardJson.Write(FemWizardJson.Read<PlateWizardParams>(json)));
        Assert.Contains("\"zones\"", json);
        Assert.Contains("\"kind\": \"line\"", json);
        Assert.Contains("\"zone\": \"Склад\"", json);
    }

    [Fact]
    public void Generate_creates_region_and_line_loads_summing_same_zone()
    {
        var p = Plate(new() { Kind = PlateLoadKind.Zone, Zone = "склад ", Q = 2 }, new() { Kind = PlateLoadKind.Zone, Zone = "Склад", Q = 3 },
            new() { Kind = PlateLoadKind.Line, Zone = "Перегородка", Q = 4 });
        Assert.Empty(PlateWizardValidator.Validate(p));
        var m = PlateWizard.Generate(p);
        var zone = Assert.Single(m.ElementLoads, l => l.TargetKind == FemLoadTargetKinds.Region);
        Assert.Equal(FemElementLoadKinds.Uniform, zone.LoadKind);
        Assert.Equal([-5000.0], zone.Values);
        Assert.Equal([(0.0, 0.0), (3.0, 0.0), (3.0, 2.0), (0.0, 2.0)], zone.Geometry);
        Assert.Equal(["P1"], zone.TargetTags);
        var line = Assert.Single(m.ElementLoads, l => l.LoadKind == FemElementLoadKinds.Line);
        Assert.Equal(FemLoadTargetKinds.Members, line.TargetKind);
        Assert.Equal([-4000.0], line.Values);
        Assert.Equal(2, line.Geometry.Count);
    }

    [Fact]
    public void Missing_zone_bad_name_and_bad_geometry_are_errors()
    {
        var p = Plate(new() { Kind = PlateLoadKind.Zone, Zone = "Перегородка", Q = 1 }, new() { Kind = PlateLoadKind.Line, Zone = "Нет", Q = 1 });
        p.Zones.Add(new() { Name = "склад", Points = [[0, 0], [1, 1]] });
        p.Zones.Add(new() { Name = "", Kind = PlateZoneKind.Line, Points = [[0, 0]] });
        var issues = PlateWizardValidator.Validate(p);
        Assert.Contains(issues, i => i.Path == "loadCases[0].loads[0].zone" && i.Key == "WizardErrPlateLoadZoneMissing");
        Assert.Contains(issues, i => i.Path == "loadCases[0].loads[1].zone" && i.Key == "WizardErrPlateLoadLineMissing");
        Assert.Contains(issues, i => i.Path == "zones[2].name" && i.Key == "WizardErrPlateZoneName");
        Assert.Contains(issues, i => i.Path == "zones[2].points" && i.Key == "WizardErrPlateZone");
        Assert.Contains(issues, i => i.Path == "zones[3].name");
        Assert.Contains(issues, i => i.Path == "zones[3].points" && i.Key == "WizardErrPlateLine");
    }

    [Fact]
    public void Placement_notes_and_outside_zone_is_skipped()
    {
        var p = Plate(new() { Kind = PlateLoadKind.Zone, Zone = "Вне", Q = 1 }, new() { Kind = PlateLoadKind.Zone, Zone = "Край", Q = 1 },
            new() { Kind = PlateLoadKind.Zone, Zone = "Накрывает", Q = 1 });
        p.Contour.Holes.Add([[4, 1], [5, 1], [5, 2], [4, 2]]);
        p.Zones.Add(new() { Name = "Вне", Points = [[10, 0], [11, 0], [11, 1]] });
        p.Zones.Add(new() { Name = "Край", Points = [[5, 3], [7, 3], [7, 5], [5, 5]] });
        p.Zones.Add(new() { Name = "Накрывает", Points = [[-1, -1], [7, -1], [7, 5], [-1, 5]] });
        p.Zones.Add(new() { Name = "Над отверстием", Points = [[3.5, 0.5], [4.5, 0.5], [4.5, 1.5], [3.5, 1.5]] });
        p.Zones.Add(new() { Name = "Вокруг отверстия", Points = [[3.5, 0.5], [5.5, 0.5], [5.5, 2.5], [3.5, 2.5]] });
        Assert.Empty(PlateWizardValidator.Validate(p));
        var notes = PlateWizard.ZoneNotes(p);
        Assert.Contains(notes, n => n.Path == "zones[2]" && n.Key == "WizardNotePlateZoneOutside");
        Assert.Contains(notes, n => n.Path == "zones[3]" && n.Key == "WizardNotePlateZonePartial");
        Assert.Contains(notes, n => n.Path == "zones[4]" && n.Key == "WizardNotePlateZonePartial");
        Assert.Contains(notes, n => n.Path == "zones[5]" && n.Key == "WizardNotePlateZonePartial");
        Assert.DoesNotContain(notes, n => n.Path is "zones[0]" or "zones[1]" or "zones[6]");
        var m = PlateWizard.Generate(p);
        Assert.Equal(2, m.ElementLoads.Count(l => l.TargetKind == FemLoadTargetKinds.Region));   // «Вне» пропущена
    }

    [Fact]
    public void Line_partly_outside_is_note()
    {
        var p = Plate();
        p.Zones[1].Points = [[1, 3], [8, 3]];
        Assert.Contains(PlateWizard.ZoneNotes(p), n => n.Path == "zones[1]" && n.Key == "WizardNotePlateLoadLinePartial");
    }
}
