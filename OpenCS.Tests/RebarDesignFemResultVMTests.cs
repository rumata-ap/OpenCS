using OpenCS.Utilites;
using OpenCS.ViewModels;
using Xunit;

namespace OpenCS.Tests;

/// <summary>
/// Результат проверки по КЭ «подбор продольной арматуры» (<c>rebar_design</c>):
/// разбор JSON исполнителя проверки, текст рекомендации по зонам и отбор строк по статусу.
/// </summary>
[Collection("Loc language")]
public sealed class RebarDesignFemResultVMTests : IDisposable
{
    public RebarDesignFemResultVMTests() => Loc.SetLanguage(Loc.Russian);
    public void Dispose() => Loc.SetLanguage(null);

    [Fact]
    public void FailedLayout_IsForReviewOnly()
    {
        var vm = RebarDesignFemResultVM.Parse("""
            {"sections":[{"sectionId":10,"status":"not_passed",
              "recommended":[{"kind":"edgeTop","count":2,"diameterMm":12}]}]}
            """);
        var row = Assert.Single(vm.Sections);
        Assert.Single(row.Zones);
        Assert.False(row.CanApply);
        Assert.Equal(System.Windows.Visibility.Collapsed, vm.ApplyAllVisibility);
    }

    [Fact]
    public void Parse_MapsElementsAndSections()
    {
        const string json = """
        {
          "elements": [
            { "elementId": 1, "sectionId": 10, "utilization": 0.8, "status": "ok" },
            { "elementId": 2, "sectionId": 10, "utilization": 1.1, "status": "not_passed" }
          ],
          "sections": [
            { "sectionId": 10, "worstElementId": 2, "status": "ok", "recommended": { "status": "ok", "isBiaxial": false, "coverM": 0.04, "zones": [] } }
          ]
        }
        """;
        var vm = RebarDesignFemResultVM.Parse(json);
        Assert.Equal(2, vm.Elements.Count);
        Assert.Single(vm.Sections);
        Assert.Equal(2, vm.Sections[0].WorstElementId);
        Assert.Equal("ok", vm.Sections[0].Status);
    }

    [Fact]
    public void RecommendedText_ListsZonesBottomFirst()
    {
        // Контракт исполнителя проверки: recommended — массив зон, режим и слой — у сводки.
        const string json = """
        {
          "sections": [
            {
              "sectionId": 10, "sectionTag": "Б1", "status": "ok", "isBiaxial": false, "coverM": 0.04,
              "recommended": [
                { "kind": "edgeTop", "count": 2, "diameterMm": 12, "areaM2": 0.000226, "positions": [] },
                { "kind": "edgeBottom", "count": 3, "diameterMm": 20, "areaM2": 0.000942, "positions": [] }
              ]
            }
          ]
        }
        """;
        var vm = RebarDesignFemResultVM.Parse(json);
        var section = Assert.Single(vm.Sections);
        Assert.Equal("низ 3⌀20, верх 2⌀12", section.RecommendedText);
        Assert.True(section.CanApply);
        Assert.Equal(0.04, section.CoverM, 6);
    }

    [Fact]
    public void Recommended_ObjectWithZones_IsRead()
    {
        // Допускается и объектная форма рекомендации: зоны, режим и защитный слой внутри.
        const string json = """
        {
          "sections": [
            {
              "sectionId": 7, "status": "not_passed",
              "recommended": {
                "status": "not_passed", "isBiaxial": true, "coverM": 0.05,
                "zones": [{ "kind": "corner", "count": 4, "diameterMm": 16, "areaM2": 0.0008, "positions": [] }]
              }
            }
          ]
        }
        """;
        var vm = RebarDesignFemResultVM.Parse(json);
        var section = Assert.Single(vm.Sections);
        Assert.True(section.IsBiaxial);
        Assert.Equal(0.05, section.CoverM, 6);
        Assert.Contains("4⌀16", section.RecommendedText);
    }

    [Fact]
    public void Filter_NotPassed_KeepsOnlyFailedRows()
    {
        const string json = """
        {
          "elements": [
            { "elementId": 1, "sectionId": 10, "utilization": 0.8, "status": "ok" },
            { "elementId": 2, "sectionId": 10, "utilization": 1.1, "status": "not_passed" },
            { "elementId": 3, "sectionId": 10, "status": "not_applicable", "reason": "Нет усилий" }
          ],
          "sections": [
            { "sectionId": 10, "worstElementId": 2, "status": "not_passed", "recommended": [] },
            { "sectionId": 11, "status": "ok", "recommended": [] }
          ]
        }
        """;
        var vm = RebarDesignFemResultVM.Parse(json);
        Assert.Equal(3, vm.Elements.Count);
        Assert.Equal(2, vm.Sections.Count);
        Assert.True(vm.ShowAll);

        // «Не проходят» — только не прошедшие, без прошедших и неприменимых.
        vm.ShowFailed = true;
        var element = Assert.Single(vm.Elements);
        Assert.Equal("not_passed", element.Status);
        var section = Assert.Single(vm.Sections);
        Assert.Equal("not_passed", section.Status);
        Assert.False(vm.ShowAll);
        Assert.True(vm.ShowFailed);

        // Повторная установка того же отбора строки не меняет.
        vm.ShowFailed = true;
        Assert.Single(vm.Elements);

        // «Не применимо» — только неприменимые строки.
        vm.ShowNotApplicable = true;
        Assert.Equal("not_applicable", Assert.Single(vm.Elements).Status);
        Assert.Empty(vm.Sections);

        // «Все» — снова весь результат.
        vm.ShowAll = true;
        Assert.Equal(3, vm.Elements.Count);
        Assert.Equal(2, vm.Sections.Count);
    }

    [Fact]
    public void Parse_ErrorRoot_ShowsReason()
    {
        var vm = RebarDesignFemResultVM.Parse("""{ "error": "схема не найдена" }""");
        Assert.Empty(vm.Elements);
        Assert.Empty(vm.Sections);
        Assert.Contains("схема не найдена", vm.SummaryText);
    }

    [Fact]
    public void IsRebarDesignJson_RecognizesCheckSummary()
    {
        Assert.True(RebarDesignFemResultVM.IsRebarDesignJson("""{ "normCode": "rebar_design", "elements": [] }"""));
        Assert.False(RebarDesignFemResultVM.IsRebarDesignJson("""{ "normCode": "rc_check", "elements": [] }"""));
        Assert.False(RebarDesignFemResultVM.IsRebarDesignJson("""{ "rows": [] }"""));
        Assert.False(RebarDesignFemResultVM.IsRebarDesignJson("не json"));
    }
}
