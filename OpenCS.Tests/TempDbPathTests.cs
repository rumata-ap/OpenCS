using Xunit;

namespace OpenCS.Tests;

/// <summary>Временная база нового проекта: недоступная TEMP процесса (C:\WINDOWS\TEMP) не роняет запуск.</summary>
public class TempDbPathTests
{
    [Fact]
    public void Недоступная_папка_пропускается()
    {
        string root = Path.Combine(Path.GetTempPath(), $"opencs_tmpdb_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            // Первая кандидатка — путь «внутри файла»: папку создать нельзя (как запрет доступа к системной TEMP).
            string blocker = Path.Combine(root, "файл");
            File.WriteAllText(blocker, "");
            string good = Path.Combine(root, "ok");
            string path = AppViewModel.GetTempDbPath([Path.Combine(blocker, "temp"), good]);
            Assert.Equal(good, Path.GetDirectoryName(path));
            Assert.Equal($"opencs_new_{Environment.ProcessId}.db", Path.GetFileName(path));
            Assert.Throws<IOException>(() => AppViewModel.GetTempDbPath([Path.Combine(blocker, "temp")]));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
