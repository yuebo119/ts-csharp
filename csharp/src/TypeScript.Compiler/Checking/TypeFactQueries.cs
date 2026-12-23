using TypeScript.Compiler.Text;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace TypeScript.Compiler.Checking;

internal interface ITypeFactHost
{
    Type GlobalFunction { get; }

    ValueTask<bool> SubtypeAsync(Type source, Type target, CancellationToken cancellation);

    ValueTask<Type> NonNullableInstantiationAsync(Type type, CancellationToken cancellation);
}

internal sealed class TypeFactQueries
{
    private readonly TypeContext context;
    private readonly TypeAlgebra algebra;
    private readonly TypeConstraints constraints;
    private readonly TypeViews views;
    private readonly StructuredMembers members;
    private readonly ITypeFactHost host;
    private readonly ReusableStack<Type> maybeKindStack = new();

    internal TypeFactQueries(TypeContext context, TypeAlgebra algebra, TypeConstraints constraints, TypeViews views,
        StructuredMembers members, ITypeFactHost host)
    {
        this.context = context;
        this.algebra = algebra;
        this.constraints = constraints;
        this.views = views;
        this.members = members;
        this.host = host;
    }

    internal async ValueTask<TypeFacts> GetAsync(Type type, TypeFacts mask, CancellationToken cancellation = default)
        => await WorkerAsync(type, mask, cancellation).ConfigureAwait(false) & mask;

