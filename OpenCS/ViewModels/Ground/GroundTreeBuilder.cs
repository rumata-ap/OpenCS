using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Ground;

/// <summary>Собирает иерархию дерева вкладки «Грунт» из SQLite с сохранением состояния раскрытых узлов.</summary>
public static class GroundTreeBuilder
{
    /// <summary>Строит список корневых узлов площадок.</summary>
    public static List<GroundSiteTreeNode> BuildRoots(DatabaseService db, ISet<string>? expandedKeys = null)
    {
        bool IsExp(string key, bool def) => expandedKeys is null || expandedKeys.Count == 0 ? def : expandedKeys.Contains(key);

        var roots = new List<GroundSiteTreeNode>();
        foreach (var site in db.GetGroundSites())
        {
            var bundle = GroundSiteBundle.Load(db, site.Id);
            if (bundle is null) continue;

            var siteKey = $"site:{site.Id}";
            var siteNode = new GroundSiteTreeNode
            {
                Key = siteKey,
                SiteId = site.Id,
                Site = site,
                Title = string.IsNullOrWhiteSpace(site.Name) ? string.Format(Loc.S("GroundDefaultSiteName"), site.Num) : site.Name,
                Subtitle = site.InterpStrategy == GroundInterpStrategy.S3 ? "S3" : "S2",
                IsBold = true,
                IsExpanded = IsExp(siteKey, true)
            };

            // ИГЭ
            var igesKey = $"iges:{site.Id}";
            var igesFolder = new GroundIgesFolderNode
            {
                Key = igesKey,
                SiteId = site.Id,
                Title = $"{Loc.S("GroundNodeIges")} ({bundle.Iges.Count})",
                IsExpanded = IsExp(igesKey, false)
            };
            for (var i = 0; i < bundle.Iges.Count; i++)
            {
                var ige = bundle.Iges[i];
                igesFolder.Children.Add(new GroundIgeTreeNode
                {
                    Key = $"ige:{ige.Id}",
                    SiteId = site.Id,
                    Ige = ige,
                    Title = IgeNaming.TreeTitle(ige, i + 1),
                    SwatchColor = IgePalette.Resolve(ige.Color, i + 1)
                });
            }
            siteNode.Children.Add(igesFolder);

            // Скважины
            var boresKey = $"bores:{site.Id}";
            var boresFolder = new GroundBoresFolderNode
            {
                Key = boresKey,
                SiteId = site.Id,
                Title = $"{Loc.S("GroundNodeBores")} ({bundle.Bores.Count})",
                IsExpanded = IsExp(boresKey, false)
            };
            for (var i = 0; i < bundle.Bores.Count; i++)
            {
                var b = bundle.Bores[i];
                boresFolder.Children.Add(new GroundBoreTreeNode
                {
                    Key = $"bore:{b.Id}",
                    SiteId = site.Id,
                    Bore = b,
                    Title = BoreNaming.TreeTitle(b, i + 1)
                });
            }
            siteNode.Children.Add(boresFolder);

            // Георазрезы
            var secKey = $"sections:{site.Id}";
            var sectionsFolder = new GroundSectionsFolderNode
            {
                Key = secKey,
                SiteId = site.Id,
                Title = $"{Loc.S("GroundNodeSections")} ({bundle.Sections.Count})",
                IsExpanded = IsExp(secKey, false)
            };
            foreach (var sec in bundle.Sections)
            {
                sectionsFolder.Children.Add(new GroundSectionTreeNode
                {
                    Key = $"section:{sec.Id}",
                    SiteId = site.Id,
                    Section = sec,
                    Title = string.IsNullOrWhiteSpace(sec.Name) ? $"Разрез {sec.Num}" : sec.Name
                });
            }
            siteNode.Children.Add(sectionsFolder);

            // Сооружения
            var stFolderKey = $"structures:{site.Id}";
            var stFolder = new GroundStructuresFolderNode
            {
                Key = stFolderKey,
                SiteId = site.Id,
                Title = $"{Loc.S("GroundNodeStructures")} ({bundle.Structures.Count})",
                IsExpanded = IsExp(stFolderKey, true)
            };
            foreach (var st in bundle.Structures)
            {
                var stKey = $"structure:{st.Id}";
                var stNode = new GroundStructureTreeNode
                {
                    Key = stKey,
                    SiteId = site.Id,
                    Structure = st,
                    Title = string.IsNullOrWhiteSpace(st.Name) ? string.Format(Loc.S("GroundDefaultStructureName"), st.Num) : st.Name,
                    IsExpanded = IsExp(stKey, true)
                };

                var planningVerts = bundle.PlanningByStructure.GetValueOrDefault(st.Id) ?? [];
                stNode.Children.Add(new GroundPlanningTreeNode
                {
                    Key = $"planning:{st.Id}",
                    SiteId = site.Id,
                    Structure = st,
                    Title = $"{Loc.S("GroundNodePlanning")} ({planningVerts.Count})"
                });

                var founds = bundle.FoundationsByStructure.GetValueOrDefault(st.Id) ?? [];
                var fFolderKey = $"foundations:{st.Id}";
                var fFolder = new GroundFoundationsFolderNode
                {
                    Key = fFolderKey,
                    SiteId = site.Id,
                    Structure = st,
                    Title = $"{Loc.S("GroundNodeFoundations")} ({founds.Count})",
                    IsExpanded = IsExp(fFolderKey, true)
                };
                foreach (var f in founds)
                {
                    var fKey = $"foundation:{f.Id}";
                    var fNode = new GroundFoundationTreeNode
                    {
                        Key = fKey,
                        SiteId = site.Id,
                        Foundation = f,
                        Title = string.IsNullOrWhiteSpace(f.Name) ? $"Ф-{f.Num}" : f.Name,
                        BadgeText = GroundFoundationTreeNode.KindLabel(f.Kind),
                        BadgeColor = GroundFoundationTreeNode.KindColor(f.Kind),
                        IsExpanded = IsExp(fKey, false)
                    };

                    if (f.Kind == GroundFoundationKind.Pile)
                    {
                        var pilesCount = bundle.PilesByFoundation.GetValueOrDefault(f.Id)?.Count ?? 0;
                        fNode.Children.Add(new GroundPilesFolderNode
                        {
                            Key = $"piles:{f.Id}",
                            SiteId = site.Id,
                            Foundation = f,
                            Title = $"{Loc.S("GroundNodePiles")} ({pilesCount})"
                        });
                    }

                    var loadsCount = bundle.LoadsByFoundation.GetValueOrDefault(f.Id)?.Count ?? 0;
                    fNode.Children.Add(new GroundLoadsFolderNode
                    {
                        Key = $"loads:{f.Id}",
                        SiteId = site.Id,
                        Foundation = f,
                        Title = $"{Loc.S("GroundNodeLoads")} ({loadsCount})"
                    });

                    fFolder.Children.Add(fNode);
                }
                stNode.Children.Add(fFolder);
                stFolder.Children.Add(stNode);
            }
            siteNode.Children.Add(stFolder);

            // Расчёты
            var calcKey = $"calcs:{site.Id}";
            var calcFolder = new GroundCalcsFolderNode
            {
                Key = calcKey,
                SiteId = site.Id,
                Title = $"{Loc.S("GroundNodeCalcs")} ({bundle.CalcResults.Count})",
                IsExpanded = IsExp(calcKey, false)
            };
            foreach (var r in bundle.CalcResults)
            {
                calcFolder.Children.Add(new GroundCalcResultTreeNode
                {
                    Key = $"calc:{r.Id}",
                    SiteId = site.Id,
                    Result = r,
                    Title = string.IsNullOrWhiteSpace(r.Name) ? r.CalcKind.ToDbCode() : r.Name,
                    Subtitle = r.CreatedAt
                });
            }
            siteNode.Children.Add(calcFolder);

            roots.Add(siteNode);
        }

        return roots;
    }
}
