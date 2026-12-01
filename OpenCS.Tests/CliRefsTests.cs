using OpenCS.Cli;
using Xunit;

namespace OpenCS.Tests;

/// <summary>Ссылки консоли на объекты: id, точный тег, псевдонимы, начало тега.</summary>
[Collection("Loc language")]
public sealed class CliRefsTests : IDisposable
{
    public CliRefsTests() => OpenCS.Utilites.Loc.SetLanguage("ru-RU");
    public void Dispose() => OpenCS.Utilites.Loc.SetLanguage(null);

    sealed record Item(int Id, string Tag, string Alias = "");

    static readonly Item[] Materials =
    [
        new(1, "B25"), new(2, "A240 (6-40 мм)"), new(3, "A400 (6-8 мм)"), new(4, "A400 (10-40 мм)"), new(5, "A2400"),
    ];

    static Item Mat(string spec) => CliRefs.Resolve(Materials, spec, i => i.Id, i => i.Tag, "CliKindMaterial", prefix: true);

    [Fact]
    public void Начало_имени_по_границе_слова()
    {
        Assert.Equal(2, Mat("A240").Id);
        Assert.Equal(2, Mat("а240").Id);                         // кириллица и регистр
        Assert.Equal(1, Mat("B25").Id);                          // точный тег раньше начала
        Assert.Equal(1, Mat("В25").Id);                          // кириллическая «В» — тоже бетон B25
        Assert.Equal(4, Mat("A400 (10").Id);
        var amb = Assert.Throws<CliException>(() => Mat("A400"));
        Assert.Equal(CliExitCode.Usage, amb.ExitCode);
        Assert.Contains("#3", amb.Message);
        Assert.Contains("#4", amb.Message);
        Assert.Throws<CliException>(() => Mat("A24"));           // не граница слова
        Assert.Equal(5, Mat("#5").Id);
    }

    [Fact]
    public void Без_флага_начало_не_ищется()
    {
        Assert.Throws<CliException>(() => CliRefs.Resolve(Materials, "A240", i => i.Id, i => i.Tag, "CliKindMaterial"));
    }

    [Fact]
    public void Псевдонимы_без_пробелов_минуса_и_запятой()
    {
        Item[] joints = [new(7, "", "В/1, +7,200"), new(8, "", "В/1, −0,300")];
        Item J(string spec) => CliRefs.Resolve(joints, spec, i => i.Id, i => i.Tag, "CliKindPunchingJoint", aliases: i => [i.Alias]);
        Assert.Equal(7, J("В/1, +7,200").Id);
        Assert.Equal(7, J("B/1,+7.200").Id);
        Assert.Equal(8, J("В/1, -0,300").Id);
        Assert.Throws<CliException>(() => J("В/1"));
    }
}
