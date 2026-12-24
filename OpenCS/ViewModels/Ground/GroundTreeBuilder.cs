using CSground.Domain;
using OpenCS.Services.Ground;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Ground;

/// <summary>Собирает иерархию дерева вкладки «Грунт» из SQLite с сохранением состояния раскрытых узлов.</summary>
public static class GroundTreeBuilder
{
    /// <summary>Максимальное число узлов фундаментов на одно сооружение в дереве.</summary>
    public const int MaxFoundationNodesPerStructure = 200;

    /// <summary>Порог авто-раскрытия папки фундаментов (большие списки сворачиваются по умолчанию).</summary>
    public const int AutoExpandFoundationsLimit = 50;

    /// <summary>Строит список корневых узлов площадок без загрузки лишних контуров и нагрузок.</summary>
    public static List<GroundSiteTreeNode> BuildRoots(DatabaseService db, ISet<string>? expandedKeys = null)
    {
        bool IsExp(string key, bool def) => expandedKeys is null || expandedKeys.Count == 0 ? def : expandedKeys.Contains(key);

        var roots = new List<GroundSiteTreeNode>();
        foreach (var site in db.GetGroundSites())
        {
            var iges = db.GetGroundIges(site.Id);
            var bores = db.GetGroundBores(site.Id, includeLayers: false);
            var sections = db.GetGroundSections(site.Id);
            var structures = db.GetGroundStructures(site.Id);
            var foundationCounts = db.GetGroundFoundationCountsBySite(site.Id);
            var calcResults = db.GetGroundCalcResults(site.Id);

            var siteKey = $"site:{site.Id}";
            var siteNode = new GroundSiteTreeNode
            {
                Key = siteKey,
                SiteId = site.Id,
                Site = site,
                Title = string.IsNullOrWhiteSpace(site.Name) ? string.Format(Loc.S("GroundDefaultSiteName"), site.Num) : site.Name,
                Subtitle = site.InterpStrategy switch
                {
                    GroundInterpStrategy.S2Boundary => Loc.S("GroundStrategyS2Boundary"),
                    GroundInterpStrategy.S3Boundary => Loc.S("GroundStrategyS3Boundary"),
                    GroundInterpStrategy.S3 => "S3",
                    _ => "S2"
                },
                IsBold = true,
                IsExpanded = IsExp(siteKey, true)
            };

            var terrain = new GroundTerrainNode
            {
                Key = $"terrain:{site.Id}", SiteId = site.Id, Title = Loc.S("SiteTerrain"),
                IsExpanded = IsExp($"terrain:{site.Id}", true)
            };
            terrain.Children.Add(new GroundTerrainNode
            {
                Key = $"natural:{site.Id}", SiteId = site.Id, Title = Loc.S("SiteNatural")
            });
            terrain.Children.Add(new GroundTerrainNode
            {
                Key = $"design:{site.Id}", SiteId = site.Id, Title = Loc.S("SiteDesign"), Design = true
            });
            siteNode.Children.Add(terrain);

            // ИГЭ
            var igesKey = $"iges:{site.Id}";
            var igesFolder = new GroundIgesFolderNode
            {
                Key = igesKey,
                SiteId = site.Id,
                Title = $"{Loc.S("GroundNodeIges")} ({iges.Count})",
                IsExpanded = IsExp(igesKey, false)
            };
            for (var i = 0; i < iges.Count; i++)
            {
                var ige = iges[i];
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
                Title = $"{Loc.S("GroundNodeBores")} ({bores.Count})",
                IsExpanded = IsExp(boresKey, false)
            };
            for (var i = 0; i < bores.Count; i++)
            {
                var b = bores[i];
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
                Title = $"{Loc.S("GroundNodeSections")} ({sections.Count})",
                IsExpanded = IsExp(secKey, false)
            };
            foreach (var sec in sections)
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
                Title = $"{Loc.S("GroundNodeStructures")} ({structures.Count})",
                IsExpanded = IsExp(stFolderKey, true)
            };
            foreach (var st in structures)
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

                stNode.Children.Add(new GroundParametersNode
                {
                    Key = $"parameters:{st.Id}",
                    SiteId = site.Id,
                    Structure = st,
                    Title = Loc.S("SiteParameters")
                });

                var totalFounds = foundationCounts.GetValueOrDefault(st.Id);
                var founds = totalFounds > 0
                    ? db.GetGroundFoundationsLimited(st.Id, MaxFoundationNodesPerStructure)
                    : [];
                var loadCounts = totalFounds > 0 ? db.GetGroundLoadCountsByStructure(st.Id) : [];
                var pileCounts = totalFounds > 0 ? db.GetGroundPileCountsByStructure(st.Id) : [];

                var fFolderKey = $"foundations:{st.Id}";
                var fFolder = new GroundFoundationsFolderNode
                {
                    Key = fFolderKey,
                    SiteId = site.Id,
                    Structure = st,
                    Title = $"{Loc.S("GroundNodeFoundations")} ({totalFounds})",
                    IsExpanded = IsExp(fFolderKey, totalFounds <= AutoExpandFoundationsLimit)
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
                        var pilesCount = pileCounts.GetValueOrDefault(f.Id);
                        fNode.Children.Add(new GroundPilesFolderNode
                        {
                            Key = $"piles:{f.Id}",
                            SiteId = site.Id,
                            Foundation = f,
                            Title = $"{Loc.S("GroundNodePiles")} ({pilesCount})"
                        });
                    }

                    var loadsCount = loadCounts.GetValueOrDefault(f.Id);
                    fNode.Children.Add(new GroundLoadsFolderNode
                    {
                        Key = $"loads:{f.Id}",
                        SiteId = site.Id,
                        Foundation = f,
                        Title = $"{Loc.S("GroundNodeLoads")} ({loadsCount})"
                    });

                    fFolder.Children.Add(fNode);
                }

                if (totalFounds > MaxFoundationNodesPerStructure)
                {
                    fFolder.Children.Add(new GroundFoundationsOverflowNode
                    {
                        Key = $"foundations_more:{st.Id}",
                        SiteId = site.Id,
                        Structure = st,
                        Title = string.Format(Loc.S("GroundNodeFoundationsMore"), founds.Count, totalFounds)
                    });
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
                Title = $"{Loc.S("GroundNodeCalcs")} ({calcResults.Count})",
                IsExpanded = IsExp(calcKey, false)
            };
            foreach (var r in calcResults)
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
