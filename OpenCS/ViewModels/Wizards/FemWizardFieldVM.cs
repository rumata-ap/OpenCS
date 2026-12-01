using System.Runtime.CompilerServices;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Вариант выпадающего списка мастера: значение и подпись.</summary>
public sealed record WizardOption<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// База строки или поля мастера: текст ошибки под строкой и событие правки данных (<see cref="Edited"/>) — его
/// поднимают только сеттеры данных через <see cref="Set{T}"/>, а не ошибки и подписи, чтобы проверка не зацикливалась.
/// </summary>
public class FemWizardFieldVM : ViewModelBase
{
    string? _error;

    /// <summary>Пользователь изменил данные строки (имя свойства).</summary>
    public event Action<string>? Edited;

    /// <summary>Текст ошибки; null — нет.</summary>
    public string? Error
    {
        get => _error;
        set
        {
            if (_error == value) return;
            _error = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasError));
        }
    }

    /// <summary>Есть ошибка.</summary>
    public bool HasError => _error != null;

    /// <summary>Меняет поле данных: уведомляет привязки и поднимает <see cref="Edited"/>.</summary>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        Edited?.Invoke(name ?? "");
        return true;
    }

    /// <summary>Поднимает <see cref="Edited"/> без смены своего поля (составные правки).</summary>
    protected void RaiseEdited(string name) => Edited?.Invoke(name);

    /// <summary>Склейка нескольких ошибок строки; пусто — null.</summary>
    public static string? Join(IEnumerable<string> messages)
    {
        var list = messages.Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList();
        return list.Count == 0 ? null : string.Join(Environment.NewLine, list);
    }
}
