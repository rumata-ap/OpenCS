using System.IO;
using OpenCS.Services.Cad;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

public class DwgSurveyTests
{
    static string FilePath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "Dwg", name);

    [Fact]
    public void ReadsModelInsertionAndKeepsTextSeparateFromZ()
    {
        if (!OperatingSystem.IsWindows()) return;
        var drawing = DwgSurveyReader.Read(FilePath("text.dwg"));
        Assert.Equal(1d, drawing.MetersPerUnit);
        Assert.Equal(3, drawing.Labels.Length);
        var point = Assert.Single(drawing.Labels, t => t.Text == "250,40");
        Assert.Equal(new SurveyLabel("TEXT", "SURVEY", 101.25, 202.75, 3.5, "250,40"), point);
        Assert.Equal(250.4, point.Elevation);
        var multi = Assert.Single(drawing.Labels, t => t.Kind == "MTEXT");
        Assert.Equal(257.5, multi.Elevation);
        Assert.Equal((110d, 205d, 0d), (multi.X, multi.Y, multi.Z));
        Assert.Null(Assert.Single(drawing.Labels, t => t.Layer == "NOTES").Elevation);
        Assert.Throws<InvalidDataException>(() => DwgSurveyReader.Read(FilePath("survey.dwg")));
    }

    [Fact]
    public void SurveySurvivesReopeningAndSiteEdit()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".ocs");
        var label = new SurveyLabel("TEXT", "Рельеф", 5, 6, 0, "−2,80");
        try
        {
            int id;
            using (var db = new DatabaseService(path))
            {
                var site = new GroundProjectService(db).CreateSite();
                id = site.Id;
                Assert.Null(db.GetSurvey(id));
                db.SetSurvey(id, new("план.dwg", null, [label]));
                db.UpdateGroundSite(site);
            }
            using var reopened = new DatabaseService(path);
            var saved = Assert.Single(reopened.GetSurvey(id)!.Labels);
            Assert.Equal(label, saved);
            Assert.Equal(-2.8, saved.Elevation);
            Assert.Empty(reopened.GetGroundBores(id, false));
        }
        finally { File.Delete(path); }
    }
}
