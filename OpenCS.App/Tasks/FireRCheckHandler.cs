using System.Text.Json;
using System.Text.Json.Serialization;
using CScore;
using CScore.Fire;
using CScore.Fire.Entities;
using OpenCS.Utilites;

namespace OpenCS.Tasks;

/// <summary>Параметры огневой R-проверки в <see cref="CalcTask.ParamsJson"/>.</summary>
public sealed class FireRCheckParams
{
    [JsonPropertyName("fire_section_id")]
    public int FireSectionId { get; set; }

    [JsonPropertyName("method")]
    public string Method { get; set; } = "fiber";

    /// <summary>Устаревший индекс снимка: читается только у задач, не прошедших миграцию v62.</summary>
    [JsonPropertyName("snapshot_index")]
    public int SnapshotIndex { get; set; } = -1;

    /// <summary>Момент проверки, мин; null — конец теплового расчёта (длительность пожара).</summary>
    [JsonPropertyName("snapshot_time_min")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SnapshotTimeMin { get; set; }

    public static FireRCheckParams Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}")
            return new FireRCheckParams();
        return JsonSerializer.Deserialize<FireRCheckParams>(json) ?? new FireRCheckParams();
    }
}

/// <summary>Обработчик задачи R-проверки огнестойкости для одной строки усилий.</summary>
public sealed class FireRCheckHandler : ITaskHandler
{
    public string Kind => "fire_r_check";

    // Общий снимок для всего пакета. Индекс −1 означает последнее поле.
    internal static object Field(FireThermalResult thermal, int index)
    {
        var info = thermal.MeshInfo;
        var mesh = info.Mesh;
        return new
        {
            x = mesh.X, y = mesh.Y, triangles = mesh.Elements,
            temperature = thermal.Snapshots[index < 0 ? thermal.Snapshots.Length - 1 : index],
            bars = info.Rebars.Select(b => new { x = b.X, y = b.Y })
        };
    }

    public CalcResult Run(CalcTask task, CrossSection section, LoadItem item, CalcSettings settings, TaskRunContext? ctx = null)
    {
        var created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        try
        {
            if (ctx?.Database is null)
                throw new InvalidOperationException(Loc.S("FireTaskErrNoDatabase"));

            var p = FireRCheckParams.Parse(task.ParamsJson);
            if (p.FireSectionId <= 0)
                throw new InvalidOperationException(Loc.S("CalcTaskNeedFireSection"));

            FireSectionDef? fireDef = ctx.FireSections?.FirstOrDefault(f => f.Id == p.FireSectionId);
            if (fireDef is null)
                throw new InvalidOperationException(string.Format(Loc.S("FireTaskErrFireSectionNotFound"), p.FireSectionId));

            section.ResolveAndBuildDiagramms(settings.Sp63DescEtaMin, pool: ctx?.Database?.Diagrams,
               rebarDifferentialDiagram: settings.RebarDifferentialDiagram, ekbEtaMin: settings.EkbDescEtaMin);
            var reference = FireThermalReference.Resolve(ctx!.Database!, fireDef, section);
            FireThermalResult thermal = reference.Thermal;
            int? thermalId = reference.ResultId;
            int snapshotIndex = FireThermalReference.ResolveSnapshotIndex(thermal, p.SnapshotTimeMin, p.SnapshotIndex);
            FireCheckResult check = FireRCheck.Run(
                thermal,
                section,
                item.N,
                item.Mx,
                item.My,
                task.CalcType,
                p.Method,
                snapshotIndex,
                fireDef,
                thermalId,
                settings.Sp63DescEtaMin,
                settings.RebarDifferentialDiagram,
                ctx?.Database?.Diagrams, settings.EkbDescEtaMin);

            var data = new
            {
                criterion = check.Criterion,
                passed = check.Passed,
                margin = Math.Round(check.Margin, 6),
                critical_time_min = check.CriticalTimeMin,
                thermal_result_id = reference.ResultId,
                thermal_input_hash = reference.InputHash,
                mesh_warning = FireMeshWarning.Text(section, fireDef),
                field = Field(thermal, snapshotIndex),
                details = check.Details
            };

            return new CalcResult
            {
                TaskId = task.Id,
                TaskKind = task.Kind,
                TaskTag = task.Tag,
                Created = created,
                Status = check.Passed ? "ok" : "not_passed",
                DataJson = JsonSerializer.Serialize(data)
            };
        }
        catch (Exception ex)
        {
            string error = ex is FireCalculationException fireError
                ? Loc.S(fireError.ErrorKey) : ex.Message;
            return new CalcResult
            {
                TaskId = task.Id,
                TaskKind = task.Kind,
                TaskTag = task.Tag,
                Created = created,
                Status = "error",
                DataJson = JsonSerializer.Serialize(new { error })
            };
        }
    }
}
