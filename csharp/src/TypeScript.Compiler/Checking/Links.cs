using TypeScript.Compiler.Text;
using System.Runtime.InteropServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;

namespace TypeScript.Compiler.Checking;

// Sparse BCL tables are per checker, never attached to shared ASTs or symbols.
// TryGet/Has do not allocate links or force assignment of a global node ID.
internal sealed class LinkStore<TKey, TValue> where TKey : class where TValue : class, new()
{
    private readonly RefMap<TKey, TValue> values = new();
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
            value = new();
        }
        return value;
    }
}

// Synthetic property symbols created by a checker (object-literal members and similar) are
// checker-private, so their value links live on the symbol itself instead of occupying the
// shared per-checker link table. Shared program symbols keep using that table.
internal sealed class TransientPropertySymbol(SymbolFlags flags, Utf8String name) : Symbol(flags, name)
{
    internal ValueSymbolLinks? OwnedLinks { get; set; }
}

internal sealed class SymbolValueLinks
{
    private readonly RefMap<Symbol, ValueSymbolLinks> values = new();

    internal int Count => values.Count;

    internal ValueSymbolLinks Get(Symbol key)
    {
        if (key is TransientPropertySymbol { OwnedLinks: { } owned })
            return owned;
        ref var value = ref values.GetValueRefOrAddDefault(key, out _);
        if (value is null)
        {
            Diagnostics.CompilationCapture.CountLinkCreate();
            value = new();
        }
        return value;
    }

    internal ValueSymbolLinks GetOwned(Symbol key)
    {
        if (key is not TransientPropertySymbol transient)
            return Get(key);
        if (transient.OwnedLinks is { } owned)
            return owned;
        Diagnostics.CompilationCapture.CountLinkCreate();
        return transient.OwnedLinks = new();
    }

    internal ValueSymbolLinks? TryGet(Symbol key)
        => key is TransientPropertySymbol { OwnedLinks: { } owned } ? owned : values.TryGet(key);

    internal bool Has(Symbol key)
        => key is TransientPropertySymbol { OwnedLinks: not null } || values.TryGet(key) is not null;

    internal bool Remove(Symbol key)
    {
        if (key is TransientPropertySymbol transient && transient.OwnedLinks is not null)
        {
            transient.OwnedLinks = null;
            return true;
        }
        return values.Remove(key);
    }
}

internal sealed class ValueSymbolLinks
{
    internal Type? ResolvedType { get; set; }
    internal Symbol? Target { get; set; }
    internal Type? NameType { get; set; }

    // Write types, mappers, containing types and overload check state are only used by a
    // minority of symbols; keep them out of the per-symbol link header so the common
    // object-literal property and variable links stay compact.
    private ValueSymbolLinksExtra? extra;

    internal Type? WriteType
    {
        get => extra?.WriteType;
        set
        {
            if (value is null && extra is null) return;
            (extra ??= new()).WriteType = value;
        }
    }

    internal TypeMapper? Mapper
    {
        get => extra?.Mapper;
        set
        {
            if (value is null && extra is null) return;
            (extra ??= new()).Mapper = value;
        }
    }

    internal Type? ContainingType
    {
        get => extra?.ContainingType;
        set
        {
            if (value is null && extra is null) return;
            (extra ??= new()).ContainingType = value;
        }
    }

    internal bool FunctionOrConstructorChecked
    {
        get => extra?.FunctionOrConstructorChecked ?? false;
        set
        {
            if (!value && extra is null) return;
            (extra ??= new()).FunctionOrConstructorChecked = value;
        }
    }

    private sealed class ValueSymbolLinksExtra
    {
        internal Type? WriteType;
        internal TypeMapper? Mapper;
        internal Type? ContainingType;
        internal bool FunctionOrConstructorChecked;
    }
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
    internal Dictionary<TypeCacheKey, Type>? Instantiations { get; set; }
    internal bool IsConstructorDeclaredProperty { get; set; }
}

internal sealed class DeclaredTypeLinks
{
    internal Type? DeclaredType { get; set; }
}

internal sealed class NodeLinks
{
    internal NodeCheckFlags Flags { get; set; }
    internal bool? DeclarationRequiresScopeChange { get; set; }
    internal bool HasReportedStatementInAmbientContext { get; set; }
}

internal sealed class TypeNodeLinks
{
    internal Type? ResolvedType { get; set; }
    internal IReadOnlyList<Type>? OuterTypeParameters { get; set; }
}

internal sealed class SymbolNodeLinks
{
    internal Symbol? ResolvedSymbol { get; set; }
}

internal sealed class SignatureLinks
{
    internal Signature? ResolvedSignature { get; set; }
}

internal sealed class CheckerLinks
{
    internal SymbolValueLinks Values { get; } = new();
    internal LinkStore<Symbol, DeferredSymbolLinks> DeferredSymbols { get; } = new();
    internal LinkStore<Symbol, AliasSymbolLinks> Aliases { get; } = new();
    internal LinkStore<Symbol, MappedSymbolLinks> MappedSymbols { get; } = new();
    internal LinkStore<Symbol, SpreadSymbolLinks> Spreads { get; } = new();
    internal LinkStore<Symbol, ReverseMappedSymbolLinks> ReverseMappedSymbols { get; } = new();
    internal LinkStore<Symbol, ExportTypeLinks> ExportTypes { get; } = new();
    internal LinkStore<Symbol, ModuleSymbolLinks> Modules { get; } = new();
    internal LinkStore<Symbol, TypeAliasLinks> TypeAliases { get; } = new();
    internal LinkStore<Symbol, DeclaredTypeLinks> DeclaredTypes { get; } = new();
    internal LinkStore<SyntaxNode, NodeLinks> Nodes { get; } = new();
    internal LinkStore<SyntaxNode, TypeNodeLinks> TypeNodes { get; } = new();
    internal LinkStore<SyntaxNode, SymbolNodeLinks> SymbolNodes { get; } = new();
    internal LinkStore<SyntaxNode, SignatureLinks> Signatures { get; } = new();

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
