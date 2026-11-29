using System.Collections.ObjectModel;
using System.ComponentModel;
using CScore.Fem;
using CScore.Grids;
using OpenCS.Utilites;

namespace OpenCS.ViewModels;

/// <summary>Узел дерева «Сетки осей»: проекта (<c>schema == null</c>) или МКЭ-схемы.</summary>
public sealed class CoordinateGridsNode : FemSubNode, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    readonly DatabaseService _db;

    public CoordinateGridsNode(DatabaseService db, FemSchema? schema)
    {
        _db = db;
        Schema = schema;
        db.CoordinateGridsChanged += owner => { if (owner == OwnerSchemaId) Reload(); };
        if (schema is null || schema.Id != 0) Reload();
    }

    public FemSchema? Schema { get; }
    public int? OwnerSchemaId => Schema?.Id;
    /// <summary>У несохранённой схемы сетки недоступны: их не к чему привязать.</summary>
    public bool CanEdit => Schema is null || Schema.Id != 0;
    public ObservableCollection<CoordinateGrid> Grids { get; } = [];
    public int Count => Grids.Count;

    public void Reload()
    {
        Grids.Clear();
        if (CanEdit)
            foreach (var grid in _db.GetCoordinateGrids(OwnerSchemaId)) Grids.Add(grid);
        PropertyChanged?.Invoke(this, new(nameof(Count)));
    }
}
