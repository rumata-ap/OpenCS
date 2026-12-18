using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCS.Tasks;

public sealed class ShellSimplParams
{
    [JsonPropertyName("nx")]   public double Nx { get; set; }
    [JsonPropertyName("ny")]   public double Ny { get; set; }
    [JsonPropertyName("nxy")]  public double Nxy { get; set; }
    [JsonPropertyName("mx")]   public double Mx { get; set; }
    [JsonPropertyName("my")]   public double My { get; set; }
    [JsonPropertyName("mxy")]  public double Mxy { get; set; }
    /// <summary>Поперечные силы, кН/м: проверка (8.55), (8.60) в задачах ПС1 и подборе; 0 — без проверки.</summary>
    [JsonPropertyName("qx")]   public double Qx { get; set; }
    [JsonPropertyName("qy")]   public double Qy { get; set; }
    /// <summary>ПС1 Капра–Мори: исключить проверку Q и подбор хомутов, сохранив исходные усилия.</summary>
    [JsonPropertyName("ignore_shear")]
    public bool IgnoreShear { get; set; }
    [JsonPropertyName("auto_stress_to_force")]
    public bool AutoStressToForce { get; set; } = true;
    [JsonPropertyName("step_deg")]    public double StepDeg { get; set; } = 10.0;
    [JsonPropertyName("acrc_lim_mm")] public double AcrcLimMm { get; set; } = 0.3;
    [JsonPropertyName("phi1")] public double Phi1 { get; set; } = 1.0;
    [JsonPropertyName("phi2")] public double Phi2 { get; set; } = 0.5;

    /// <summary>
    /// Способ получения σs,crc в формуле ψs (п. 8.2.18): "stress" — по напряжениям,
    /// ф. (8.137) (по умолчанию); "moment" — через Mcrc, ф. (8.138).
    /// </summary>
    [JsonPropertyName("sigma_s_crc_method")]
    public string SigmaSCrcMethod { get; set; } = "stress";

    /// <summary>Разобранное значение <see cref="SigmaSCrcMethod"/>; при неизвестном — по умолчанию.</summary>
    /// <summary>
    /// Источник коэффициента пластичности γ в Wpl = γ·Wred: "sp63" (по умолчанию),
    /// "snip" (1,75) или "radaykin" (по степени армирования).
    /// </summary>
    [JsonPropertyName("wpl_gamma")]
    public string WplGammaMethod { get; set; } = "sp63";

    /// <summary>Разобранное значение <see cref="WplGammaMethod"/>.</summary>
    [JsonIgnore]
    public CScore.WplGammaMethod WplGamma => (WplGammaMethod?.Trim().ToLowerInvariant()) switch
    {
        "snip" => CScore.WplGammaMethod.Snip2030184,
        "radaykin" => CScore.WplGammaMethod.Radaykin2018,
        _ => CScore.WplGammaMethod.Sp63,
    };

    /// <summary>
    /// Модель полосы: "ndm" — одноосная НДМ полосы; "" или "formulas" — формулы СП 63. Сохранённые
    /// задачи без поля считаются по формулам; новые создаются с НДМ (диалог свойств задачи).
    /// </summary>
    [JsonPropertyName("strip_model")]
    public string StripModel { get; set; } = "";

    /// <summary>Разобранное значение <see cref="StripModel"/>.</summary>
    [JsonIgnore]
    public CScore.StripModel Model =>
        string.Equals(StripModel?.Trim(), "ndm", System.StringComparison.OrdinalIgnoreCase)
            ? CScore.StripModel.Ndm
            : CScore.StripModel.Formulas;

    /// <summary>
    /// Способ проверки Капра–Мори: "constraints" — через ограничения r(θ)/As_n(θ) (требования по НДМ
    /// полосы); "" или "direct" — по фасеткам (по умолчанию).
    /// </summary>
    [JsonPropertyName("capri_check_mode")]
    public string CapriCheckMode { get; set; } = "";

    /// <summary>Разобранное значение <see cref="CapriCheckMode"/>.</summary>
    [JsonIgnore]
    public CScore.CapriCheckMode CapriMode =>
        string.Equals(CapriCheckMode?.Trim(), "constraints", System.StringComparison.OrdinalIgnoreCase)
            ? CScore.CapriCheckMode.Constraints
            : CScore.CapriCheckMode.Direct;

    [JsonIgnore]
    public CScore.SigmaSCrcMethod SigmaSCrc =>
        string.Equals(SigmaSCrcMethod?.Trim(), "moment", System.StringComparison.OrdinalIgnoreCase)
            ? CScore.SigmaSCrcMethod.CrackingMoment8138
            : CScore.SigmaSCrcMethod.ReleasedConcrete8137;

    public static ShellSimplParams Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}")
            return new ShellSimplParams();
        return JsonSerializer.Deserialize<ShellSimplParams>(json) ?? new ShellSimplParams();
    }
}
