using CScore;
using CScore.Sp63.IndirectReinforcement;
using OpenCS.Utilites;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCS.ViewModels;

/// <summary>
/// ViewModel диалога построения диаграммы бетона с косвенным армированием
/// по Приложению И СП 63.13330.2018 (в ред. Изм. № 1).
/// </summary>
public sealed class Sp63IndirectReinforcementDialogVM : ViewModelBase
{
    readonly List<Material> _concretes;
    Material? _selectedConcrete;
    CalcType _selectedCalcType;
    DiagrammType _selectedDiagramType = DiagrammType.L3;
    bool _isMeshMode;

    double _muXy = 0.015;
    double _rsxyMPa = 350.0;

    int _nx = 5;
    double _asxMm2 = 50.3;
    double _lxMm = 340.0;
    int _ny = 5;
    double _asyMm2 = 50.3;
    double _lyMm = 340.0;
    double _areaEfMm2 = 115_600.0;
    double _spacingMm = 80.0;

    Sp63IndirectReinforcementResult? _preview;
    string _errorMessage = "";

    public Sp63IndirectReinforcementDialogVM(IEnumerable<Material> materials, CalcType initialCalcType = CalcType.N)
    {
        _concretes = materials.Where(m => m.Type == MatType.Concrete).ToList();
        _selectedCalcType = initialCalcType;
        _selectedConcrete = _concretes.FirstOrDefault(m => m.GetChars(initialCalcType) != null)
                            ?? _concretes.FirstOrDefault();
        if (_selectedConcrete != null && _selectedConcrete.GetChars(_selectedCalcType) == null)
        {
            _selectedCalcType = AvailableCalcTypes.FirstOrDefault();
        }
        Recompute();
    }

    public IReadOnlyList<Material> Concretes => _concretes;

    public IReadOnlyList<CalcType> AvailableCalcTypes =>
        Enum.GetValues<CalcType>()
            .Where(ct => _selectedConcrete?.GetChars(ct) != null)
            .ToList();

    public IReadOnlyList<DiagrammType> DiagramTypes { get; } =
        [DiagrammType.L2, DiagrammType.L3, DiagrammType.SP63];

