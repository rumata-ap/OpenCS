using System.Collections.ObjectModel;
using System.Windows.Input;
using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;
using OpenCS.ViewModels.Ground;

namespace OpenCS
{
    /// <summary>Команды, дерево и навигация вкладки «Грунт» в главном окне OpenCS.</summary>
    public partial class AppViewModel
    {
        public ObservableCollection<GroundSiteTreeNode> GroundTreeRoots { get; } = [];
        public int? CurrentGroundSiteId { get; set; }

        public ICommand AddGroundSiteCommand { get; private set; } = null!;
        public ICommand ImportGroundSldCommand { get; private set; } = null!;
        public ICommand ExportGroundSldCommand { get; private set; } = null!;
        public ICommand ImportGroundDxfCommand { get; private set; } = null!;
        public ICommand RefreshGroundTreeCommand { get; private set; } = null!;

        internal DatabaseService GroundDb => db;

        void InitGroundCommands()
        {
            AddGroundSiteCommand = new RelayCommand(_ => AddGroundSite());
            ImportGroundSldCommand = new RelayCommand(_ => _ = ImportGroundSldAsync(), _ => !IsBusy);
            ExportGroundSldCommand = new RelayCommand(p => ExportGroundSld(p as int? ?? CurrentGroundSiteId));
            ImportGroundDxfCommand = new RelayCommand(p => ImportGroundDxf(p as int? ?? CurrentGroundSiteId));
            RefreshGroundTreeCommand = new RelayCommand(_ => RefreshGroundTree());
        }

        /// <summary>Перестраивает дерево площадок вкладки «Грунт» с сохранением раскрытых узлов.</summary>
        public void RefreshGroundTree()
        {
            var expanded = new HashSet<string>(StringComparer.Ordinal);
            static void Collect(IEnumerable<GroundTreeNode> nodes, HashSet<string> set)
            {
                foreach (var n in nodes)
                {
                    if (n.IsExpanded) set.Add(n.Key);
                    Collect(n.Children, set);
                }
            }
            Collect(GroundTreeRoots, expanded);

            GroundTreeRoots.Clear();
            foreach (var root in GroundTreeBuilder.BuildRoots(db, expanded))
                GroundTreeRoots.Add(root);

            if (!GroundTreeRoots.Any(s => s.SiteId == CurrentGroundSiteId))
                CurrentGroundSiteId = GroundTreeRoots.FirstOrDefault()?.SiteId;
        }

        /// <summary>Создаёт новую площадку (с «Сооружением 1») и открывает её страницу.</summary>
        public void AddGroundSite()
        {
            var site = new GroundProjectService(db).CreateSite();
            CurrentGroundSiteId = site.Id;
            MarkDirty();
            RefreshGroundTree();
            CurrentPage = new Views.Ground.GroundSitePage(this, site.Id);
        }

        /// <summary>Импортирует файл ЛИРА-ГРУНТ (.sld) в новую площадку асинхронно.</summary>
        public void ImportGroundSld() => _ = ImportGroundSldAsync();

        /// <summary>Асинхронно импортирует файл ЛИРА-ГРУНТ (.sld) с индикатором прогресса и возможностью отмены.</summary>
        public async Task ImportGroundSldAsync()
        {
            var path = FileDialogService.OpenFile(Loc.S("GroundFilterSld"), Loc.S("GroundImportSld"));
            if (string.IsNullOrWhiteSpace(path)) return;
            var cts = BeginBusyWithCancellation(Loc.S("GroundBusyImportSld"), indeterminate: true);
            try
            {
                await Task.Yield();
                var mapped = await Task.Run(() => GroundSldService.ReadAndMapSld(path), cts.Token);
                cts.Token.ThrowIfCancellationRequested();

                ReportBusyProgress(0.65, Loc.S("GroundBusySavingSld"));
                await Task.Yield();
                var site = new GroundSldService(db).SaveMappedSite(mapped);

                ReportBusyProgress(0.9, Loc.S("GroundBusyUpdatingUi"));
                await Task.Yield();
                CurrentGroundSiteId = site.Id;
                MarkDirty();
                RefreshGroundTree();
                CurrentPage = new Views.Ground.GroundSitePage(this, site.Id);
                LogService.Info(string.Format(Loc.S("CliGroundImportedSld"), site.Id, site.Name,
                    mapped.Iges.Count, mapped.Bores.Count, mapped.Foundations.Count));
                foreach (var warning in GroundSldService.FormatImportWarnings(mapped))
                    LogService.Warning(warning);
            }
            catch (OperationCanceledException)
            {
                LogService.Warning(Loc.S("GroundWarnImportCanceled"));
            }
            catch (Exception ex)
            {
                LogService.Error(ex.Message);
            }
            finally
            {
                EndBusy();
            }
        }

        /// <summary>Экспортирует площадку в бинарный файл ЛИРА-ГРУНТ (.sld).</summary>
        public void ExportGroundSld(int? siteId)
        {
            var targetId = siteId ?? db.GetGroundSites().FirstOrDefault()?.Id;
            if (targetId is null)
            {
                LogService.Warning(Loc.S("GroundLblNoSite"));
                return;
            }
            var path = FileDialogService.SaveFile(Loc.S("GroundFilterSld"), ".sld", Loc.S("GroundExportSld"));
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var sldSvc = new GroundSldService(db);
                var warn = sldSvc.BuildSldExportWarning(targetId.Value);
                sldSvc.ExportSld(targetId.Value, path);
                LogService.Info(string.Format(Loc.S("GroundLblExported"), path));
                if (!string.IsNullOrEmpty(warn))
                    LogService.Warning(warn);
            }
            catch (Exception ex)
            {
                LogService.Error(ex.Message);
            }
        }

