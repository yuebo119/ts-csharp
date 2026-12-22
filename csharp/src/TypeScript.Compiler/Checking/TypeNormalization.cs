using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal interface ITypeNormalizationHost
{
    ValueTask<Type> SimplifyAsync(Type type, bool writing, CancellationToken cancellation);

    ValueTask<IReadOnlyDictionary<Utf8String, Symbol>> MembersAsync(Symbol symbol, CancellationToken cancellation);
}

internal sealed class TypeNormalization(TypeContext context, TypeAlgebra algebra, TypeReferences references, TupleTypes tuples,
    TypeInstantiation instantiation, BaseTypes bases, TypeViews views, ITypeNormalizationHost host)
{
    internal static bool NeedsNormalization(Type type) =>
        type is LiteralType literal && literal.FreshType == type
        || TypeConstraints.IsGenericTuple(type)
        || type is TypeReference reference && (reference.ObjectFlags & ObjectFlags.Reference) != 0
        || type is UnionOrIntersectionType
        || type is SubstitutionType
        || (type.Flags & TypeFlags.Simplifiable) != 0;

    internal static bool TryNormalizeCached(Type type, bool writing, out Type normalized)
    {
        if (!NeedsNormalization(type))
        {
            normalized = type;
            return true;
        }
        if (type is LiteralType literal && literal.FreshType == type && literal.RegularType is { } regular
            && !NeedsNormalization(regular))
        {
            normalized = regular;
            return true;
        }
        if (GetCached(type, writing) is { } conditionalCached)
        {
            normalized = conditionalCached;
            return true;
        }
        if (type is UnionType union && (union.ObjectFlags & ObjectFlags.ContainsIntersections) == 0)
        {
            normalized = union;
            return true;
        }
        normalized = type;
        return false;
    }

    internal ValueTask<Type> RelationTargetAsync(Type source, Type target, CancellationToken cancellation)
    {
        if ((source.Flags & TypeFlags.DefinitelyNonNullable) == 0 || target is not UnionType)
            return ValueTask.FromResult(target);
        return RelationTargetSlowAsync(source, target, cancellation);
    }

    private async ValueTask<Type> RelationTargetSlowAsync(Type source, Type target, CancellationToken cancellation)
    {
        var union = (UnionType)target;
        var parts = union.Types;
        Type? candidate = parts.Count == 2 && (parts[0].Flags & TypeFlags.Nullable) != 0 ? parts[1]
            : parts.Count == 3 && (parts[0].Flags & TypeFlags.Nullable) != 0 && (parts[1].Flags & TypeFlags.Nullable) != 0
                ? parts[2] : null;
        if (candidate is not null && (candidate.Flags & TypeFlags.Nullable) == 0)
            return await GetAsync(candidate, true, cancellation).ConfigureAwait(false);
        return target;
    }

    private static Type? GetCached(Type type, bool writing) => type switch
    {
        TypeReference reference => writing ? reference.NormalizedWrite : reference.NormalizedRead,
        ConditionalType conditional => writing ? conditional.NormalizedWrite : conditional.NormalizedRead,
        _ => null
    };

    private static void SetCached(Type type, bool writing, Type value)
    {
        if (type is TypeReference reference)
        {
            if (writing) reference.NormalizedWrite = value;
            else reference.NormalizedRead = value;
        }
        else if (type is ConditionalType conditional)
        {
            if (writing) conditional.NormalizedWrite = value;
            else conditional.NormalizedRead = value;
        }
    }

    internal ValueTask<Type> GetAsync(Type type, bool writing = false, CancellationToken cancellation = default)
    {
        if (GetCached(type, writing) is { } cached)
            return ValueTask.FromResult(cached);
        if (Diagnostics.CompilationCapture.StackGuard() != ConfigureAwaitOptions.None)
            return GetYieldedAsync(type, writing, cancellation);
        return GetCoreAsync(type, writing, cancellation);
    }

    private async ValueTask<Type> GetYieldedAsync(Type type, bool writing, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await GetCoreAsync(type, writing, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> GetCoreAsync(Type type, bool writing, CancellationToken cancellation)
    {
        context.RequireOwned(type);
        var cacheReference = type is TypeReference or ConditionalType ? type : null;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            Type next;
            if (type is LiteralType literal && literal.FreshType == type)
                next = literal.RegularType;
            else if (TypeConstraints.IsGenericTuple(type))
                next = await TupleAsync((TypeReference)type, writing, cancellation).ConfigureAwait(false);
            else if (type is TypeReference reference && (type.ObjectFlags & ObjectFlags.Reference) != 0)
            {
                if (reference.Node is null)
                    next = await SingleBaseAsync(reference, cancellation).ConfigureAwait(false) ?? type;
                else
                {
                    var arguments = await references.TypeArgumentsAsync(reference, cancellation).ConfigureAwait(false);
                    next = context.CreateTypeReference(
                        (InterfaceType)reference.ReferencedType,
                        arguments is Type[] array ? array : arguments.ToArray());
                }
            }
            else if (type is UnionOrIntersectionType composite)
            {
                next = await views.ReducedAsync(type, cancellation).ConfigureAwait(false);
                if (next == type
                    && composite is IntersectionType
                    && await NormalizeIntersectionAsync(composite, cancellation).ConfigureAwait(false))
                {
                    var parts = new Type[composite.Types.Count];
                    bool changed = false;
                    for (int i = 0; i < parts.Length; i++)
                    {
                        parts[i] = await GetAsync(composite.Types[i], writing, cancellation).ConfigureAwait(false);
                        changed |= parts[i] != composite.Types[i];
                    }
                    if (changed)
                        next = await algebra.IntersectionAsync(parts, cancellation: cancellation).ConfigureAwait(false);
                }
            }
            else if (type is SubstitutionType substitution)
                next = writing
                    ? substitution.BaseType
                    : await algebra.IntersectionAsync(
                        [substitution.Constraint, substitution.BaseType],
                        cancellation: cancellation).ConfigureAwait(false);
            else if ((type.Flags & TypeFlags.Simplifiable) != 0)
                next = await host.SimplifyAsync(type, writing, cancellation).ConfigureAwait(false);
            else
            {
                if (cacheReference is not null)
                    SetCached(cacheReference, writing, type);
                return type;
            }
            if (next == type)
            {
                if (cacheReference is not null
                    && (cacheReference is not ConditionalType conditional
                        || conditional.ResolvedTrueType is not null && conditional.ResolvedFalseType is not null))
                    SetCached(cacheReference, writing, next);
                return next;
            }
            if (cacheReference is not null && cacheReference is ConditionalType)
                SetCached(cacheReference, writing, next);
            type = next;
        }
    }

    private async ValueTask<bool> NormalizeIntersectionAsync(UnionOrIntersectionType type, CancellationToken cancellation)
    {
        bool instantiable = false, nullable = false;
        var parts = type.TypesSpan;
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            instantiable |= (part.Flags & TypeFlags.Instantiable) != 0;
            nullable = nullable
                || (part.Flags & TypeFlags.Nullable) != 0
                || await views.EmptyAnonymousAsync(part, cancellation).ConfigureAwait(false);
            if (instantiable && nullable)
                return true;
        }
        return false;
    }

    private async ValueTask<Type> TupleAsync(TypeReference type, bool writing, CancellationToken cancellation)
    {
        var target = (TupleType)type.ReferencedType;
        var allArguments = await references.TypeArgumentsAsync(
            type,
            cancellation).ConfigureAwait(false);
        int count = target.ElementInfos.Count;
        var elements = new Type[count];
        for (int i = 0; i < count; i++)
            elements[i] = allArguments[i];
        bool changed = false;
        for (int i = 0; i < elements.Length; i++)
            if ((elements[i].Flags & TypeFlags.Simplifiable) != 0)
            {
                var next = await host.SimplifyAsync(elements[i], writing, cancellation).ConfigureAwait(false);
                changed |= next != elements[i];
                elements[i] = next;
            }
        return changed ? await tuples.NormalizeReferenceAsync(target, elements, cancellation: cancellation).ConfigureAwait(false) : type;
    }

    internal async ValueTask<Type?> SingleBaseAsync(TypeReference type, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if ((type.ObjectFlags & ObjectFlags.Reference) == 0 || (type.ReferencedType.ObjectFlags & ObjectFlags.ClassOrInterface) == 0)
            return null;
        if ((type.ObjectFlags & ObjectFlags.IdenticalBaseTypeCalculated) != 0)
            return type.IdenticalBaseType;
        type.ObjectFlags |= ObjectFlags.IdenticalBaseTypeCalculated;
        try
        {
            var target = (InterfaceType)type.ReferencedType;
            if ((target.ObjectFlags & ObjectFlags.Class) != 0)
            {
                var declaration = target.Symbol!.Declarations.FirstOfType<ClassDeclarationNode>();
                var node = declaration?.HeritageClauses?.OfType<HeritageClauseNode>().FirstOrDefault(c => c.Token == SyntaxKind.ExtendsKeyword)?.Types?.FirstOrDefault();
                if (node is ExpressionWithTypeArgumentsNode expression
                    && expression.Expression is not (IdentifierNode or PropertyAccessExpressionNode))
                    return null;
            }
            var baseTypes = await bases.GetAsync(target, cancellation).ConfigureAwait(false);
            if (baseTypes.Count != 1 || (await host.MembersAsync(type.Symbol!, cancellation).ConfigureAwait(false)).Count != 0)
                return null;
            int count = target.AllTypeParameters.Count - (target.ThisType is null ? 0 : 1);
            Type result = baseTypes[0];
            if (count != 0)
            {
                var allArguments = await references.TypeArgumentsAsync(type, cancellation).ConfigureAwait(false);
                // Own parameters (skipping the outer ones) and the matching argument prefix, copied by
                // index because the Take/ToArray chains allocated two enumerators and an array per
                // single-base normalization.
                var parameters = new Type[count];
                var arguments = new Type[count];
                for (int i = 0; i < count; i++)
                {
                    parameters[i] = target.AllTypeParameters[i];
                    arguments[i] = allArguments[i];
                }
                result = await instantiation.InstantiateAsync(
                    result,
                    TypeMapper.Create(parameters, arguments),
                    cancellation: cancellation).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Base normalization returned no type");
            }
            var fullArguments = await references.TypeArgumentsAsync(type, cancellation).ConfigureAwait(false);
            if (fullArguments.Count > count)
                result = await bases.WithThisAsync(result, fullArguments[^1], cancellation: cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            type.IdenticalBaseType = result;
            return result;
        }
        catch
        {
            type.ObjectFlags &= ~ObjectFlags.IdenticalBaseTypeCalculated;
            type.IdenticalBaseType = null;
            throw;
        }
    }
}
