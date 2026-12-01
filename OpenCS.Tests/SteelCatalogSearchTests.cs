using CScore.ParametricSteel;
using CScore.Sp16;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Поиск профиля сортамента по имени (общий для консоли и мастеров схем).</summary>
public class SteelCatalogSearchTests
{
    sealed class TwoStandards : ISteelSortament
    {
        static readonly SteelCatalogSubtype S1 = new(1, "Двутавры", "ГОСТ 26020-83"), S2 = new(2, "Двутавры", "ГОСТ Р 57837-2017");
        public IReadOnlyList<SteelCatalogSubtype> GetSteelCatalogSubtypes(SteelProfileKind kind, SteelFabrication fabrication) =>
            kind == SteelProfileKind.IBeam && fabrication == SteelFabrication.Rolled ? [S1, S2] : [];
        public IReadOnlyList<SteelCatalogProfileItem> GetSteelCatalogProfiles(int subtypeId) => [new(10 + subtypeId, "30Б1")];
        public SteelCatalogEntry? GetSteelCatalogEntry(int subtypeId, int profileId) =>
            new("Двутавры", subtypeId == 1 ? S1.Name : S2.Name, subtypeId, profileId, "30Б1", SteelProfileKind.IBeam,
                SteelFabrication.Rolled, 0.296, 0.14, 0.0058, 0.0085, 0.015, 0, 0, 41.92, 6328, 390);
    }

    [Fact]
    public void Find_ByNameLatinTwin_AndStandard()
    {
        var s = new TwoStandards();
        var amb = SteelCatalogSearch.Find(s, "30 б1", null);          // пробел и регистр не важны; неоднозначно
        Assert.Null(amb.Entry);
        Assert.Equal(2, amb.Ambiguous.Count);
        Assert.Equal("ГОСТ Р 57837-2017", SteelCatalogSearch.Find(s, "30Б1", "57837").Entry!.Standard);
        Assert.Equal(1, SteelCatalogSearch.Find(s, "30Б1", "1").Entry!.SubTypeId); // номер подтипа
        Assert.True(SteelCatalogSearch.Find(s, "99Б9", null).Missing);
    }
}
