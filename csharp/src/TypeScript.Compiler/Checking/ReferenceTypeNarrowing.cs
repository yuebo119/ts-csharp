using TypeScript.Compiler.Ast;

namespace TypeScript.Compiler.Checking;

internal interface IReferenceTypeNarrowingHost
{
    ValueTask<Type> ExpressionAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask<Type?> ContextualReferenceAsync(SyntaxNode node, bool skipBindingPatterns, CancellationToken cancellation);
}

internal sealed class ReferenceTypeNarrowing(
    TypeContext context,
    TypeAlgebra algebra,
    TypeConstraints constraints,
    TypePredicates predicates,
    MappedTypes mapped,
    IReferenceTypeNarrowingHost host)
{
    internal async ValueTask<Type> GetAsync(Type type, SyntaxNode node, CheckMode mode, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if (type is SubstitutionType substitution && (substitution.Constraint.Flags & TypeFlags.Unknown) != 0)
            type = substitution.BaseType;
        if ((mode & CheckMode.Inferential) == 0 && await GenericConstraintAsync(type, true, cancellation).ConfigureAwait(false)
            && (await ConstraintPositionAsync(type, node, cancellation).ConfigureAwait(false)
                || await ConcreteContextAsync(node, mode, cancellation).ConfigureAwait(false)))
            return await algebra.MapAsync(
                type,
                constraints,
                static async (c, part, token) => await c.BaseConstraintOrTypeAsync(part, token).ConfigureAwait(false),
                cancellation: cancellation).ConfigureAwait(false) ?? throw new InvalidOperationException("Constraint mapping removed a type");
        return type;
    }

    private async ValueTask<bool> ConstraintPositionAsync(Type type, SyntaxNode node, CancellationToken cancellation)
    {
        var parent = node.Parent;
        return parent is PropertyAccessExpressionNode or QualifiedNameNode
            || parent is CallExpressionNode call && call.Expression == node
            || parent is NewExpressionNode construct && construct.Expression == node
            || parent is ElementAccessExpressionNode index && index.Expression == node
                && !(await GenericConstraintAsync(type, false, cancellation).ConfigureAwait(false)
                    && ((await mapped.GenericFlagsAsync(
                        await host.ExpressionAsync(index.ArgumentExpression!, cancellation).ConfigureAwait(false),
                        cancellation).ConfigureAwait(false)) & ObjectFlags.IsGenericIndexType) != 0);
    }

    private async ValueTask<bool> ConcreteContextAsync(SyntaxNode node, CheckMode mode, CancellationToken cancellation)
    {
        if (node is not (IdentifierNode or PropertyAccessExpressionNode or ElementAccessExpressionNode)
            || node.Parent is JsxOpeningElementNode opening && opening.TagName == node
            || node.Parent is JsxSelfClosingElementNode selfClosing && selfClosing.TagName == node)
            return false;
        return await host.ContextualReferenceAsync(
            node,
            (mode & CheckMode.RestBindingElement) != 0,
            cancellation).ConfigureAwait(false) is { } type
            && await mapped.GenericFlagsAsync(type, cancellation).ConfigureAwait(false) == 0;
    }

    private async ValueTask<bool> GenericConstraintAsync(Type type, bool unionConstraint, CancellationToken cancellation)
    {
        if (type is UnionOrIntersectionType composite)
        {
            var parts = composite.Types;
            for (int i = 0; i < parts.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (await GenericConstraintAsync(parts[i], unionConstraint, cancellation).ConfigureAwait(false))
                    return true;
            }
            return false;
        }
        if ((type.Flags & TypeFlags.Instantiable) == 0)
            return false;
        var constraint = await constraints.BaseConstraintOrTypeAsync(type, cancellation).ConfigureAwait(false);
        return unionConstraint ? (constraint.Flags & (TypeFlags.Nullable | TypeFlags.Union)) != 0
            : !predicates.Maybe(constraint, TypeFlags.Nullable, cancellation);
    }
}
