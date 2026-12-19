using CSground.Domain;

namespace CSground.Interpolation;

/// <summary>
/// Стратегия S2: послойная IDW-интерполяция с нулевой мощностью выклинившихся слоёв.
/// Для каждого ИГЭ кровля и подошва интерполируются отдельно.
/// </summary>
public static class InterpolateS2
{
    /// <summary>Строит виртуальную колонку в точке (tx, ty) по стратегии S2.</summary>
    public static VirtualBorehole Evaluate(
        IReadOnlyList<InterpolationBorehole> boreholes,
        double tx,
        double ty,
        double power = 2.0)
    {
        if (boreholes.Count == 0)
            return new VirtualBorehole { Id = $"({tx:F1},{ty:F1})", X = tx, Y = ty, Strategy = GroundInterpStrategy.S2 };

        var allXy = boreholes.Select(b => (b.X, b.Y)).ToList();
        var zTop = Idw.Interpolate(allXy, boreholes.Select(b => b.ZTop).ToList(), tx, ty, power);
        var wl = Idw.InterpolateOptional(boreholes, b => b.Wl, tx, ty, power);

        var geoBoreholes = boreholes.Where(b => b.Layers.Count > 0).ToList();
        if (geoBoreholes.Count == 0)
        {
            return new VirtualBorehole
            {
                Id = $"Виртуальная ({tx:F1},{ty:F1})",
                X = tx,
                Y = ty,
                ZTop = Math.Round(zTop, 3),
                Wl = wl is double w0 ? Math.Round(w0, 3) : null,
                Strategy = GroundInterpStrategy.S2,
                Layers = []
            };
        }

        var allIge = new HashSet<int>();
        var igeMeta = new Dictionary<int, (string Name, string Color)>();
        foreach (var b in geoBoreholes)
        {
            foreach (var layer in b.Layers)
            {
                allIge.Add(layer.IgeId);
                igeMeta.TryAdd(layer.IgeId, (layer.Name, layer.Color));
            }
        }

        var igeSorted = allIge.OrderBy(i => i).ToList();

        // Соседи выше/ниже для восстановления отметки выклинившихся слоёв
        var igeNeighbors = new Dictionary<int, (HashSet<int> Above, HashSet<int> Below)>();
        foreach (var b in geoBoreholes)
        {
            var slayers = b.Layers.OrderByDescending(l => b.AbsTop(l)).ToList();
            for (var i = 0; i < slayers.Count; i++)
            {
                var layer = slayers[i];
                if (!igeNeighbors.ContainsKey(layer.IgeId))
                    igeNeighbors[layer.IgeId] = ([], []);
                if (i > 0)
                    igeNeighbors[layer.IgeId].Above.Add(slayers[i - 1].IgeId);
                if (i < slayers.Count - 1)
                    igeNeighbors[layer.IgeId].Below.Add(slayers[i + 1].IgeId);
            }
        }

        // Средние отметки слоёв для fallback при отсутствии соседей
        var igeMidPts = new Dictionary<int, List<((double X, double Y) Xy, double Mid)>>();
        foreach (var b in geoBoreholes)
        {
            foreach (var layer in b.Layers)
            {
                var mid = (b.AbsTop(layer) + b.AbsBot(layer)) / 2.0;
                if (!igeMidPts.TryGetValue(layer.IgeId, out var list))
                {
                    list = [];
                    igeMidPts[layer.IgeId] = list;
                }
                list.Add(((b.X, b.Y), mid));
            }
        }

        // Карты скважин: защита от повторяющегося IgeId в одной скважине (объединяем интервал [minBot, maxTop]).
        // Используем только скважины с геологией, чтобы пустые скважины (DXF/CSV без слоёв) не схлопывали слои в ноль.
        var bhMaps = new List<BoreholeMap>(geoBoreholes.Count);
        foreach (var b in geoBoreholes)
        {
            var present = new Dictionary<int, (double Top, double Bot, Dictionary<string, double> Props)>();
            foreach (var l in b.Layers)
            {
                var lTop = b.AbsTop(l);
                var lBot = b.AbsBot(l);
                if (present.TryGetValue(l.IgeId, out var existing))
                {
                    var mergedProps = new Dictionary<string, double>(existing.Props, StringComparer.OrdinalIgnoreCase);
                    foreach (var (k, v) in l.Props)
                        mergedProps.TryAdd(k, v);
                    present[l.IgeId] = (Math.Max(existing.Top, lTop), Math.Min(existing.Bot, lBot), mergedProps);
                }
                else
                {
                    present[l.IgeId] = (lTop, lBot, new Dictionary<string, double>(l.Props, StringComparer.OrdinalIgnoreCase));
                }
            }

            var full = new Dictionary<int, (double Top, double Bot, Dictionary<string, double> Props)>();
            foreach (var ige in igeSorted)
            {
                if (present.TryGetValue(ige, out var p))
                {
                    full[ige] = p;
                    continue;
                }

                double? reference = null;
                if (igeNeighbors.TryGetValue(ige, out var nb))
                {
                    foreach (var a in nb.Above)
                    {
                        if (present.TryGetValue(a, out var ap))
                        {
                            reference = ap.Bot;
                            break;
                        }
                    }

                    if (reference is null)
                    {
                        foreach (var bl in nb.Below)
                        {
                            if (present.TryGetValue(bl, out var bp))
                            {
                                reference = bp.Top;
                                break;
                            }
                        }
                    }
                }

                if (reference is null)
                {
                    if (igeMidPts.TryGetValue(ige, out var midPts) && midPts.Count > 0)
                    {
                        reference = Idw.Interpolate(
                            midPts.Select(mp => mp.Xy).ToList(),
                            midPts.Select(mp => mp.Mid).ToList(),
                            b.X, b.Y, power);
                    }
                    else
                    {
                        reference = b.ZTop;
                    }
                }

                var refVal = reference.Value;
                full[ige] = (refVal, refVal, new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));
            }

            bhMaps.Add(new BoreholeMap((b.X, b.Y), full));
        }

