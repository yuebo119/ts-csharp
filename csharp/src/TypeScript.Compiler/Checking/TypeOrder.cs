using TypeScript.Compiler.Text;
using System.Numerics;
using System.Runtime.InteropServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;

namespace TypeScript.Compiler.Checking;

// Deterministic order used by normalized unions and relation keys. This is not
// assignability or structural equality. Declarations precede allocation IDs.
internal sealed class TypeOrder : IComparer<Type>, IComparer<Symbol>
{
    private readonly Dictionary<SourceFileNode, int> files = new(IdentityKeyComparer<SourceFileNode>.Instance);
    private WorkStack? reusableParts;

    internal TypeOrder(IEnumerable<SourceFileNode> sourceFiles)
    {
        foreach (var source in sourceFiles)
            files.Add(source, files.Count);
    }

    private enum PartKind
    {
        Type,
        Structure,
        TypeId,
        Names,
        Types,
        Mappers,
        Result
    }

    private sealed class WorkStack
    {
        internal PartKind[] Kinds = new PartKind[16];
        internal object?[] Lefts = new object?[16];
        internal object?[] Rights = new object?[16];
        internal int[] Results = new int[16];
        internal int Count;
    }

    private static void Push(WorkStack stack, PartKind kind) => Push(stack, kind, null, null, 0);

    private static void Push(WorkStack stack, PartKind kind, object? left, object? right) =>
        Push(stack, kind, left, right, 0);

    private static void Push(WorkStack stack, PartKind kind, object? left, object? right, int result)
    {
        int count = stack.Count;
        if (count == stack.Kinds.Length)
        {
            int length = count * 2;
            Array.Resize(ref stack.Kinds, length);
            Array.Resize(ref stack.Lefts, length);
            Array.Resize(ref stack.Rights, length);
            Array.Resize(ref stack.Results, length);
        }
        stack.Kinds[count] = kind;
        stack.Lefts[count] = left;
        stack.Rights[count] = right;
        stack.Results[count] = result;
        stack.Count = count + 1;
    }

    private static bool TryPop(WorkStack stack, out PartKind kind, out object? left, out object? right, out int result)
    {
        int count = stack.Count;
        if (count == 0)
        {
            kind = default;
            left = right = null;
            result = 0;
            return false;
        }
        count--;
        kind = stack.Kinds[count];
        left = stack.Lefts[count];
        right = stack.Rights[count];
        result = stack.Results[count];
        stack.Kinds[count] = default;
        stack.Lefts[count] = null;
        stack.Rights[count] = null;
        stack.Results[count] = 0;
        stack.Count = count;
        return true;
    }

    private static void Clear(WorkStack stack)
    {
        Array.Clear(stack.Lefts, 0, stack.Count);
        Array.Clear(stack.Rights, 0, stack.Count);
        stack.Count = 0;
    }

    public int Compare(Type? left, Type? right)
    {
        if (ReferenceEquals(left, right))
            return 0;
        if (left is null)
            return -1;
        if (right is null)
            return 1;
        // The stack machine's first step is always the sort-flag comparison; most union sorts
        // compare members of different kinds (object vs null, literal vs primitive), so handling
        // it here avoids renting and pushing/popping the work stack at all.
        int flagOrder = SortFlags(left).CompareTo(SortFlags(right));
        if (flagOrder != 0)
            return flagOrder;
        if (left is LiteralType a && right is LiteralType b && a.Flags == b.Flags
            && (a.Flags & TypeFlags.EnumLike) == 0 && a.Alias is null && b.Alias is null)
        {
            a.Context.RequireOwned(b);
            int result = CompareLiteralValues(a, b);
            return result != 0 ? result : a.Id.CompareTo(b.Id);
        }
        var pending = Interlocked.Exchange(ref reusableParts, null) ?? new WorkStack();
        try
        {
            return CompareCore(left, right, pending);
        }
        finally
        {
            Clear(pending);
            Interlocked.CompareExchange(ref reusableParts, pending, null);
        }
    }

