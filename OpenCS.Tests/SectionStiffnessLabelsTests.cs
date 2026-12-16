using System.IO;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Обозначения жёсткостей сечения — в осях сечения x–y: EIx и EIy, без лишней оси z.</summary>
public sealed class SectionStiffnessLabelsTests
{
    static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "OpenCS.sln")))
                return dir.FullName;
        throw new DirectoryNotFoundException("Не найден каталог с OpenCS.sln");
    }

    [Fact]
    public void StrainSummaryBody_UsesEIxAndEIy_NoEIz()
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot(), "OpenCS", "Views", "StrainSummaryBody.xaml"));
        Assert.Contains("Text=\"EIx₀\"", xaml);
        Assert.Contains("Text=\"EIx (ц.т.)\"", xaml);
        Assert.Contains("Text=\"EIx,упр\"", xaml);
        Assert.Contains("Text=\"φEIx\"", xaml);
        Assert.DoesNotContain("EIz", xaml);
    }

    [Theory]
    [InlineData("Strings.ru-RU.xaml", "EIx₀", "EIx (ц.т.)", "EIx, упр.")]
    [InlineData("Strings.en-US.xaml", "EIx₀", "EIx (centroid)", "EIx, elastic")]
    public void TotalCurvatureStiffnessResources_UseEIx_NoEIz(string file, string zero, string centroid, string elastic)
    {
        string xaml = File.ReadAllText(Path.Combine(RepoRoot(), "OpenCS.App", "Resources", file));
        Assert.Contains($"x:Key=\"TotalCurvature_StiffnessEIx0\">{zero}</system:String>", xaml);
        Assert.Contains($"x:Key=\"TotalCurvature_StiffnessEIxc\">{centroid}</system:String>", xaml);
        Assert.Contains($"x:Key=\"TotalCurvature_StiffnessEIxel\">{elastic}</system:String>", xaml);
        Assert.Contains("x:Key=\"TotalCurvature_StiffnessPhiEIx\">φEIx</system:String>", xaml);
        Assert.DoesNotContain("TotalCurvature_StiffnessEIz", xaml);
        Assert.DoesNotContain("TotalCurvature_StiffnessPhiEIz", xaml);
    }

    [Fact]
    public void SectionReportStiffness_UsesEIxAndEIy_NoEIz()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), "OpenCS.Reporting", "SectionReportSections.cs"));
        Assert.Contains("[\"EIx₀\"", source);
        Assert.Contains("[\"EIx (ц.т.)\"", source);
        Assert.Contains("[\"φEIx\"", source);
        Assert.DoesNotContain("EIz", source);
    }
}
