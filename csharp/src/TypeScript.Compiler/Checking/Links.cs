using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;

namespace TypeScript.Compiler.Checking;

// Sparse BCL tables are per checker, never attached to shared ASTs or symbols.
// TryGet/Has do not allocate links or force assignment of a global node ID.
internal sealed class LinkStore<TKey, TValue> where TKey : class where TValue : class
{
    private readonly RefMap<TKey, TValue> values = new();
    private readonly Func<TValue> create;
    internal LinkStore(Func<TValue> create) => this.create = create;
    internal int Count => values.Count;

    internal TValue? TryGet(TKey key) => values.TryGet(key);

    internal bool Has(TKey key) => values.TryGet(key) is not null;

    internal bool Remove(TKey key) => values.Remove(key);

    internal TValue Get(TKey key)
    {
        ref var value = ref values.GetValueRefOrAddDefault(key, out _);
        if (value is null)
        {
            Diagnostics.CompilationCapture.CountLinkCreate();
            value = create();
        }
        return value;
    }
}

// Synthetic property symbols created by a checker (object-literal members and similar) are
// checker-private. They now use the same inline link store as shared symbols; no per-symbol
// link object is allocated.
internal sealed class TransientPropertySymbol(SymbolFlags flags, Utf8String name) : Symbol(flags, name)
{
}

internal struct ValueLinkData
{
    internal Type? ResolvedType;
    internal Symbol? Target;
    internal ValueSymbolLinksExtra? Extra;
}

internal sealed class ValueSymbolLinksExtra
{
    internal Type? WriteType;
    internal TypeMapper? Mapper;
    internal Type? ContainingType;
    internal Type? NameType;
    internal bool FunctionOrConstructorChecked;
}

// Per-checker symbol links are stored in blocks of ValueLinkData indexed by a dense slot; the
// symbol -> slot map only stores the integer slot. Handles carry owner + slot so property
// accesses stay direct array indexing and no per-symbol wrapper object is allocated.
internal sealed class SymbolValueLinks
{
    private const int BlockShift = 8;
    private const int BlockSize = 1 << BlockShift;
    private const int BlockMask = BlockSize - 1;

    private Symbol?[]? keys;
    private int[]? indices;
    private int mapCount;
    private readonly List<ValueLinkData[]> blocks = [];
    private int slotCount;
    private List<int>? freeSlots;

    internal int Count => mapCount;

    private static int Hash(Symbol key) => TypeScript.Compiler.IdentityKeys.Hash(key);

    private void Initialize()
    {
        keys = new Symbol?[16];
        indices = new int[16];
    }

    private int FindIndex(Symbol key)
    {
        var tableKeys = keys;
        if (tableKeys is null) return -1;
        var tableIndices = indices!;
        int mask = tableKeys.Length - 1;
        int index = Hash(key) & mask;
        while (true)
        {
            var existing = tableKeys[index];
            if (existing is null) return -1;
            if (ReferenceEquals(existing, key)) return tableIndices[index];
            index = (index + 1) & mask;
        }
    }

    internal ValueSymbolLinks Get(Symbol key)
    {
        var tableKeys = keys;
        if (tableKeys is null)
        {
            Initialize();
            tableKeys = keys!;
        }
        var tableIndices = indices!;
        int mask = tableKeys.Length - 1;
        int hash = Hash(key);
        int index = hash & mask;
        while (tableKeys[index] is { } existing)
        {
            if (ReferenceEquals(existing, key))
                return new ValueSymbolLinks(this, tableIndices[index]);
            index = (index + 1) & mask;
        }
        if ((mapCount + 1) * 5 > tableKeys.Length * 4)
        {
            Grow();
            tableKeys = keys!;
            tableIndices = indices!;
            mask = tableKeys.Length - 1;
            index = hash & mask;
            while (tableKeys[index] is { } existing)
            {
                if (ReferenceEquals(existing, key))
                    return new ValueSymbolLinks(this, tableIndices[index]);
                index = (index + 1) & mask;
            }
        }
        int slot;
        if (freeSlots is { Count: > 0 } free)
        {
            slot = free[^1];
            free.RemoveAt(free.Count - 1);
            Data(slot) = default;
        }
        else
        {
            slot = slotCount++;
            if ((slot >> BlockShift) >= blocks.Count)
                blocks.Add(new ValueLinkData[BlockSize]);
        }
        tableKeys[index] = key;
        tableIndices[index] = slot;
        mapCount++;
        Diagnostics.CompilationCapture.CountLinkCreate();
        return new ValueSymbolLinks(this, slot);
    }

