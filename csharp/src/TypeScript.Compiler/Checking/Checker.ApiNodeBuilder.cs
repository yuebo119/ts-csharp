using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal sealed partial class Checker
{
    private TypeSyntaxContext CreateApiNodeBuilderContext(SyntaxNode? enclosing, NodeBuilderFlags flags) =>
        new(enclosing,
            (flags & NodeBuilderFlags.UseAliasDefinedOutsideCurrentScope) != 0,
            (flags & NodeBuilderFlags.UseOnlyExternalAliasing) != 0,
            flags);

    private static SymbolFormatFlags ApiSymbolFormatFlags(NodeBuilderFlags flags) =>
        ((flags & NodeBuilderFlags.UseOnlyExternalAliasing) != 0 ? SymbolFormatFlags.UseOnlyExternalAliasing : 0)
        | ((flags & NodeBuilderFlags.UseAliasDefinedOutsideCurrentScope) != 0 ? SymbolFormatFlags.UseAliasDefinedOutsideCurrentScope : 0);

    internal async ValueTask<SyntaxNode?> SymbolToEntityNameQueryAsync(Symbol symbol, SymbolFlags meaning, SyntaxNode? location,
        NodeBuilderFlags flags, CancellationToken cancellation = default)
    {
        return await VisibilityQueryAsync(location, () => ChainOperationAsync(() => ContainerOperationAsync(async () =>
        {
            var state = CreateApiNodeBuilderContext(location, flags);
            var chain = location is null || (symbol.Flags & SymbolFlags.TypeParameter) != 0
                ? [symbol]
                : await DisplaySymbolChainAsync(symbol, meaning, true, state.Symbols, cancellation).ConfigureAwait(false) ?? [symbol];
            var f = state.Factory;
            SyntaxNode? node = null;
            for (int i = 0; i < chain.Count; i++)
            {
                var name = DisplayNameAsWritten(chain[i], state.Symbols, i == 0, cancellation);
                var identifier = f.NewIdentifier(name);
                state.NoAsciiEscape.Add(identifier);
                node = node is null ? identifier : f.NewQualifiedName(node, identifier);
            }
            return FinishTypeSyntax(state) ? node : null;
        }, cancellation), cancellation), cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<SyntaxNode?> SymbolToExpressionQueryAsync(Symbol symbol, SymbolFlags meaning, SyntaxNode? location,
        NodeBuilderFlags flags, CancellationToken cancellation = default)
    {
        return await VisibilityQueryAsync(location, () => ChainOperationAsync(() => ContainerOperationAsync(async () =>
        {
            var state = CreateApiNodeBuilderContext(location, flags);
            var chain = location is null || (symbol.Flags & SymbolFlags.TypeParameter) != 0
                ? [symbol]
                : await DisplaySymbolChainAsync(symbol, meaning, true, state.Symbols, cancellation).ConfigureAwait(false) ?? [symbol];
            var f = state.Factory;
            SyntaxNode? expression = null;
            for (int i = 0; i < chain.Count; i++)
            {
                var part = chain[i];
                var name = DisplayNameAsWritten(part, state.Symbols, i == 0, cancellation);
                if (Quoted(name) && part.Declarations.Any(NonGlobalExternalModule))
                    expression = f.NewStringLiteral(await DisplayModuleSpecifierAsync(part, state.Symbols, cancellation).ConfigureAwait(false), TokenFlags.None);
                else if (expression is null || IdentifierName(name))
                {
                    var identifier = f.NewIdentifier(name);
                    if (state.DisplaySymbols is { } display) display[identifier] = part;
                    state.NoAsciiEscape.Add(identifier);
                    expression = expression is null ? identifier : f.NewPropertyAccessExpression(expression, null, identifier, NodeFlags.None);
                }
                else
                {
                    if (name.Span.StartsWith((byte)'[')) name = name[1..^1];
                    var key = Quoted(name) ? (SyntaxNode)f.NewStringLiteral(UnquoteSymbolText(name), TokenFlags.None)
                        : f.NewNumericLiteral(name, TokenFlags.None);
                    expression = f.NewElementAccessExpression(expression, null, key, NodeFlags.None);
                }
            }
            return FinishTypeSyntax(state) ? expression : null;
        }, cancellation), cancellation), cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<SyntaxNode?> SymbolToParameterDeclarationQueryAsync(Symbol symbol, SyntaxNode? location,
        NodeBuilderFlags flags, CancellationToken cancellation = default)
    {
        return await VisibilityQueryAsync(location, () => ChainOperationAsync(() => ContainerOperationAsync(async () =>
        {
            var state = CreateApiNodeBuilderContext(location, flags);
            var node = await ParameterSyntaxAsync(symbol, state, cancellation).ConfigureAwait(false);
            return FinishTypeSyntax(state) ? node : null;
        }, cancellation), cancellation), cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<IReadOnlyList<SyntaxNode>?> SymbolToTypeParameterDeclarationsQueryAsync(Symbol symbol, SyntaxNode? location,
        NodeBuilderFlags flags, CancellationToken cancellation = default)
    {
        return await VisibilityQueryAsync(location, () => ChainOperationAsync(() => ContainerOperationAsync(async () =>
        {
            var state = CreateApiNodeBuilderContext(location, flags);
            var target = (symbol.CheckFlags & CheckFlags.Instantiated) != 0 && links.Values.TryGet(symbol)?.Target is { } resolved
                ? resolved : symbol;
            IReadOnlyList<TypeParameter> parameters;
            if ((target.Flags & (SymbolFlags.Class | SymbolFlags.Interface | SymbolFlags.TypeAlias)) != 0)
                parameters = program.Scopes.Local(target, cancellation).OfType<TypeParameter>().ToArray();
            else if ((target.Flags & SymbolFlags.Function) != 0 && target.ValueDeclaration is { } declaration)
            {
                var signature = await Signatures.FromDeclarationAsync(declaration, cancellation).ConfigureAwait(false);
                parameters = signature.TypeParameters;
            }
            else return null;
            if (parameters.Count == 0) return null;
            var result = new List<SyntaxNode>(parameters.Count);
            foreach (var parameter in parameters)
                result.Add(await TypeParameterDeclarationNodeAsync(parameter, state, cancellation).ConfigureAwait(false));
            return FinishTypeSyntax(state) ? result : null;
        }, cancellation), cancellation), cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<SyntaxNode?> TypeParameterToDeclarationQueryAsync(Type parameter, SyntaxNode? location,
        NodeBuilderFlags flags, CancellationToken cancellation = default)
    {
        if (parameter is not TypeParameter typeParameter) return null;
        return await VisibilityQueryAsync(location, () => ChainOperationAsync(() => ContainerOperationAsync(async () =>
        {
            var state = CreateApiNodeBuilderContext(location, flags);
            var node = await TypeParameterDeclarationNodeAsync(typeParameter, state, cancellation).ConfigureAwait(false);
            return FinishTypeSyntax(state) ? node : null;
        }, cancellation), cancellation), cancellation).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode> TypeParameterDeclarationNodeAsync(TypeParameter parameter, TypeSyntaxContext state,
        CancellationToken cancellation)
    {
        var constraint = await Instantiation.Constraints.ConstraintAsync(parameter, cancellation).ConfigureAwait(false);
        var constraintNode = constraint is null ? null : await ConstraintSyntaxAsync(parameter, constraint, state, cancellation).ConfigureAwait(false);
        return await TypeParameterSyntaxAsync(parameter, constraintNode, state, cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<SyntaxNode?> IndexInfoToIndexSignatureDeclarationQueryAsync(IndexInfo info, SyntaxNode? location,
        NodeBuilderFlags flags, CancellationToken cancellation = default)
    {
        return await VisibilityQueryAsync(location, () => ChainOperationAsync(() => ContainerOperationAsync(async () =>
        {
            var state = CreateApiNodeBuilderContext(location, flags);
            var node = await IndexSignatureSyntaxAsync(info, state, cancellation).ConfigureAwait(false);
            return FinishTypeSyntax(state) ? node : null;
        }, cancellation), cancellation), cancellation).ConfigureAwait(false);
    }
}
