namespace CSgeometry;

/// <summary>Статический пространственный индекс STR (Sort-Tile-Recursive) R-tree по AABB. Замена NTS STRtree.</summary>
public sealed class SpatialIndex2d<T>
{
    readonly struct Entry(Bounds2d bounds, T item)
    {
        public readonly Bounds2d Bounds = bounds;
        public readonly T Item = item;
    }

    sealed class Node
    {
        public Bounds2d Bounds;
        public Entry[]? Entries;
        public Node[]? Children;
        public bool IsLeaf => Entries != null;
    }

    const int NodeCapacity = 10;
    readonly List<Entry> _pending = [];
    Node? _root;
    bool _built;

    public int Count => _pending.Count;

    public void Insert(Bounds2d bounds, T item)
    {
        if (_built)
            throw new InvalidOperationException("Нельзя добавлять элементы после построения SpatialIndex2d.");
        if (bounds.IsEmpty) return;
        _pending.Add(new Entry(bounds, item));
    }

    public void Build()
    {
        if (_built) return;
        _built = true;
        if (_pending.Count == 0) return;

        var items = _pending.ToArray();
        _root = BuildLevel(items);
    }

    static Node BuildLevel(Entry[] entries)
    {
        if (entries.Length <= NodeCapacity)
            return new Node { Bounds = ComputeBounds(entries), Entries = entries };

        var nodes = SliceSort(entries, e => e.Bounds.CenterX, e => e.Bounds.CenterY, e => e.Bounds);
        while (nodes.Length > NodeCapacity)
            nodes = SliceSort(nodes, n => n.Bounds.CenterX, n => n.Bounds.CenterY, n => n.Bounds);

        return new Node { Bounds = ComputeNodeBounds(nodes), Children = nodes };
    }

    static Node[] SliceSort<TItem>(
        TItem[] items,
        Func<TItem, double> getX,
        Func<TItem, double> getY,
        Func<TItem, Bounds2d> getBounds)
    {
        int leafCount = (int)Math.Ceiling((double)items.Length / NodeCapacity);
        int sliceCount = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(leafCount)));
        int sliceSize = sliceCount * NodeCapacity;

        Array.Sort(items, (a, b) => getX(a).CompareTo(getX(b)));
        var result = new List<Node>(leafCount);
        for (int start = 0; start < items.Length; start += sliceSize)
        {
            int len = Math.Min(sliceSize, items.Length - start);
            Array.Sort(items, start, len, Comparer<TItem>.Create((a, b) => getY(a).CompareTo(getY(b))));
            for (int j = start; j < start + len; j += NodeCapacity)
            {
                int chunkLen = Math.Min(NodeCapacity, start + len - j);
                var slice = new TItem[chunkLen];
                Array.Copy(items, j, slice, 0, chunkLen);
                var b = Bounds2d.Empty;
                for (int k = 0; k < chunkLen; k++) b = b.ExpandToInclude(getBounds(slice[k]));
                if (typeof(TItem) == typeof(Entry))
                    result.Add(new Node { Bounds = b, Entries = (Entry[])(object)slice });
                else
                    result.Add(new Node { Bounds = b, Children = (Node[])(object)slice });
            }
        }
        return result.ToArray();
    }

    static Bounds2d ComputeBounds(Entry[] entries)
    {
        var b = Bounds2d.Empty;
        for (int i = 0; i < entries.Length; i++) b = b.ExpandToInclude(entries[i].Bounds);
        return b;
    }

    static Bounds2d ComputeNodeBounds(Node[] nodes)
    {
        var b = Bounds2d.Empty;
        for (int i = 0; i < nodes.Length; i++) b = b.ExpandToInclude(nodes[i].Bounds);
        return b;
    }

    /// <summary>Возвращает все элементы, чьи AABB пересекают <paramref name="query"/>. Потокобезопасно после построения.</summary>
    public List<T> Query(Bounds2d query)
    {
        if (!_built) Build();
        var result = new List<T>();
        if (_root == null || query.IsEmpty) return result;
        var stack = new Stack<Node>();
        stack.Push(_root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!node.Bounds.Intersects(query)) continue;
            if (node.IsLeaf)
            {
                var entries = node.Entries!;
                for (int i = 0; i < entries.Length; i++)
                    if (entries[i].Bounds.Intersects(query))
                        result.Add(entries[i].Item);
            }
            else
            {
                var children = node.Children!;
                for (int i = 0; i < children.Length; i++)
                    if (children[i].Bounds.Intersects(query))
                        stack.Push(children[i]);
            }
        }
        return result;
    }

    /// <summary>Возвращает все элементы, чьи AABB пересекают <paramref name="query"/>, с заданным допуском.</summary>
    public List<T> Query(Bounds2d query, double tolerance) => Query(query.ExpandBy(tolerance));

    public IEnumerable<(Bounds2d Bounds, T Item)> AllItems()
    {
        foreach (var e in _pending) yield return (e.Bounds, e.Item);
    }
}