        var result = new List<VirtualLayer>();
        var pts = bhMaps.Select(m => m.Xy).ToList();
        foreach (var ige in igeSorted)
        {
            var tops = bhMaps.Select(m => m.Layers[ige].Top).ToList();
            var bots = bhMaps.Select(m => m.Layers[ige].Bot).ToList();
            var atop = Idw.Interpolate(pts, tops, tx, ty, power);
            var abot = Idw.Interpolate(pts, bots, tx, ty, power);
            if (atop - abot < 0.05)
                continue;

            var props = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in InterpolationConstants.NumericProps)
            {
                var pPts = new List<(double X, double Y)>();
                var pVals = new List<double>();
                foreach (var m in bhMaps)
                {
                    if (m.Layers[ige].Props.TryGetValue(prop, out var pv))
                    {
                        pPts.Add(m.Xy);
                        pVals.Add(pv);
                    }
                }
                if (pPts.Count > 0)
                    props[prop] = Math.Round(Idw.Interpolate(pPts, pVals, tx, ty, power), 3);
            }

            var (name, color) = igeMeta[ige];
            result.Add(new VirtualLayer
            {
                IgeId = ige,
                Name = name,
                Color = color,
                AbsTop = Math.Round(atop, 3),
                AbsBot = Math.Round(abot, 3),
                DepthFrom = Math.Round(zTop - atop, 3),
                DepthTo = Math.Round(zTop - abot, 3),
                Props = props
            });
        }

        result.Sort((a, b) => b.AbsTop.CompareTo(a.AbsTop));

        // Подрезаем слои, выходящие выше интерполированной поверхности zTop, и убираем вырожденные.
        var clamped = new List<VirtualLayer>(result.Count);
        foreach (var l in result)
        {
            var top = Math.Min(l.AbsTop, zTop);
            if (top - l.AbsBot < 0.05)
                continue;
            clamped.Add(new VirtualLayer
            {
                IgeId = l.IgeId,
                Name = l.Name,
                Color = l.Color,
                AbsTop = Math.Round(top, 3),
                AbsBot = Math.Round(l.AbsBot, 3),
                DepthFrom = Math.Round(Math.Max(0.0, zTop - top), 3),
                DepthTo = Math.Round(Math.Max(0.0, zTop - l.AbsBot), 3),
                Props = l.Props
            });
        }

        // Если верхний слой в скважинах начинается с поверхности, подтягиваем его кровлю к zTop (без воздушного зазора).
        if (clamped.Count > 0 && clamped[0].AbsTop < zTop - 1e-3)
        {
            var topIgeId = clamped[0].IgeId;
            var startsAtSurface = geoBoreholes.Any(b => b.Layers.Any(l => l.IgeId == topIgeId && l.DepthFrom <= 1e-3));
            if (startsAtSurface)
            {
                var first = clamped[0];
                clamped[0] = new VirtualLayer
                {
                    IgeId = first.IgeId,
                    Name = first.Name,
                    Color = first.Color,
                    AbsTop = Math.Round(zTop, 3),
                    AbsBot = first.AbsBot,
                    DepthFrom = 0.0,
                    DepthTo = Math.Round(Math.Max(0.0, zTop - first.AbsBot), 3),
                    Props = first.Props
                };
            }
        }

        return new VirtualBorehole
        {
            Id = $"Виртуальная ({tx:F1},{ty:F1})",
            X = tx,
            Y = ty,
            ZTop = Math.Round(zTop, 3),
            Wl = wl is double w ? Math.Round(w, 3) : null,
            Strategy = CSground.Domain.GroundInterpStrategy.S2,
            Layers = clamped
        };
    }

    sealed record BoreholeMap(
        (double X, double Y) Xy,
        Dictionary<int, (double Top, double Bot, Dictionary<string, double> Props)> Layers);
}
