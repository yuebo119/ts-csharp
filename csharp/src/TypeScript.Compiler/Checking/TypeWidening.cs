using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Binding;

namespace TypeScript.Compiler.Checking;

internal interface ITypeWideningHost
{
    bool IsArray(Type type);

    ValueTask<IReadOnlyList<Type>> TypeArgumentsAsync(TypeReference type, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Symbol>> PropertiesAsync(Type type, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Symbol>> ObjectPropertiesAsync(Type type, CancellationToken cancellation);

    ValueTask<Symbol?> ObjectPropertyAsync(Type type, Utf8String name, CancellationToken cancellation);

    ValueTask<Type> SymbolTypeAsync(Symbol symbol, CancellationToken cancellation);

    ValueTask<IReadOnlyList<IndexInfo>> IndexesAsync(Type type, CancellationToken cancellation);

    ValueTask<Type> EnumBaseAsync(Type type, CancellationToken cancellation);
}

internal sealed class TypeWidening(TypeContext context, TypeAlgebra algebra, TypeViews views, CheckerLinks links, ITypeWideningHost host)
{
    private readonly Dictionary<Type, Type> widened = [];
    private readonly Dictionary<Type, Type> literalBases = [];
    private readonly Dictionary<Utf8String, Symbol> undefinedProperties = [];

    private sealed class WideningContext(WideningContext? parent, Utf8String? name, IReadOnlyList<Type>? siblings)
    {
        internal WideningContext? Parent { get; } = parent;
        internal Utf8String? Name { get; } = name;
        internal IReadOnlyList<Type>? Siblings { get; set; } = siblings;
        internal IReadOnlyList<Symbol>? Properties { get; set; }
        internal Dictionary<Type, Type> Types { get; } = [];
        internal Dictionary<Utf8String, WideningContext> Children { get; } = [];

        internal WideningContext Child(Utf8String name)
        {
            if (!Children.TryGetValue(name, out var child))
                Children[name] = child = new(this, name, null);
            return child;
        }
    }

    internal ValueTask<Type> GetAsync(Type type, CancellationToken cancellation = default)
    {
        if ((type.ObjectFlags & ObjectFlags.RequiresWidening) == 0)
        {
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                return GetYieldedAsync(type, cancellation);
            cancellation.ThrowIfCancellationRequested();
            context.RequireOwned(type);
            return ValueTask.FromResult(type);
        }
        return GetAsync(type, null, cancellation);
    }

    private async ValueTask<Type> GetYieldedAsync(Type type, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await GetAsync(type, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> GetAsync(Type type, WideningContext? widening, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if ((type.ObjectFlags & ObjectFlags.RequiresWidening) == 0)
            return type;
        if (widening is null && widened.TryGetValue(type, out var cached))
            return cached;
        Diagnostics.CompilationCapture.ProbeMark allocMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            return await WidenCoreAsync(type, widening, cancellation).ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.Widen, allocMark);
        }
    }

    private async ValueTask<Type> WidenCoreAsync(Type type, WideningContext? widening, CancellationToken cancellation)
    {
        Type? result = null;
        if ((type.Flags & (TypeFlags.Any | TypeFlags.Nullable)) != 0)
            result = context.AnyType;
        else if ((type.ObjectFlags & ObjectFlags.ObjectLiteral) != 0)
            result = await ObjectAsync(type, widening, cancellation).ConfigureAwait(false);
        else if (type is UnionType union)
        {
            var unionContext = widening ?? new WideningContext(null, null, union.Types);
            var parts = new Type[union.Types.Count];
            for (int i = 0; i < parts.Length; i++)
                parts[i] = (union.Types[i].Flags & TypeFlags.Nullable) != 0 ? union.Types[i]
                    : await GetAsync(union.Types[i], unionContext, cancellation).ConfigureAwait(false);
            bool empty = false;
            foreach (var part in parts)
                if (await views.EmptyObjectAsync(part, cancellation).ConfigureAwait(false))
                {
                    empty = true;
                    break;
                }
            result = await algebra.UnionAsync(
                parts,
                empty ? UnionReduction.Subtype : UnionReduction.Literal,
                cancellation: cancellation).ConfigureAwait(false);
        }
        else if (type is IntersectionType intersection)
        {
            var parts = new Type[intersection.Types.Count];
            for (int i = 0; i < parts.Length; i++)
                parts[i] = await GetAsync(intersection.Types[i], cancellation).ConfigureAwait(false);
            result = await algebra.IntersectionAsync(parts, cancellation: cancellation).ConfigureAwait(false);
        }
        else if (host.IsArray(type) || type is TypeReference { Target: TupleType })
        {
            var reference = (TypeReference)type;
            var args = (await host.TypeArgumentsAsync(reference, cancellation).ConfigureAwait(false)).ToArray();
            for (int i = 0; i < args.Length; i++)
                args[i] = await GetAsync(args[i], cancellation).ConfigureAwait(false);
            result = context.CreateTypeReference((InterfaceType)reference.Target!, args);
        }
        cancellation.ThrowIfCancellationRequested();
        if (result is not null && widening is null)
            widened[type] = result;
        return result ?? type;
    }

    private async ValueTask<Type> ObjectAsync(Type type, WideningContext? widening, CancellationToken cancellation)
    {
        if (widening?.Types.TryGetValue(type, out var cached) == true)
            return cached;
        Diagnostics.CompilationCapture.ProbeMark allocMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            return await ObjectCoreAsync(type, widening, cancellation).ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.WidenObject, allocMark);
        }
    }