    internal ValueSymbolLinks GetOwned(Symbol key) => Get(key);

    internal ValueSymbolLinks? TryGet(Symbol key)
    {
        int slot = FindIndex(key);
        return slot < 0 ? null : new ValueSymbolLinks(this, slot);
    }

    internal bool Has(Symbol key) => FindIndex(key) >= 0;

    internal bool Remove(Symbol key)
    {
        var tableKeys = keys;
        if (tableKeys is null) return false;
        var tableIndices = indices!;
        int mask = tableKeys.Length - 1;
        int index = Hash(key) & mask;
        while (true)
        {
            var existing = tableKeys[index];
            if (existing is null) return false;
            if (ReferenceEquals(existing, key)) break;
            index = (index + 1) & mask;
        }
        int slot = tableIndices[index];
        int hole = index;
        int next = (hole + 1) & mask;
        while (tableKeys[next] is { } moved)
        {
            int home = Hash(moved) & mask;
            if (((hole - home) & mask) < ((next - home) & mask))
            {
                tableKeys[hole] = moved;
                tableIndices[hole] = tableIndices[next];
                hole = next;
            }
            next = (next + 1) & mask;
        }
        tableKeys[hole] = null;
        tableIndices[hole] = 0;
        mapCount--;
        Data(slot) = default;
        (freeSlots ??= []).Add(slot);
        return true;
    }

    private void Grow()
    {
        var oldKeys = keys!;
        var oldIndices = indices!;
        var grownKeys = new Symbol?[oldKeys.Length * 2];
        var grownIndices = new int[grownKeys.Length];
        int mask = grownKeys.Length - 1;
        for (int i = 0; i < oldKeys.Length; i++)
        {
            if (oldKeys[i] is not { } key) continue;
            int index = Hash(key) & mask;
            while (grownKeys[index] is not null)
                index = (index + 1) & mask;
            grownKeys[index] = key;
            grownIndices[index] = oldIndices[i];
        }
        keys = grownKeys;
        indices = grownIndices;
    }

    internal ref ValueLinkData Data(int slot)
    {
        var block = blocks[slot >> BlockShift];
        return ref block[slot & BlockMask];
    }
}

internal readonly struct ValueSymbolLinks
{
    private readonly SymbolValueLinks owner;
    private readonly int index;

    internal ValueSymbolLinks(SymbolValueLinks owner, int index)
    {
        this.owner = owner;
        this.index = index;
    }

    internal Type? ResolvedType
    {
        get => owner.Data(index).ResolvedType;
        set => owner.Data(index).ResolvedType = value;
    }

    internal Symbol? Target
    {
        get => owner.Data(index).Target;
        set => owner.Data(index).Target = value;
    }

    internal Type? NameType
    {
        get => owner.Data(index).Extra?.NameType;
        set
        {
            ref var data = ref owner.Data(index);
            if (value is null && data.Extra is null) return;
            (data.Extra ??= new()).NameType = value;
        }
    }

    internal Type? WriteType
    {
        get => owner.Data(index).Extra?.WriteType;
        set
        {
            ref var data = ref owner.Data(index);
            if (value is null && data.Extra is null) return;
            (data.Extra ??= new()).WriteType = value;
        }
    }

    internal TypeMapper? Mapper
    {
        get => owner.Data(index).Extra?.Mapper;
        set
        {
            ref var data = ref owner.Data(index);
            if (value is null && data.Extra is null) return;
            (data.Extra ??= new()).Mapper = value;
        }
    }

    internal Type? ContainingType
    {
        get => owner.Data(index).Extra?.ContainingType;
        set
        {
            ref var data = ref owner.Data(index);
            if (value is null && data.Extra is null) return;
            (data.Extra ??= new()).ContainingType = value;
        }
    }

    internal bool FunctionOrConstructorChecked
    {
        get => owner.Data(index).Extra?.FunctionOrConstructorChecked ?? false;
        set
        {
            ref var data = ref owner.Data(index);
            if (!value && data.Extra is null) return;
            (data.Extra ??= new()).FunctionOrConstructorChecked = value;
        }
    }

    public static bool operator ==(ValueSymbolLinks left, ValueSymbolLinks right) =>
        ReferenceEquals(left.owner, right.owner) && left.index == right.index;
    public static bool operator !=(ValueSymbolLinks left, ValueSymbolLinks right) => !(left == right);
    public override bool Equals(object? value) => value is ValueSymbolLinks other && this == other;
    public override int GetHashCode() => HashCode.Combine(owner, index);
}

