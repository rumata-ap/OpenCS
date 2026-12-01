using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CScore;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.ViewModels;

namespace OpenCS.Views;

/// <summary>Окно параметров задачи «Продавливание плиты (СП 63)»: форма слева, живой рисунок и результат справа.</summary>
public partial class PunchingParamsDialog : Window
{
    readonly AppViewModel? _app;
    readonly CalcTask _task;
    readonly PunchingParamsVM _vm;

    /// <summary>Нажато «Сохранить и рассчитать».</summary>
    public bool RunRequested { get; private set; }

    /// <summary>Создаёт окно для задачи проекта.</summary>
    public PunchingParamsDialog(AppViewModel app, CalcTask task)
        : this(task, CreateVM(app, task))
    {
        _app = app;
    }

    /// <summary>Создаёт окно проекта по готовой VM (редактор узла продавливания).</summary>
    public PunchingParamsDialog(AppViewModel app, CalcTask task, PunchingParamsVM vm)
        : this(task, vm)
    {
        _app = app;
    }

    /// <summary>Создаёт окно по готовой VM без сохранения в базу (проверка разметки).</summary>
    public PunchingParamsDialog(CalcTask task, PunchingParamsVM vm)
    {
        InitializeComponent();
        _task = task;
        _vm = vm;
        vm.Confirm = text => MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        vm.DeferUi = action => Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.ContextIdle);        DataContext = vm;
        Title = $"{Title} — {task.Tag}";
    }

    /// <summary>VM по задаче: одиночной — строка набора как источник усилий, пакету — все строки набора.</summary>
    static PunchingParamsVM CreateVM(AppViewModel app, CalcTask task)
    {
        var set = app.BarForceSets?.FirstOrDefault(f => f.Id == task.ForceSetId);
        var joints = app.db.GetPunchingJoints();
        var grids = app.db.GetCoordinateGrids(null).ToDictionary(g => g.Id);
        int? newJoint = app.PendingPunchingJointId;   // новая задача по узлу (действует только для пустых параметров)
        return task.Kind == PunchingBatchRunner.Kind
            ? new PunchingParamsVM(task, app.Materials ?? [], app.PlateSections ?? [], null, set?.Items ?? [], set?.Tag ?? "",
                joints, grids, newJoint) { DefaultSwClass = app.CalcSettings.PunchingSwClass }
            : new PunchingParamsVM(task, app.Materials ?? [], app.PlateSections ?? [], set?.Items.FirstOrDefault(i => i.Id == task.ForceItemId),
                joints: joints, grids: grids, newJointId: newJoint) { DefaultSwClass = app.CalcSettings.PunchingSwClass };
    }

    bool _syncingJointCombo;

    /// <summary>
    /// Выбор в списке узлов: применяется после закрытия выпадающего списка (вопрос — модальный); если VM выбор не приняла
    /// («Нет»), список возвращается к её значению. SetCurrentValue не снимает привязку OneWay.
    /// </summary>
    void JointCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingJointCombo || JointCombo.SelectedItem is not JointChoice choice || choice == _vm.SelectedJoint) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (choice != _vm.SelectedJoint) _vm.SelectedJoint = choice;
            if (Equals(JointCombo.SelectedItem, _vm.SelectedJoint)) return;
            _syncingJointCombo = true;
            try { JointCombo.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, _vm.SelectedJoint); }
            finally { _syncingJointCombo = false; }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>«Изменить узел…»: окно узла, затем новые разделы узла в форме задачи.</summary>
    void EditJoint_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || _vm.SelectedJoint.Id is not { } id || _app.db.GetPunchingJoint(id) is not { } joint) return;
        if (_app.EditPunchingJoint(joint, this) is { } saved) _vm.ReloadJoint(saved);
    }

    void Save()
    {
        _task.ParamsJson = _vm.ToJson();
        _app?.db.SaveCalcTask(_task);
    }

    /// <summary>Сохранённый узел (режим «узел»).</summary>
    PunchingJoint? _savedJoint;

    /// <summary>
    /// Запись узла: ошибки положения — сообщение, окно не закрывается; изменились исходные данные, а у задач-ссылок
    /// есть результаты, — вопрос «удалить устаревшие?» (Да — удалить, Нет — оставить, Отмена — не сохранять).
    /// </summary>
    bool SaveJoint()
    {
        var pos = _vm.JointPosition!;
        if (pos.HasErrors)
        {
            MessageBox.Show(this, pos.ErrorText, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        var after = _vm.ToJoint();
        if (_app is null) { _savedJoint = after; return true; }
        var db = _app.db;
        bool deleteResults = false;
        int results = after.Id == 0 ? 0 : PunchingJointService.ResultCount(db, after.Id);
        var before = after.Id == 0 ? null : db.GetPunchingJoint(after.Id);
        if (results > 0 && before is not null && PunchingJointService.GeometryChanged(before, after))
        {
            var answer = _app.AskYesNoCancel(string.Format(Utilites.Loc.S("PunchingJointResultsStale"),
                PunchingJointLabel.Display(after, PunchingJointService.GridOf(db, after)), results));
            if (answer is MessageBoxResult.Cancel or MessageBoxResult.None) return false;
            deleteResults = answer == MessageBoxResult.Yes;
        }
        var tasks = deleteResults ? PunchingJointService.Tasks(db, after.Id).Select(t => t.Id).ToHashSet() : [];
        PunchingJointService.Save(db, after, deleteResults);
        // Показанный результат задачи-ссылки удалён — страницу закрыть, как при удалении задачи.
        if (_app.CurrentPage is CalcResultView view && tasks.Contains(view.Result.TaskId)) _app.CurrentPage = null!;
        _savedJoint = after;
        return true;
    }

    /// <summary>Правка узла продавливания (новый — Id == 0). Возвращает сохранённый узел или null.</summary>
    public static PunchingJoint? EditJoint(AppViewModel app, PunchingJoint joint, Window? owner)
    {
        var vm = PunchingParamsVM.ForJoint(joint, app.db.GetCoordinateGrids(null), app.Materials ?? [], app.PlateSections ?? []);
        string title = joint.Id == 0 ? Utilites.Loc.S("PunchingJointNewTitle", "новый узел")
            : PunchingJointLabel.Display(joint, PunchingJointService.GridOf(app.db, joint));
        var dlg = new PunchingParamsDialog(app, new CalcTask { Kind = PunchingRunner.Kind, Tag = title }, vm)
        {
            Owner = owner ?? Application.Current?.MainWindow,
        };
        dlg.Title = $"{Utilites.Loc.S("PunchingJointEditTitle", "Узел продавливания")} — {title}";
        return dlg.ShowDialog() == true ? dlg._savedJoint : null;
    }

    /// <summary>Поле с отложенной записью (Delay) отдаёт текст в модель до проверки: Enter сразу после ввода не теряет его.</summary>
    static void FlushFocusedField() =>
        (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

    /// <summary>«Из DXF…» (режим «узел»): окно импорта в одиночном выборе, геометрия и положение строки — в форму.</summary>
    void FromDxf_Click(object sender, RoutedEventArgs e)
    {
        if (_app is null || _app.OpenPunchingJointDxf(this) is not { } source) return;
        var current = _vm.ToJoint().Geometry;
        var vm = new PunchingJointDxfImportVM(_app.db, source, _app.AcadImportSettings, _app.Materials ?? [], _app.PlateSections ?? [], current);
        var dialog = new PunchingJointDxfImportDialog(vm, _app) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Single is not { } r) return;
        _app.db.SaveAcadImportSettings(_app.AcadImportSettings);
        _vm.ApplyDxf(r.Geometry, r.Position, r.DiameterFromMark);
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        FlushFocusedField();
        if (!InputsValid()) return;
        if (_vm.IsJointMode)
        {
            if (!SaveJoint()) return;
        }
        else Save();
        DialogResult = true;
    }

    void SaveAndRun_Click(object sender, RoutedEventArgs e)
    {
        FlushFocusedField();
        if (!InputsValid() || _vm.HasErrors) return;
        Save();
        RunRequested = true;
        DialogResult = true;
    }

    /// <summary>
    /// Нет полей с нераспознанным числом (красная рамка). Иначе — сообщение и фокус на первое такое поле:
    /// в модели осталось прежнее значение, и молча сохранять его нельзя.
    /// </summary>
    bool InputsValid()
    {
        var bad = FindInvalid(this);
        if (bad is null) return true;
        MessageBox.Show(this, Utilites.Loc.S("PunchingInvalidNumber", "Поле содержит нераспознанное число. Исправьте значение, выделенное красной рамкой."),
            Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        bad.Focus();
        return false;
    }

    static TextBox? FindInvalid(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBox { IsVisible: true } tb && Validation.GetHasError(tb)) return tb;
            if (FindInvalid(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>Числовое поле при входе с клавиатуры выделяет весь текст — новый ввод заменяет старое значение.</summary>
    void NumBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox tb) tb.SelectAll();
    }

    /// <summary>Первый щелчок по неактивному числовому полю — фокус и выделение всего текста, а не курсор в середине.</summary>
    void NumBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is TextBox { IsKeyboardFocusWithin: false } tb)
        {
            e.Handled = true;
            tb.Focus();
        }
    }

    /// <summary>
    /// Открывает окно параметров; при «Сохранить и рассчитать» выполняет задачу и показывает результат.
    /// Возвращает true, если параметры сохранены.
    /// </summary>
    public static bool Edit(AppViewModel app, CalcTask task, Window? owner)
    {
        var dlg = new PunchingParamsDialog(app, task) { Owner = owner ?? Application.Current?.MainWindow };
        if (dlg.ShowDialog() != true) return false;
        if (dlg.RunRequested)
            _ = CalcTaskExecutor.RunAsync(app, task, showResult: r => app.CurrentPage = new CalcResultView(r, app));
        return true;
    }
}
