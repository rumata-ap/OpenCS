using CSground.Domain;

namespace CSground.Interpolation;

/// <summary>
/// Стратегия S3: литологическое поле с дискретизацией по глубине dz и весовым голосованием ИГЭ.
/// </summary>
public static class InterpolateS3
{
    /// <summary>Строит виртуальную колонку в точке (tx, ty) по стратегии S3.</summary>
    public static VirtualBorehole Evaluate(
        IReadOnlyList<InterpolationBorehole> boreholes,
        double tx,
        double ty,
        double power = 2.0,
        double dz = 0.1)
    {
        if (boreholes.Count == 0)
            return new VirtualBorehole { Id = $"({tx:F1},{ty:F1})", X = tx, Y = ty, Strategy = GroundInterpStrategy.S3 };

        var safeDz = Math.Max(0.01, dz);
        var allXy = boreholes.Select(b => (b.X, b.Y)).ToList();
        var zTop = Idw.Interpolate(allXy, boreholes.Select(b => b.ZTop).ToList(), tx, ty, power);
        var wl = Idw.InterpolateOptional(boreholes, b => b.Wl, tx, ty, power);

        var geoBoreholes = boreholes.Where(b => b.Layers.Count > 0).ToList();

        // При точном совпадении со скважиной возвращаем её слои без интерполяции.
        // Если совпавшая скважина не имеет слоёв, сохраняем её устье/УГВ и интерполируем геологию по geoBoreholes.
        foreach (var b in boreholes)
        {
            var d = Math.Sqrt((b.X - tx) * (b.X - tx) + (b.Y - ty) * (b.Y - ty));
            if (d < 1e-9)
            {
                if (b.Layers.Count > 0)
                {
                    return new VirtualBorehole
                    {
                        Id = $"Виртуальная ({tx:F1},{ty:F1})",
                        X = tx,
                        Y = ty,
                        ZTop = b.ZTop,
                        Wl = b.Wl,
                        Strategy = GroundInterpStrategy.S3,
                        Layers = b.Layers.Select(l => new VirtualLayer
                        {
                            IgeId = l.IgeId,
                            Name = l.Name,
                            Color = l.Color,
                            AbsTop = b.AbsTop(l),
                            AbsBot = b.AbsBot(l),
                            DepthFrom = l.DepthFrom,
                            DepthTo = l.DepthTo,
                            Props = new Dictionary<string, double>(l.Props, StringComparer.OrdinalIgnoreCase)
                        }).ToList()
                    };
                }

                zTop = b.ZTop;
                wl = b.Wl ?? wl;
                break;
            }
        }

        if (geoBoreholes.Count == 0)
        {
            return new VirtualBorehole
            {
                Id = $"Виртуальная ({tx:F1},{ty:F1})",
                X = tx,
                Y = ty,
                ZTop = Math.Round(zTop, 3),
                Wl = wl is double wEmpty ? Math.Round(wEmpty, 3) : null,
                Strategy = GroundInterpStrategy.S3,
                Layers = []
            };
        }

        var weights = geoBoreholes
            .Select(b => 1.0 / Math.Pow(Math.Sqrt((b.X - tx) * (b.X - tx) + (b.Y - ty) * (b.Y - ty)), power))
            .ToList();
        var igeMeta = IgeMetaFromBoreholes(geoBoreholes);

        var zMax = Math.Max(zTop, geoBoreholes.Max(b => b.ZTop));
        var zMin = geoBoreholes.Min(b => b.ZTop - b.MaxDepth());
        var nSteps = Math.Max(1, (int)((zMax - zMin) / safeDz) + 2);

        var profiles = new List<(int Code, Dictionary<string, double> Props)[]>(geoBoreholes.Count);
        foreach (var b in geoBoreholes)
        {
            var prof = new (int Code, Dictionary<string, double> Props)[nSteps];
            var topIge = b.Layers.Count > 0 ? b.Layers[0].IgeId : 0;
            var topProps = b.Layers.Count > 0 ? b.Layers[0].Props : new Dictionary<string, double>();

            for (var s = 0; s < nSteps; s++)
            {
                var z = zMax - s * safeDz;
                var code = 0;
                Dictionary<string, double>? props = null;
                foreach (var layer in b.Layers)
                {
                    if (b.AbsBot(layer) <= z && z <= b.AbsTop(layer))
                    {
                        code = layer.IgeId;
                        props = layer.Props;
                        break;
                    }
                }

                if (code == 0 && b.Layers.Count > 0 && b.ZTop < z && z <= zTop)
                {
                    code = topIge;
                    props = topProps;
                }

                prof[s] = (code, props ?? new Dictionary<string, double>());
            }

            profiles.Add(prof);
        }

        var virtualProfile = new List<(double Z, int Ige, Dictionary<string, double> Props)>();
        for (var s = 0; s < nSteps; s++)
        {
            var z = zMax - s * safeDz;
            if (z > zTop)
                continue;

            var voteW = new Dictionary<int, double>();
            var votePw = new Dictionary<int, Dictionary<string, List<(double W, double V)>>>();

            for (var j = 0; j < profiles.Count; j++)
            {
                var (code, props) = profiles[j][s];
                if (code == 0)
                    continue;

                voteW[code] = voteW.GetValueOrDefault(code) + weights[j];
                if (!votePw.TryGetValue(code, out var propVotes))
                {
                    propVotes = new Dictionary<string, List<(double W, double V)>>(StringComparer.OrdinalIgnoreCase);
                    votePw[code] = propVotes;
                }

                foreach (var (prop, val) in props)
                {
                    if (!propVotes.TryGetValue(prop, out var list))
                    {
                        list = [];
                        propVotes[prop] = list;
                    }
                    list.Add((weights[j], val));
                }
            }

            if (voteW.Count == 0)
                continue;

            var winner = voteW.MaxBy(kv => kv.Value).Key;
            var iprops = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (prop, wv) in votePw[winner])
            {
                var tw = wv.Sum(x => x.W);
                iprops[prop] = Math.Round(wv.Sum(x => x.W * x.V) / tw, 3);
            }

            virtualProfile.Add((z, winner, iprops));
        }