internal sealed class AliasSymbolLinks
{
    internal Symbol? ImmediateTarget { get; set; }
    internal Symbol? AliasTarget { get; set; }
    internal bool Referenced { get; set; }
    internal SyntaxNode? TypeOnlyDeclaration { get; set; }
}

internal sealed class DeferredSymbolLinks
{
    internal Type? Parent { get; set; }
    internal IReadOnlyList<Type> Constituents { get; set; } = [];
    internal IReadOnlyList<Type> WriteConstituents { get; set; } = [];
}

internal sealed class MappedSymbolLinks
{
    internal Type? KeyType { get; set; }
    internal Symbol? SyntheticOrigin { get; set; }
}

internal sealed class SpreadSymbolLinks
{
    internal Symbol? Left { get; set; }
    internal Symbol? Right { get; set; }
}

internal sealed class ReverseMappedSymbolLinks
{
    internal Type? PropertyType { get; set; }
    internal MappedType? MappedType { get; set; }
    internal IndexType? ConstraintType { get; set; }
}

internal sealed class ExportTypeLinks
{
    internal Symbol? Target { get; set; }
    internal SyntaxNode? OriginatingImport { get; set; }
}

internal sealed class ModuleSymbolLinks
{
    internal IReadOnlyDictionary<Utf8String, Symbol>? ResolvedExports { get; set; }
    internal IReadOnlyDictionary<Utf8String, SyntaxNode>? TypeOnlyExportStars { get; set; }
}

internal sealed class TypeAliasLinks
{
    internal Type? DeclaredType { get; set; }
    internal IReadOnlyList<TypeParameter>? TypeParameters { get; set; }
    internal TypeCacheMap<Type>? Instantiations { get; set; }
    internal bool IsConstructorDeclaredProperty { get; set; }
}

internal sealed class SingleLinkStore<TKey, TValue> where TKey : class where TValue : class
{
    private readonly RefMap<TKey, TValue> values = new();
    internal int Count => values.Count;
    internal TValue? Get(TKey key) => values.TryGet(key);
    internal bool Has(TKey key) => values.TryGet(key) is not null;
    internal bool Remove(TKey key) => values.Remove(key);
    internal void Set(TKey key, TValue? value)
    {
        if (value is null)
            values.Remove(key);
        else
            values.Set(key, value);
    }
}

internal sealed class DeclaredTypeLinkStore
{
    private readonly SingleLinkStore<Symbol, Type> values = new();
    internal int Count => values.Count;
    internal DeclaredTypeLinks Get(Symbol symbol) => new(values, symbol);
    internal DeclaredTypeLinks? TryGet(Symbol symbol) => values.Has(symbol) ? new(values, symbol) : null;
}

internal readonly struct DeclaredTypeLinks
{
    private readonly SingleLinkStore<Symbol, Type> store;
    private readonly Symbol symbol;
    internal DeclaredTypeLinks(SingleLinkStore<Symbol, Type> store, Symbol symbol)
    {
        this.store = store;
        this.symbol = symbol;
    }
    internal Type? DeclaredType
    {
        get => store.Get(symbol);
        set => store.Set(symbol, value);
    }
    public static bool operator ==(DeclaredTypeLinks left, DeclaredTypeLinks right) =>
        ReferenceEquals(left.store, right.store) && ReferenceEquals(left.symbol, right.symbol);
    public static bool operator !=(DeclaredTypeLinks left, DeclaredTypeLinks right) => !(left == right);
    public override bool Equals(object? value) => value is DeclaredTypeLinks other && this == other;
    public override int GetHashCode() => HashCode.Combine(store, symbol);
}

internal sealed class NodeLinks
{
    internal NodeCheckFlags Flags { get; set; }
    internal bool? DeclarationRequiresScopeChange { get; set; }
    internal bool HasReportedStatementInAmbientContext { get; set; }
}

internal sealed class TypeNodeLinkStore
{
    private sealed class OuterTypeParametersBox(IReadOnlyList<Type> value)
    {
        internal IReadOnlyList<Type> Value = value;
    }

    private readonly RefMap<SyntaxNode, Type> values = new();
    private readonly RefMap<SyntaxNode, OuterTypeParametersBox> outerTypeParameterOverrides = new();

