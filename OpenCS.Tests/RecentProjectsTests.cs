using System.IO;
using CScore;
using OpenCS.Services;
using OpenCS.Utilites;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Меню «Файл → Последние»: запоминание открытых проектов в файле пользователя и повторное открытие.</summary>
[Collection("Loc language")]
public sealed class RecentProjectsTests
{
    static void RunSta(Action<string> test)
    {
        Exception? error = null;
        var thread = StaThread.New(() =>
        {
            Loc.SetLanguage(Loc.Russian);
            string dir = Path.Combine(Path.GetTempPath(), $"opencs-recent-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try { test(dir); }
            catch (Exception ex) { error = ex; }
            finally
            {
                Loc.SetLanguage(null);
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    static void CreateProject(string path, string tag)
    {
        using var db = new DatabaseService(path);
        db.AddMaterial(new Material(0) { Tag = tag, Type = MatType.Concrete });
        db.SaveAll();
    }

    [Fact]
    public void UserPreferences_RoundTrip_RecentProjects_AndLegacyFileWithoutField()
    {
        RunSta(dir =>
        {
            string path = Path.Combine(dir, "ui.json");
            var expected = new[] { @"C:\Projects\a.ocs", @"C:\Projects\b.ocs" };
            Assert.True(new UserUiPreferences { Language = "ru-RU", RecentProjects = [.. expected] }.Save(path));

            var loaded = UserUiPreferences.Load(path);
            Assert.Equal("ru-RU", loaded.Language);
            Assert.Equal(expected, loaded.RecentProjects);

            File.WriteAllText(path, """{"language":"en-US"}""");
            loaded = UserUiPreferences.Load(path);
            Assert.Equal("en-US", loaded.Language);
            Assert.Empty(loaded.RecentProjects);

            File.WriteAllText(path, """{"language":"en-US","recentProjects":null}""");
            loaded = UserUiPreferences.Load(path);
            Assert.Equal("en-US", loaded.Language);
            Assert.Empty(loaded.RecentProjects);
        });
    }

    [Fact]
    public void OpenProject_RemembersNewestFirst_Deduplicates_PersistsAndRestores()
    {
        RunSta(dir =>
        {
            string prefsPath = Path.Combine(dir, "ui.json");
            Assert.True(new UserUiPreferences { Language = "en-US" }.Save(prefsPath));

            string p1 = Path.Combine(dir, "first.ocs");
            string p2 = Path.Combine(dir, "second.ocs");
            CreateProject(p1, "FirstMat");
            CreateProject(p2, "SecondMat");

            var app = new AppViewModel(new LogService(), new NullFileDialogService(),
                Path.Combine(dir, "init.db"), uiPreferencesPath: prefsPath);
            try
            {
                Assert.True(app.OpenProjectFromPath(p1));
                Assert.Equal([p1], app.RecentProjects);
                Assert.True(app.OpenProjectFromPath(p2));
                Assert.Equal([p2, p1], app.RecentProjects);
                Assert.True(app.OpenProjectFromPath(p1));
                Assert.Equal([p1, p2], app.RecentProjects);

                var prefs = UserUiPreferences.Load(prefsPath);
                Assert.Equal("en-US", prefs.Language);
                Assert.Equal([p1, p2], prefs.RecentProjects);
            }
            finally { app.db.Dispose(); }

            var restored = new AppViewModel(new LogService(), new NullFileDialogService(),
                Path.Combine(dir, "restored.db"), uiPreferencesPath: prefsPath);
            try
            {
                Assert.Equal([p1, p2], restored.RecentProjects);

                restored.OpenRecentProjectCommand.Execute(p2);
                Assert.Equal(p2, restored.CurrentProjectPath);
                Assert.Equal([p2, p1], restored.RecentProjects);
                Assert.Equal([p2, p1], UserUiPreferences.Load(prefsPath).RecentProjects);

                restored.ClearRecentProjectsCommand.Execute(null);
                Assert.Empty(restored.RecentProjects);
                var prefs = UserUiPreferences.Load(prefsPath);
                Assert.Empty(prefs.RecentProjects);
                Assert.Equal("en-US", prefs.Language);
            }
            finally { restored.db.Dispose(); }
        });
    }

    [Fact]
    public void LoadRecentProjects_NormalizesDeduplicatesAndCapsAtLimit()
    {
        RunSta(dir =>
        {
            string prefsPath = Path.Combine(dir, "ui.json");
            var many = Enumerable.Range(0, UserUiPreferences.MaxRecentProjects + 3)
                .Select(i => Path.Combine(dir, $"p{i}.ocs"))
                .ToList();
            var stored = new List<string> { many[0], many[0] };
            stored.AddRange(many.Skip(1));
            Assert.True(new UserUiPreferences { RecentProjects = stored }.Save(prefsPath));

            var app = new AppViewModel(new LogService(), new NullFileDialogService(),
                Path.Combine(dir, "init.db"), uiPreferencesPath: prefsPath);
            try
            {
                Assert.Equal(UserUiPreferences.MaxRecentProjects, app.RecentProjects.Count);
                Assert.Equal(many.Take(UserUiPreferences.MaxRecentProjects), app.RecentProjects);
            }
            finally { app.db.Dispose(); }
        });
    }

    [Fact]
    public void OpenRecentProject_MissingFile_WarnsAndRemovesEntry()
    {
        RunSta(dir =>
        {
            string prefsPath = Path.Combine(dir, "ui.json");
            string missing = Path.Combine(dir, "gone.ocs");
            Assert.True(new UserUiPreferences { RecentProjects = [missing] }.Save(prefsPath));

            var app = new AppViewModel(new LogService(), new NullFileDialogService(),
                Path.Combine(dir, "init.db"), new RecordingNotifier(), prefsPath);
            try
            {
                app.OpenRecentProjectCommand.Execute(missing);
                Assert.Empty(app.RecentProjects);
                Assert.Single(((RecordingNotifier)app.Notifier).Warnings);
                Assert.Empty(UserUiPreferences.Load(prefsPath).RecentProjects);
            }
            finally { app.db.Dispose(); }
        });
    }
}
