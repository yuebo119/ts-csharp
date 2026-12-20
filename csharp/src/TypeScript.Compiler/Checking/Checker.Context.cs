using TypeScript.Compiler.Text;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Semantics;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal sealed partial class Checker : IBindingPatternHost, IExpressionContextHost, IArrayLiteralHost, IObjectLiteralHost, ITypeDiscriminationHost, IExcessPropertyHost, ILateMemberHost
{
    internal BindingPatterns BindingPatterns { get; }
    internal ExpressionContexts Contexts { get; }
    internal ContextualProperties ContextualProperties { get; }
    internal ArrayLiterals ArrayLiterals { get; }
    internal ObjectSpreads ObjectSpreads { get; }
    internal ObjectLiterals ObjectLiterals { get; }
    internal TypeDiscrimination TypeDiscrimination { get; }
    internal ExcessProperties ExcessProperties { get; }
    internal LateMembers LateMembers { get; }

    public ValueTask<Type> ComputedNameAsync(ComputedPropertyNameNode node, CancellationToken cancellation) =>
        ObjectLiterals.ComputedAsync(node, cancellation);

    public ValueTask<Type> ComputedNameForLateBindingAsync(ComputedPropertyNameNode node, CancellationToken cancellation) =>
        ObjectLiterals.ComputedAsync(node, cancellation, bypassInProgress: true);

    public bool IsCircularConstraintType(Type type) => ReferenceEquals(type, context.CircularConstraintType);

    public ValueTask<bool> LateIndexTypeAsync(Type type, CancellationToken cancellation) =>
        AssignableAsync(type, context.StringNumberSymbolType, cancellation);

    public ValueTask<IReadOnlyDictionary<Utf8String, Symbol>> ModuleExportsAsync(Symbol symbol, CancellationToken cancellation) =>
        program.ModuleExports.ResolveAsync(symbol, cancellation);

    public ValueTask<Type> ObjectMethodAsync(MethodDeclarationNode node, CheckMode mode, CancellationToken cancellation) =>
        Functions.CheckAsync(node, mode, cancellation);

    public ValueTask<bool> CheckLiteralAssignableAsync(
        Type source,
        Type target,
        SyntaxNode node,
        SyntaxNode expression,
        CancellationToken cancellation)
    {
        // Fresh object literals against their declared identical-shape object type would be
        // accepted by the relation engine's IdenticalShape fast path anyway; answering before
        // the relation session avoids building the cache key, renting a session and running
        // the simple/normalization probes. Tracing stays on the full path so trace output is
        // unchanged.
        if (context.TraceRecorder is null && ReferenceEquals(source, target)
            && (source.ObjectFlags & ObjectFlags.FreshLiteral) == 0)
            return ValueTask.FromResult(true);
        if (context.TraceRecorder is null
            && source is ObjectType { ObjectFlags: var sourceFlags }
            && (sourceFlags & (ObjectFlags.ObjectLiteral | ObjectFlags.FreshLiteral)) == (ObjectFlags.ObjectLiteral | ObjectFlags.FreshLiteral)
            && target is ObjectType and not TypeReference
            && Structural.TryIdenticalShape(source, target))
            return ValueTask.FromResult(true);
        return RelationDiagnostics.CheckAsync(source, target, RelationKind.Assignable, node, expression, cancellation: cancellation);
    }

    private readonly HashSet<(SyntaxNode Node, SyntaxNode Spread)> reportedSpreadOverrides = [];

    public void SpreadOverride(SyntaxNode node, Symbol property, SyntaxNode spread)
    {
        if (!reportedSpreadOverrides.Add((node, spread)))
            return;
        var note = CheckerDiagnostic.Create(spread, Messages.This_spread_always_overwrites_this_property);
        if (reported.Contains((node, DiagnosticCode.X0IsSpecifiedMoreThanOnceSoThisUsageWillBeOverwritten)))
            AddRelationNote(node, note);
        else
            Error(node, CheckerDiagnostic.Create(node, Messages.X_0_is_specified_more_than_once_so_this_usage_will_be_overwritten,
                property.Name) with
            { RelatedInformation = [note] });
    }

    public bool ContextSensitive(SyntaxNode node) => program.IsContextSensitive(node);

    public ValueTask<Type> SpreadElementAsync(Type type, SyntaxNode node, CancellationToken cancellation) =>
        Iteration.CheckAsync(IterationUse.Spread, type, context.UndefinedType, node, cancellation);

    public ValueTask<Type> PatternInitializerAsync(BindingElementNode element, Type contextual, CancellationToken cancellation) =>
        DeclarationInitializerWithContextAsync(element, 0, contextual, cancellation);

    public async ValueTask<Type> IterableOfAsync(Type element, CancellationToken cancellation)
    {
        var target = await program.Globals.GetAsync(Utf8Literals.Iterable, 3, true, cancellation);
        return target == context.EmptyGenericType ? context.EmptyObjectType
            : context.CreateTypeReference((InterfaceType)target, [element, context.VoidType, context.UndefinedType]);
    }

    public async ValueTask<Type?> StaticPropertyContextAsync(
        PropertyDeclarationNode node,
        ContextFlags flags,
        CancellationToken cancellation) =>
        node.Parent is ClassExpressionNode && await Contexts.GetAsync(node.Parent, flags, cancellation) is { } parent
            // Don't contextually type a static property by its own class, its type might still be in-progress and that would cause spurious circularities
            && parent.Symbol != program.Symbols.Declaration(node.Parent)
            ? await ContextualProperties.GetAsync(parent, program.Symbols.Declaration(node)!.Name, cancellation: cancellation) : null;

    public ValueTask<Type?> ObjectElementContextAsync(SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        TypeScript.Compiler.Diagnostics.CompilationCapture.ProbeMark elementMark = TypeScript.Compiler.Diagnostics.CompilationCapture.Mark();
        try
        {
            var pending = ObjectElementContextCoreAsync(node, flags, cancellation);
            if (pending.IsCompletedSuccessfully)
            {
                var result = pending.Result;
                TypeScript.Compiler.Diagnostics.CompilationCapture.Report(TypeScript.Compiler.Diagnostics.AllocationProbes.CtxElement, elementMark);
                return ValueTask.FromResult<Type?>(result);
            }
            return AwaitObjectElementContextAsync(pending, elementMark);
        }
        catch
        {
            TypeScript.Compiler.Diagnostics.CompilationCapture.Report(TypeScript.Compiler.Diagnostics.AllocationProbes.CtxElement, elementMark);
            throw;
        }
    }

    private async ValueTask<Type?> AwaitObjectElementContextAsync(ValueTask<Type?> pending, TypeScript.Compiler.Diagnostics.CompilationCapture.ProbeMark mark)
    {
        try
        {
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            TypeScript.Compiler.Diagnostics.CompilationCapture.Report(TypeScript.Compiler.Diagnostics.AllocationProbes.CtxElement, mark);
        }
    }

    private static async ValueTask<Type?> AwaitNodeTypeAsync(ValueTask<Type> pending)
        => await pending.ConfigureAwait(false);

    private ValueTask<Type?> ObjectElementContextCoreAsync(SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        if (node is ITypedNode { Type: { } annotation } && node is not MethodDeclarationNode)
            return AwaitNodeTypeAsync(Nodes.FromNodeAsync(annotation, cancellation));
        var pending = Contexts.ApparentAsync(node.Parent!, flags, cancellation);
        if (!pending.IsCompletedSuccessfully)
            return ObjectElementContextAwaitApparentAsync(pending, node, flags, cancellation);
        return ObjectElementContextWithApparentAsync(pending.Result, node, flags, cancellation);
    }

    private async ValueTask<Type?> ObjectElementContextAwaitApparentAsync(ValueTask<Type?> pending, SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        var type = await pending.ConfigureAwait(false);
        return await ObjectElementContextWithApparentAsync(type, node, flags, cancellation).ConfigureAwait(false);
    }

    private ValueTask<Type?> ObjectElementContextWithApparentAsync(Type? type, SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        if (type is not { } contextual)
            return ValueTask.FromResult<Type?>(null);
        // Ordinary identifier-named literal members take their lookup name straight from the AST:
        // the binder symbol's Name is that identifier and its link never carries a NameType.
        if ((node is PropertyAssignmentNode or ShorthandPropertyAssignmentNode)
            && ((INamedNode)node).Name is IdentifierNode identifierName)
            return ContextualProperties.GetAsync(contextual, identifierName.Text, null, cancellation);
        if ((node as INamedNode)?.Name is not ComputedPropertyNameNode)
        {
            var symbol = program.Symbols.Declaration(node)!;
            // The name type is only set on the link by computed-name handling; reading it without
            // creating a link keeps the common property path allocation-free.
            return ContextualProperties.GetAsync(contextual, symbol.Name, links.Values.TryGet(symbol)?.NameType, cancellation);
        }
        return ObjectElementContextComputedAsync(contextual, node, flags, cancellation);
    }

    private async ValueTask<Type?> ObjectElementContextComputedAsync(Type type, SyntaxNode node, ContextFlags flags, CancellationToken cancellation)
    {
        if (await BindableNameAsync(node, cancellation).ConfigureAwait(false))
        {
            var symbol = program.Symbols.Declaration(node)!;
            return await ContextualProperties.GetAsync(type, symbol.Name, links.Values.TryGet(symbol)?.NameType, cancellation).ConfigureAwait(false);
        }
        if (node is INamedNode { Name: ComputedPropertyNameNode computed })
        {
            var key = await Expressions.CheckAsync(computed.Expression!, cancellation: cancellation);
            if ((key.Flags & TypeFlags.StringOrNumberLiteralOrUnique) != 0
                && await ContextualProperties.GetAsync(type, MappedMembers.PropertyName(key), cancellation: cancellation) is { } property)
                return property;
        }
        if (node is INamedNode { Name: { } name })
        {
            var key = await LiteralNameTypeAsync(name, cancellation);
            return await Algebra.MapAsync(type, async part => part is StructuredType structured
                ? (await IndexSignatures.ApplicableAsync(
                    (await Members.ResolveAsync(structured, cancellation)).IndexInfos,
                    key,
                    cancellation))?.ValueType
                : null, true, cancellation);
        }
        return null;
    }

    public ValueTask<Type> DiscriminateObjectContextAsync(ObjectLiteralExpressionNode node, UnionType type, CancellationToken cancellation) =>
        TypeDiscrimination.ObjectAsync(node, type, cancellation);

    public ValueTask<Type?> IteratedContextAsync(Type type, CancellationToken cancellation) =>
        Iteration.TryAsync(IterationUse.Element, type, context.UndefinedType, cancellation: cancellation);

    public async ValueTask<bool> ConstArgumentAsync(SyntaxNode node, CancellationToken cancellation)
    {
        while (node is ParenthesizedExpressionNode parentheses)
            node = parentheses.Expression!;
        if (node.Kind is SyntaxKind.StringLiteral or SyntaxKind.NoSubstitutionTemplateLiteral or SyntaxKind.NumericLiteral
            or SyntaxKind.BigIntLiteral
            or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword or SyntaxKind.ArrayLiteralExpression or SyntaxKind.ObjectLiteralExpression or SyntaxKind.TemplateExpression)
            return true;
        if (node is PrefixUnaryExpressionNode prefix)
            return prefix.Operator == SyntaxKind.MinusToken && prefix.Operand is NumericLiteralNode or BigIntLiteralNode
                || prefix.Operator == SyntaxKind.PlusToken && prefix.Operand is NumericLiteralNode;
        SyntaxNode? receiver = node switch
        {
            PropertyAccessExpressionNode p => p.Expression,
            ElementAccessExpressionNode e => e.Expression,
            _ => null
        };
        while (receiver is ParenthesizedExpressionNode parentheses)
            receiver = parentheses.Expression;
        return receiver is not null && ConstantEvaluator.EntityName(receiver)
            && await program.EntityNames.ResolveAsync(receiver, SymbolFlags.Value, true, cancellation: cancellation) is { Flags: var flags }
            && (flags & SymbolFlags.Enum) != 0;
    }

    public bool InlineImportAttributes(SyntaxNode node)
    {
        if (node is not ObjectLiteralExpressionNode || node.Parent is not PropertyAssignmentNode property || property.Initializer != node
            || property.Name is not IdentifierNode and not StringLiteralNode and not NoSubstitutionTemplateLiteralNode
            || SyntaxNameText.Get(property.Name) != Utf8Literals.With || property.Parent is not ObjectLiteralExpressionNode options)
            return false;
        var call = DeclarationOrder.Ancestor(
            options,
            n => n is CallExpressionNode { Expression.Kind: SyntaxKind.ImportKeyword }) as CallExpressionNode;
        if (call?.Arguments is not { Count: > 1 } arguments)
            return false;
        var expression = arguments[1];
        while (expression is ParenthesizedExpressionNode parentheses)
            expression = parentheses.Expression!;
        return expression == options;
    }
}