    internal int Count => values.Count;

    internal TypeNodeLinks Get(SyntaxNode node) => new(this, node);

    internal TypeNodeLinks? TryGet(SyntaxNode node)
        => values.TryGet(node) is not null || outerTypeParameterOverrides.TryGet(node) is not null
            ? new(this, node) : null;

    internal bool Has(SyntaxNode node)
        => values.TryGet(node) is not null || outerTypeParameterOverrides.TryGet(node) is not null;

    internal bool Remove(SyntaxNode node)
    {
        bool removed = values.Remove(node);
        if (outerTypeParameterOverrides.Remove(node))
            removed = true;
        return removed;
    }

    internal Type? GetResolvedType(SyntaxNode node) => values.TryGet(node);

    internal void SetResolvedType(SyntaxNode node, Type? value)
    {
        if (value is null)
            values.Remove(node);
        else
            values.Set(node, value);
    }

    internal IReadOnlyList<Type>? GetOuterTypeParameters(SyntaxNode node)
        => outerTypeParameterOverrides.TryGet(node)?.Value;

    internal void SetOuterTypeParameters(SyntaxNode node, IReadOnlyList<Type>? value)
    {
        if (value is null)
        {
            outerTypeParameterOverrides.Remove(node);
            return;
        }
        if (outerTypeParameterOverrides.TryGet(node) is { } box)
            box.Value = value;
        else
            outerTypeParameterOverrides.Add(node, new OuterTypeParametersBox(value));
    }
}

internal readonly struct TypeNodeLinks
{
    private readonly TypeNodeLinkStore store;
    private readonly SyntaxNode node;

    internal TypeNodeLinks(TypeNodeLinkStore store, SyntaxNode node)
    {
        this.store = store;
        this.node = node;
    }

    internal Type? ResolvedType
    {
        get => store.GetResolvedType(node);
        set => store.SetResolvedType(node, value);
    }

    internal IReadOnlyList<Type>? OuterTypeParameters
    {
        get => store.GetOuterTypeParameters(node);
        set => store.SetOuterTypeParameters(node, value);
    }
    public static bool operator ==(TypeNodeLinks left, TypeNodeLinks right) =>
        ReferenceEquals(left.store, right.store) && ReferenceEquals(left.node, right.node);
    public static bool operator !=(TypeNodeLinks left, TypeNodeLinks right) => !(left == right);
    public override bool Equals(object? value) => value is TypeNodeLinks other && this == other;
    public override int GetHashCode() => HashCode.Combine(store, node);
}

internal sealed class SymbolNodeLinkStore
{
    private readonly SingleLinkStore<SyntaxNode, Symbol> values = new();
    internal int Count => values.Count;
    internal SymbolNodeLinks Get(SyntaxNode node) => new(values, node);
    internal Symbol? ResolvedSymbol(SyntaxNode node) => values.Get(node);
    internal SymbolNodeLinks? TryGet(SyntaxNode node) => values.Has(node) ? new(values, node) : null;
}

internal readonly struct SymbolNodeLinks
{
    private readonly SingleLinkStore<SyntaxNode, Symbol> store;
    private readonly SyntaxNode node;
    internal SymbolNodeLinks(SingleLinkStore<SyntaxNode, Symbol> store, SyntaxNode node)
    {
        this.store = store;
        this.node = node;
    }
    internal Symbol? ResolvedSymbol
    {
        get => store.Get(node);
        set => store.Set(node, value);
    }
    public static bool operator ==(SymbolNodeLinks left, SymbolNodeLinks right) =>
        ReferenceEquals(left.store, right.store) && ReferenceEquals(left.node, right.node);
    public static bool operator !=(SymbolNodeLinks left, SymbolNodeLinks right) => !(left == right);
    public override bool Equals(object? value) => value is SymbolNodeLinks other && this == other;
    public override int GetHashCode() => HashCode.Combine(store, node);
}

internal sealed class SignatureLinks
{
    internal Signature? ResolvedSignature { get; set; }
}

