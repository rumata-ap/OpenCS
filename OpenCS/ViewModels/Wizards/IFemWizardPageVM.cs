using System.Collections.ObjectModel;
using CScore.Fem.Wizards.Sketch;
using OpenCS.Services;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Страница мастера в окне: ошибки, эскиз, загружения, подписи путей ошибок.</summary>
public interface IFemWizardPageVM
{
    /// <summary>Ошибки текущих параметров (с подставленными текстами).</summary>
    IReadOnlyList<FieldError> Errors { get; }

    /// <summary>Последний верный эскиз.</summary>
    WizardSketch? Sketch { get; }

    FemWizardLoadCasesVM LoadCases { get; }

    /// <summary>Параметры поменялись (после проверки).</summary>
    event Action? Changed;

    /// <summary>Подпись поля по пути ошибки — для подсказки у кнопки «Создать».</summary>
    string PathLabel(string path);

    /// <summary>Раскладывает ошибки по полям и строкам.</summary>
    void ApplyErrors(IReadOnlyList<FieldError> errors);
}

/// <summary>Общие приёмы страниц мастеров.</summary>
public static class FemWizardPages
{
    /// <summary>Список вариантов — на месте: строки с выбранным значением не теряют его при смене соседних вариантов.</summary>
    public static void Sync<T>(ObservableCollection<WizardOption<T>> target, IReadOnlyList<WizardOption<T>> want)
    {
        for (int i = target.Count - 1; i >= 0; i--)
            if (!want.Contains(target[i])) target.RemoveAt(i);
        for (int i = 0; i < want.Count; i++)
            if (i >= target.Count || target[i] != want[i]) target.Insert(i, want[i]);
    }
}