    public Material? SelectedConcrete
    {
        get => _selectedConcrete;
        set
        {
            if (Equals(_selectedConcrete, value)) return;
            _selectedConcrete = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AvailableCalcTypes));
            if (_selectedConcrete != null && _selectedConcrete.GetChars(_selectedCalcType) == null)
            {
                _selectedCalcType = AvailableCalcTypes.FirstOrDefault();
                OnPropertyChanged(nameof(SelectedCalcType));
            }
            Recompute();
        }
    }

    public CalcType SelectedCalcType
    {
        get => _selectedCalcType;
        set { if (_selectedCalcType == value) return; _selectedCalcType = value; OnPropertyChanged(); Recompute(); }
    }

    public DiagrammType SelectedDiagramType
    {
        get => _selectedDiagramType;
        set { if (_selectedDiagramType == value) return; _selectedDiagramType = value; OnPropertyChanged(); Recompute(); }
    }

    public bool IsDirectMode
    {
        get => !_isMeshMode;
        set { if (!_isMeshMode == value) return; _isMeshMode = !value; OnPropertyChanged(); OnPropertyChanged(nameof(IsMeshMode)); Recompute(); }
    }

    public bool IsMeshMode
    {
        get => _isMeshMode;
        set { if (_isMeshMode == value) return; _isMeshMode = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsDirectMode)); Recompute(); }
    }

    public double MuXy
    {
        get => _muXy;
        set { _muXy = value; OnPropertyChanged(); Recompute(); }
    }

    public double RsxyMPa
    {
        get => _rsxyMPa;
        set { _rsxyMPa = value; OnPropertyChanged(); Recompute(); }
    }

    public int Nx { get => _nx; set { _nx = value; OnPropertyChanged(); Recompute(); } }
    public double AsxMm2 { get => _asxMm2; set { _asxMm2 = value; OnPropertyChanged(); Recompute(); } }
    public double LxMm { get => _lxMm; set { _lxMm = value; OnPropertyChanged(); Recompute(); } }
    public int Ny { get => _ny; set { _ny = value; OnPropertyChanged(); Recompute(); } }
    public double AsyMm2 { get => _asyMm2; set { _asyMm2 = value; OnPropertyChanged(); Recompute(); } }
    public double LyMm { get => _lyMm; set { _lyMm = value; OnPropertyChanged(); Recompute(); } }
    public double AreaEfMm2 { get => _areaEfMm2; set { _areaEfMm2 = value; OnPropertyChanged(); Recompute(); } }
    public double SpacingMm { get => _spacingMm; set { _spacingMm = value; OnPropertyChanged(); Recompute(); } }

    public Sp63IndirectReinforcementResult? Preview => _preview;
    public string ErrorMessage => _errorMessage;
    public bool CanBuild => _preview.HasValue && string.IsNullOrEmpty(_errorMessage);

    public string PreviewMuText => _preview is { } r ? $"{r.MuXy:0.00000}" : "—";
    public string PreviewAlphaText => _preview is { } r ? $"{r.AlphaRed:0.0000}" : "—";
    public string PreviewPhiText => _preview is { } r ? $"{r.Phi:0.000}" : "—";
    public string PreviewRbRedText => _preview is { } r
        ? $"{r.RbRed / 1000.0:0.00}" + (r.IsRbRedCapped ? Loc.S("Sp63IndirectRbRedCapped") : "")
        : "—";
    public string PreviewEpsB0RedText => _preview is { } r ? $"{r.EpsB0Red:0.00000}" : "—";
    public string PreviewEpsB2RedText => _preview is { } r ? $"{r.EpsB2Red:0.00000}" : "—";
    public string PreviewNu0Text => _preview is { } r ? $"{r.Nu0:0.000}" : "—";

    /// <summary>Вычисляет текущее значение μxy (прямой ввод или формула 8.86).</summary>
    double ResolveMuXy()
    {
        if (!_isMeshMode) return _muXy;

        var mesh = new Sp63IndirectMeshParams(
            Nx: _nx,
            Asx: _asxMm2 * 1e-6,
            Lx: _lxMm * 1e-3,
            Ny: _ny,
            Asy: _asyMm2 * 1e-6,
            Ly: _lyMm * 1e-3,
            AreaEf: _areaEfMm2 * 1e-6,
            Spacing: _spacingMm * 1e-3);
        return Sp63IndirectReinforcementFormulas.MuXy(mesh);
    }

    void Recompute()
    {
        _preview = null;
        _errorMessage = "";

        if (_concretes.Count == 0 || _selectedConcrete == null)
        {
            _errorMessage = Loc.S("Sp63IndirectNoConcrete");
        }
        else if (_selectedConcrete.GetChars(_selectedCalcType) is not { } chars)
        {
            _errorMessage = Loc.S("Sp63IndirectNoChars");
        }
        else
        {
            try
            {
                double mu = ResolveMuXy();
                _preview = Sp63IndirectReinforcementFormulas.Compute(
                    Math.Abs(chars.Fc),
                    chars.Ec0,
                    chars.Ec2,
                    mu,
                    _rsxyMPa * 1000.0);
            }
            catch (Exception ex)
            {
                _errorMessage = ex.Message;
            }
        }

        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(CanBuild));
        OnPropertyChanged(nameof(PreviewMuText));
        OnPropertyChanged(nameof(PreviewAlphaText));
        OnPropertyChanged(nameof(PreviewPhiText));
        OnPropertyChanged(nameof(PreviewRbRedText));
        OnPropertyChanged(nameof(PreviewEpsB0RedText));
        OnPropertyChanged(nameof(PreviewEpsB2RedText));
        OnPropertyChanged(nameof(PreviewNu0Text));
    }

    /// <summary>Строит готовую диаграмму по текущим параметрам и формирует её обозначение.</summary>
    public (Diagramm Diagram, string Tag, CalcType CalcType) BuildDiagram()
    {
        if (_selectedConcrete == null)
            throw new InvalidOperationException(Loc.S("Sp63IndirectNoConcrete"));
        var chars = _selectedConcrete.GetChars(_selectedCalcType)
                    ?? throw new InvalidOperationException(Loc.S("Sp63IndirectNoChars"));

        double mu = ResolveMuXy();
        double rsxyKpa = _rsxyMPa * 1000.0;

        Diagramm diagram = _selectedDiagramType switch
        {
            DiagrammType.L2 => Sp63IndirectReinforcementMaterial.BuildL2(chars, mu, rsxyKpa),
            DiagrammType.L3 => Sp63IndirectReinforcementMaterial.BuildL3(chars, mu, rsxyKpa),
            DiagrammType.SP63 => Sp63IndirectReinforcementMaterial.BuildSp63(chars, mu, rsxyKpa),
            _ => throw new ArgumentOutOfRangeException(nameof(_selectedDiagramType), "Поддерживаются только L2, L3, SP63.")
        };

        string tag = string.Format(Loc.S("Sp63IndirectTagFormat"), _selectedConcrete.Tag, mu, _selectedDiagramType);
        return (diagram, tag, _selectedCalcType);
    }
}