    private int CompareCore(Type? left, Type? right, WorkStack pending)
    {
        Push(pending, PartKind.Type, left, right);
        while (TryPop(pending, out var partKind, out var partLeft, out var partRight, out var pendingResult))
        {
            if (partKind == PartKind.Result)
            {
                if (pendingResult != 0)
                    return pendingResult;
                continue;
            }
            if (ReferenceEquals(partLeft, partRight))
                continue;
            int result;
            switch (partKind)
            {
                case PartKind.Type:
                    if (partLeft is null)
                        return -1;
                    if (partRight is null)
                        return 1;
                    var a = (Type)partLeft;
                    var b = (Type)partRight;
                    a.Context.RequireOwned(b);
                    result = SortFlags(a).CompareTo(SortFlags(b));
                    if (result != 0)
                        return result;
                    Push(pending, PartKind.TypeId, a, b);
                    Push(pending, PartKind.Structure, a, b);
                    Push(pending, PartKind.Names, a, b);
                    break;
                case PartKind.TypeId:
                    return ((Type)partLeft!).Id.CompareTo(((Type)partRight!).Id);
                case PartKind.Names:
                    a = (Type)partLeft!;
                    b = (Type)partRight!;
                    Symbol? sa = NameSymbol(a), sb = NameSymbol(b);
                    if (sa == sb)
                        Push(pending, PartKind.Types, a.Alias?.TypeArguments, b.Alias?.TypeArguments);
                    else
                    {
                        if (sa is null)
                            return 1;
                        if (sb is null)
                            return -1;
                        result = CompareSymbolNames(sa.Name, sb.Name);
                        if (result != 0)
                            return result;
                        result = CompareSymbols(sa, sb);
                        if (result != 0)
                            return result;
                    }
                    break;
                case PartKind.Types:
                    var ta = (IReadOnlyList<Type>?)partLeft ?? [];
                    var tb = (IReadOnlyList<Type>?)partRight ?? [];
                    if (ta.Count != tb.Count)
                        return ta.Count.CompareTo(tb.Count);
                    for (int i = ta.Count - 1; i >= 0; i--)
                        Push(pending, PartKind.Type, ta[i], tb[i]);
                    break;
                case PartKind.Mappers:
                    if (partLeft is null)
                        return 1;
                    if (partRight is null)
                        return -1;
                    var ma = (TypeMapper)partLeft;
                    var mb = (TypeMapper)partRight;
                    result = ma.Kind.CompareTo(mb.Kind);
                    if (result != 0)
                        return result;
                    switch (ma.Kind)
                    {
                        case TypeMapperKind.Simple:
                            Push(pending, PartKind.Type, ma.Single.Target, mb.Single.Target);
                            Push(pending, PartKind.Type, ma.Single.Source, mb.Single.Source);
                            break;
                        case TypeMapperKind.Array:
                            Push(pending, PartKind.Types, ma.Targets, mb.Targets);
                            Push(pending, PartKind.Types, ma.Sources, mb.Sources);
                            break;
                        case TypeMapperKind.Merged:
                            Push(pending, PartKind.Mappers, ma.Parts.Second, mb.Parts.Second);
                            Push(pending, PartKind.Mappers, ma.Parts.First, mb.Parts.First);
                            break;
                    }
                    break;
                case PartKind.Structure:
                    result = Structure((Type)partLeft!, (Type)partRight!, pending);
                    if (result != 0)
                        return result;
                    break;
            }
        }
        return 0;
    }

