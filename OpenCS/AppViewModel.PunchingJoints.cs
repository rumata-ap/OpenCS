using System.Windows;
using CScore;
using OpenCS.Services;
using OpenCS.Tasks;
using OpenCS.Utilites;
using OpenCS.ViewModels;

namespace OpenCS
{
   /// <summary>Команды узла «Узлы продавливания».</summary>
   public partial class AppViewModel
   {
      PunchingJointsNode? projectPunchingJoints;

      /// <summary>Узлы продавливания проекта (основное дерево).</summary>
      public PunchingJointsNode? ProjectPunchingJoints
      {
         get => projectPunchingJoints;
         private set { projectPunchingJoints = value; OnPropertyChanged(); }
      }

      /// <summary>Редактор узла (окно параметров в режиме «узел»): сохраняет и возвращает узел; null — «Отмена». Заменяется в тестах.</summary>
      public Func<PunchingJoint, Window?, PunchingJoint?> ShowPunchingJointEditor { get; set; } = (_, _) => null;

      public void NewPunchingJoint()
      {
         if (ShowPunchingJointEditor(new PunchingJoint(), Application.Current?.MainWindow) is { } saved)
            LogService.Info(string.Format(Loc.S("PunchingJointCreated"), PunchingJointLabel.Display(saved, PunchingJointService.GridOf(db, saved))));
      }

      public PunchingJoint? EditPunchingJoint(PunchingJoint joint, Window? owner = null)
         => ShowPunchingJointEditor(joint.Clone(), owner ?? Application.Current?.MainWindow);

      public void DuplicatePunchingJoint(PunchingJoint joint) => PunchingJointService.Duplicate(db, joint);

      public void DeletePunchingJoint(PunchingJoint joint)
      {
         int tasks = PunchingJointService.Tasks(db, joint.Id).Count;
         string title = PunchingJointLabel.Display(joint, PunchingJointService.GridOf(db, joint));
         string question = tasks > 0
            ? string.Format(Loc.S("PunchingJointDeleteWithTasks"), title, tasks)
            : string.Format(Loc.S("PunchingJointDeleteConfirm"), title);
         if (AskConfirmDelete(question) != MessageBoxResult.Yes) return;
         PunchingJointService.Delete(db, joint);
         if (tasks > 0) CalcTaskModified?.Invoke();
      }

      /// <summary>Узел и вид для следующей создаваемой задачи — читает диалог задачи.</summary>
      internal int? PendingPunchingJointId { get; private set; }
      internal string? PendingPunchingKind { get; private set; }

      /// <summary>Новая задача продавливания (одиночная или пакет) по узлу: обычный диалог задачи, затем окно параметров.</summary>
      public void NewPunchingTaskForJoint(PunchingJoint joint, bool batch)
      {
         PendingPunchingJointId = joint.Id;
         PendingPunchingKind = batch ? PunchingBatchRunner.Kind : PunchingRunner.Kind;
         try { NewCalcTask("uls"); }
         finally { PendingPunchingJointId = null; PendingPunchingKind = null; }
         ProjectPunchingJoints?.Reload();
      }

      System.Windows.Input.ICommand? extractPunchingJointCommand;

      /// <summary>«Вынести в узел» из меню задачи: доступно у продавливания без узла.</summary>
      public System.Windows.Input.ICommand ExtractPunchingJointCommand => extractPunchingJointCommand ??= new RelayCommand(
         p => { if (p is CalcTask t) ExtractPunchingJoint([t]); },
         p => p is CalcTask t && PunchingBatchRunner.IsPunchingKind(t.Kind) && PunchingJointService.JointIdOf(t) is null);

      /// <summary>«Вынести в узел»: разделы задач — в новые узлы; редактор открывается, если задача одна.</summary>
      public void ExtractPunchingJoint(IReadOnlyList<CalcTask> tasks)
      {
         var eligible = tasks.Where(t => PunchingBatchRunner.IsPunchingKind(t.Kind) && PunchingJointService.JointIdOf(t) is null).ToList();
         if (eligible.Count == 0) return;
         PunchingJoint? last = null;
         foreach (var t in eligible) last = PunchingJointService.Extract(db, t);
         ProjectPunchingJoints?.Reload();
         CalcTaskModified?.Invoke();
         if (eligible.Count == 1 && last is not null) EditPunchingJoint(last);
      }
   }
}
