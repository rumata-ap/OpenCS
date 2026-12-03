using CScore.Fem.Wizards;
using OpenCS.Utilites;

namespace OpenCS.ViewModels.Wizards;

/// <summary>Сторона внешнего контура плиты в таблице: номер (как на эскизе), длина, концы и условие опирания.</summary>
public sealed class PlateSideRowVM : ViewModelBase
{
    PlateEdgeSupport _support;

    public PlateSideRowVM(PlateSide side, PlateEdgeSupport support)
    {
        Side = side;
        _support = support;
    }

    public PlateSide Side { get; }
    public int Number => Side.Index + 1;
    public double Length => Side.Length;

    public PlateEdgeSupport Support
    {
        get => _support;
        set
        {
            if (_support == value) return;
            _support = value;
            OnPropertyChanged();
        }
    }

    public PlateSideParams ToParams() => new() { X1 = Side.X1, Y1 = Side.Y1, X2 = Side.X2, Y2 = Side.Y2, Support = _support };
}