internal sealed class CheckerLinks
{
    internal SymbolValueLinks Values { get; } = new();
    internal LinkStore<Symbol, DeferredSymbolLinks> DeferredSymbols { get; } = new(static () => new DeferredSymbolLinks());
    internal LinkStore<Symbol, AliasSymbolLinks> Aliases { get; } = new(static () => new AliasSymbolLinks());
    internal LinkStore<Symbol, MappedSymbolLinks> MappedSymbols { get; } = new(static () => new MappedSymbolLinks());
    internal LinkStore<Symbol, SpreadSymbolLinks> Spreads { get; } = new(static () => new SpreadSymbolLinks());
    internal LinkStore<Symbol, ReverseMappedSymbolLinks> ReverseMappedSymbols { get; } = new(static () => new ReverseMappedSymbolLinks());
    internal LinkStore<Symbol, ExportTypeLinks> ExportTypes { get; } = new(static () => new ExportTypeLinks());
    internal LinkStore<Symbol, ModuleSymbolLinks> Modules { get; } = new(static () => new ModuleSymbolLinks());
    internal LinkStore<Symbol, TypeAliasLinks> TypeAliases { get; } = new(static () => new TypeAliasLinks());
    internal DeclaredTypeLinkStore DeclaredTypes { get; } = new();
    internal LinkStore<SyntaxNode, NodeLinks> Nodes { get; } = new(static () => new NodeLinks());
    internal TypeNodeLinkStore TypeNodes { get; } = new();
    internal SymbolNodeLinkStore SymbolNodes { get; } = new();
    internal LinkStore<SyntaxNode, SignatureLinks> Signatures { get; } = new(static () => new SignatureLinks());

    internal bool HasResolvedProperty(object target, TypeSystemPropertyName property) => property switch
    {
        TypeSystemPropertyName.Type => Values.TryGet((Symbol)target)?.ResolvedType is not null,
        TypeSystemPropertyName.DeclaredType => TypeAliases.TryGet((Symbol)target)?.DeclaredType is not null,
        TypeSystemPropertyName.ResolvedTypeArguments => ((TypeReference)target).ResolvedTypeArguments is not null,
        TypeSystemPropertyName.ResolvedBaseTypes => ((InterfaceType)target).BaseTypesResolved,
        TypeSystemPropertyName.ResolvedBaseConstructorType => ((InterfaceType)target).ResolvedBaseConstructorType is not null,
        TypeSystemPropertyName.ResolvedReturnType => ((Signature)target).ResolvedReturnType is not null,
        TypeSystemPropertyName.ResolvedBaseConstraint => ((ConstrainedType)target).ResolvedBaseConstraint is not null,
        TypeSystemPropertyName.InitializerIsUndefined => ((Nodes.TryGet((SyntaxNode)target)?.Flags ?? 0) & NodeCheckFlags.InitializerIsUndefinedComputed) != 0,
        TypeSystemPropertyName.WriteType => Values.TryGet((Symbol)target)?.WriteType is not null,
        TypeSystemPropertyName.AliasTarget => Aliases.TryGet((Symbol)target)?.AliasTarget is not null,
        _ => throw new ArgumentOutOfRangeException(nameof(property))
    };
}

// A failed push poisons the participating resolutions, but does not push a frame.
// An already resolved property terminates the search for cycles. ResolutionStart
// isolates nested computations that must not participate in an outer resolution.
internal sealed class TypeResolutionStack(CheckerLinks links)
{
    private readonly List<Entry> entries = [];
    private int resolutionStart;
    internal int Count => entries.Count;

    internal int ResolutionStart
    {
        get => resolutionStart;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, entries.Count);
            resolutionStart = value;
        }
    }

    private readonly record struct Entry(object Target, TypeSystemPropertyName Property, bool Result);

    internal bool Push(object target, TypeSystemPropertyName property)
    {
        int cycle = FindCycleStart(target, property);
        if (cycle >= 0)
        {
            for (int i = cycle; i < entries.Count; i++)
                entries[i] = entries[i] with { Result = false };
            return false;
        }
        entries.Add(new(target, property, true));
        return true;
    }

    internal bool Pop()
    {
        if (entries.Count <= resolutionStart)
            throw new InvalidOperationException("Cannot pop past the current resolution boundary");
        var entry = entries[^1];
        entries.RemoveAt(entries.Count - 1);
        return entry.Result;
    }

    internal int FindCycleStart(object target, TypeSystemPropertyName property)
    {
        for (int i = entries.Count - 1; i >= resolutionStart; i--)
        {
            var entry = entries[i];
            if (links.HasResolvedProperty(entry.Target, entry.Property))
                return -1;
            if (ReferenceEquals(entry.Target, target) && entry.Property == property)
                return i;
        }
        return -1;
    }
}