        /// <summary>Импортирует скважины из DXF в указанную или первую площадку.</summary>
        public void ImportGroundDxf(int? siteId)
        {
            var path = FileDialogService.OpenFile(Loc.S("GroundFilterDxf"), Loc.S("GroundImportDxf"));
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var targetId = siteId ?? db.GetGroundSites().FirstOrDefault()?.Id ?? new GroundProjectService(db).CreateSite().Id;
                var added = new GroundCadService(db).ImportBores(targetId, path);
                CurrentGroundSiteId = targetId;
                MarkDirty();
                RefreshGroundTree();
                if (CurrentPage is Views.Ground.GroundSitePage page) page.Reload();
                if (CurrentPage is Views.Ground.GroundBoresPage bores) bores.Reload();
                LogService.Info(string.Format(Loc.S("GroundLblImportedBores"), added));
            }
            catch (Exception ex)
            {
                LogService.Error(ex.Message);
            }
        }

        /// <summary>Открывает контекстную страницу в правой области для выбранного узла groundTree.</summary>
        public void OpenGroundNodePage(GroundTreeNode node)
        {
            CurrentGroundSiteId = node.SiteId;
            switch (node)
            {
                case GroundSiteTreeNode s:
                    CurrentPage = new Views.Ground.GroundSitePage(this, s.Site.Id);
                    break;
                case GroundIgesFolderNode f:
                    CurrentPage = new Views.Ground.GroundIgesPage(this, f.SiteId);
                    break;
                case GroundIgeTreeNode i:
                    CurrentPage = new Views.Ground.GroundIgesPage(this, i.SiteId, i.Ige.Id);
                    break;
                case GroundBoresFolderNode bf:
                    CurrentPage = new Views.Ground.GroundBoresPage(this, bf.SiteId);
                    break;
                case GroundBoreTreeNode b:
                    CurrentPage = new Views.Ground.GroundBoreLayersPage(this, b.SiteId, b.Bore.Id);
                    break;
                case GroundSectionsFolderNode sf:
                {
                    var firstSec = db.GetGroundSections(sf.SiteId).FirstOrDefault();
                    if (firstSec is null)
                    {
                        firstSec = new GroundSection { SiteId = sf.SiteId, Num = 1, Name = "1-1", PointsJson = "[]", StepM = 2.0 };
                        db.InsertGroundSection(firstSec);
                        MarkDirty();
                        RefreshGroundTree();
                    }
                    CurrentPage = new Views.Ground.GroundSectionPage(this, sf.SiteId, firstSec.Id);
                    break;
                }
                case GroundSectionTreeNode sec:
                    CurrentPage = new Views.Ground.GroundSectionPage(this, sec.SiteId, sec.Section.Id);
                    break;
                case GroundTerrainNode terrain:
                    CurrentPage = new Views.Ground.GroundSitePage(this, terrain.SiteId,
                        terrain.Design ? Views.Ground.SiteView.Design : Views.Ground.SiteView.Natural);
                    break;
                case GroundStructuresFolderNode stf:
                    CurrentPage = new Views.Ground.GroundSitePage(this, stf.SiteId, Views.Ground.SiteView.Structures);
                    break;
                case GroundStructureTreeNode st:
                    CurrentPage = new Views.Ground.GroundStructurePage(this, st.SiteId, st.Structure.Id);
                    break;
                case GroundParametersNode pl:
                    CurrentPage = new Views.Ground.GroundStructurePage(this, pl.SiteId, pl.Structure.Id);
                    break;
                case GroundFoundationsFolderNode ff:
                    CurrentPage = new Views.Ground.GroundFoundationsPage(this, ff.SiteId, ff.Structure.Id);
                    break;
                case GroundFoundationsOverflowNode ov:
                    CurrentPage = new Views.Ground.GroundFoundationsPage(this, ov.SiteId, ov.Structure.Id);
                    break;
                case GroundFoundationTreeNode fn:
                    CurrentPage = new Views.Ground.GroundFoundationPage(this, fn.SiteId, fn.Foundation.Id, initialTab: 0);
                    break;
                case GroundLoadsFolderNode lf:
                    CurrentPage = new Views.Ground.GroundFoundationPage(this, lf.SiteId, lf.Foundation.Id, initialTab: 1);
                    break;
                case GroundPilesFolderNode pf:
                    CurrentPage = new Views.Ground.GroundFoundationPage(this, pf.SiteId, pf.Foundation.Id, initialTab: 2);
                    break;
                case GroundCalcsFolderNode cf:
                    CurrentPage = new Views.Ground.GroundSitePage(this, cf.SiteId);
                    break;
                case GroundCalcResultTreeNode cr:
                    CurrentPage = new Views.Ground.GroundFoundationPage(this, cr.SiteId, cr.Result.TargetId, initialTab: 3, resultId: cr.Result.Id);
                    break;
            }
        }
    }
}
