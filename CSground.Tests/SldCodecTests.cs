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

    static SoilLoad MakeRectLoad(
        float bx,
        float by,
        float w,
        float h,
        float z,
        float pressure,
        uint u3,
        uint u4,
        uint flt3Bits,
        uint u1 = 1,
        uint u2 = 1,
        uint u5 = 1,
        bool withCenter = true,
        bool closed = false,
        float centerDx = 0f,
        float centerDy = 0f)
    {
        var pts = new List<ContourPoint>();
        if (withCenter)
            pts.Add(new(w * 0.5f + centerDx, h * 0.5f + centerDy));
        pts.Add(new(0, 0));
        pts.Add(new(w, 0));
        pts.Add(new(w, h));
        pts.Add(new(0, h));
        if (closed)
            pts.Add(new(0, 0));

        var load = new SoilLoad
        {
            Id = 1,
            Pressure = pressure,
            ZBase = z,
            BaseX = bx,
            BaseY = by,
            U1 = u1,
            U2 = u2,
            U3 = u3,
            U4 = u4,
            U5 = u5,
            Points = pts
        };
        load.Flt3Bits = flt3Bits;
        return load;
    }

    [Fact]
    public void SldMesh_DuplicateAggregatesInAnyOrder_NoDoubleCountingAndLosslessExport()
    {
        SoilLoad Fe(float x, float y, float p) => MakeRectLoad(x, y, 1, 1, 100, p, u3: 0, u4: 0, flt3Bits: 1);
        SoilLoad Agg() => MakeRectLoad(0, 0, 2, 2, 100, 10, u3: 1, u4: 0, flt3Bits: 0, closed: true);
        SoilLoad Cut() => MakeRectLoad(2, 0, 1, 1, 100, 10, u3: 2, u4: 1, flt3Bits: 0, closed: true);

        SoilLoad[] feCells = [Fe(0, 0, 10), Fe(1, 0, 10), Fe(0, 1, 10), Fe(1, 1, 10)];

        // Вариант 1: агрегат в начале; вариант 2: в конце; вариант 3: вперемешку.
        List<SoilLoad>[] orders =
        [
            [Agg(), Cut(), .. feCells],
            [.. feCells, Agg(), Cut()],
            [feCells[0], Agg(), feCells[1], Cut(), feCells[2], feCells[3]]
        ];

        foreach (var order in orders)
        {
            var doc = new SoilDocument { Loads = order.ToList() };
            var site = SldSiteMapper.FromSoilDocument(doc, "Dedup");

            Assert.Single(site.Foundations);
            var mesh = SldMesh.Read(site.Foundations[0])!;
            Assert.Equal(4, mesh.Elements.Length);
            Assert.NotNull(mesh.AuxiliaryRecords);
            Assert.Equal(2, mesh.AuxiliaryRecords!.Length);
            Assert.Contains(mesh.AuxiliaryRecords, r => r.Role == SldRecordRole.Aggregate && r.U3 == 1);
            Assert.Contains(mesh.AuxiliaryRecords, r => r.Role == SldRecordRole.AggregateCutout && r.U3 == 2);
            Assert.Equal(GroundUnits.TfPerM2ToKpa(40), site.Loads[0].N, 3);
            Assert.Equal(GroundUnits.TfPerM2ToKpa(10), site.Loads[0].Q, 3);
            Assert.Empty(site.ImportWarnings);

            var exported = SldSiteMapper.ToSoilDocument(site);
            Assert.Equal(order.Count, exported.Loads.Count);
            for (int i = 0; i < order.Count; i++)
            {
                Assert.Equal(order[i].U3, exported.Loads[i].U3);
                Assert.Equal(order[i].U4, exported.Loads[i].U4);
                Assert.Equal(order[i].Flt3Bits, exported.Loads[i].Flt3Bits);
                Assert.Equal(order[i].U1, exported.Loads[i].U1);
                Assert.Equal(order[i].U2, exported.Loads[i].U2);
                Assert.Equal(order[i].U5, exported.Loads[i].U5);
                Assert.Equal(order[i].Points, exported.Loads[i].Points);
                Assert.Equal(order[i].Pressure, exported.Loads[i].Pressure);
            }
        }
    }

    [Fact]
    public void SldMesh_VariablePressuresAndMultipleLevels_PreservesElementPressuresAndChecksMismatch()
    {
        var doc = new SoilDocument
        {
            Loads =
            [
                // Уровень 100: согласованное переменное давление (10 + 30) / 2 = 20
                MakeRectLoad(0, 0, 1, 1, 100, 10, u3: 0, u4: 0, flt3Bits: 1),
                MakeRectLoad(1, 0, 1, 1, 100, 30, u3: 0, u4: 0, flt3Bits: 1),
                MakeRectLoad(0, 0, 2, 1, 100, 20, u3: 1, u4: 0, flt3Bits: 0, closed: true),
                // Уровень 102: расхождение N_agg = 40 vs N_fe = 20
                MakeRectLoad(0, 0, 1, 1, 102, 10, u3: 0, u4: 0, flt3Bits: 1),
                MakeRectLoad(1, 0, 1, 1, 102, 10, u3: 0, u4: 0, flt3Bits: 1),
                MakeRectLoad(0, 0, 2, 1, 102, 20, u3: 1, u4: 0, flt3Bits: 0, closed: true)
            ]
        };

        var site = SldSiteMapper.FromSoilDocument(doc, "MultiLevel");
        Assert.Equal(2, site.Foundations.Count);
        var raft1 = site.Foundations[0];
        var mesh1 = SldMesh.Read(raft1)!;
        Assert.Equal([10f, 30f], mesh1.Elements.Select(e => e.Pressure).OrderBy(p => p).ToArray());
        Assert.Equal(GroundUnits.TfPerM2ToKpa(40), site.Loads[0].N, 3);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(20), site.Loads[1].N, 3);
        Assert.Contains(site.ImportWarnings, w => w.Code == "SLD_FORCE_MISMATCH" && w.MessageKey == "GroundSldWarnAggregateForceMismatch");
    }

    [Fact]
    public void SldMesh_PartialAggregateOverlap_EmitsWarningAndAvoidsDoubleCount()
    {
        var doc = new SoilDocument
        {
            Loads =
            [
                // КЭ покрывает только половину агрегата [0..2] x [0..1]
                MakeRectLoad(0, 0, 1, 1, 100, 10, u3: 0, u4: 0, flt3Bits: 1),
                MakeRectLoad(0, 0, 2, 1, 100, 10, u3: 1, u4: 0, flt3Bits: 0, closed: true)
            ]
        };

        var site = SldSiteMapper.FromSoilDocument(doc, "Partial");
        Assert.Single(site.Foundations);
        var mesh = SldMesh.Read(site.Foundations[0])!;
        Assert.Single(mesh.Elements);
        Assert.Single(mesh.AuxiliaryRecords!);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(10), site.Loads[0].N, 3);
        Assert.Contains(site.ImportWarnings, w => w.Code == "SLD_PARTIAL_OVERLAP" && w.MessageKey == "GroundSldWarnPartialOverlap");

        var exported = SldSiteMapper.ToSoilDocument(site);
        Assert.Equal(2, exported.Loads.Count);
    }

    [Fact]
    public void SldMesh_IndependentOverlappingLoads_PreservesBothAndWarns()
    {
        var doc = new SoilDocument
        {
            Loads =
            [
                MakeRectLoad(0, 0, 2, 2, 100, 10, u3: 0, u4: 0, flt3Bits: 1),
                MakeRectLoad(1, 0, 2, 2, 100, 15, u3: 0, u4: 1, flt3Bits: 1)
            ]
        };

        var site = SldSiteMapper.FromSoilDocument(doc, "OverlapIndep");
        Assert.Single(site.Foundations);
        var mesh = SldMesh.Read(site.Foundations[0])!;
        Assert.Equal(2, mesh.Elements.Length);
        Assert.Null(mesh.AuxiliaryRecords);
        // N = 4*10 + 4*15 = 100 tf; площадь объединения = 6 м²; q_ср = 100 / 6 tf/м²
        Assert.Equal(GroundUnits.TfPerM2ToKpa(100), site.Loads[0].N, 3);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(100.0 / 6.0), site.Loads[0].Q, 3);
        Assert.Contains(site.ImportWarnings, w => w.Code == "SLD_OVERLAPPING_LOADS" && w.MessageKey == "GroundSldWarnOverlappingLoads");
    }

    [Fact]
    public void SldMesh_LegacyOverlapWithoutU3_DeduplicatesFlt3ZeroAndWarns()
    {
        var doc = new SoilDocument
        {
            Loads =
            [
                MakeRectLoad(0, 0, 2, 1, 100, 12, u3: 0, u4: 0, flt3Bits: 0),
                MakeRectLoad(0, 0, 1, 1, 100, 12, u3: 0, u4: 0, flt3Bits: 1),
                MakeRectLoad(1, 0, 1, 1, 100, 12, u3: 0, u4: 0, flt3Bits: 1)
            ]
        };

        var site = SldSiteMapper.FromSoilDocument(doc, "Legacy");
        var mesh = SldMesh.Read(site.Foundations[0])!;
        Assert.Equal(2, mesh.Elements.Length);
        Assert.Single(mesh.AuxiliaryRecords!);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(24), site.Loads[0].N, 3);
        Assert.Contains(site.ImportWarnings, w => w.Code == "SLD_OVERLAP_DEDUP" && w.MessageKey == "GroundSldWarnOverlapDedup");
        Assert.Equal(3, SldSiteMapper.ToSoilDocument(site).Loads.Count);
    }

    [Fact]
    public void SldMesh_AggregateWithHoleAndCutout_PreservesHoleOnRoundtrip()
    {
        var loads = new List<SoilLoad>();
        for (int x = 0; x < 3; x++)
            for (int y = 0; y < 3; y++)
                if (x != 1 || y != 1)
                    loads.Add(MakeRectLoad(x, y, 1, 1, 100, 10, u3: 0, u4: 0, flt3Bits: 1));
        loads.Add(MakeRectLoad(0, 0, 3, 3, 100, 10, u3: 1, u4: 0, flt3Bits: 0, closed: true));
        loads.Add(MakeRectLoad(1, 1, 1, 1, 100, 10, u3: 2, u4: 0, flt3Bits: 0, closed: true));

        var site = SldSiteMapper.FromSoilDocument(new SoilDocument { Loads = loads }, "Hole");
        Assert.Single(site.Foundations);
        var mesh = SldMesh.Read(site.Foundations[0])!;
        Assert.Single(mesh.Holes);
        Assert.Equal(8, mesh.Elements.Length);
        Assert.Equal(2, mesh.AuxiliaryRecords!.Length);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(80), site.Loads[0].N, 3);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(10), site.Loads[0].Q, 3);

        var back = SldSiteMapper.FromSoilDocument(SldSiteMapper.ToSoilDocument(site), "Hole");
        Assert.Single(SldMesh.Read(back.Foundations[0])!.Holes);
        Assert.Equal(8, SldMesh.Read(back.Foundations[0])!.Elements.Length);
        Assert.Equal(2, SldMesh.Read(back.Foundations[0])!.AuxiliaryRecords!.Length);
    }

    [Fact]
    public void SldMesh_OffsetCentroidInLiraFe_DetectsCenterAndPreservesArea()
    {
        var fe = MakeRectLoad(10, 20, 0.2f, 0.2f, 100, 5, u3: 0, u4: 0, flt3Bits: 1, u1: 1, centerDx: 0.002f, centerDy: -0.001f);
        var site = SldSiteMapper.FromSoilDocument(new SoilDocument { Loads = [fe] }, "OffsetCenter");

        var mesh = SldMesh.Read(site.Foundations[0])!;
        Assert.Single(mesh.Elements);
        Assert.True(mesh.Elements[0].HasCenter);
        Assert.NotNull(mesh.Elements[0].LocalCenter);
        Assert.Equal(0.04, mesh.Elements[0].Area, 5);
        Assert.Equal(4, mesh.Elements[0].Nodes.Length);

        var exported = SldSiteMapper.ToSoilDocument(site);
        Assert.Equal(fe.Points, exported.Loads[0].Points);
    }

    [Fact]
    public void SldMesh_StandaloneAggregateWithoutCells_KeptAsCalculation()
    {
        var doc = new SoilDocument
        {
            Loads = [MakeRectLoad(0, 0, 3, 2, 100, 15, u3: 1, u4: 0, flt3Bits: 0, closed: true)]
        };

        var site = SldSiteMapper.FromSoilDocument(doc, "StandaloneAgg");
        Assert.Single(site.Foundations);
        var mesh = SldMesh.Read(site.Foundations[0])!;
        Assert.Single(mesh.Elements);
        Assert.Null(mesh.AuxiliaryRecords);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(90), site.Loads[0].N, 3);
        Assert.Equal(GroundUnits.TfPerM2ToKpa(15), site.Loads[0].Q, 3);
    }
}
