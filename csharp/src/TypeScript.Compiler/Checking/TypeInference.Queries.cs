using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal sealed partial class TypeInference
{
    private static bool IsConstTypeParameter(TypeParameter parameter)
    {
        if (parameter.Symbol is not { } symbol)
            return false;
        var declarations = symbol.Declarations;
        for (int i = 0; i < declarations.Length; i++)
            if (SemanticSyntax.HasModifier(declarations[i], SyntaxKind.ConstKeyword))
                return true;
        return false;
    }

    internal async ValueTask<bool> ConstVariableAsync(Type type, CancellationToken cancellation = default)
    {
        context.RequireOwned(type);
        cancellation.ThrowIfCancellationRequested();
        if (type is TypeParameter direct)
            return IsConstTypeParameter(direct);
        if (type is not (UnionOrIntersectionType or IndexedAccessType or ConditionalType or SubstitutionType or MappedType)
            && !(type is TypeReference { Target: TupleType } tupleReference && TypeConstraints.IsGenericTuple(tupleReference)))
            return false;
        (Type Type, int Depth)[] pending = System.Buffers.ArrayPool<(Type, int)>.Shared.Rent(16);
        try
        {
            int count = 0;
            pending[count++] = (type, 0);
            while (count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var (current, depth) = pending[--count];
                if (depth >= 5)
                    continue;
                switch (current)
                {
                    case TypeParameter parameter:
                        if (IsConstTypeParameter(parameter))
                            return true;
                        break;
                    case UnionOrIntersectionType composite:
                        var parts = composite.Types;
                        Ensure(ref pending, count + parts.Count);
                        for (int i = parts.Count - 1; i >= 0; i--)
                            pending[count++] = (parts[i], depth);
                        break;
                    case IndexedAccessType access:
                        Ensure(ref pending, count + 1);
                        pending[count++] = (access.ObjectType, depth + 1);
                        break;
                    case ConditionalType conditional:
                        var constraint = await constraints.ConditionalConstraintAsync(conditional, cancellation).ConfigureAwait(false);
                        Ensure(ref pending, count + 1);
                        pending[count++] = (constraint, depth + 1);
                        break;
                    case SubstitutionType substitution:
                        Ensure(ref pending, count + 1);
                        pending[count++] = (substitution.BaseType, depth);
                        break;
                    case MappedType mapping:
                        if (await mapped.HomomorphicVariableAsync(mapping, cancellation).ConfigureAwait(false) is { } variable)
                        {
                            Ensure(ref pending, count + 1);
                            pending[count++] = (variable, depth);
                        }
                        break;
                    case TypeReference { Target: TupleType tuple } reference when TypeConstraints.IsGenericTuple(reference):
                        var arguments = await host.TypeArgumentsAsync(reference, cancellation).ConfigureAwait(false);
                        Ensure(ref pending, count + tuple.ElementInfos.Count);
                        for (int i = tuple.ElementInfos.Count - 1; i >= 0; i--)
                            if ((tuple.ElementInfos[i].Flags & ElementFlags.Variadic) != 0)
                                pending[count++] = (arguments[i], depth);
                        break;
                }
            }
            return false;
        }
        finally
        {
            System.Buffers.ArrayPool<(Type, int)>.Shared.Return(pending, clearArray: true);
        }

        static void Ensure(ref (Type, int)[] buffer, int required)
        {
            if (required <= buffer.Length)
                return;
            var grown = System.Buffers.ArrayPool<(Type, int)>.Shared.Rent(Math.Max(required, buffer.Length * 2));
            Array.Copy(buffer, grown, buffer.Length);
            var old = buffer;
            buffer = grown;
            System.Buffers.ArrayPool<(Type, int)>.Shared.Return(old, clearArray: true);
        }
    }

    internal async ValueTask<bool> DefinitelyUnrelatedAsync(Type source, Type target, CancellationToken cancellation = default)
    {
        context.RequireOwned(source);
        context.RequireOwned(target);
        if (source is TypeReference { Target: TupleType left } && target is TypeReference { Target: TupleType right })
            return (right.CombinedFlags & ElementFlags.Variadic) == 0 && right.MinLength > left.MinLength
                || (right.CombinedFlags & ElementFlags.Variable) == 0
                    && ((left.CombinedFlags & ElementFlags.Variable) != 0 || right.FixedLength < left.FixedLength);
        return await UnmatchedAsync(source, target, true, cancellation).ConfigureAwait(false)
            && await UnmatchedAsync(target, source, false, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<bool> UnmatchedAsync(Type source, Type target, bool discriminants, CancellationToken cancellation)
    {
        foreach (var property in await host.LayoutPropertiesAsync(target, cancellation).ConfigureAwait(false))
        {
            if (property.ValueDeclaration is INamedNode { Name: PrivateIdentifierNode }
                && SemanticSyntax.HasModifier(property.ValueDeclaration, SyntaxKind.StaticKeyword))
                continue;
            if ((property.Flags & SymbolFlags.Optional) != 0 || (property.CheckFlags & CheckFlags.Partial) != 0)
                continue;
            var sourceProperty = await host.PropertyAsync(source, property.Name, cancellation).ConfigureAwait(false);
            if (sourceProperty is null)
                return true;
            if (discriminants)
            {
                var targetProperty = await host.PropertyAsync(target, property.Name, cancellation).ConfigureAwait(false) ?? property;
                var targetType = await host.SymbolTypeAsync(targetProperty, cancellation).ConfigureAwait(false);
                if ((targetType.Flags & TypeFlags.Unit) != 0)
                {
                    var sourceType = await host.SymbolTypeAsync(sourceProperty, cancellation).ConfigureAwait(false);
                    if ((sourceType.Flags & TypeFlags.Any) == 0
                        && await algebra.RegularTypeAsync(
                            sourceType,
                            cancellation).ConfigureAwait(false) != await algebra.RegularTypeAsync(
                                targetType,
                                cancellation).ConfigureAwait(false))
                        return true;
                }
            }
        }
        return false;
    }
}