    private async ValueTask<Type> ObjectCoreAsync(Type type, WideningContext? widening, CancellationToken cancellation)
    {
        var members = new Dictionary<Utf8String, Symbol>();
        foreach (var property in await host.ObjectPropertiesAsync(type, cancellation).ConfigureAwait(false))
        {
            var next = property;
            if ((property.Flags & SymbolFlags.Property) != 0)
            {
                var original = await host.SymbolTypeAsync(property, cancellation).ConfigureAwait(false);
                var value = await GetAsync(original, widening?.Child(property.Name), cancellation).ConfigureAwait(false);
                if (value != original)
                    next = WithType(property, value);
            }
            members[property.Name] = next;
        }
        if (widening is not null)
            foreach (var property in await ContextPropertiesAsync(widening, cancellation).ConfigureAwait(false))
                if (!members.ContainsKey(property.Name))
                {
                    if (!undefinedProperties.TryGetValue(property.Name, out var undefined))
                    {
                        undefined = WithType(property, context.UndefinedOrMissingType);
                        undefined.Flags |= SymbolFlags.Optional;
                        undefinedProperties[property.Name] = undefined;
                    }
                    members[property.Name] = undefined;
                }
        var indexes = new List<IndexInfo>();
        foreach (var index in await host.IndexesAsync(type, cancellation).ConfigureAwait(false))
            indexes.Add(context.NewIndexInfo(index.KeyType, await GetAsync(index.ValueType, cancellation).ConfigureAwait(false),
                index.IsReadonly, index.Declaration, index.Components.ToArray()));
        var result = context.NewObjectType(ObjectFlags.Anonymous, type.Symbol);
        result.Members = members.AsReadOnly();
        result.Properties = members.Values.Order(algebra.Order).ToArray();
        result.CallSignatures = [];
        result.ConstructSignatures = [];
        result.IndexInfos = indexes.AsReadOnly();
        result.ObjectFlags |= ObjectFlags.MembersResolved | type.ObjectFlags & (ObjectFlags.JSLiteral | ObjectFlags.NonInferrableType);
        cancellation.ThrowIfCancellationRequested();
        if (widening?.Parent is not null)
            widening.Types[type] = result;
        return result;
    }

    private async ValueTask<IReadOnlyList<Symbol>> ContextPropertiesAsync(WideningContext widening, CancellationToken cancellation)
    {
        if (widening.Properties is { } cached)
            return cached;
        var properties = new Dictionary<Utf8String, Symbol>();
        foreach (var type in await SiblingsAsync(widening, cancellation).ConfigureAwait(false))
            if ((type.ObjectFlags & (ObjectFlags.ObjectLiteral | ObjectFlags.ContainsSpread)) == ObjectFlags.ObjectLiteral)
                foreach (var property in await host.PropertiesAsync(type, cancellation).ConfigureAwait(false))
                    properties[property.Name] = property;
        cancellation.ThrowIfCancellationRequested();
        return widening.Properties = properties.Values.ToArray();
    }

