using TypeScript.Compiler.Text;
using System.Collections;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;
using S = TypeScript.Compiler.Binding.SymbolFlags;
using O = TypeScript.Compiler.Checking.ObjectFlags;

namespace TypeScript.Compiler.Checking;

internal interface IStructuredMemberHost
{
    ValueTask<IReadOnlyDictionary<Utf8String, Symbol>> MembersAsync(Symbol symbol, CancellationToken cancellation);

    ValueTask<IReadOnlyDictionary<Utf8String, Symbol>> ExportsAsync(Symbol symbol, CancellationToken cancellation);

    ValueTask<IReadOnlyList<IndexInfo>> IndexInfosAsync(Symbol indexSymbol, IReadOnlyList<Symbol> siblings, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Type>> BaseTypesAsync(InterfaceType type, CancellationToken cancellation);

    ValueTask<Type> WithThisAsync(Type type, Type argument, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Symbol>> PropertiesAsync(Type type, CancellationToken cancellation);

    ValueTask<Symbol?> PropertyAsync(Type type, Utf8String name, bool skipAugment, bool includeTypeOnly, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Signature>> SignaturesAsync(Type type, bool construct, CancellationToken cancellation);

    ValueTask<IReadOnlyList<IndexInfo>> IndexesAsync(Type type, CancellationToken cancellation);

    ValueTask<Type> BaseConstructorAsync(InterfaceType type, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Signature>> DefaultConstructorsAsync(InterfaceType type, CancellationToken cancellation);

    ValueTask<Type> SymbolTypeAsync(Symbol symbol, CancellationToken cancellation);

    ValueTask<Type> DeclaredTypeAsync(Symbol symbol, CancellationToken cancellation);

    ValueTask ResolveUnionAsync(UnionType type, CancellationToken cancellation);

    ValueTask ResolveIntersectionAsync(IntersectionType type, CancellationToken cancellation);

    ValueTask ResolveReverseMappedAsync(ReverseMappedType type, CancellationToken cancellation);
}

internal sealed class StructuredMembers(TypeContext context, CheckerSymbols symbols, TypeParameterScopes scopes,
    TypeReferences references, TypeInstantiation instantiation, Signatures signatures, AliasResolver aliases,
    MappedMembers mapped, TypeOrder order, IStructuredMemberHost host)
{
    private readonly IndexInfo anyBaseIndex = context.NewIndexInfo(context.StringType, context.AnyType);
    internal IndexInfo AnyBaseIndex => anyBaseIndex;
    private readonly IndexInfo enumIndex = context.NewIndexInfo(context.NumberType, context.StringType, true);
    internal IndexInfo EnumNumberIndex => enumIndex;

    private readonly TypeCacheMap<MemberLayout> memberLayoutCache = new();
    private uint memberLayoutCount;
    private readonly List<ResolvingObjectType> resolvingObjectTypes = [];

    private sealed class ResolvingObjectType
    {
        internal Type Type = null!;
        internal TypeMapper? Mapper;
        internal Type[] BaseTypes = [];
        internal Dictionary<Utf8String, Symbol>? ResolvedMembers;
    }

    internal ValueTask<StructuredType> ResolveAsync(StructuredType type, CancellationToken cancellation = default)
    {
        if ((type.ObjectFlags & O.MembersResolved) != 0)
        {
            if (type is not TypeReference { Lazy: { } lazy } referenceType
                || ((type.ObjectFlags & O.Reference) != 0 ? (InterfaceType)referenceType.ReferencedType : (InterfaceType)type)
                    .DeclaredMembers?.Count == lazy.Layout.DeclaredCount)
                return ValueTask.FromResult(type);
        }
        if (Diagnostics.CompilationCapture.StackGuard() != ConfigureAwaitOptions.None)
            return ResolveYieldedAsync(type, cancellation);
        return ResolveCoreAsync(type, cancellation);
    }

    private async ValueTask<StructuredType> ResolveYieldedAsync(StructuredType type, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await ResolveCoreAsync(type, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<StructuredType> ResolveCoreAsync(StructuredType type, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        bool resolved = (type.ObjectFlags & O.MembersResolved) != 0;
        bool stale = false;
        if (resolved && type is TypeReference { Lazy: { } lazy } referenceType)
        {
            var sourceType = (type.ObjectFlags & O.Reference) != 0 ? (InterfaceType)referenceType.ReferencedType : (InterfaceType)type;
            stale = (sourceType.DeclaredMembers?.Count ?? 0) != lazy.Layout.DeclaredCount;
        }
        if (resolved && !stale)
            return type;
        var oldMembers = type.Members;
        var oldProperties = type.Properties;
        var oldCalls = type.CallSignatures;
        var oldConstructors = type.ConstructSignatures;
        var oldIndexes = type.IndexInfos;
        var oldLazy = (type as TypeReference)?.Lazy;
        var oldFlags = type.ObjectFlags & (O.MembersResolved | O.UnresolvedMembers);
        Diagnostics.CompilationCapture.ProbeMark allocMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            switch (type)
            {
                case TypeReference reference when (type.ObjectFlags & O.Reference) != 0:
                    var source = (InterfaceType)reference.ReferencedType;
                    var arguments = await references.TypeArgumentsAsync(reference, cancellation).ConfigureAwait(false);
                    // The appended array keeps the this-argument case on the mapper's span fast path.
                    await ObjectAsync(reference, source, source.AllTypeParameters,
                        arguments.Count == source.AllTypeParameters.Count - 1 ? (Type[])[.. arguments, reference] : arguments,
                        cancellation).ConfigureAwait(false);
                    break;
                case InterfaceType intf:
                    await ObjectAsync(intf, intf, [], [], cancellation).ConfigureAwait(false);
                    break;
                case ReverseMappedType reverse:
                    await host.ResolveReverseMappedAsync(reverse, cancellation).ConfigureAwait(false);
                    break;
                case MappedType mappedType:
                    await mapped.ResolveAsync(mappedType, cancellation).ConfigureAwait(false);
                    break;
                case ObjectType anonymous:
                    await AnonymousAsync(anonymous, cancellation).ConfigureAwait(false);
                    break;
                case UnionType union:
                    await host.ResolveUnionAsync(union, cancellation).ConfigureAwait(false);
                    break;
                case IntersectionType intersection:
                    await host.ResolveIntersectionAsync(intersection, cancellation).ConfigureAwait(false);
                    break;
                default:
                    throw new InvalidOperationException("Unknown structured type");
            }
            cancellation.ThrowIfCancellationRequested();
            if ((type.ObjectFlags & O.MembersResolved) == 0)
                throw new InvalidOperationException("Member resolver did not resolve the type");
            return type;
        }
        catch
        {
            type.Members = oldMembers;
            type.Properties = oldProperties;
            type.CallSignatures = oldCalls;
            type.ConstructSignatures = oldConstructors;
            type.IndexInfos = oldIndexes;
            if (type is TypeReference reference)
                reference.Lazy = oldLazy;
            type.ObjectFlags = type.ObjectFlags & ~(O.MembersResolved | O.UnresolvedMembers) | oldFlags;
            throw;
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.ResolveMembers, allocMark);
        }
    }

    internal async ValueTask ResolveDeclaredAsync(InterfaceType type, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if (type.DeclaredMembersResolved)
            return;
        var members = await host.MembersAsync(type.Symbol!, cancellation).ConfigureAwait(false);
        var oldMembers = type.DeclaredMembers;
        var oldCalls = type.DeclaredCallSignatures;
        var oldConstructs = type.DeclaredConstructSignatures;
        var oldIndexes = type.DeclaredIndexInfos;
        type.DeclaredMembersResolved = true;
        type.DeclaredMembers = members;
        try
        {
            type.DeclaredCallSignatures = await signatures.OfSymbolAsync(
                members.GetValueOrDefault(Symbol.InternalCall),
                cancellation).ConfigureAwait(false);
            type.DeclaredConstructSignatures = await signatures.OfSymbolAsync(
                members.GetValueOrDefault(Symbol.InternalNew),
                cancellation).ConfigureAwait(false);
            type.DeclaredIndexInfos = members.TryGetValue(Symbol.InternalIndex, out var index)
                ? await host.IndexInfosAsync(index, members.Values.ToArray(), cancellation).ConfigureAwait(false) : [];
            cancellation.ThrowIfCancellationRequested();
        }
        catch
        {
            type.DeclaredMembersResolved = false;
            type.DeclaredMembers = oldMembers;
            type.DeclaredCallSignatures = oldCalls;
            type.DeclaredConstructSignatures = oldConstructs;
            type.DeclaredIndexInfos = oldIndexes;
            throw;
        }
    }

    private async ValueTask ObjectAsync(ObjectType type, InterfaceType source, IReadOnlyList<Type> parameters,
        IReadOnlyList<Type> arguments, CancellationToken cancellation)
    {
        // Reference comparison in an index loop rather than SequenceEqual: the enumerable overload
        // boxed an enumerator for each side on every instantiated member table. Type carries no
        // Equals override, so reference inequality is what the default comparer resolved to.
        bool instantiated = parameters.Count != arguments.Count;
        for (int i = 0; !instantiated && i < parameters.Count; i++)
            instantiated = parameters[i] != arguments[i];
        TypeMapper? mapper = instantiated ? TypeMapper.Create(parameters, arguments) : null;
        // Declared members are available while resolving base types and late-bound member names,
        // as their expressions can refer back to this type.
        var resolving = new ResolvingObjectType { Type = type, Mapper = mapper };
        bool resolvingAdded = false;
        try
        {
            await ResolveDeclaredAsync(source, cancellation).ConfigureAwait(false);
            IReadOnlyList<Signature> calls = source.DeclaredCallSignatures ?? [], constructors = source.DeclaredConstructSignatures ?? [];
            IReadOnlyList<IndexInfo> indexes = source.DeclaredIndexInfos ?? [];
            if (mapper is not null)
            {
                calls = await InstantiateSignaturesAsync(calls, mapper, cancellation).ConfigureAwait(false);
                constructors = await InstantiateSignaturesAsync(constructors, mapper, cancellation).ConfigureAwait(false);
                indexes = await InstantiateIndexesAsync(indexes, mapper, cancellation).ConfigureAwait(false);
            }
            var bases = await host.BaseTypesAsync(source, cancellation).ConfigureAwait(false);
            // Go resolves base types before pushing the resolving-type frame; declared members
            // are only visible while those base types are instantiated and the layout is built.
            resolvingObjectTypes.Add(resolving);
            resolvingAdded = true;
            Type[] instantiatedBaseTypes;
            if (bases.Count != 0)
            {
                instantiatedBaseTypes = new Type[bases.Count];
                bool hasThisArgument = arguments.Count != 0;
                var thisArgument = hasThisArgument ? arguments[^1] : null;
                for (int i = 0; i < bases.Count; i++)
                {
                    var instantiatedBase = bases[i];
                    if (hasThisArgument)
                    {
                        instantiatedBase = await instantiation.InstantiateAsync(
                            instantiatedBase,
                            mapper,
                            cancellation: cancellation).ConfigureAwait(false)
                            ?? throw new InvalidOperationException("Base instantiation returned no type");
                        instantiatedBase = await host.WithThisAsync(instantiatedBase, thisArgument!, cancellation).ConfigureAwait(false);
                    }
                    instantiatedBaseTypes[i] = instantiatedBase;
                }
            }
            else instantiatedBaseTypes = [];
            resolving.BaseTypes = instantiatedBaseTypes;
            // Member layout must be computed before inherited signatures, which may circularly depend on it.
            var layout = await GetMemberLayoutAsync(type, source, instantiatedBaseTypes, cancellation).ConfigureAwait(false);
            for (int i = 0; i < instantiatedBaseTypes.Length; i++)
            {
                var instantiatedBase = instantiatedBaseTypes[i];
                calls = Concatenate(calls, await host.SignaturesAsync(instantiatedBase, false, cancellation).ConfigureAwait(false));
                constructors = Concatenate(
                    constructors,
                    await host.SignaturesAsync(instantiatedBase, true, cancellation).ConfigureAwait(false));
                IReadOnlyList<IndexInfo> inheritedIndexes = instantiatedBase == context.AnyType ? [anyBaseIndex]
                    : await host.IndexesAsync(instantiatedBase, cancellation).ConfigureAwait(false);
                if (inheritedIndexes.Count == 0)
                    continue;
                // The merge is a per-base-type append of the inherited index infos whose key type the
                // type does not declare yet. Doing it with one list and nested scans keeps the whole
                // loop at a single allocation per base type instead of a LINQ chain (a Where enumerator
                // plus an Any enumerator per inherited entry) over a fresh merged array.
                var merged = new List<IndexInfo>(indexes.Count + inheritedIndexes.Count);
                merged.AddRange(indexes);
                for (int inheritedIndex = 0; inheritedIndex < inheritedIndexes.Count; inheritedIndex++)
                {
                    var next = inheritedIndexes[inheritedIndex];
                    bool duplicate = false;
                    for (int oldIndex = 0; oldIndex < indexes.Count; oldIndex++)
                        if (indexes[oldIndex].KeyType == next.KeyType)
                        {
                            duplicate = true;
                            break;
                        }
                    if (!duplicate)
                        merged.Add(next);
                }
                indexes = [.. merged];
            }
            if (type is not TypeReference reference)
                throw new InvalidOperationException("Class or interface type is not a type reference");
            var lazy = new LazyState { Layout = layout, Mapper = mapper, BaseTypes = instantiatedBaseTypes, Owner = type, Members = this };
            type.CallSignatures = calls;
            type.ConstructSignatures = constructors;
            type.IndexInfos = indexes;
            reference.Lazy = lazy;
            type.Members = null;
            type.Properties = lazy;
            type.ObjectFlags |= O.MembersResolved;
            PropagateResolvedDeclaredMembers();
        }
        finally
        {
            if (resolvingAdded)
                resolvingObjectTypes.RemoveAt(resolvingObjectTypes.Count - 1);
        }
    }

    private async ValueTask<MemberLayout> GetMemberLayoutAsync(Type type, Type source, Type[] baseTypes, CancellationToken cancellation)
    {
        if ((type.ObjectFlags & O.Reference) == 0)
            return await CreateMemberLayoutAsync(source, baseTypes, cancellation).ConfigureAwait(false);
        var key = await GetMemberLayoutKeyAsync(source, baseTypes, cancellation).ConfigureAwait(false);
        if (memberLayoutCache.TryGetValue(key, out var cached))
            return cached;
        var layout = await CreateMemberLayoutAsync(source, baseTypes, cancellation).ConfigureAwait(false);
        memberLayoutCache[key] = layout;
        return layout;
    }

    private async ValueTask<TypeCacheKey> GetMemberLayoutKeyAsync(Type source, Type[] baseTypes, CancellationToken cancellation)
    {
        int length = 3 + baseTypes.Length * 2;
        Span<int> values = length <= 32 ? stackalloc int[length] : new int[length];
        values[0] = unchecked((int)source.Id);
        values[1] = ((InterfaceType)source).DeclaredMembers?.Count ?? 0;
        values[2] = baseTypes.Length;
        int offset = 3;
        for (int i = 0; i < baseTypes.Length; i++)
        {
            var baseType = baseTypes[i];
            if ((baseType.ObjectFlags & O.Reference) != 0 && baseType is TypeReference reference)
            {
                await ResolveAsync(reference, cancellation).ConfigureAwait(false);
                var layout = reference.Lazy ?? throw new InvalidOperationException("Resolved reference has no lazy member layout");
                values[offset++] = 1;
                values[offset++] = unchecked((int)layout.Layout.Id);
            }
            else
            {
                values[offset++] = 0;
                values[offset++] = unchecked((int)baseType.Id);
            }
        }
        return TypeCacheKey.Sequence(values);
    }

    private async ValueTask<MemberLayout> CreateMemberLayoutAsync(Type source, Type[] baseTypes, CancellationToken cancellation)
    {
        var sourceInterface = (InterfaceType)source;
        await ResolveDeclaredAsync(sourceInterface, cancellation).ConfigureAwait(false);
        int capacity = sourceInterface.DeclaredMembers?.Count ?? 0;
        for (int baseIndex = 0; baseIndex < baseTypes.Length; baseIndex++)
        {
            var baseType = baseTypes[baseIndex];
            if ((baseType.ObjectFlags & (O.Reference | O.ClassOrInterface)) != 0 && baseType is TypeReference baseReference)
            {
                await ResolveAsync(baseReference, cancellation).ConfigureAwait(false);
                capacity += (baseReference.Lazy ?? throw new InvalidOperationException("Resolved base has no lazy member layout"))
                    .Layout.MemberInfos.Length;
            }
            else
                capacity += (await host.PropertiesAsync(baseType, cancellation).ConfigureAwait(false)).Count;
        }
        var members = new Dictionary<Utf8String, MemberInfo>(Math.Max(capacity, 4), Utf8StringComparer.Ordinal);
        await ResolveDeclaredAsync(sourceInterface, cancellation).ConfigureAwait(false);
        foreach (var (id, symbol) in sourceInterface.DeclaredMembers ?? new Dictionary<Utf8String, Symbol>())
            if (await NamedAsync(id, symbol, cancellation).ConfigureAwait(false))
                AddMember(members, symbol, -1);
        for (int baseIndex = 0; baseIndex < baseTypes.Length; baseIndex++)
        {
            var baseType = baseTypes[baseIndex];
            if ((baseType.ObjectFlags & (O.Reference | O.ClassOrInterface)) != 0 && baseType is TypeReference baseReference)
            {
                await ResolveAsync(baseReference, cancellation).ConfigureAwait(false);
                var baseLayout = baseReference.Lazy ?? throw new InvalidOperationException("Resolved base has no lazy member layout");
                foreach (var info in baseLayout.Layout.MemberInfos)
                    if (!IsStaticPrivateIdentifierProperty(info.Symbol))
                        AddMember(members, info.Symbol, baseIndex);
            }
            else
            {
                var baseProperties = await host.PropertiesAsync(baseType, cancellation).ConfigureAwait(false);
                for (int propertyIndex = 0; propertyIndex < baseProperties.Count; propertyIndex++)
                {
                    var symbol = baseProperties[propertyIndex];
                    if (!IsStaticPrivateIdentifierProperty(symbol))
                        AddMember(members, symbol, baseIndex);
                }
            }
        }
        // Keep the insertion order used by the Go checker's member layout: declared members
        // first, then inherited members, each in symbol-table order without re-sorting.
        // The insertion-order dictionary itself is the name map: assigning slot indices in
        // place avoids a second dictionary and a second hash table per resolved reference.
        var infos = new MemberInfo[members.Count];
        int slot = 0;
        foreach (var key in members.Keys)
        {
            ref var info = ref CollectionsMarshal.GetValueRefOrNullRef(members, key);
            info.SlotIndex = slot;
            infos[slot++] = info;
        }
        return new MemberLayout
        {
            Id = memberLayoutCount++,
            DeclaredCount = sourceInterface.DeclaredMembers?.Count ?? 0,
            MemberInfoMap = members,
            MemberInfos = infos
        };
    }

    private static void AddMember(Dictionary<Utf8String, MemberInfo> members, Symbol symbol, int baseIndex)
    {
        if (!members.ContainsKey(symbol.Name))
            members.Add(symbol.Name, new MemberInfo { Symbol = symbol, BaseIndex = baseIndex });
    }

    private static bool IsStaticPrivateIdentifierProperty(Symbol symbol)
        => symbol.ValueDeclaration is { } declaration
            && SemanticSyntax.IsStatic(declaration)
            && (declaration as INamedNode)?.Name is PrivateIdentifierNode;

    internal async ValueTask<Symbol?> DeclaredPropertyOfResolvingTypeAsync(Type type, Utf8String name, CancellationToken cancellation)
    {
        for (int i = resolvingObjectTypes.Count - 1; i >= 0; i--)
        {
            var entry = resolvingObjectTypes[i];
            if (entry.Type != type)
                continue;
            if (entry.ResolvedMembers is { } cached && cached.TryGetValue(name, out var resolved))
                return resolved;
            resolved = null;
            var source = (type.ObjectFlags & O.Reference) != 0 && type is TypeReference { Target: { } target } ? target : type;
            if (source is InterfaceType sourceInterface)
            {
                await ResolveDeclaredAsync(sourceInterface, cancellation).ConfigureAwait(false);
                if (sourceInterface.DeclaredMembers is { } declared && declared.GetValueOrDefault(name) is { } declaredSymbol
                    && await NamedAsync(name, declaredSymbol, cancellation).ConfigureAwait(false))
                    resolved = await instantiation.SymbolAsync(declaredSymbol, entry.Mapper, cancellation).ConfigureAwait(false);
            }
            if (resolved is null)
                foreach (var baseType in entry.BaseTypes)
                    if (await host.PropertyAsync(baseType, name, true, false, cancellation).ConfigureAwait(false) is { } baseSymbol
                        && !IsStaticPrivateIdentifierProperty(baseSymbol))
                    {
                        resolved = baseSymbol;
                        break;
                    }
            if (resolved is not null)
                (entry.ResolvedMembers ??= new(Utf8StringComparer.Ordinal))[name] = resolved;
            return resolved;
        }
        return null;
    }

    private void PropagateResolvedDeclaredMembers()
    {
        if (resolvingObjectTypes.Count == 0)
            return;
        var entry = resolvingObjectTypes[^1];
        if (entry.ResolvedMembers is not { Count: > 0 } resolvedMembers)
            return;
        if (entry.Type is not TypeReference { Lazy: { } lazy })
            return;
        var slots = lazy.Properties ??= new Symbol?[lazy.Layout.MemberInfos.Length];
        foreach (var symbol in resolvedMembers.Values)
            if (lazy.Layout.MemberInfoMap.TryGetValue(symbol.Name, out var info))
                slots[info.SlotIndex] = symbol;
        entry.ResolvedMembers = null;
    }

    private async ValueTask<Symbol> GetPropertyAtAsync(StructuredType type, int index, LazyState lazy, CancellationToken cancellation)
    {
        if (lazy.Properties is { } slots && slots[index] is { } cached)
            return cached;
        var info = lazy.Layout.MemberInfos[index];
        Symbol? member;
        if (info.BaseIndex < 0)
            member = await instantiation.SymbolAsync(info.Symbol, lazy.Mapper, cancellation).ConfigureAwait(false);
        else
            member = await host.PropertyAsync(lazy.BaseTypes[info.BaseIndex], info.Symbol.Name, false, false, cancellation).ConfigureAwait(false);
        if (member is null)
            throw new InvalidOperationException($"Lazy member '{info.Symbol.Name}' resolved to no symbol");
        (lazy.Properties ??= new Symbol?[lazy.Layout.MemberInfos.Length])[index] = member;
        return member;
    }

    internal Symbol GetPropertyAtSync(StructuredType type, int index, LazyState lazy)
    {
        if (lazy.Properties is { } slots && slots[index] is { } cached)
            return cached;
        var pending = GetPropertyAtAsync(type, index, lazy, CancellationToken.None);
        return pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
    }

    internal ValueTask<IReadOnlyList<Symbol>> GetPropertiesAsync(StructuredType type, CancellationToken cancellation = default)
    {
        if (type is not TypeReference { Lazy: { } lazy } || lazy.PropertiesResolved)
            return ValueTask.FromResult(type.Properties ?? []);
        return ResolvePropertiesAsync(type, lazy, cancellation);
    }

    private async ValueTask<IReadOnlyList<Symbol>> ResolvePropertiesAsync(StructuredType type, LazyState lazy, CancellationToken cancellation)
    {
        for (int i = 0; i < lazy.Layout.MemberInfos.Length; i++)
            await GetPropertyAtAsync(type, i, lazy, cancellation).ConfigureAwait(false);
        lazy.PropertiesResolved = true;
        return type.Properties ?? [];
    }

    internal async ValueTask<IReadOnlyDictionary<Utf8String, Symbol>> GetMembersAsync(StructuredType type, CancellationToken cancellation = default)
    {
        if (type.Members is { } members)
            return members;
        var properties = await GetPropertiesAsync(type, cancellation).ConfigureAwait(false);
        var table = new SymbolTable(properties.Count);
        for (int propertyIndex = 0; propertyIndex < properties.Count; propertyIndex++)
            table[properties[propertyIndex].Name] = properties[propertyIndex];
        type.Members = table;
        return table;
    }

    internal ValueTask<Symbol?> GetMemberAsync(StructuredType type, Utf8String name, CancellationToken cancellation = default)
    {
        if (type.Members is { } members)
            return ValueTask.FromResult(members.GetValueOrDefault(name));
        if (type is TypeReference { Lazy: { } lazy } && lazy.Layout.MemberInfoMap.TryGetValue(name, out var info))
        {
            if (lazy.Properties is { } slots && (uint)info.SlotIndex < (uint)slots.Length && slots[info.SlotIndex] is { } cached)
                return ValueTask.FromResult<Symbol?>(cached);
            var pending = GetPropertyAtAsync(type, info.SlotIndex, lazy, cancellation);
            return pending.IsCompletedSuccessfully ? ValueTask.FromResult<Symbol?>(pending.Result) : AwaitMemberAsync(pending);
        }
        return ValueTask.FromResult<Symbol?>(null);
    }

    private static async ValueTask<Symbol?> AwaitMemberAsync(ValueTask<Symbol> pending)
        => await pending.ConfigureAwait(false);

    internal bool HasMember(StructuredType type, Utf8String name)
    {
        if (type.Members is { } members)
            return members.ContainsKey(name);
        return type is TypeReference { Lazy: { } lazy } && lazy.Layout.MemberInfoMap.ContainsKey(name);
    }

    private async ValueTask AnonymousAsync(ObjectType type, CancellationToken cancellation)
    {
        if (type.Target is { } target)
        {
            await SetAsync(type, null, [], [], [], cancellation).ConfigureAwait(false);
            var targetProperties = await host.PropertiesAsync(target, cancellation).ConfigureAwait(false);
            var members = new SymbolTable(targetProperties.Count);
            for (int propertyIndex = 0; propertyIndex < targetProperties.Count; propertyIndex++)
            {
                var property = targetProperties[propertyIndex];
                members[property.Name] = (await instantiation.SymbolAsync(property, type.Mapper!, cancellation).ConfigureAwait(false))!;
            }
            await SetAsync(type, members,
                await InstantiateSignaturesAsync(
                    await host.SignaturesAsync(target, false, cancellation).ConfigureAwait(false),
                    type.Mapper!,
                    cancellation).ConfigureAwait(false),
                await InstantiateSignaturesAsync(
                    await host.SignaturesAsync(target, true, cancellation).ConfigureAwait(false),
                    type.Mapper!,
                    cancellation).ConfigureAwait(false),
                await InstantiateIndexesAsync(
                    await host.IndexesAsync(target, cancellation).ConfigureAwait(false),
                    type.Mapper!,
                    cancellation).ConfigureAwait(false),
                cancellation).ConfigureAwait(false);
            return;
        }
        var symbol = symbols.Merger.GetMergedSymbol(type.Symbol) ?? throw new InvalidOperationException("Anonymous type has no symbol");
        if ((symbol.Flags & S.TypeLiteral) != 0)
        {
            await SetAsync(type, null, [], [], [], cancellation).ConfigureAwait(false);
            var members = await host.MembersAsync(symbol, cancellation).ConfigureAwait(false);
            await SetAsync(type, members,
                await signatures.OfSymbolAsync(
                    members.GetValueOrDefault(Symbol.InternalCall),
                    cancellation).ConfigureAwait(false),
                await signatures.OfSymbolAsync(
                    members.GetValueOrDefault(Symbol.InternalNew),
                    cancellation).ConfigureAwait(false),
                members.TryGetValue(Symbol.InternalIndex, out var index)
                    ? await host.IndexInfosAsync(index, members.Values.ToArray(), cancellation).ConfigureAwait(false) : [],
                cancellation).ConfigureAwait(false);
            return;
        }
        IReadOnlyDictionary<Utf8String, Symbol> exports = await host.ExportsAsync(symbol, cancellation).ConfigureAwait(false);
        if (symbol == symbols.GlobalThisSymbol)
            exports = exports.Where(p => (p.Value.Flags & S.BlockScoped) == 0
                && !((p.Value.Flags & S.ValueModule) != 0 && p.Value.Declarations.Length != 0
                    && p.Value.Declarations.All(
                        d => d is ModuleDeclarationNode { Name: StringLiteralNode }
                            or ModuleDeclarationNode { Keyword: SyntaxKind.GlobalKeyword })))
                .ToDictionary(p => p.Key, p => p.Value, Utf8StringComparer.Ordinal);
        await SetAsync(type, exports, [], [], [], cancellation).ConfigureAwait(false);
        bool anyBase = false;
        InterfaceType? classType = null;
        if ((symbol.Flags & S.Class) != 0)
        {
            classType = await scopes.ClassOrInterfaceAsync(symbol, cancellation).ConfigureAwait(false);
            var baseConstructor = await host.BaseConstructorAsync(classType, cancellation).ConfigureAwait(false);
            if ((baseConstructor.Flags & (TypeFlags.Object | TypeFlags.Intersection | TypeFlags.TypeVariable)) != 0)
            {
                var inherited = new SymbolTable(exports);
                Inherit(inherited, await host.PropertiesAsync(baseConstructor, cancellation).ConfigureAwait(false));
                exports = inherited;
                await SetAsync(type, exports, [], [], [], cancellation).ConfigureAwait(false);
            }
            else
                anyBase = baseConstructor == context.AnyType;
        }
        var indexInfos = new List<IndexInfo>();
        if (exports.TryGetValue(Symbol.InternalIndex, out var indexSymbol))
            indexInfos.AddRange(await host.IndexInfosAsync(indexSymbol, exports.Values.ToArray(), cancellation).ConfigureAwait(false));
        else
        {
            if (anyBase)
                indexInfos.Add(anyBaseIndex);
            if ((symbol.Flags & S.Enum) != 0)
            {
                bool numeric = (await host.DeclaredTypeAsync(symbol, cancellation).ConfigureAwait(false)).Flags.HasFlag(TypeFlags.Enum);
                if (!numeric)
                    foreach (var property in type.Properties!)
                        if (((await host.SymbolTypeAsync(property, cancellation).ConfigureAwait(false)).Flags & TypeFlags.NumberLike) != 0)
                        {
                            numeric = true;
                            break;
                        }
                if (numeric)
                    indexInfos.Add(enumIndex);
            }
        }
        type.IndexInfos = [.. indexInfos];
        if ((symbol.Flags & (S.Function | S.Method)) != 0)
            type.CallSignatures = await signatures.OfSymbolAsync(symbol, cancellation).ConfigureAwait(false);
        if (classType is not null)
        {
            var constructors = await signatures.OfSymbolAsync(
                symbol.Members.GetValueOrDefault(Symbol.InternalConstructor),
                cancellation).ConfigureAwait(false);
            type.ConstructSignatures = constructors.Count != 0
                ? constructors
                : await host.DefaultConstructorsAsync(classType, cancellation).ConfigureAwait(false);
        }
    }

    internal async ValueTask SetAsync(StructuredType type, IReadOnlyDictionary<Utf8String, Symbol>? members, IReadOnlyList<Signature> calls,
        IReadOnlyList<Signature> constructors, IReadOnlyList<IndexInfo> indexes, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        Diagnostics.CompilationCapture.ProbeMark allocMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            await SetCoreAsync(type, members, calls, constructors, indexes, cancellation).ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.SetMembers, allocMark);
        }
    }

    // SetCoreAsync fills one array from both ends: declared members forward, inherited members
    // backward. No temporary member lists or final CopyTo remain, and the common case (every
    // member kept) needs no compaction at all. Alias resolution can re-enter member lookup while
    // this fill is live; the state is entirely local, so re-entry only needs its own array.
    private async ValueTask SetCoreAsync(StructuredType type, IReadOnlyDictionary<Utf8String, Symbol>? members, IReadOnlyList<Signature> calls,
        IReadOnlyList<Signature> constructors, IReadOnlyList<IndexInfo> indexes, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        // Alias resolution can re-enter member lookup for a sibling export.
        // ResolveAsync restores this provisional state if resolution fails.
        type.Members = members;
        type.ObjectFlags |= O.MembersResolved;
        int capacity = members?.Count ?? 0;
        var properties = capacity == 0 ? [] : new Symbol[capacity];
        int declaredCount = 0, inheritedCount = 0;
        // Enumerating through IReadOnlyDictionary boxes the small-table iterator into a ReadSmall
        // state machine (and copies a 24-byte KeyValuePair per MoveNext); the concrete SymbolTable's
        // pattern-based struct enumerator avoids both.
        if (members is SymbolTable table)
        {
            foreach (var (name, symbol) in table)
            {
                if (!await NamedAsync(name, symbol, cancellation).ConfigureAwait(false))
                    continue;
                if (type.Symbol is { } owner && (owner.Flags & (S.Class | S.Interface)) != 0 && symbol.ValueDeclaration is { } value
                    && DeclaredIn(owner, value))
                    properties[declaredCount++] = symbol;
                else
                    properties[capacity - 1 - inheritedCount++] = symbol;
            }
        }
        else if (members is not null)
            foreach (var (name, symbol) in members)
            {
                if (!await NamedAsync(name, symbol, cancellation).ConfigureAwait(false))
                    continue;
                if (type.Symbol is { } owner && (owner.Flags & (S.Class | S.Interface)) != 0 && symbol.ValueDeclaration is { } value
                    && DeclaredIn(owner, value))
                    properties[declaredCount++] = symbol;
                else
                    properties[capacity - 1 - inheritedCount++] = symbol;
            }
        int total = declaredCount + inheritedCount;
        if (total != capacity)
        {
            // Members skipped by NamedAsync leave a gap between the two segments; compact only the
            // inherited side and shrink to the exact logical size.
            if (inheritedCount != 0)
                Array.Copy(properties, capacity - inheritedCount, properties, declaredCount, inheritedCount);
            if (total != 0)
                Array.Resize(ref properties, total);
            else
                properties = [];
        }
        order.SortSymbols(properties.AsSpan(0, total));
        cancellation.ThrowIfCancellationRequested();
        type.Properties = properties;
        type.CallSignatures = calls;
        type.ConstructSignatures = constructors;
        type.IndexInfos = indexes;
    }

    // Positional containment test for one member against its owner's declarations. Written as a loop
    // because the LINQ form captured `value` and allocated a closure plus delegate for every member of
    // every member table.
    private static bool DeclaredIn(Symbol owner, SyntaxNode value)
    {
        var declarations = owner.Declarations;
        for (int i = 0; i < declarations.Length; i++)
        {
            var declaration = declarations[i];
            if (value.Pos >= declaration.Pos && value.End <= declaration.End)
                return true;
        }
        return false;
    }

    private async ValueTask<IReadOnlyList<Signature>> InstantiateSignaturesAsync(
        IReadOnlyList<Signature> source,
        TypeMapper mapper,
        CancellationToken cancellation)
    {
        // An empty table is the common case (most object types declare no call or construct
        // signatures) and used to allocate an array plus the read-only wrapper around it.
        if (source.Count == 0)
            return [];
        var result = new Signature[source.Count];
        for (int i = 0; i < result.Length; i++)
            result[i] = await instantiation.SignatureAsync(
                source[i],
                mapper,
                mapper == instantiation.PermissiveMapper,
                cancellation).ConfigureAwait(false);
        return result;
    }

    private async ValueTask<IReadOnlyList<IndexInfo>> InstantiateIndexesAsync(
        IReadOnlyList<IndexInfo> source,
        TypeMapper mapper,
        CancellationToken cancellation)
    {
        if (source.Count == 0)
            return [];
        var result = new IndexInfo[source.Count];
        for (int i = 0; i < result.Length; i++)
            result[i] = await instantiation.IndexInfoAsync(source[i], mapper, cancellation).ConfigureAwait(false);
        return result;
    }

    internal ValueTask<bool> NamedAsync(Utf8String name, Symbol symbol, CancellationToken cancellation)
    {
        if (name.Span.StartsWith(Symbol.InternalPrefix, StringComparison.Ordinal)
            && name.Length >= 2 && name[1] is not ((byte)'@' or (byte)'#'))
            return ValueTask.FromResult(false);
        if ((symbol.Flags & S.Value) != 0)
            return ValueTask.FromResult(true);
        if ((symbol.Flags & S.Alias) == 0)
            return ValueTask.FromResult(false);
        return NamedAliasAsync(symbol, cancellation);
    }

    private async ValueTask<bool> NamedAliasAsync(Symbol symbol, CancellationToken cancellation)
        => (await aliases.FlagsAsync(symbol, excludeTypeOnly: true, cancellation: cancellation).ConfigureAwait(false) & S.Value) != 0;

    private static void Inherit(SymbolTable members, IReadOnlyList<Symbol> source)
    {
        for (int i = 0; i < source.Count; i++)
        {
            var symbol = source[i];
            if (!(symbol.ValueDeclaration is { } declaration
                && SemanticSyntax.IsStatic(declaration)
                && (declaration as INamedNode)?.Name is PrivateIdentifierNode)
                && (!members.TryGetValue(symbol.Name, out var current) || (current.Flags & S.Value) == 0))
                members[symbol.Name] = symbol;
        }
    }

    private static IReadOnlyList<T> Concatenate<T>(IReadOnlyList<T> left, IReadOnlyList<T> right)
    {
        if (right.Count == 0)
            return left;
        if (left.Count == 0)
            return right;
        // An exact-size array rather than Array.AsReadOnly around it: the wrapper was one extra
        // allocation per merged base signature list.
        T[] combined = [.. left, .. right];
        return combined;
    }
}