    private int Structure(Type a, Type b, WorkStack pending)
    {
        // Boolean is also a union, but is ordered with the singleton types.
        if ((a.Flags & TypeFlags.Singleton) != 0)
            return 0;
        int result;
        switch (a)
        {
            case ObjectType oa:
                var ob = (ObjectType)b;
                if (oa is InstantiationExpressionType expressionA && ob is InstantiationExpressionType expressionB)
                {
                    result = CompareNodes(
                        expressionA.Symbol?.Declarations.FirstOrDefault(),
                        expressionB.Symbol?.Declarations.FirstOrDefault());
                    if (result != 0)
                        return result;
                    result = CompareNodes(expressionA.Node, expressionB.Node);
                    if (result != 0)
                        return result;
                }
                else
                {
                    result = CompareSymbols(oa.Symbol, ob.Symbol);
                    if (result != 0)
                        return result;
                }
                bool ar = (oa.ObjectFlags & ObjectFlags.Reference) != 0, br = (ob.ObjectFlags & ObjectFlags.Reference) != 0;
                if (ar && br)
                {
                    var ra = (TypeReference)oa;
                    var rb = (TypeReference)ob;
                    if (ra.Target is TupleType tupleA && rb.Target is TupleType tupleB)
                    {
                        result = CompareTuples(tupleA, tupleB);
                        if (result != 0)
                            return result;
                    }
                    if (ra.Node is null && rb.Node is null)
                        Push(pending, PartKind.Types, ra.ResolvedTypeArguments, rb.ResolvedTypeArguments);
                    else
                    {
                        result = CompareNodes(ra.Node, rb.Node);
                        if (result != 0)
                            return result;
                        Push(pending, PartKind.Mappers, ra.Mapper, rb.Mapper);
                    }
                }
                else if (ar)
                    return -1;
                else if (br)
                    return 1;
                else
                {
                    result = (oa.ObjectFlags & ObjectFlags.ObjectTypeKindMask).CompareTo(ob.ObjectFlags & ObjectFlags.ObjectTypeKindMask);
                    if (result != 0)
                        return result;
                    var ma = oa.Mapper;
                    var mb = ob.Mapper;
                    if (oa is MappedType)
                    {
                        ma = ma?.Parts.Second;
                        mb = mb?.Parts.Second;
                    }
                    Push(pending, PartKind.Mappers, ma, mb);
                    if (oa is ReverseMappedType reverseA)
                    {
                        var reverseB = (ReverseMappedType)ob;
                        Push(pending, PartKind.Type, reverseA.ConstraintType, reverseB.ConstraintType);
                        Push(pending, PartKind.Type, reverseA.MappedType, reverseB.MappedType);
                        Push(pending, PartKind.Type, reverseA.Source, reverseB.Source);
                    }
                }
                break;
            case UnionType ua:
                var ub = (UnionType)b;
                if (ua.Origin is null && ub.Origin is null)
                    Push(pending, PartKind.Types, ua.Types, ub.Types);
                else if (ua.Origin is null)
                    return 1;
                else if (ub.Origin is null)
                    return -1;
                else
                    Push(pending, PartKind.Type, ua.Origin, ub.Origin);
                break;
            case IntersectionType ia:
                Push(pending, PartKind.Types, ia.Types, ((IntersectionType)b).Types);
                break;
            case LiteralType when (a.Flags & TypeFlags.EnumLike) != 0:
            case UniqueSymbolType:
            case TypeParameter:
                return CompareSymbols(a.Symbol, b.Symbol);
            case LiteralType la:
                return CompareLiteralValues(la, (LiteralType)b);
            case IndexType xa:
                var xb = (IndexType)b;
                Push(pending, PartKind.Result, null, null, xa.IndexFlags.CompareTo(xb.IndexFlags));
                Push(pending, PartKind.Type, xa.Target, xb.Target);
                break;
            case IndexedAccessType aa:
                var ab = (IndexedAccessType)b;
                Push(pending, PartKind.Type, aa.IndexType, ab.IndexType);
                Push(pending, PartKind.Type, aa.ObjectType, ab.ObjectType);
                break;
            case ConditionalType ca:
                var cb = (ConditionalType)b;
                result = CompareNodes(ca.Root.Node, cb.Root.Node);
                if (result != 0)
                    return result;
                Push(pending, PartKind.Mappers, ca.Mapper, cb.Mapper);
                break;
            case SubstitutionType sa:
                var sb = (SubstitutionType)b;
                Push(pending, PartKind.Type, sa.Constraint, sb.Constraint);
                Push(pending, PartKind.Type, sa.BaseType, sb.BaseType);
                break;
            case TemplateLiteralType ta:
                var tb = (TemplateLiteralType)b;
                for (int i = 0; i < Math.Min(ta.Texts.Count, tb.Texts.Count); i++)
                {
                    result = CompareText(ta.Texts[i], tb.Texts[i]);
                    if (result != 0)
                        return result;
                }
                if (ta.Texts.Count != tb.Texts.Count)
                    return ta.Texts.Count.CompareTo(tb.Texts.Count);
                Push(pending, PartKind.Types, ta.Types, tb.Types);
                break;
            case StringMappingType ma:
                Push(pending, PartKind.Type, ma.Target, ((StringMappingType)b).Target);
                break;
        }
        return 0;
    }

