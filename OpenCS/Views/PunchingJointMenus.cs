using System.Windows.Controls;
using OpenCS.ViewModels;
using OpenCS.Views.Helpers;

namespace OpenCS.Views;

/// <summary>Контекстные меню узла «Узлы продавливания» и его строк.</summary>
public static class PunchingJointMenus
{
    public static void Fill(ContextMenu menu, object dataContext, AppViewModel vm)
    {
        menu.Items.Clear();
        if (dataContext is PunchingJointsNode)
        {
            Item(menu, "PunchingJointNew", vm.NewPunchingJoint);
            Item(menu, "PunchingJointImportDxf", vm.ImportPunchingJointsDxf);
        }
        else if (dataContext is PunchingJointItem item)
        {
            var j = item.Joint;
            Item(menu, "PunchingJointEdit", () => vm.EditPunchingJoint(j));
            Item(menu, "PunchingJointDuplicate", () => vm.DuplicatePunchingJoint(j));
            Item(menu, "PunchingJointNewTask", () => vm.NewPunchingTaskForJoint(j, batch: false));
            Item(menu, "PunchingJointNewBatch", () => vm.NewPunchingTaskForJoint(j, batch: true));
            menu.Items.Add(new Separator());
            Item(menu, "PunchingJointDelete", () => vm.DeletePunchingJoint(j));
        }
    }

    static void Item(ContextMenu menu, string key, Action action)
    {
        var item = CommandIcons.Item(key);
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }
}