    private async ValueTask<TypeFacts> WorkerAsync(Type type, TypeFacts mask, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(
            RuntimeHelpers.TryEnsureSufficientExecutionStack() ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if ((type.Flags & (TypeFlags.Intersection | TypeFlags.Instantiable)) != 0)
            type = await constraints.BaseConstraintAsync(type, cancellation).ConfigureAwait(false) ?? context.UnknownType;
        var flags = type.Flags;
        bool strict = context.StrictNullChecks;
        if ((flags & (TypeFlags.String | TypeFlags.StringMapping)) != 0)
            return strict ? TypeFacts.StringStrictFacts : TypeFacts.StringFacts;
        if ((flags & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral)) != 0)
        {
            bool empty = type is LiteralType { Value: Utf8String text } && text.Length == 0;
            return strict
                ? empty ? TypeFacts.EmptyStringStrictFacts : TypeFacts.NonEmptyStringStrictFacts
                : empty ? TypeFacts.EmptyStringFacts : TypeFacts.NonEmptyStringFacts;
        }
        if ((flags & (TypeFlags.Number | TypeFlags.Enum)) != 0)
            return strict ? TypeFacts.NumberStrictFacts : TypeFacts.NumberFacts;
        if ((flags & TypeFlags.NumberLiteral) != 0)
        {
            bool zero = (double)((LiteralType)type).Value! == 0;
            return strict
                ? zero ? TypeFacts.ZeroNumberStrictFacts : TypeFacts.NonZeroNumberStrictFacts
                : zero ? TypeFacts.ZeroNumberFacts : TypeFacts.NonZeroNumberFacts;
        }
        if ((flags & TypeFlags.BigInt) != 0)
            return strict ? TypeFacts.BigIntStrictFacts : TypeFacts.BigIntFacts;
        if ((flags & TypeFlags.BigIntLiteral) != 0)
        {
            bool zero = ((BigInteger)((LiteralType)type).Value!).IsZero;
            return strict
                ? zero ? TypeFacts.ZeroBigIntStrictFacts : TypeFacts.NonZeroBigIntStrictFacts
                : zero ? TypeFacts.ZeroBigIntFacts : TypeFacts.NonZeroBigIntFacts;
        }
        if ((flags & TypeFlags.Boolean) != 0)
            return strict ? TypeFacts.BooleanStrictFacts : TypeFacts.BooleanFacts;
        if ((flags & TypeFlags.BooleanLike) != 0)
        {
            bool isFalse = type == context.FalseType || type == context.RegularFalseType;
            return strict
                ? isFalse ? TypeFacts.FalseStrictFacts : TypeFacts.TrueStrictFacts
                : isFalse ? TypeFacts.FalseFacts : TypeFacts.TrueFacts;
        }
        if ((flags & TypeFlags.Object) != 0)
        {
            var possible = strict
                ? TypeFacts.EmptyObjectStrictFacts | TypeFacts.FunctionStrictFacts | TypeFacts.ObjectStrictFacts
                : TypeFacts.EmptyObjectFacts | TypeFacts.FunctionFacts | TypeFacts.ObjectFacts;
            if ((mask & possible) == 0)
                return 0;
            if ((type.ObjectFlags & ObjectFlags.Anonymous) != 0 && await views.EmptyObjectAsync(type, cancellation).ConfigureAwait(false))
                return strict ? TypeFacts.EmptyObjectStrictFacts : TypeFacts.EmptyObjectFacts;
            if (await FunctionAsync((ObjectType)type, cancellation).ConfigureAwait(false))
                return strict ? TypeFacts.FunctionStrictFacts : TypeFacts.FunctionFacts;
            return strict ? TypeFacts.ObjectStrictFacts : TypeFacts.ObjectFacts;
        }
        if ((flags & TypeFlags.Void) != 0)
            return TypeFacts.VoidFacts;
        if ((flags & TypeFlags.Undefined) != 0)
            return TypeFacts.UndefinedFacts;
        if ((flags & TypeFlags.Null) != 0)
            return TypeFacts.NullFacts;
        if ((flags & TypeFlags.ESSymbolLike) != 0)
            return strict ? TypeFacts.SymbolStrictFacts : TypeFacts.SymbolFacts;
        if ((flags & TypeFlags.NonPrimitive) != 0)
            return strict ? TypeFacts.ObjectStrictFacts : TypeFacts.ObjectFacts;
        if ((flags & TypeFlags.Never) != 0)
            return 0;
        if (type is UnionType union)
        {
            TypeFacts result = 0;
            var parts = union.TypesSpan;
            for (int i = 0; i < parts.Length; i++)
                result |= await WorkerAsync(parts[i], mask, cancellation).ConfigureAwait(false);
            return result;
        }
        if (type is IntersectionType intersection)
        {
            bool ignore = MaybeKind(intersection, TypeFlags.Primitive);
            TypeFacts either = 0, both = TypeFacts.All;
            var parts = intersection.TypesSpan;
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (!ignore || (part.Flags & TypeFlags.Object) == 0)
                {
                    var facts = await WorkerAsync(part, mask, cancellation).ConfigureAwait(false);
                    either |= facts;
                    both &= facts;
                }
            }
            return either & TypeFacts.OrFactsMask | both & TypeFacts.AndFactsMask;
        }
        return TypeFacts.UnknownFacts;
    }

    private async ValueTask<bool> FunctionAsync(ObjectType type, CancellationToken cancellation)
    {
        if ((type.ObjectFlags & ObjectFlags.EvolvingArray) != 0)
            return false;
        var resolved = await members.ResolveAsync(type, cancellation).ConfigureAwait(false);
        return resolved.CallSignatures.Count != 0 || resolved.ConstructSignatures.Count != 0
            || members.HasMember(resolved, Utf8Literals.Bind)
                && await host.SubtypeAsync(type, host.GlobalFunction, cancellation).ConfigureAwait(false);
    }

    private bool MaybeKind(Type type, TypeFlags kind)
    {
        using var pendingLease = maybeKindStack.Rent(out var pending);
        pending.Push(type);
        while (pending.TryPop(out var current))
        {
            if ((current.Flags & kind) != 0)
                return true;
            if (current is UnionOrIntersectionType composite)
            {
                var parts = composite.TypesSpan;
                for (int i = 0; i < parts.Length; i++)
                    pending.Push(parts[i]);
            }
        }
        return false;
    }

    internal async ValueTask<Type> FilterAsync(Type type, TypeFacts include, CancellationToken cancellation = default)
    {
        if (type is not UnionType union)
            return (type.Flags & TypeFlags.Never) != 0
                || await GetAsync(type, include, cancellation).ConfigureAwait(false) != 0 ? type : context.NeverType;
        var parts = union.TypesSpan;
        var keep = new bool[parts.Length];
        int kept = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            keep[i] = await GetAsync(parts[i], include, cancellation).ConfigureAwait(false) != 0;
            if (keep[i]) kept++;
        }
        if (kept == parts.Length)
            return type;
        Type? origin = null;
        if (union.Origin is UnionType oldOrigin)
        {
            var oldTypes = oldOrigin.TypesSpan;
            var originList = new List<Type>(oldTypes.Length);
            for (int i = 0; i < oldTypes.Length; i++)
            {
                var part = oldTypes[i];
                bool keepPart;
                if (part is UnionType)
                    keepPart = true;
                else
                {
                    int found = -1;
                    for (int j = 0; j < parts.Length; j++)
                        if (ReferenceEquals(parts[j], part))
                        {
                            found = j;
                            break;
                        }
                    keepPart = found >= 0 ? keep[found]
                        : await GetAsync(part, include, cancellation).ConfigureAwait(false) != 0;
                }
                if (keepPart)
                    originList.Add(part);
            }
            if (oldOrigin.Types.Count - originList.Count == parts.Length - kept)
            {
                if (originList.Count == 1)
                    return originList[0];
                origin = context.NewUnionTypeOwned(originList);
            }
        }
        var filtered = new Type[kept];
        int index = 0;
        for (int i = 0; i < parts.Length; i++)
            if (keep[i])
                filtered[index++] = parts[i];
        return context.GetUnionFromSortedTypes(
            filtered,
            union.ObjectFlags & (ObjectFlags.PrimitiveUnion | ObjectFlags.ContainsIntersections),
            origin: origin);
    }

    internal ValueTask<Type> NonNullableAsync(Type type, CancellationToken cancellation = default)
        => context.StrictNullChecks ? AdjustAsync(type, TypeFacts.NEUndefinedOrNull, cancellation) : ValueTask.FromResult(type);

    internal async ValueTask<Type> AdjustAsync(Type type, TypeFacts facts, CancellationToken cancellation = default)
    {
        var result = await FilterAsync(
            context.StrictNullChecks && (type.Flags & TypeFlags.Unknown) != 0 ? context.UnknownUnionType : type,
            facts,
            cancellation).ConfigureAwait(false);
        if (result == context.UnknownUnionType)
            result = context.UnknownType;
        if (!context.StrictNullChecks)
            return result;
        if (facts == TypeFacts.NEUndefined)
            return await RemoveNullableAsync(
                result,
                TypeFacts.EQUndefined,
                TypeFacts.EQNull,
                TypeFacts.IsNull,
                context.NullType,
                cancellation).ConfigureAwait(false);
        if (facts == TypeFacts.NENull)
            return await RemoveNullableAsync(
                result,
                TypeFacts.EQNull,
                TypeFacts.EQUndefined,
                TypeFacts.IsUndefined,
                context.UndefinedType,
                cancellation).ConfigureAwait(false);
        if (facts is TypeFacts.NEUndefinedOrNull or TypeFacts.Truthy)
            return await algebra.MapAsync(result, this,
                static async (self, part, token) => (await self.GetAsync(part, TypeFacts.EQUndefinedOrNull, token).ConfigureAwait(false)) != 0
                    ? await self.host.NonNullableInstantiationAsync(part, token).ConfigureAwait(false) : part,
                cancellation: cancellation).ConfigureAwait(false) ?? context.NeverType;
        return result;
    }

    private async ValueTask<Type> RemoveNullableAsync(
        Type type,
        TypeFacts target,
        TypeFacts other,
        TypeFacts otherIncludes,
        Type otherType,
        CancellationToken cancellation)
    {
        var facts = await GetAsync(
            type,
            TypeFacts.EQUndefined | TypeFacts.EQNull | TypeFacts.IsUndefined | TypeFacts.IsNull,
            cancellation).ConfigureAwait(false);
        if ((facts & target) == 0)
            return type;
        var nullable = await algebra.UnionAsync(context.EmptyObjectType, otherType, cancellation: cancellation).ConfigureAwait(false);
        return await algebra.MapAsync(type, (Self: this, Facts: facts, Target: target, Other: other, OtherIncludes: otherIncludes, Nullable: nullable),
            static async (state, part, token) =>
        {
            if ((await state.Self.GetAsync(part, state.Target, token).ConfigureAwait(false)) == 0)
                return part;
            var right = (state.Facts & state.OtherIncludes) == 0
                && (await state.Self.GetAsync(part, state.Other, token).ConfigureAwait(false)) != 0
                ? state.Nullable
                : state.Self.context.EmptyObjectType;
            return await state.Self.algebra.IntersectionAsync(part, right, cancellation: token).ConfigureAwait(false);
        }, cancellation: cancellation).ConfigureAwait(false) ?? context.NeverType;
    }
}