    private static uint SortFlags(Type type) => (type.Flags & TypeFlags.EnumLike) != 0 && (type.Flags & TypeFlags.Union) == 0
        ? (uint)TypeFlags.Enum : (uint)type.Flags;

    private static int CompareLiteralValues(LiteralType left, LiteralType right) => left.Value switch
    {
        Utf8String text => CompareText(text, (Utf8String)right.Value!),
        double number => number.CompareTo((double)right.Value!),
        BigInteger integer => integer.CompareTo((BigInteger)right.Value!),
        bool boolean => boolean.CompareTo((bool)right.Value!),
        _ => throw new InvalidOperationException("Invalid literal value")
    };

    private static Symbol? NameSymbol(Type type) => type.Alias?.Symbol
        ?? ((type.Flags & (TypeFlags.TypeParameter | TypeFlags.StringMapping)) != 0
            || (type.ObjectFlags & (ObjectFlags.ClassOrInterface | ObjectFlags.Reference)) != 0 ? type.Symbol : null);

    internal int CompareSymbols(Symbol? left, Symbol? right)
    {
        if (left == right)
            return 0;
        if (left is null)
            return 1;
        if (right is null)
            return -1;
        if (left.Declarations.Length != 0 && right.Declarations.Length != 0)
        {
            int result = CompareNodes(left.Declarations[0], right.Declarations[0]);
            if (result != 0)
                return result;
        }
        else if (left.Declarations.Length != 0)
            return -1;
        else if (right.Declarations.Length != 0)
            return 1;
        int name = CompareSymbolNames(left.Name, right.Name);
        return name != 0 ? name : left.Id.CompareTo(right.Id);
    }

    int IComparer<Symbol>.Compare(Symbol? left, Symbol? right) => CompareSymbols(left, right);

    internal int CompareNodes(SyntaxNode? left, SyntaxNode? right)
    {
        if (left == right)
            return 0;
        if (left is null)
            return 1;
        if (right is null)
            return -1;
        static SourceFileNode? Source(SyntaxNode node)
        {
            while (node.Parent is { } parent)
                node = parent;
            return node as SourceFileNode;
        }
        var a = Source(left);
        var b = Source(right);
        return a == b ? left.Pos.CompareTo(right.Pos)
            : (a is null ? 0 : files.GetValueOrDefault(a)).CompareTo(b is null ? 0 : files.GetValueOrDefault(b));
    }

    private static int CompareTuples(TupleType left, TupleType right)
    {
        if (left == right)
            return 0;
        if (left.IsReadonly != right.IsReadonly)
            return left.IsReadonly ? 1 : -1;
        if (left.ElementInfos.Count != right.ElementInfos.Count)
            return left.ElementInfos.Count.CompareTo(right.ElementInfos.Count);
        for (int i = 0; i < left.ElementInfos.Count; i++)
        {
            int result = left.ElementInfos[i].Flags.CompareTo(right.ElementInfos[i].Flags);
            if (result != 0)
                return result;
        }
        for (int i = 0; i < left.ElementInfos.Count; i++)
        {
            var a = left.ElementInfos[i].LabeledDeclaration;
            var b = right.ElementInfos[i].LabeledDeclaration;
            if (a == b)
                continue;
            if (a is null)
                return -1;
            if (b is null)
                return 1;
            int result = CompareText(((IdentifierNode)((INamedNode)a).Name!).Text, ((IdentifierNode)((INamedNode)b).Name!).Text);
            if (result != 0)
                return result;
        }
        return 0;
    }

