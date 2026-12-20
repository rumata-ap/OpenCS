using CSground.Domain;
using CSground.Formats.Sld;
using Xunit;

namespace CSground.Tests;

public class SldCodecTests
{
    [Fact]
    public void SldMesh_OpeningAndSeparateRafts_PreserveCellsAndCentroids()
    {
        var doc = new SoilDocument();
        void Add(int x, int y, int z = 0)
        {
            doc.Loads.Add(new SoilLoad
            {
                Id = 1, BaseX = x, BaseY = y, ZBase = z, Pressure = x + 1,
                Points = [new(.5f, .5f), new(0, 0), new(1, 0), new(1, 1), new(0, 1)]
            });
        }
        for (int x = 0; x < 4; x++)
            for (int y = 0; y < 3; y++)
                if (x != 1 || y != 1) Add(x, y);
        Add(4, 3); // касание в одной точке
        Add(0, 0, 2); // другая подошва

        var site = SldSiteMapper.FromSoilDocument(doc, "QA");
        Assert.Equal(3, site.Foundations.Count);
        Assert.All(site.Foundations, f => Assert.Equal(GroundFoundationKind.Raft, f.Kind));
        var slab = site.Foundations[0];
        var mesh = SldMesh.Read(slab)!;
        Assert.Single(mesh.Holes);
        Assert.Equal(11, mesh.Elements.Length);
        Assert.Equal(11, mesh.Elements.Sum(e => e.Area), 6);
        Assert.Equal((24 - 1.5) / 11, CSground.Interpolation.FoundationCentroid.Get(slab).X, 6);
        Assert.Equal(0.5, mesh.Elements[0].X);
        Assert.Equal(4, mesh.Elements[0].Nodes.Length);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(28), site.Loads[0].N, 4);
        var exported = SldSiteMapper.ToSoilDocument(site);
        Assert.Equal(doc.Loads.Count, exported.Loads.Count);
        Assert.Equal(doc.Loads[0].Points, exported.Loads[0].Points);
        var again = SldSiteMapper.FromSoilDocument(exported, "QA");
        Assert.Single(SldMesh.Read(again.Foundations[0])!.Holes);
    }

    [Fact]
    public void SldRoundtrip_PreservesDrillsSoilsLoadsCyrillicLongStringAndTrailingData()
    {
        var longName = "Суглинок мягкопластичный " + new string('А', 260);
        var colorRef = IgePalette.ToColorRef("#8B7355");

        var doc = new SoilDocument
        {
            Header = "Soil-",
            Version = 0x02000002,
            NormativeCode = 3,
            LimitDepth = 7.5f,
            Lambda = 0.5f,
            TrailingData = [1, 2, 3, 4, 5],
            SoilTypes =
            [
                new SoilType
                {
                    Id = 1,
                    Code = "ИГЭ-1",
                    Name = longName,
                    Color = colorRef,
                    E = 1500f,
                    Nu = 0.35f,
                    Gamma = 1.9f,
                    C = 2.0f,
                    Phi = 20f,
                    LimitPressure = 25f
                }
            ],
            Drills =
            [
                new Drill
                {
                    Id = 1,
                    Dw0 = 1,
                    X = 1.5f,
                    Y = 2.5f,
                    ZMouth = 120f,
                    Depth = 10f,
                    Strata = [new DrillStratum { IgeId = 1, AbsoluteZ = 110f, CumulativeDepth = 10f, Thickness = 10f }]
                }
            ],
            Loads =
            [
                new SoilLoad
                {
                    Id = 1,
                    Pressure = 20f,
                    ZBase = 117f,
                    BaseX = 5f,
                    BaseY = 5f,
                    Width = 2f,
                    Length = 3f,
                    Points = [new(-1, -1.5f), new(1, -1.5f), new(1, 1.5f), new(-1, 1.5f)]
                }
            ]
        };

        using var ms = new MemoryStream();
        SldWriter.Write(doc, ms);
        ms.Position = 0;
        var parsed = SldReader.Read(ms);

        Assert.Equal("Soil-", parsed.Header);
        Assert.Equal(longName, parsed.SoilTypes[0].Name);
        Assert.Equal(doc.TrailingData, parsed.TrailingData);
        Assert.Single(parsed.SoilTypes);
        Assert.Single(parsed.Drills);
        Assert.Single(parsed.Loads);

        var mapped = SldSiteMapper.FromSoilDocument(parsed, "Площадка SLD");
        Assert.Equal("#8B7355", mapped.Iges[0].Color);
        Assert.Equal(GroundUnits.TfPerM2ToMpa(1500), mapped.Iges[0].E!.Value, 4);
        Assert.Equal(GroundUnits.TfPerM3ToKnPerM3(1.9), mapped.Iges[0].RoII!.Value, 4);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(2.0), mapped.Iges[0].CII!.Value, 4);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(25.0), mapped.Iges[0].R0!.Value, 4);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(20.0), mapped.Loads[0].Q, 3);
        Assert.NotNull(mapped.Meta.TrailingDataBase64);

        var exportedUnchanged = SldSiteMapper.ToSoilDocument(mapped);
        Assert.Equal(doc.TrailingData, exportedUnchanged.TrailingData);
        Assert.Equal(colorRef, exportedUnchanged.SoilTypes[0].Color);
        Assert.Equal(1500f, exportedUnchanged.SoilTypes[0].E, 1);
        Assert.Equal(1.9f, exportedUnchanged.SoilTypes[0].Gamma, 3);
        Assert.Equal(2.0f, exportedUnchanged.SoilTypes[0].C, 3);
        Assert.Equal(25f, exportedUnchanged.SoilTypes[0].LimitPressure, 2);
        Assert.Equal(20f, exportedUnchanged.Loads[0].Pressure, 2);

        // При изменении координаты скважины TrailingData обязан очищаться.
        mapped.Bores[0].X += 1.0;
        var exportedModified = SldSiteMapper.ToSoilDocument(mapped);
        Assert.Null(exportedModified.TrailingData);
    }

    [Fact]
    public void BuildRectangleContour_ZeroAnd90Degrees()
    {
        var pts0 = SldSiteMapper.BuildRectangleContour(x: 10, y: 20, b: 2, l: 4, alfaDeg: 0);
        Assert.Equal(4, pts0.Count);
        Assert.Equal(2.0, pts0.Max(p => p.X) - pts0.Min(p => p.X), 4);
        Assert.Equal(4.0, pts0.Max(p => p.Y) - pts0.Min(p => p.Y), 4);

        var pts90 = SldSiteMapper.BuildRectangleContour(x: 10, y: 20, b: 2, l: 4, alfaDeg: 90);
        Assert.Equal(4, pts90.Count);
        Assert.Equal(4.0, pts90.Max(p => p.X) - pts90.Min(p => p.X), 4);
        Assert.Equal(2.0, pts90.Max(p => p.Y) - pts90.Min(p => p.Y), 4);
    }

    [Fact]
    public void SldRoundtrip_PreservesCustomBoreNums()
    {
        var mapped = new SldMappedSite
        {
            Iges = [new GroundIge { Id = 1, Num = 1, Code = "1", Description = "Суглинок", E = 12, Nu = 0.35, RoII = 19 }],
            Bores =
            [
                new GroundBore { Id = 101, Num = 10, Name = "Скв.10", X = 0, Y = 0, ZTop = 120, Layers = [new() { SortOrder = 0, IgeId = 1, DepthFrom = 0, DepthTo = 5 }] },
                new GroundBore { Id = 102, Num = 20, Name = "Скв.20", X = 10, Y = 0, ZTop = 121, Layers = [] }
            ]
        };

        var doc = SldSiteMapper.ToSoilDocument(mapped);
        using var ms = new MemoryStream();
        SldWriter.Write(doc, ms);
        ms.Position = 0;
        var reimported = SldSiteMapper.FromSoilDocument(SldReader.Read(ms), "Проверка номеров");

        Assert.Equal(2, reimported.Bores.Count);
        Assert.Equal(10, reimported.Bores[0].Num);
        Assert.Equal("Скв.10", reimported.Bores[0].Name);
        Assert.Equal(20, reimported.Bores[1].Num);
        Assert.Equal("Скв.20", reimported.Bores[1].Name);
    }

    [Fact]
    public void SldRoundtrip_PreservesIgeNumbers_NullableR0_AndSkipsZeroLoads()
    {
        var mapped = new SldMappedSite
        {
            Iges =
            [
                new GroundIge { Id = 101, Num = 1, Code = "1", Description = "Грунт 1", E = 10, Nu = 0.3, RoII = 18, R0 = 150 },
                new GroundIge { Id = 102, Num = 4, Code = "4", Description = "Грунт 4", E = 20, Nu = 0.3, RoII = 19, R0 = null },
                new GroundIge { Id = 103, Num = 10, Code = "10", Description = "Грунт 10", E = 25, Nu = 0.3, RoII = 20, R0 = 250 },
                new GroundIge { Id = 104, Num = 11, Code = "11", Description = "Грунт 11", E = 30, Nu = 0.3, RoII = 21, R0 = null }
            ],
            Bores =
            [
                new GroundBore
                {
                    Id = 1,
                    Num = 1,
                    Name = "Скв.1",
                    X = 0,
                    Y = 0,
                    ZTop = 120,
                    Layers =
                    [
                        new() { SortOrder = 0, IgeId = 102, DepthFrom = 0, DepthTo = 3 },
                        new() { SortOrder = 1, IgeId = 103, DepthFrom = 3, DepthTo = 8 }
                    ]
                }
            ],
            Foundations =
            [
                new GroundFoundation { Id = 1, Num = 1, Name = "Ф-1", Kind = GroundFoundationKind.Column, X = 0, Y = 0, B = 2, L = 2, Fl = 118 },
                new GroundFoundation { Id = 2, Num = 2, Name = "Ф-2", Kind = GroundFoundationKind.Column, X = 5, Y = 0, B = 2, L = 2, Fl = 118 }
            ],
            Loads =
            [
                new GroundFoundationLoad { FoundationId = 1, Num = 1, Name = "SLD-1", Q = 200, N = 800, InFoot = true }
            ]
        };

        var doc = SldSiteMapper.ToSoilDocument(mapped);
        using var ms = new MemoryStream();
        SldWriter.Write(doc, ms);
        ms.Position = 0;
        var reimported = SldSiteMapper.FromSoilDocument(SldReader.Read(ms), "Проверка ИГЭ");

        Assert.Equal([1, 4, 10, 11], reimported.Iges.Select(i => i.Num).ToArray());
        Assert.Equal(150.0, reimported.Iges[0].R0!.Value, 2);
        Assert.Null(reimported.Iges[1].R0);
        Assert.Equal(250.0, reimported.Iges[2].R0!.Value, 2);
        Assert.Null(reimported.Iges[3].R0);
        Assert.Equal([4, 10], reimported.Bores[0].Layers.Select(l => l.IgeId).ToArray());
        Assert.Single(reimported.Loads);
        Assert.Equal(1, reimported.Loads[0].FoundationId);
    }
}
