using CScore;
using CScore.Fem;
using CScore.Planar;
using CScore.PlateRebar;
using CScore.PlateStrip;
using OpenCS.Services;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Общая заготовка тестов диалога плоского КонЭ: проект с плитой 10×10 м «Плита 1» (сечение, один КЭ на весь
/// регион) и открытый VM диалога.</summary>
internal static class PlanarRegionMemberVmFixture
{
    internal static Material LinearMaterial(int id)
    {
        MaterialChars Ch(CalcType ct) => new(ct)
        {
            E = 30_000, Ry = 600, Ru = 600, Ft = 600, Fc = -600,
            Ec2 = -0.05, Et2 = 0.05, Type = MatType.ReSteelF,
        };
        var m = new Material { Id = id, E = 30_000, Type = MatType.ReSteelF, Tag = $"lin-{id}" };
        m.MaterialChars = [Ch(CalcType.C), Ch(CalcType.CL), Ch(CalcType.N), Ch(CalcType.NL)];
        return m;
    }

    /// <summary>Схема с плитой 10×10 м (КонЭ с сечением и одним КЭ на весь регион) и открытым VM диалога;
    /// <paramref name="prepareRegion"/> дополняет область до записи в БД.</summary>
    internal static void WithVm(Action<PlanarRegionMemberVM, AppViewModel> test, Action<PlanarRegion>? prepareRegion = null)
    {
        string path = Path.Combine(Path.GetTempPath(), $"opencs-region-strip-vm-{Guid.NewGuid():N}.db");
        var app = new AppViewModel(new LogService(), new NullFileDialogService(), path);
        try
        {
            app.Materials.Add(LinearMaterial(1));
            app.Materials.Add(LinearMaterial(2));
            var schema = new FemSchema { Tag = "Схема SCAD", SourceType = "scad" };
            app.db.SaveFemSchema(schema);

            var region = PlanarRegion.CreateFromContour(new Contour { X = [0, 10, 10, 0], Y = [0, 0, 10, 10] });
            prepareRegion?.Invoke(region);
            app.db.AddPlanarRegion(region, schema.Id);
            var section = new PlateSection
            {
                H = 0.3, NLayers = 20, TensionConcrete = true, PlateModel = "layered",
                ConcreteMaterialId = 1, RebarMaterialId = 2, ConcreteDiagramType = DiagrammType.L2,
                RebarLayers =
                [
                    new PlateRebarLayer { InputMode = "direct", Asx = 0.002, Asy = 0.002, Zsx = -0.12, Zsy = -0.11, Face = RebarFace.MinusN }
                ]
            };
            app.db.SavePlateSection(section);

            var member = new FemMember
            {
                SchemaId = schema.Id, ElemTag = "Плита 1", ElemType = "shell", NodeIdsJson = "[]",
                PlanarRegionId = region.Id, PlateSectionId = section.Id, Kind = "plate"
            };
            app.db.SaveFemMember(member);
            app.db.SaveFemMeshSnapshot(schema.Id,
                [new FemMeshNode { NodeTag = "1", X = 0, Y = 0 }, new FemMeshNode { NodeTag = "2", X = 10, Y = 0 },
                 new FemMeshNode { NodeTag = "3", X = 10, Y = 10 }, new FemMeshNode { NodeTag = "4", X = 0, Y = 10 }],
                [new FemElement
                {
                    ElemTag = "1", ElemType = "shell", NodeIdsJson = "[1,2,4,3]", ThicknessM = 0.3,
                    SourceMemberTag = member.ElemTag, Origin = FemMember.MeshSourceImported
                }]);

            var saved = app.db.GetPlanarRegions(schema.Id).Single();
            var vm = new PlanarRegionMemberVM(app, schema, saved.Frame, member, saved);
            // «Бетон» теста — линейный материал типа арматуры (как в EquivalentSectionProjectServiceTests): список бетонов
            // проекта его не содержит, и VM сечения при открытии обнулил бы ссылку на материал.
            section.ConcreteMaterialId = 1;
            test(vm, app);
        }
        finally
        {
            app.db.Dispose();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                try { File.Delete(path + suffix); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
