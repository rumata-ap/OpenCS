using CScore;
using CScore.Fire.Entities;

using OpenCS.Services;
using OpenCS.Utilites;
using OpenCS.ViewModels;
using OpenCS.Views;

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace OpenCS
{
   /// <summary>
   /// Interaction logic for MainWindow.xaml
   /// </summary>
   public partial class MainWindow : Window
   {
      public AppViewModel vm;

      CalcTasksRootNode? _tasksRoot;

      public MainWindow()
      {
         InitializeComponent();

         var logService = new LogService();
         var fileDialogService = new WpfFileDialogService();

         DataContext = new AppViewModel(logService, fileDialogService,
             uiPreferencesPath: Utilites.UserUiPreferences.DefaultPath);
         vm = (AppViewModel)DataContext;
         vm.ApplyStartupLanguage();
         vm.RecentProjects.CollectionChanged += (_, _) => RebuildRecentProjectsMenu();
         RebuildRecentProjectsMenu();
         // Горячие клавиши редактора схемы работают, где бы ни был фокус в окне (дерево, 3D, панели), кроме полей ввода.
         PreviewKeyDown += (_, e) =>
         {
            if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control && vm.CurrentPage is Views.FemSchemaPage page
                && System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase
                && page.HandleShortcut(e.Key))
               e.Handled = true;
         };
         vm.FireSectionReselect += def =>
         {
            // Подписи огневых сечений перестроены — вернуть выделение тому же элементу (без перехода по дереву).
            fireNode.UpdateLayout();
            if (fireNode.ItemContainerGenerator.ContainerFromItem(def) is TreeViewItem item) item.IsSelected = true;
         };

         vm.LogService.LogEntries.CollectionChanged += (_, _) =>
            Dispatcher.BeginInvoke(() =>
            {
               if (LoggerListBox.Items.Count > 0)
                  LoggerListBox.ScrollIntoView(LoggerListBox.Items[^1]);
            });

         Loaded += (_, _) =>
         {
            RebuildTasksRoot();
            vm.CalcTaskModified += () => _tasksRoot?.Rebuild();
         };
         vm.PropertyChanged += (_, e2) =>
         {
            if (e2.PropertyName == nameof(AppViewModel.CalcTasks))
               RebuildTasksRoot();
            else if (e2.PropertyName == nameof(AppViewModel.LangID))
            {
               _tasksRoot?.RefreshLanguage();
               RebuildRecentProjectsMenu();
            }
         };
      }

      /// <summary>Пересобирает подменю «Файл → Последние» по текущему списку путей и языку интерфейса.</summary>
      void RebuildRecentProjectsMenu()
      {
         recentProjectsMenu.Items.Clear();
         if (vm.RecentProjects.Count == 0)
         {
            recentProjectsMenu.Items.Add(new MenuItem
            {
               Header = Utilites.Loc.S("NoRecentProjects"),
               IsEnabled = false
            });
            return;
         }

         foreach (string path in vm.RecentProjects)
         {
            string name = System.IO.Path.GetFileName(path);
            recentProjectsMenu.Items.Add(new MenuItem
            {
               Header = string.IsNullOrEmpty(name) ? path : name,
               ToolTip = path,
               Command = vm.OpenRecentProjectCommand,
               CommandParameter = path
            });
         }
         recentProjectsMenu.Items.Add(new Separator());
         recentProjectsMenu.Items.Add(new MenuItem
         {
            Header = Utilites.Loc.S("ClearRecentProjects"),
            Command = vm.ClearRecentProjectsCommand
         });
      }

      void RebuildTasksRoot()
      {
         _tasksRoot = new CalcTasksRootNode(vm);
         tasksNode.ItemsSource = _tasksRoot.Groups;
      }

      private void About_Click(object sender, RoutedEventArgs e)
      {
         new AboutDialog { Owner = this }.ShowDialog();
      }

      private void ContourDel_Click(object sender, RoutedEventArgs e)
      {
         vm.DelContourCommand.Execute(null);
      }

      private void ConcreteAdd_Click(object sender, RoutedEventArgs e)
      {
         vm.NewMaterialFromSource(0);
      }

      private void RfsteelAdd_Click(object sender, RoutedEventArgs e)
      {
         vm.NewMaterialFromSource(1);
      }

      private void SteelAdd_Click(object sender, RoutedEventArgs e)
      {
         vm.NewMaterialFromSource(2);
      }

      private void ConcreteDel_Click(object sender, RoutedEventArgs e)
      {
         vm.DelMaterialCommand.Execute(null);
      }

      private void ExportAbaqusCdp_Click(object sender, RoutedEventArgs e)
      {
         if (sender is not MenuItem menuItem || menuItem.CommandParameter is not Material material)
            return;

         if (material.Type is not (MatType.Concrete or MatType.Steel or MatType.ReSteelF or MatType.ReSteelU))
         {
            MessageBox.Show(this, Loc.S("AbaqusCdpNotConcrete"),
               Loc.S("AbaqusCdpExportTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
         }

         new AbaqusCdpExportWindow(material) { Owner = this }.ShowDialog();
      }

      /// <summary>
      /// Правый щелчок по сечению сначала выделяет его: команды контекстного меню группы сечений
      /// («Изменить», «Удалить сечение») работают с текущим сечением, а без выделения оно не то или пустое.
      /// </summary>
      void structureTree_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
      {
         var node = e.OriginalSource as DependencyObject;
         while (node != null && node is not TreeViewItem)
            node = node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
               ? System.Windows.Media.VisualTreeHelper.GetParent(node)
               : LogicalTreeHelper.GetParent(node);
         if (node is TreeViewItem item
             && item.DataContext is CrossSection or ParametricCrossSectionTreeItem or ParametricSteelSectionTreeItem
             && !item.IsSelected)
         {
            item.IsSelected = true;
            item.Focus();
         }
      }

      private void structureTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
      {
         if (vm.SuppressTreeNavigation) return;
         if (e.NewValue is Material materialItem)
         {
            vm.CurrentMaterial = materialItem;
         }
         if (e.NewValue is CScore.Grids.CoordinateGrid projectGrid) ShowCoordinateGridPage(projectGrid);
         if (e.NewValue is ContourVM contourItem)
         {
            vm.CurrentContour = contourItem;
         }
         if (e.NewValue is MaterialChars chars)
         {
            var parent = vm.Materials.FirstOrDefault(m => m.MaterialChars.Contains(chars));
            if (parent != null)
            {
               var charVM = new MaterialCharsVM(chars, parent.Tag);
               vm.CurrentPage = new MaterialCharsPage(charVM, parent, vm);
            }
         }
          if (e.NewValue is Diagramm diagramItem)
          {
             vm.CurrentDiagram = diagramItem;
          }

          if (e.NewValue is CrossSection csItem)
          {
             vm.CurrentCrossSection = csItem;
          }

          if (e.NewValue is ParametricCrossSectionTreeItem parametricItem)
          {
             vm.CurrentCrossSection = parametricItem.Section;
          }

          if (e.NewValue is ParametricSteelSectionTreeItem parametricSteelItem)
          {
             vm.CurrentCrossSection = parametricSteelItem.Section;
          }

          if (e.NewValue is MaterialArea areaItem)
          {
             vm.CurrentMaterialArea = areaItem;
          }

          if (e.NewValue is CScore.ForceSet forceSetItem)
          {
             if (forceSetItem.Kind == "shell")
                vm.CurrentShellForceSet = forceSetItem;
             else
                vm.CurrentBarForceSet = forceSetItem;
          }

           if (e.NewValue is CScore.PlateSection plateSectionItem)
           {
              vm.CurrentPlateSection = plateSectionItem;
           }

           if (e.NewValue is CScore.PlateStrip.EquivalentSection equivalentSectionItem)
           {
              vm.CurrentEquivalentSection = equivalentSectionItem;
           }

           if (e.NewValue is FireSectionDef fireSectionItem)
          {
             vm.CurrentFireSection = fireSectionItem;
          }

          if(e.NewValue is TreeViewItem treeViewItem)
          {
             if (treeViewItem.Name == "ContoursTreeItem")
             {
                vm.CurrentPage = new ContoursView(vm);
             }
             if (treeViewItem.Name == "CirclesTreeItem")
             {
                vm.CurrentPage = new CirclesView(vm);
             }
             if (treeViewItem.Name == "tasksNode")
             {
                vm.CurrentPage = new CalcTasksPage(vm);
             }
             if (treeViewItem.Name == "fireNode")
             {
                vm.CurrentPage = null!;
             }
          }

          if (e.NewValue is CalcTasksSubGroupNode)
          {
             vm.CurrentPage = new CalcTasksPage(vm);
          }

          if (e.NewValue is CalcTaskVM calcTaskVmItem)
          {
             vm.CurrentPage = new CalcTasksPage(vm, calcTaskVmItem.Model);
          }

          if (e.NewValue is CalcResult calcResultItem)
          {
             vm.CurrentPage = new CalcResultView(calcResultItem, vm);
          }

        }

      /// <summary>КонЭ, отмеченные в дереве Ctrl+щелчком (одной схемы); пусто — меню одного элемента.</summary>
      readonly List<ViewModels.FemMemberTreeItem> multiSelectedMembers = [];

      void ClearMultiSelectedMembers()
      {
         foreach (var item in multiSelectedMembers) item.IsMultiSelected = false;
         multiSelectedMembers.Clear();
      }

      /// <summary>
      /// Ctrl+щелчок по КонЭ дерева отмечает его (или снимает отметку) без смены текущего элемента; первым в отметку
      /// попадает выделенный КонЭ той же схемы. Щелчок без Ctrl снимает все отметки.
      /// </summary>
      void FemMemberTreeItem_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
      {
         if (sender is not FrameworkElement { DataContext: ViewModels.FemMemberTreeItem item }) return;
         if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == 0)
         {
            ClearMultiSelectedMembers();
            return;
         }
         e.Handled = true;
         if (multiSelectedMembers.Count > 0 && multiSelectedMembers[0].Schema.Id != item.Schema.Id) ClearMultiSelectedMembers();
         if (multiSelectedMembers.Count == 0 && femTree.SelectedItem is ViewModels.FemMemberTreeItem current
             && current.Schema.Id == item.Schema.Id && !ReferenceEquals(current, item))
         {
            current.IsMultiSelected = true;
            multiSelectedMembers.Add(current);
         }
         item.IsMultiSelected = !item.IsMultiSelected;
         if (item.IsMultiSelected) multiSelectedMembers.Add(item);
         else multiSelectedMembers.Remove(item);
      }

      private void femTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
      {
          ClearMultiSelectedMembers();
          if (e.NewValue is ViewModels.FemSchemaTreeVM schemaTreeVM)
          {
             vm.CurrentFemSchema = schemaTreeVM.Schema;
          }
          // Разделы «Узлы», «Стержни», «Пластины» схемы, открытой в редакторе, щелчком редактор не закрывают (уход
          // спрашивал бы о правках); их таблица — из меню («Открыть страницу»).
          else if (e.NewValue is ViewModels.FemNodesSubNode nodesNode)
          {
             if (!vm.IsFemEditorOpenFor(nodesNode.Owner.Schema)) vm.CurrentPage = new Views.FemNodesView(nodesNode, vm);
          }
          else if (e.NewValue is ViewModels.FemBarsSubNode barsNode)
          {
             if (!vm.IsFemEditorOpenFor(barsNode.Owner.Schema)) vm.CurrentPage = new Views.FemBarsView(barsNode, vm);
          }
          else if (e.NewValue is ViewModels.FemShellsSubNode shellsNode)
          {
             if (!vm.IsFemEditorOpenFor(shellsNode.Owner.Schema)) vm.CurrentPage = new Views.FemShellsView(shellsNode, vm);
          }
          // Узел или КонЭ схемы, открытой в редакторе, — выделение в редакторе (страница не меняется, правки не под
          // вопросом); иначе — его страница. Страница доступна и из меню («Открыть страницу»).
          else if (e.NewValue is ViewModels.FemMemberTreeItem memberItem)
          {
             if (!vm.SelectInOpenFemEditor(memberItem.Schema, [], [memberItem.Member.ElemTag]))
                vm.CurrentPage = new Views.FemMemberPage(memberItem, vm);
          }
          else if (e.NewValue is ViewModels.FemNodeTreeItem nodeItem)
          {
             if (!vm.SelectInOpenFemEditor(nodeItem.Schema, [nodeItem.Node.NodeTag], []))
                vm.CurrentPage = new Views.FemNodePage(nodeItem, vm);
          }
          // Строки-мозаики (переменные пружины, упругое основание) щелчком не выделяются — мозаика по «Показать на схеме».
          else if (e.NewValue is ViewModels.FemBoundaryGroupItem { IsMosaic: false } boundaryGroup)
             vm.SelectFemBoundaryInEditor(boundaryGroup.Schema, boundaryGroup.Targets());
          else if (e.NewValue is ViewModels.FemBoundaryCategoryNode { Kind: not ViewModels.FemBoundaryKind.Foundation } boundaryCategory)
             vm.SelectFemBoundaryInEditor(boundaryCategory.Schema, boundaryCategory.Targets());
          // Сетка схемы, открытой в редакторе, уже видна в её 3D-виде — редактор щелчком не закрывается.
          else if (e.NewValue is CScore.Grids.CoordinateGrid schemaGrid)
          {
             var owner = vm.FemSchemas.FirstOrDefault(s => s.Id == schemaGrid.OwnerSchemaId);
             if (owner is null || !vm.IsFemEditorOpenFor(owner)) ShowCoordinateGridPage(schemaGrid);
          }
          else if (e.NewValue is ViewModels.FemLoadCaseTreeItem loadCaseItem)
             vm.ActivateFemLoadCase(loadCaseItem.Schema, loadCaseItem.LoadCase.Tag);
          else if (e.NewValue is ViewModels.FemCombinationTreeItem combinationItem)
             vm.ShowFemCombination(combinationItem.Schema, combinationItem.Definition.Tag);
          else if (e.NewValue is ViewModels.FemBoundarySubNode boundary)
             vm.SelectFemBoundaryInEditor(boundary.Schema, boundary.NodalSupports.Targets());
          else if (e.NewValue is ViewModels.FemMeshNodesSubNode meshNodesNode)
             vm.CurrentPage = new Views.FemMeshNodesView(meshNodesNode);
          else if (e.NewValue is ViewModels.FemMeshBarsSubNode meshBarsNode)
             vm.CurrentPage = new Views.FemMeshBarsView(meshBarsNode, vm);
          else if (e.NewValue is ViewModels.FemMeshShellsSubNode meshShellsNode)
             vm.CurrentPage = new Views.FemMeshShellsView(meshShellsNode, vm);
          else if (e.NewValue is CScore.ForceSet forceSetItem)
          {
             if (forceSetItem.Kind == "shell")
                vm.CurrentShellForceSet = forceSetItem;
             else
                vm.CurrentBarForceSet = forceSetItem;
          }
          else if (e.NewValue is CScore.Fem.FemMemberGroup femMemberItem)
             vm.CurrentFemMember = femMemberItem;
          else if (e.NewValue is CScore.Fem.FemCheck femCheckItem)
          {
             vm.CurrentFemCheck = femCheckItem;
             if (femCheckItem.ResultId != null)
             {
                var result = vm.db.GetCalcResultByFemCheck(femCheckItem.Id);
                if (result != null)
                   vm.CurrentPage = femCheckItem.NormCode == Tasks.PunchingFemCheckParams.NormCode
                      ? new Views.PunchingFemResultView(result, vm, femCheckItem)
                      : new Views.FemCheckResultView(result, vm.db, vm, femCheckItem);
             }
             else
             {
                // Не рассчитана — пояснение с кнопками «Запустить проверку» и «Редактировать…», а не пустая панель.
                vm.CurrentPage = new Views.FemCheckPendingView(femCheckItem, vm);
             }
          }
      }

      /// <summary>
      /// Двойной щелчок по проверке МКЭ в дереве: рассчитанная уже открыта щелчком (результат), нерассчитанная —
      /// «Редактировать…» (окно параметров с «Сохранить и рассчитать»), как двойной щелчок по загружению.
      /// </summary>
      void FemCheckTreeItem_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
      {
         if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: CScore.Fem.FemCheck check }) return;
         if (check.ResultId == null) vm.EditFemCheckCommand.Execute(check);
         e.Handled = true;
      }

      /// <summary>Двойной щелчок по загружению или комбинации в дереве — «Изменить…».</summary>
      void FemLoadTreeItem_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
      {
         if (e.ClickCount != 2 || sender is not FrameworkElement element) return;
         if (element.DataContext is ViewModels.FemLoadCaseTreeItem loadCase) vm.EditFemLoadCase(loadCase);
         else if (element.DataContext is ViewModels.FemImperfectionTreeItem imperfection) vm.EditFemImperfection(imperfection);
         else if (element.DataContext is ViewModels.FemCombinationTreeItem combination) vm.EditFemCombination(combination);
         else return;
         e.Handled = true;
      }

      /// <summary>Меню КонЭ и узлов «Конструктивные элементы», «Стержни», «Пластины» — собирается при открытии.</summary>
      void FemMembersNode_ContextMenuOpening(object sender, ContextMenuEventArgs e)
      {
         if (sender is not FrameworkElement { ContextMenu: { } menu } element) return;
         menu.Items.Clear();
         switch (element.DataContext)
         {
            case ViewModels.FemMemberTreeItem { IsMultiSelected: true } item when multiSelectedMembers.Count > 1:
               Views.FemMemberTreeMenus.FillMembers(menu.Items, item.Schema, multiSelectedMembers.ToList(), vm);
               break;
            case ViewModels.FemMemberTreeItem item:
               Views.FemMemberTreeMenus.FillMember(menu.Items, item, vm);
               break;
            case ViewModels.FemNodeTreeItem nodeItem:
               Views.FemMemberTreeMenus.FillNode(menu.Items, nodeItem, vm);
               break;
            case ViewModels.FemNodesSubNode nodes:
               Views.FemMemberTreeMenus.AddOpenPage(menu.Items, () => vm.CurrentPage = new Views.FemNodesView(nodes, vm));
               Views.FemMemberTreeMenus.FillNodes(menu.Items, nodes.Owner.Schema, vm);
               break;
            case ViewModels.FemBarsSubNode bars:
               Views.FemMemberTreeMenus.AddOpenPage(menu.Items, () => vm.CurrentPage = new Views.FemBarsView(bars, vm));
               Views.FemMemberTreeMenus.FillCategory(menu.Items, bars.Owner.Schema, bars.Members, vm, shells: false);
               break;
            case ViewModels.FemShellsSubNode shells:
               Views.FemMemberTreeMenus.AddOpenPage(menu.Items, () => vm.CurrentPage = new Views.FemShellsView(shells, vm));
               Views.FemMemberTreeMenus.FillCategory(menu.Items, shells.Owner.Schema, shells.Members, vm, shells: true);
               break;
            case ViewModels.FemBoundaryGroupItem group:
               Views.FemMemberTreeMenus.FillBoundaryGroup(menu.Items, group, vm);
               break;
            case ViewModels.FemBoundaryCategoryNode category:
               Views.FemMemberTreeMenus.FillBoundaryCategory(menu.Items, category, vm);
               break;
            case ViewModels.FemFieldsSubNode fields:
               Views.FemMemberTreeMenus.FillFields(menu.Items, fields, vm);
               break;
            case ViewModels.FemFieldItem field:
               Views.FemMemberTreeMenus.FillField(menu.Items, field, vm);
               break;
            case ViewModels.FemLoadCasesSubNode loadCases:
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemLoadCaseCreate", () => vm.CreateFemLoadCase(loadCases.Schema)));
               break;
            case ViewModels.FemLoadCaseTreeItem loadCaseItem:
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemLoadCaseActivate",
                  () => vm.ActivateFemLoadCase(loadCaseItem.Schema, loadCaseItem.LoadCase.Tag)));
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemLoadCaseEdit", () => vm.EditFemLoadCase(loadCaseItem)));
               if (loadCaseItem.IsImperfection)
               {
                  menu.Items.Add(new Separator());
                  menu.Items.Add(Views.FemMemberTreeMenus.Item("FemImperfectionAddSway",
                     () => vm.CreateFemImperfection(loadCaseItem, CScore.Fem.Imperfections.FemImperfectionKinds.Sway)));
                  menu.Items.Add(Views.FemMemberTreeMenus.Item("FemImperfectionAddBow",
                     () => vm.CreateFemImperfection(loadCaseItem, CScore.Fem.Imperfections.FemImperfectionKinds.Bow)));
                  menu.Items.Add(Views.FemMemberTreeMenus.Item("FemImperfectionAddModes",
                     () => vm.CreateFemImperfection(loadCaseItem, CScore.Fem.Imperfections.FemImperfectionKinds.Modes)));
                  menu.Items.Add(Views.FemMemberTreeMenus.Item("FemImperfectionAddWallBow",
                     () => vm.CreateFemImperfection(loadCaseItem, CScore.Fem.Imperfections.FemImperfectionKinds.WallBow)));
               }
               menu.Items.Add(new Separator());
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemLoadCaseCreate", () => vm.CreateFemLoadCase(loadCaseItem.Schema)));
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemLoadCaseDelete", () => vm.DeleteFemLoadCase(loadCaseItem)));
               break;
            case ViewModels.FemImperfectionTreeItem imperfectionItem:
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemImperfectionEdit", () => vm.EditFemImperfection(imperfectionItem)));
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemImperfectionDelete", () => vm.DeleteFemImperfection(imperfectionItem)));
               break;
            case ViewModels.FemCombinationsSubNode combinations:
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemCombinationCreate", () => vm.CreateFemCombination(combinations.Schema)));
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemCombinationsSp20", () => vm.GenerateFemSp20Combinations(combinations.Schema)));
               if (combinations.Count > 0)
               {
                  menu.Items.Add(new Separator());
                  menu.Items.Add(CountedItem("FemCombinationsDeleteAll", combinations.Count,
                     () => vm.DeleteFemCombinations(combinations.Schema, combinations.Items.ToList())));
               }
               break;
            case ViewModels.FemCombinationGroupNode group:
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemCombinationCreate", () => vm.CreateFemCombination(group.Schema)));
               menu.Items.Add(new Separator());
               menu.Items.Add(CountedItem("FemCombinationGroupDelete", group.Count,
                  () => vm.DeleteFemCombinations(group.Schema, group.Items.ToList())));
               break;
            case ViewModels.FemCombinationTreeItem combinationItem:
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemCombinationShow",
                  () => vm.ShowFemCombination(combinationItem.Schema, combinationItem.Definition.Tag)));
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemCombinationEdit", () => vm.EditFemCombination(combinationItem)));
               menu.Items.Add(new Separator());
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemCombinationCreate", () => vm.CreateFemCombination(combinationItem.Schema)));
               menu.Items.Add(Views.FemMemberTreeMenus.Item("FemCombinationDelete", () => vm.DeleteFemCombination(combinationItem)));
               break;
            case ViewModels.FemElementsSubNode all:
               Views.FemMemberTreeMenus.FillCategory(menu.Items, all.Owner.Schema,
                  [.. all.Bars.Members, .. all.Shells.Members], vm, shells: null);
               break;
         }
         if (menu.Items.Count == 0) e.Handled = true;
      }

      /// <summary>Пункт меню с числом объектов в подписи: «Удалить группу (12)».</summary>
      static MenuItem CountedItem(string key, int count, Action action)
      {
         var item = Views.FemMemberTreeMenus.Item(key, action);
         item.Header = string.Format(Loc.S(key), count);
         return item;
      }

      /// <summary>Delete в дереве: комбинация — сразу, группа типа и ветка «Комбинации» — с подтверждением.</summary>
      void structureTree_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
      {
         if (e.Key != System.Windows.Input.Key.Delete) return;
         switch (structureTree.SelectedItem)
         {
            case ViewModels.FemCombinationTreeItem item:
               vm.DeleteFemCombination(item);
               break;
            case ViewModels.FemCombinationGroupNode group:
               vm.DeleteFemCombinations(group.Schema, group.Items.ToList());
               break;
            case ViewModels.FemCombinationsSubNode combinations:
               vm.DeleteFemCombinations(combinations.Schema, combinations.Items.ToList());
               break;
            default:
               return;
         }
         e.Handled = true;
      }

      void TasksNode_Selected(object sender, RoutedEventArgs e)
      {
         vm.CurrentPage = new CalcTasksPage(vm);
         e.Handled = true;
      }

      void DeleteDiagram_Click(object sender, RoutedEventArgs e)
      {
         var item = sender as MenuItem;
         if (item == null) return;
         var target = (item.Parent as ContextMenu)?.PlacementTarget as FrameworkElement;
         var ctx = item.CommandParameter as Diagramm ?? target?.DataContext as Diagramm;
         if (ctx == null) return;
         var res = MessageBox.Show(Loc.S("ConfirmDeleteDiagram"), Loc.S("Confirmation"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
         if (res != MessageBoxResult.Yes) return;
         if (!OpenCS.Services.DiagramAuthoring.TryDelete(vm.db, ctx, out var usedBy))
         {
            MessageBox.Show(string.Format(Loc.S("DiagramUsedByMaterials"), string.Join(", ", usedBy)),
               Loc.S("Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
         }
         vm.DiagramsLive.Remove(ctx);
         if (vm.CurrentPage is Views.DiagramPage { DataContext: ViewModels.DiagramEditVM page } && page.Diagram == ctx)
         {
            ((IUnsavedChanges)page).DiscardChanges();
            vm.CurrentPage = null!;
         }
         vm.LogService.Info(string.Format(Loc.S("DiagramDeleted"), ctx.Tag));
      }

      void DeleteAllDiagrams_Click(object sender, RoutedEventArgs e)
      {
          var res = MessageBox.Show(Loc.S("ConfirmDeleteAllDiagrams"), Loc.S("Confirmation"),
             MessageBoxButton.YesNo, MessageBoxImage.Warning);
          if (res != MessageBoxResult.Yes) return;

          if (vm.CurrentPage is Views.DiagramPage { DataContext: IUnsavedChanges open })
          {
             open.DiscardChanges();
             vm.CurrentPage = null!;
          }
          int kept = 0;
          foreach (var d in vm.Diagrams.ToList())
          {
             if (OpenCS.Services.DiagramAuthoring.TryDelete(vm.db, d, out var usedBy))
                vm.DiagramsLive.Remove(d);
             else
             {
                kept++;
                vm.LogService.Warning(string.Format(Loc.S("DiagramUsedByMaterialsSkipped"), d.Tag, string.Join(", ", usedBy)));
             }
          }
          if (kept == 0) vm.LogService.Info(Loc.S("AllDiagramsDeleted"));
      }

      bool closeAfterCleanup;
      bool allowFinalClose;

      void Window_Closing(object sender, CancelEventArgs e)
      {
         // WPF закрывает окно и при сбое конструктора до создания модели.
         if (vm is null || allowFinalClose)
            return;

         // Повторный вход во время асинхронного teardown — только отменяем событие.
         if (closeAfterCleanup)
         {
            e.Cancel = true;
            return;
         }

         // Несохранённая схема МКЭ — до сохранения проекта: её правки живут только в редакторе.
         if (!vm.TryLeaveFemSchemaEditor() || !vm.TryLeaveUnsavedPage() || !vm.ConfirmSaveIfNeeded())
         {
            e.Cancel = true;
            return;
         }

         e.Cancel = true;
         closeAfterCleanup = true;
         FinishClose();
      }

      void FinishClose()
      {
         try
         {
            try { vm.db.Dispose(); }
            catch (Exception ex) { vm.LogService.Error(string.Format(Loc.S("MainDbReleaseError"), ex.Message)); }
         }
         finally
         {
            allowFinalClose = true;
            // WPF запрещает повторный Close() до выхода из текущего Closing.
            Dispatcher.BeginInvoke(new Action(Close));
         }
      }

      void CopyLogEntry_Click(object sender, RoutedEventArgs e)
      {
         if (LoggerListBox.SelectedItem is LogEntry entry)
         {
            Utilites.UiClipboard.Copy(entry.FormattedMessage, this);
         }
      }

      private void groundTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
      {
         if (e.NewValue is ViewModels.Ground.GroundTreeNode node)
            vm.OpenGroundNodePage(node);
      }

      private void GroundTreeNode_ContextMenuOpening(object sender, ContextMenuEventArgs e)
      {
         if (sender is not FrameworkElement { DataContext: ViewModels.Ground.GroundTreeNode node, ContextMenu: { } menu })
            return;
         menu.Items.Clear();

         void AddItem(string headerKey, Action action)
         {
            var icon = headerKey switch
            {
               "GroundExportSld" => "GroundIconExportSld",
               "GroundImportDxf" => "GroundIconImportDxf",
               "GroundAddColumn" => "GroundIconPlusColumn",
               "GroundAddStrip" => "GroundIconPlusStrip",
               "GroundAddRaft" => "GroundIconPlusRaft",
               "GroundAddPile" => "GroundIconPlusPile",
               "GroundDuplicate" => "CmdIcon_Duplicate",
               "GroundDelete" => "CmdIcon_Delete",
               _ => null
            };
            var mi = new MenuItem { Header = Loc.S(headerKey) };
            if (icon != null)
               mi.Icon = new System.Windows.Controls.Image { Width = 16, Height = 16, Source = (System.Windows.Media.ImageSource)FindResource(icon) };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
         }

         switch (node)
         {
            case ViewModels.Ground.GroundSiteTreeNode siteNode:
               AddItem("GroundExportSld", () => vm.ExportGroundSld(siteNode.Site.Id));
               AddItem("GroundImportDxf", () => vm.ImportGroundDxf(siteNode.Site.Id));
               menu.Items.Add(new Separator());
               AddItem("GroundDelete", () =>
               {
                  vm.GroundDb.DeleteGroundSite(siteNode.Site.Id);
                  vm.MarkDirty();
                  vm.RefreshGroundTree();
                  vm.CurrentPage = null!;
               });
               break;
            case ViewModels.Ground.GroundFoundationsFolderNode ff:
               AddItem("GroundAddColumn", () => AddFoundationQuick(ff.SiteId, ff.Structure.Id, CSground.Domain.GroundFoundationKind.Column));
               AddItem("GroundAddStrip", () => AddFoundationQuick(ff.SiteId, ff.Structure.Id, CSground.Domain.GroundFoundationKind.Strip));
               AddItem("GroundAddRaft", () => AddFoundationQuick(ff.SiteId, ff.Structure.Id, CSground.Domain.GroundFoundationKind.Raft));
               AddItem("GroundAddPile", () => AddFoundationQuick(ff.SiteId, ff.Structure.Id, CSground.Domain.GroundFoundationKind.Pile));
               break;
            case ViewModels.Ground.GroundFoundationTreeNode fn:
               AddItem("GroundDuplicate", () =>
               {
                  var copy = new Services.Ground.GroundProjectService(vm.GroundDb).DuplicateFoundation(fn.Foundation.Id);
                  if (copy != null)
                  {
                     vm.MarkDirty();
                     vm.RefreshGroundTree();
                     vm.CurrentPage = new Views.Ground.GroundFoundationPage(vm, fn.SiteId, copy.Id);
                  }
               });
               AddItem("GroundDelete", () =>
               {
                  if (vm.GroundDb.UsedByGeology(foundation: fn.Foundation.Id))
                  {
                     MessageBox.Show(OpenCS.Utilites.Loc.S("GeoInUse"));
                     return;
                  }
                  vm.GroundDb.DeleteGroundFoundation(fn.Foundation.Id);
                  vm.MarkDirty();
                  vm.RefreshGroundTree();
               });
               break;
            case ViewModels.Ground.GroundBoreTreeNode bn:
               AddItem("GroundDelete", () =>
               {
                  vm.GroundDb.DeleteGroundBore(bn.Bore.Id);
                  vm.MarkDirty();
                  vm.RefreshGroundTree();
               });
               break;
            case ViewModels.Ground.GroundSectionTreeNode sn:
               AddItem("GroundDelete", () =>
               {
                  vm.GroundDb.DeleteGroundSection(sn.Section.Id);
                  vm.MarkDirty();
                  vm.RefreshGroundTree();
               });
               break;
            case ViewModels.Ground.GroundIgeTreeNode igeNode:
               AddItem("GroundDelete", () =>
               {
                  if (!new Services.Ground.GroundProjectService(vm.GroundDb).TryDeleteIge(igeNode.Ige.Id, out var errKey) && errKey != null)
                     vm.LogService.Warning(Loc.S(errKey));
                  else
                  {
                     vm.MarkDirty();
                     vm.RefreshGroundTree();
                  }
               });
               break;
         }

         if (menu.Items.Count == 0)
            e.Handled = true;
      }

      void AddFoundationQuick(int siteId, int structureId, CSground.Domain.GroundFoundationKind kind)
      {
         var next = vm.GroundDb.GetGroundFoundations(structureId).Select(f => f.Num).DefaultIfEmpty(0).Max() + 1;
         var prefix = kind switch
         {
            CSground.Domain.GroundFoundationKind.Strip => "ЛФ",
            CSground.Domain.GroundFoundationKind.Raft => "ПФ",
            CSground.Domain.GroundFoundationKind.Pile => "СФ",
            _ => "Ф"
         };
         var f = new CSground.Domain.GroundFoundation
         {
            StructureId = structureId,
            Num = next,
            Name = $"{prefix}-{next}",
            Kind = kind,
            B = 2.0,
            L = 2.0,
            D1 = 2.0,
            H = 0.5,
            Ycf = 22.0
         };
         vm.GroundDb.InsertGroundFoundation(f);
         vm.MarkDirty();
         vm.RefreshGroundTree();
         vm.CurrentPage = new Views.Ground.GroundFoundationPage(vm, siteId, f.Id);
      }
   }
}
