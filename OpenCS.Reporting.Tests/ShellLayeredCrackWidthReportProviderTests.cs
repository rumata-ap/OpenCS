using CScore;
using OpenCS.Reporting;
using Xunit;

namespace OpenCS.Reporting.Tests;

public sealed class ShellLayeredCrackWidthReportProviderTests
{
   const string PassedJson = """
      {"Strips":[
         {"LayerIndex":0,"LayerName":"верх","Direction":"x","Z":0.0875,"IsTop":true,
          "MDes":50,"NDes":0,"Mcrc":8.5,"Cracked":true,
          "SigmaS":236400,"SigmaSCrc":40000,"PsiS":0.86,"Phi1":1.0,"Phi2":0.5,"Phi3":1.0,
          "LsM":0.15,"AcrcMm":0.15,"CrackAngleDeg":90.0},
         {"LayerIndex":0,"LayerName":"верх","Direction":"y","Z":0.0875,"IsTop":true,
          "MDes":10,"NDes":0,"Mcrc":8.5,"Cracked":false,
          "SigmaS":0,"SigmaSCrc":0,"PsiS":0,"Phi1":0,"Phi2":0,"Phi3":0,
          "LsM":0,"AcrcMm":0,"CrackAngleDeg":0.0}
      ],
      "GoverningIndex":0,"AcrcMaxMm":0.15,"AcrcLimMm":0.3,"Utilization":0.5,"Passed":true,"Converged":true}
      """;

   static CalcTask MakeTask(string paramsJson = "{}") => new()
   {
      Id = 5, Kind = "shell_layered_sls", Tag = "Плита П-1",
      CalcType = CalcType.C, ParamsJson = paramsJson,
   };

   [Fact]
   public void Provider_BuildsReportWithAllStrips()
   {
      var task = MakeTask("""{"mx":50,"my":10,"phi1":1.0,"phi2":0.5,"acrc_lim_mm":0.3}""");
      var result = new CalcResult { TaskId = task.Id, TaskKind = task.Kind, DataJson = PassedJson };

      var document = new ShellLayeredCrackWidthReportProvider().Build(new ReportContext(task, result));

      var tables = document.Blocks.OfType<ReportTable>().ToList();
      var allCells = tables.SelectMany(t => t.Rows).SelectMany(r => r).ToList();
      Assert.Contains(allCells, c => c.Contains("90"));
      Assert.Contains(allCells, c => c.Contains("40"));
      Assert.Contains(allCells, c => c == "x");
      Assert.Contains(allCells, c => c == "y");
      var kvTables = document.Blocks.OfType<ReportKeyValueTable>().ToList();
      Assert.Contains(kvTables, t => t.Rows.Any(r => r.Key == "Вердикт" && r.Value.Contains("выполнено")));
      _ = new HtmlReportRenderer().Render(document);
   }

   [Fact]
   public void Provider_RejectsUnsupportedKind()
   {
      var task = new CalcTask { Kind = "cracking" };
      var result = new CalcResult { TaskKind = task.Kind, DataJson = PassedJson };
      Assert.Throws<ArgumentException>(() =>
         new ShellLayeredCrackWidthReportProvider().Build(new ReportContext(task, result)));
   }

   [Theory]
   [InlineData("shell_layered_uls_batch")]
   [InlineData("shell_layered_sls_batch")]
   [InlineData("shell_strain_state_batch")]
   public void OldBatchIsSummaryOnly(string kind)
   {
      var task = new CalcTask { Kind = kind };
      var result = new CalcResult { TaskKind = kind, DataJson = """
         {"total":2,"rows":[{"num":12,"status":"ok"},{"num":18,"status":"not_converged"}]}
         """ };
      var doc = ReportProviderRegistry.CreateDefault().Resolve(task).Build(new ReportContext(task,result));
      Assert.Equal(2,Assert.Single(doc.Blocks.OfType<ReportTable>()).Rows.Count);
      Assert.Single(doc.Blocks.OfType<ReportWarning>());
      Assert.Empty(doc.Blocks.OfType<ReportCalculationStep>());
   }

   [Theory]
   [InlineData("shell_layered_uls", """{"converged":false,"residual":0.07,"iterations":8}""")]
   [InlineData("shell_layered_sls", """{"Converged":false,"Passed":true}""")]
   [InlineData("shell_layered_sls", """{"Converged":true,"Passed":true}""")]
   [InlineData("shell_strain_state", """{"Trace":{"State":[1,2],"Converged":true}}""")]
   [InlineData("shell_layered_uls", "{")]
   public void NoVerdictFromInvalidOrUnsolvedData(string kind, string json)
   {
      var task = new CalcTask { Kind = kind };
      var result = new CalcResult { TaskKind = kind, DataJson = json };
      var doc = ReportProviderRegistry.CreateDefault().Resolve(task).Build(new ReportContext(task,result));
      Assert.Single(doc.Blocks.OfType<ReportWarning>());
      Assert.Empty(doc.Blocks.OfType<ReportCalculationStep>());
      Assert.Empty(doc.Blocks.OfType<ReportHeading>());
   }
}