    private async ValueTask<IReadOnlyList<Type>> SiblingsAsync(WideningContext widening, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        cancellation.ThrowIfCancellationRequested();
        if (widening.Siblings is { } cached)
            return cached;
        var siblings = new List<Type>();
        foreach (var type in await SiblingsAsync(widening.Parent!, cancellation).ConfigureAwait(false))
            if ((type.ObjectFlags & ObjectFlags.ObjectLiteral) != 0
                && await host.ObjectPropertyAsync(type, widening.Name!.Value, cancellation).ConfigureAwait(false) is { } property)
            {
                var value = await host.SymbolTypeAsync(property, cancellation).ConfigureAwait(false);
                siblings.AddRange(value is UnionType union ? union.Types : [value]);
            }
        cancellation.ThrowIfCancellationRequested();
        return widening.Siblings = siblings.AsReadOnly();
    }

    internal Symbol WithType(Symbol source, Type? type)
    {
        if (type is not null)
            context.RequireOwned(type);
        var result = new Symbol(source.Flags | SymbolFlags.Transient, source.Name)
        { CheckFlags = source.CheckFlags & CheckFlags.Readonly, Parent = source.Parent, ValueDeclaration = source.ValueDeclaration };
        result.DeclarationList = result.DeclarationList.AddRange(source.Declarations);
        var data = links.Values.Get(result);
        data.ResolvedType = type;
        data.Target = source;
        data.NameType = links.Values.Get(source).NameType;
        return result;
    }

    internal ValueTask<Type> LiteralBaseAsync(Type type, CancellationToken cancellation = default)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return LiteralBaseYieldedAsync(type, cancellation);
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if ((type.Flags & TypeFlags.EnumLike) != 0)
            return host.EnumBaseAsync(type, cancellation);
        if ((type.Flags & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != 0)
            return ValueTask.FromResult<Type>(context.StringType);
        if ((type.Flags & TypeFlags.NumberLiteral) != 0)
            return ValueTask.FromResult<Type>(context.NumberType);
        if ((type.Flags & TypeFlags.BigIntLiteral) != 0)
            return ValueTask.FromResult<Type>(context.BigIntType);
        if ((type.Flags & TypeFlags.BooleanLiteral) != 0)
            return ValueTask.FromResult<Type>(context.BooleanType);
        if (type is not UnionType union)
            return ValueTask.FromResult(type);
        if (literalBases.TryGetValue(type, out var cached))
            return ValueTask.FromResult(cached);
        return LiteralBaseUnionAsync(union, cancellation);
    }

    private async ValueTask<Type> LiteralBaseYieldedAsync(Type type, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await LiteralBaseAsync(type, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> LiteralBaseUnionAsync(UnionType union, CancellationToken cancellation)
    {
        var parts = new Type[union.Types.Count];
        for (int i = 0; i < parts.Length; i++)
            parts[i] = await LiteralBaseAsync(union.Types[i], cancellation).ConfigureAwait(false);
        var result = await algebra.UnionAsync(parts, cancellation: cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return literalBases[union] = result;
    }

    internal ValueTask<Type> LiteralAsync(Type type, CancellationToken cancellation = default, bool regularLiteral = false)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return LiteralYieldedAsync(type, cancellation, regularLiteral);
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if (type is LiteralType literal && (literal.IsFreshLiteral || regularLiteral) && (type.Flags & (TypeFlags.EnumLike | TypeFlags.Literal)) != 0)
            return LiteralBaseAsync(type, cancellation);
        if (type is not UnionType union)
            return ValueTask.FromResult(type);
        return LiteralUnionAsync(union, cancellation, regularLiteral);
    }

    private async ValueTask<Type> LiteralYieldedAsync(Type type, CancellationToken cancellation, bool regularLiteral = false)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await LiteralAsync(type, cancellation, regularLiteral).ConfigureAwait(false);
    }

    private async ValueTask<Type> LiteralUnionAsync(UnionType union, CancellationToken cancellation, bool regularLiteral = false)
        => await algebra.MapAsync(
            union,
            (Self: this, RegularLiteral: regularLiteral),
            static async (state, t, token) => await state.Self.LiteralAsync(t, token, state.RegularLiteral).ConfigureAwait(false),
            cancellation: cancellation).ConfigureAwait(false) ?? context.NeverType;
}