    internal static int CompareSymbolNames(Utf8String left, Utf8String right) => left.Span.SequenceCompareTo(right.Span);

    internal static int CompareText(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) => left.SequenceCompareTo(right);

    /// <summary>
    /// Allocation-free symbol sort. Array.Sort/List.Sort with an IComparer<Symbol> route through
    /// ArraySortHelper, which allocates a Comparison delegate on every call (measured at 7% of
    /// checker CPU on the object-literal-heavy medium fixture). Small spans use insertion sort;
    /// larger ones use an introsort whose comparator calls stay direct.
    /// </summary>
    internal void SortSymbols(List<Symbol> items) => SortSymbols(CollectionsMarshal.AsSpan(items));

    internal void SortSymbols(Span<Symbol> items)
    {
        if (items.Length < 2)
            return;
        int depth = 2 * (BitOperations.Log2((uint)items.Length) + 1);
        SortSymbolsCore(items, 0, items.Length - 1, depth);
    }

    private void SortSymbolsCore(Span<Symbol> items, int lo, int hi, int depth)
    {
        while (hi - lo > 16)
        {
            if (depth-- == 0)
            {
                HeapSortSymbols(items, lo, hi);
                return;
            }
            int mid = lo + ((hi - lo) >> 1);
            if (CompareSymbols(items[mid], items[lo]) < 0) (items[mid], items[lo]) = (items[lo], items[mid]);
            if (CompareSymbols(items[hi], items[lo]) < 0) (items[hi], items[lo]) = (items[lo], items[hi]);
            if (CompareSymbols(items[hi], items[mid]) < 0) (items[hi], items[mid]) = (items[mid], items[hi]);
            var pivot = items[mid];
            int i = lo, j = hi;
            while (i <= j)
            {
                while (CompareSymbols(items[i], pivot) < 0) i++;
                while (CompareSymbols(items[j], pivot) > 0) j--;
                if (i <= j)
                {
                    (items[i], items[j]) = (items[j], items[i]);
                    i++;
                    j--;
                }
            }
            if (j - lo < hi - i)
            {
                SortSymbolsCore(items, lo, j, depth);
                lo = i;
            }
            else
            {
                SortSymbolsCore(items, i, hi, depth);
                hi = j;
            }
        }
        for (int i = lo + 1; i <= hi; i++)
        {
            var key = items[i];
            int j = i - 1;
            while (j >= lo && CompareSymbols(items[j], key) > 0)
            {
                items[j + 1] = items[j];
                j--;
            }
            items[j + 1] = key;
        }
    }

    private void HeapSortSymbols(Span<Symbol> items, int lo, int hi)
    {
        int count = hi - lo + 1;
        for (int start = count / 2 - 1; start >= 0; start--)
            SiftDown(items, lo, start, count);
        for (int end = count - 1; end > 0; end--)
        {
            (items[lo], items[lo + end]) = (items[lo + end], items[lo]);
            SiftDown(items, lo, 0, end);
        }
    }

    private void SiftDown(Span<Symbol> items, int lo, int root, int count)
    {
        while (true)
        {
            int child = root * 2 + 1;
            if (child >= count) return;
            if (child + 1 < count && CompareSymbols(items[lo + child], items[lo + child + 1]) < 0) child++;
            if (CompareSymbols(items[lo + root], items[lo + child]) >= 0) return;
            (items[lo + root], items[lo + child]) = (items[lo + child], items[lo + root]);
            root = child;
        }
    }
}
