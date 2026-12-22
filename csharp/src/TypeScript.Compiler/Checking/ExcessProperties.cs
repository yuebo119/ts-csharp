using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Diagnostics;

namespace TypeScript.Compiler.Checking;

internal interface IExcessPropertyHost
{
    bool NoImplicitAny { get; }
    Type GlobalObject { get; }

    ValueTask<IndexInfo?> ApplicableIndexAsync(Type type, Utf8String name, CancellationToken cancellation);

    ValueTask<IReadOnlyList<IndexInfo>> IndexesAsync(Type type, CancellationToken cancellation);
}

internal sealed class ExcessProperties(TypeContext context, TypeAlgebra algebra, TypeViews views, TypeProperties properties,
    SymbolTypes values, TypePredicates predicates, TypeDiscrimination discrimination, IExcessPropertyHost host)
{
    internal async ValueTask<bool> HasAsync(RelationOperation operation, Type source, Type target, CancellationToken cancellation = default)
    {
        Diagnostics.CompilationCapture.ProbeMark excessMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            return await HasCoreAsync(operation, source, target, cancellation).ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.RelationExcess, excessMark);
        }
    }

    private async ValueTask<bool> HasCoreAsync(RelationOperation operation, Type source, Type target, CancellationToken cancellation)
    {
        if (!Target(target) || !host.NoImplicitAny && (target.ObjectFlags & ObjectFlags.JSLiteral) != 0)
            return false;
        bool jsx = (source.ObjectFlags & ObjectFlags.JsxAttributes) != 0;
        if (operation.Kind is RelationKind.Assignable or RelationKind.Comparable
            && (target == host.GlobalObject || target is UnionType objectUnion && objectUnion.Types.Contains(host.GlobalObject)
                || !jsx && await views.EmptyObjectAsync(target, cancellation).ConfigureAwait(false)))
            return false;
        var reduced = target;
        IReadOnlyList<Type>? checkTypes = null;
        Type? singleCheckType = null;
        if (target is UnionType union)
        {
            reduced = await discrimination.MatchAsync(
                source,
                union,
                operation,
                cancellation).ConfigureAwait(false) ?? FilterPrimitives(union);
            if (reduced is UnionType reducedUnion)
                checkTypes = reducedUnion.Types;
            else
                singleCheckType = reduced;
        }
        foreach (var property in await properties.GetAsync(source, cancellation).ConfigureAwait(false))
        {
            if (property.ValueDeclaration is null || source.Symbol?.ValueDeclaration is null
                || property.ValueDeclaration.Parent != source.Symbol.ValueDeclaration || jsx && property.Name.Span.Contains((byte)'-'))
                continue;
            if (!await KnownAsync(reduced, property.Name, jsx, cancellation).ConfigureAwait(false))
            {
                if (!jsx && operation.ReportErrors)
                    operation.Explain(
                        DiagnosticCode.ObjectLiteralMayOnlySpecifyKnownPropertiesAnd0DoesNotExistInType1,
                        target: await algebra.FilterAsync(
                        reduced,
                        part => ValueTask.FromResult(Target(part)), cancellation).ConfigureAwait(false), property: property);
                return true;
            }
            if (singleCheckType is not null)
            {
                if (await operation.CompareAsync(
                    await values.GetAsync(property, cancellation).ConfigureAwait(false),
                    await MemberTypeAsync(singleCheckType, property.Name, cancellation).ConfigureAwait(false),
                    cancellation: cancellation).ConfigureAwait(false) == Ternary.False)
                {
                    operation.Explain(DiagnosticCode.TypesOfProperty0AreIncompatible, property: property);
                    return true;
                }
            }
            else if (checkTypes is not null)
            {
                var types = new List<Type>();
                foreach (var part in checkTypes)
                {
                    var apparent = await views.ApparentAsync(part, cancellation).ConfigureAwait(false);
                    var member = apparent is UnionOrIntersectionType composite
                        ? await properties.CompositePropertyAsync(
                            composite,
                            property.Name,
                            cancellation: cancellation).ConfigureAwait(false)
                        : await properties.ObjectPropertyAsync(apparent, property.Name, cancellation).ConfigureAwait(false);
                    types.Add(member is not null ? await values.GetAsync(member, cancellation).ConfigureAwait(false)
                        : (await host.ApplicableIndexAsync(
                            apparent,
                            property.Name,
                            cancellation).ConfigureAwait(false))?.ValueType ?? context.UndefinedType);
                }
                if (await operation.CompareAsync(await values.GetAsync(property, cancellation).ConfigureAwait(false),
                    await algebra.UnionAsync(types, cancellation: cancellation).ConfigureAwait(false),
                    cancellation: cancellation).ConfigureAwait(false) == Ternary.False)
                {
                    operation.Explain(DiagnosticCode.TypesOfProperty0AreIncompatible, property: property);
                    return true;
                }
            }
        }
        return false;
    }

    private async ValueTask<Type> MemberTypeAsync(Type part, Utf8String name, CancellationToken cancellation)
    {
        var apparent = await views.ApparentAsync(part, cancellation).ConfigureAwait(false);
        var member = apparent is UnionOrIntersectionType composite
            ? await properties.CompositePropertyAsync(
                composite,
                name,
                cancellation: cancellation).ConfigureAwait(false)
            : await properties.ObjectPropertyAsync(apparent, name, cancellation).ConfigureAwait(false);
        return member is not null ? await values.GetAsync(member, cancellation).ConfigureAwait(false)
            : (await host.ApplicableIndexAsync(
                apparent,
                name,
                cancellation).ConfigureAwait(false))?.ValueType ?? context.UndefinedType;
    }

    private Type FilterPrimitives(UnionType target)
    {
        if (predicates.Maybe(target, TypeFlags.NonPrimitive))
        {
            var filtered = algebra.Filter(target, t => (t.Flags & TypeFlags.Primitive) == 0);
            if ((filtered.Flags & TypeFlags.Never) == 0)
                return filtered;
        }
        return target;
    }

    internal async ValueTask<(Symbol Property, Type Target)?> UnknownPropertyAsync(
        Type source,
        Type target,
        RelationKind kind,
        TypeRelations relations,
        CancellationToken cancellation = default)
    {
        var result = await UnknownPropertyCoreAsync(source, target, kind, relations, cancellation).ConfigureAwait(false);
        if (LiteralShapeProbe.Enabled)
            await ShapeShadowAsync(source, target, result, cancellation).ConfigureAwait(false);
        return result;
    }

    /// <summary>属性赋值节点的名字（取名字节点，不是整段赋值文本）。</summary>
    private static Utf8String PropertyName(SyntaxNode declaration) =>
        declaration is INamedNode { Name: { } nameNode } ? CheckerDiagnostic.DeclarationName(nameNode) : default;

    /// <summary>
    /// r81 W3 期 A 的影子比对：物化路径的结果与形状路径的结果逐次对照，只计数不改变诊断。
    /// 字面量节点从 `source.Symbol.ValueDeclaration` 取得，因此不需要改动关系回调的签名。
    /// </summary>
    private async ValueTask ShapeShadowAsync(Type source, Type target, (Symbol Property, Type Target)? materialized, CancellationToken cancellation)
    {
        if (source.Symbol?.ValueDeclaration is not ObjectLiteralExpressionNode literal || literal.Properties is not { Count: > 0 } properties)
            return;
        List<SyntaxNode>? declarations = null;
        for (int i = 0; i < properties.Count; i++)
            if (properties[i] is PropertyAssignmentNode { Name: IdentifierNode or StringLiteralNode or NumericLiteralNode } assignment)
                (declarations ??= []).Add(assignment);
        if (declarations is null)
            return;
        var (entry, degenerate) = await UnknownPropertyShapeAsync(declarations, target,
            jsx: (source.ObjectFlags & ObjectFlags.JsxAttributes) != 0, cancellation).ConfigureAwait(false);
        LiteralShapeProbe.ObserveShadow(
            materialized is { Property.ValueDeclaration: { } materializedDeclaration }
                ? PropertyName(materializedDeclaration) : default,
            entry is { } shaped ? PropertyName(shaped.Declaration) : default,
            degenerate);
    }

    /// <summary>
    /// r81 W3 期 A 的过量属性形状路径。与 <see cref="UnknownPropertyCoreAsync"/> 同序复用四道门与
    /// <see cref="KnownAsync"/>，源侧换成字面量的属性声明序列；联合目标返回退化信号，由调用方回退
    /// 到物化路径（那里走 discrimination.MatchAsync）。只读属性名，不计算类型。
    /// </summary>
    internal async ValueTask<((SyntaxNode Declaration, Type Target)? Entry, bool Degenerate)> UnknownPropertyShapeAsync(
        IReadOnlyList<SyntaxNode> declarations,
        Type target,
        bool jsx,
        CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        while (target is SubstitutionType { Constraint.Flags: TypeFlags.Unknown } substitution)
            target = substitution.BaseType;
        if (target is UnionType)
            return (null, true);
        if (!Target(target) || !host.NoImplicitAny && (target.ObjectFlags & ObjectFlags.JSLiteral) != 0)
            return (null, false);
        if (target == host.GlobalObject || !jsx && await views.EmptyObjectAsync(target, cancellation).ConfigureAwait(false))
            return (null, false);
        foreach (SyntaxNode declaration in declarations)
        {
            Utf8String name = PropertyName(declaration);
            if (name.IsEmpty)
                return (null, true);
            if (!await KnownAsync(target, name, jsx, cancellation).ConfigureAwait(false))
                return ((declaration,
                    await algebra.FilterAsync(target, part => ValueTask.FromResult(Target(part)), cancellation).ConfigureAwait(false)), false);
        }
        return (null, false);
    }

    private async ValueTask<(Symbol Property, Type Target)?> UnknownPropertyCoreAsync(
        Type source,
        Type target,
        RelationKind kind,
        TypeRelations relations,
        CancellationToken cancellation = default)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        while (target is SubstitutionType { Constraint.Flags: TypeFlags.Unknown } substitution)
            target = substitution.BaseType;
        if ((source.ObjectFlags & (ObjectFlags.ObjectLiteral | ObjectFlags.FreshLiteral)) != (ObjectFlags.ObjectLiteral | ObjectFlags.FreshLiteral)
            || !Target(target) || !host.NoImplicitAny && (target.ObjectFlags & ObjectFlags.JSLiteral) != 0)
            return null;
        bool jsx = (source.ObjectFlags & ObjectFlags.JsxAttributes) != 0;
        if (kind is RelationKind.Assignable or RelationKind.Comparable
            && (target == host.GlobalObject || target is UnionType objectUnion && objectUnion.Types.Contains(host.GlobalObject)
                || !jsx && await views.EmptyObjectAsync(target, cancellation).ConfigureAwait(false)))
            return null;
        bool checkPropertyTypes = target is UnionType;
        if (target is UnionType union)
            target = await discrimination.MatchAsync(
                source,
                union,
                (s, t) => relations.RelatedAsync(s, t, kind, cancellation),
                cancellation).ConfigureAwait(false)
                ?? FilterPrimitives(union);
        foreach (var property in await properties.GetAsync(source, cancellation).ConfigureAwait(false))
        {
            if (property.ValueDeclaration is not null && source.Symbol?.ValueDeclaration is not null
                && property.ValueDeclaration.Parent == source.Symbol.ValueDeclaration && !(jsx && property.Name.Span.Contains((byte)'-')))
            {
                if (!await KnownAsync(target, property.Name, jsx, cancellation).ConfigureAwait(false))
                    return (property, await algebra.FilterAsync(target, part => ValueTask.FromResult(Target(part)),
                        cancellation).ConfigureAwait(false));
                if (checkPropertyTypes)
                {
                    var types = new List<Type>();
                    if (target is UnionType parts)
                    {
                        var targetParts = parts.TypesSpan;
                        for (int i = 0; i < targetParts.Length; i++)
                            await AddTargetPropertyTypeAsync(types, targetParts[i], property, cancellation);
                    }
                    else
                        await AddTargetPropertyTypeAsync(types, target, property, cancellation);
                    var sourceType = await values.GetAsync(property, cancellation).ConfigureAwait(false);
                    var targetType = await algebra.UnionAsync(types, cancellation: cancellation).ConfigureAwait(false);
                    if (!await relations.RelatedAsync(sourceType, targetType, kind, cancellation).ConfigureAwait(false))
                        return await UnknownPropertyAsync(sourceType, targetType, kind, relations, cancellation).ConfigureAwait(false);
                }
            }
        }
        return null;
    }

    private async ValueTask AddTargetPropertyTypeAsync(List<Type> types, Type part, Symbol property, CancellationToken cancellation)
    {
        var apparent = await views.ApparentAsync(part, cancellation).ConfigureAwait(false);
        var member = await properties.PropertyAsync(
            apparent,
            property.Name,
            cancellation: cancellation).ConfigureAwait(false);
        types.Add(member is not null ? await values.GetAsync(member, cancellation).ConfigureAwait(false)
            : (await host.ApplicableIndexAsync(apparent, property.Name, cancellation).ConfigureAwait(false))?.ValueType
                ?? context.UndefinedType);
    }

    private async ValueTask<bool> KnownAsync(Type type, Utf8String name, bool jsx, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        if ((type.Flags & TypeFlags.Object) != 0
            && (await properties.ObjectPropertyAsync(type, name, cancellation).ConfigureAwait(false) is not null
                || await host.ApplicableIndexAsync(type, name, cancellation).ConfigureAwait(false) is not null
                || name.Span.StartsWith(Symbol.InternalUnique, StringComparison.Ordinal)
                    && (await host.IndexesAsync(type, cancellation).ConfigureAwait(false)).Any(i => i.KeyType == context.StringType)
                || jsx && name.Span.Contains((byte)'-')))
            return true;
        if (type is SubstitutionType substitution)
            return await KnownAsync(substitution.BaseType, name, jsx, cancellation).ConfigureAwait(false);
        if (type is UnionOrIntersectionType composite && Target(type))
        {
            var parts = composite.TypesSpan;
            for (int i = 0; i < parts.Length; i++)
                if (await KnownAsync(parts[i], name, jsx, cancellation).ConfigureAwait(false))
                    return true;
        }
        return false;
    }

    [ThreadStatic] private static Stack<(Type Type, bool Visited)>? targetPending;
    [ThreadStatic] private static Dictionary<Type, bool>? targetResults;

    private static bool Target(Type type)
    {
        var pending = targetPending ??= new(32);
        var results = targetResults ??= new();
        pending.Clear();
        results.Clear();
        try
        {
        pending.Push((type, false));
        while (pending.TryPop(out var next))
        {
            var current = next.Type;
            if (results.ContainsKey(current))
                continue;
            if ((current.Flags & TypeFlags.Object) != 0
                && (current.ObjectFlags & ObjectFlags.ObjectLiteralPatternWithComputedProperties) == 0
                || (current.Flags & TypeFlags.NonPrimitive) != 0)
            {
                results[current] = true;
                continue;
            }
            if (!next.Visited)
            {
                pending.Push((current, true));
                if (current is SubstitutionType substitution)
                    pending.Push((substitution.BaseType, false));
                else if (current is UnionOrIntersectionType composite)
                {
                    var parts = composite.TypesSpan;
                    for (int i = 0; i < parts.Length; i++)
                        pending.Push((parts[i], false));
                }
            }
            else
                results[current] = current switch
                {
                    SubstitutionType substitution => results[substitution.BaseType],
                    UnionType union => union.Types.Any(t => results[t]),
                    IntersectionType intersection => intersection.Types.All(t => results[t]),
                    _ => false
                };
        }
        return results[type];
        }
        finally
        {
            pending.Clear();
            results.Clear();
        }
    }
}