        if (virtualProfile.Count == 0)
        {
            return new VirtualBorehole
            {
                Id = $"Виртуальная ({tx:F1},{ty:F1})",
                X = tx,
                Y = ty,
                ZTop = Math.Round(zTop, 3),
                Wl = wl is double w0 ? Math.Round(w0, 3) : null,
                Strategy = GroundInterpStrategy.S3,
                Layers = []
            };
        }

        var result = new List<VirtualLayer>();
        var segStart = zTop;
        var segIge = virtualProfile[0].Ige;
        var segProps = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (p, v) in virtualProfile[0].Props)
            segProps[p] = [v];

        void Flush(double topZ, double botZ, int ige, Dictionary<string, List<double>> sp)
        {
            var thick = topZ - botZ;
            if (thick < safeDz * 0.5)
                return;

            var avg = sp.Where(kv => kv.Value.Count > 0)
                .ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value.Average(), 3), StringComparer.OrdinalIgnoreCase);
            var (name, color) = igeMeta.GetValueOrDefault(ige, ($"ИГЭ-{ige}", IgePalette.Default));
            result.Add(new VirtualLayer
            {
                IgeId = ige,
                Name = name,
                Color = color,
                AbsTop = Math.Round(topZ, 3),
                AbsBot = Math.Round(botZ, 3),
                DepthFrom = Math.Round(zTop - topZ, 3),
                DepthTo = Math.Round(zTop - botZ, 3),
                Props = avg
            });
        }

        foreach (var (z, ige, props) in virtualProfile.Skip(1))
        {
            if (ige == segIge)
            {
                foreach (var (p, v) in props)
                {
                    if (!segProps.TryGetValue(p, out var list))
                    {
                        list = [];
                        segProps[p] = list;
                    }
                    list.Add(v);
                }
            }
            else
            {
                Flush(segStart, z, segIge, segProps);
                segStart = z;
                segIge = ige;
                segProps = props.ToDictionary(kv => kv.Key, kv => new List<double> { kv.Value }, StringComparer.OrdinalIgnoreCase);
            }
        }

        Flush(segStart, virtualProfile[^1].Z, segIge, segProps);
        result.Sort((a, b) => b.AbsTop.CompareTo(a.AbsTop));

        return new VirtualBorehole
        {
            Id = $"Виртуальная ({tx:F1},{ty:F1})",
            X = tx,
            Y = ty,
            ZTop = Math.Round(zTop, 3),
            Wl = wl is double w ? Math.Round(w, 3) : null,
            Strategy = GroundInterpStrategy.S3,
            Layers = result
        };
    }

    static Dictionary<int, (string Name, string Color)> IgeMetaFromBoreholes(IReadOnlyList<InterpolationBorehole> boreholes)
    {
        var meta = new Dictionary<int, (string, string)>();
        foreach (var b in boreholes)
        {
            foreach (var layer in b.Layers)
                meta.TryAdd(layer.IgeId, (layer.Name, layer.Color));
        }
        return meta;
    }
}
