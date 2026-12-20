using System.Numerics;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Checking;

internal sealed partial class Checker
{
    internal async ValueTask<SymbolFlags> GetSymbolFlagsAsync(Symbol symbol, bool excludeTypeOnly, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(null, cancellation).ConfigureAwait(false);
        return await program.Aliases.FlagsAsync(symbol, excludeTypeOnly: excludeTypeOnly, cancellation: cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<Symbol?> GetSymbolOfNodeQueryAsync(SyntaxNode node, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(node, cancellation).ConfigureAwait(false);
        return program.Symbols.Declaration(node);
    }

    internal async ValueTask<Symbol?> GetParentOfSymbolQueryAsync(Symbol symbol, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(null, cancellation).ConfigureAwait(false);
        return program.Symbols.Parent(symbol);
    }

    internal async ValueTask<bool> IsOptionalParameterQueryAsync(SyntaxNode node, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(node, cancellation).ConfigureAwait(false);
        return node is ParameterDeclarationNode parameter && await OptionalSyntaxParameterAsync(parameter, cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<bool> IsImplementationOfOverloadQueryAsync(SyntaxNode? node, CancellationToken cancellation = default)
    {
        if (node is null || !Signatures.FunctionLike(node))
            return false;
        return await IsImplementationOfOverloadAsync(node, cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<Symbol?> GetPrivateIdentifierPropertyOfTypeQueryAsync(Type leftType, Utf8String name, SyntaxNode? location,
        CancellationToken cancellation = default)
    {
        if (location is null) return null;
        using var query = await EnterQueryAsync(location, cancellation).ConfigureAwait(false);
        Symbol? lexical = null;
        for (var container = PrivateAccess.ContainingClass(location); container is not null; container = DeclarationOrder.ContainingClass(container))
        {
            var owner = program.Symbols.Binding(container)?.Get(container)?.Symbol;
            if (owner is null) continue;
            Utf8String key = PrivateAccess.Name(owner, name);
            lexical = owner.Members.GetValueOrDefault(key) ?? owner.Exports.GetValueOrDefault(key);
            if (lexical is not null) break;
        }
        if (lexical is null) return null;
        return await Properties.PropertyAsync(leftType, lexical.Name, cancellation: cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<IReadOnlyList<Symbol>> GetJsxIntrinsicTagNamesQueryAsync(SyntaxNode location, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(location, cancellation).ConfigureAwait(false);
        var intrinsics = await JsxTypeAsync(Utf8Literals.IntrinsicElements, location, cancellation).ConfigureAwait(false);
        if (intrinsics == context.ErrorType) return [];
        return await Properties.GetAsync(intrinsics, cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<bool> IsValidPropertyAccessQueryAsync(SyntaxNode node, Utf8String propertyName, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(node, cancellation).ConfigureAwait(false);
        bool isSuper = false;
        Type type;
        switch (node)
        {
            case PropertyAccessExpressionNode property:
                isSuper = property.Expression?.Kind == SyntaxKind.SuperKeyword;
                type = await Widening.GetAsync(await Expressions.CheckAsync(property.Expression!, cancellation: cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
                break;
            case QualifiedNameNode qualified:
                type = await Widening.GetAsync(await Expressions.CheckAsync(qualified.Left!, cancellation: cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
                break;
            case ImportTypeNode:
                type = await Nodes.FromNodeAsync(node, cancellation).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException("expected a property access, qualified name, or import type");
        }
        if ((type.Flags & TypeFlags.Any) != 0) return true;
        var propertySymbol = await Properties.PropertyAsync(type, propertyName, cancellation: cancellation).ConfigureAwait(false);
        return propertySymbol is not null
            && await MemberAccessibility.CheckAsync(node, isSuper, false, type, propertySymbol, report: false, cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<Type?> GetTypeOfAssignmentPatternQueryAsync(SyntaxNode expr, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(expr, cancellation).ConfigureAwait(false);
        return await TypeOfAssignmentPatternCoreAsync(expr, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type?> TypeOfAssignmentPatternCoreAsync(SyntaxNode expr, CancellationToken cancellation)
    {
        switch (expr.Parent)
        {
            case ForInOrOfStatementNode loop:
                return loop.Kind == SyntaxKind.ForInStatement ? context.StringType
                    : await ForOfElementAsync(loop, cancellation).ConfigureAwait(false);
            case BinaryExpressionNode binary:
                return await ExpressionAsync(binary.Right!, cancellation).ConfigureAwait(false);
            case PropertyAssignmentNode property:
                return await Bindings.DestructuredPropertyAsync(
                    await AssignedTypeAsync(property.Parent!, cancellation).ConfigureAwait(false),
                    property.Name!,
                    cancellation).ConfigureAwait(false);
            case ArrayLiteralExpressionNode array:
                return await Bindings.InitialArrayElementAsync(
                    await AssignedTypeAsync(array, cancellation).ConfigureAwait(false),
                    array.Elements!.IndexOf(expr),
                    cancellation).ConfigureAwait(false);
            default:
                return null;
        }
    }

    internal async ValueTask<Symbol?> GetPropertySymbolOfDestructuringAssignmentQueryAsync(SyntaxNode? location,
        CancellationToken cancellation = default)
    {
        if (location is null || location.Parent?.Parent is not { } pattern
            || pattern is not (ArrayLiteralExpressionNode or ObjectLiteralExpressionNode)
            || !IdentifierTypes.DestructuringTarget(pattern))
            return null;
        using var query = await EnterQueryAsync(location, cancellation).ConfigureAwait(false);
        var type = await TypeOfAssignmentPatternCoreAsync(pattern, cancellation).ConfigureAwait(false)
            ?? await AssignedTypeAsync(pattern, cancellation).ConfigureAwait(false);
        Utf8String name = location switch
        {
            IdentifierNode identifier => identifier.Text,
            StringLiteralNode literal => literal.Text,
            NoSubstitutionTemplateLiteralNode literal => literal.Text,
            NumericLiteralNode number => number.Text,
            _ => default
        };
        if (name.IsEmpty) return null;
        return await Properties.PropertyAsync(type, name, cancellation: cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<Type> GetNullableTypeQueryAsync(Type type, TypeFlags flags, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(null, cancellation).ConfigureAwait(false);
        context.RequireOwned(type);
        var missing = (flags & ~type.Flags) & (TypeFlags.Undefined | TypeFlags.Null);
        if (missing == 0) return type;
        if (missing == TypeFlags.Undefined)
            return await Algebra.UnionAsync([type, context.UndefinedType], cancellation: cancellation).ConfigureAwait(false);
        if (missing == TypeFlags.Null)
            return await Algebra.UnionAsync([type, context.NullType], cancellation: cancellation).ConfigureAwait(false);
        return await Algebra.UnionAsync([type, context.UndefinedType, context.NullType], cancellation: cancellation).ConfigureAwait(false);
    }

    internal async ValueTask<Type> GetStringLiteralTypeQueryAsync(Utf8String value, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(null, cancellation).ConfigureAwait(false);
        return context.GetStringLiteralType(value);
    }

    internal async ValueTask<Type> GetNumberLiteralTypeQueryAsync(double value, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(null, cancellation).ConfigureAwait(false);
        return context.GetNumberLiteralType(value);
    }

    internal async ValueTask<Type> GetBigIntLiteralTypeQueryAsync(bool negative, Utf8String base10Value, CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(null, cancellation).ConfigureAwait(false);
        BigInteger value = base10Value.IsEmpty ? BigInteger.Zero : BigInteger.Parse(base10Value.ToString(), System.Globalization.CultureInfo.InvariantCulture);
        if (negative) value = -value;
        return context.GetBigIntLiteralType(value);
    }

    internal async ValueTask<IReadOnlyList<Type>> GetTypeArgumentsForResolvedSignatureQueryAsync(Signature signature,
        CancellationToken cancellation = default)
    {
        using var query = await EnterQueryAsync(null, cancellation).ConfigureAwait(false);
        if (signature.Context != context) throw new ArgumentException("Signature belongs to another checker", nameof(signature));
        if (signature.Mapper is null) return [];
        var target = signature.Target ?? signature;
        var result = new List<Type>(target.TypeParameters.Count);
        foreach (var parameter in target.TypeParameters)
            result.Add(await Instantiation.Engine.InstantiateAsync(parameter, signature.Mapper, cancellation: cancellation).ConfigureAwait(false)
                ?? context.ErrorType);
        return result;
    }

    internal IReadOnlyList<Symbol> GetAmbientModulesQuery()
    {
        var seen = new HashSet<Symbol>();
        var result = new List<Symbol>();
        foreach (var symbol in program.Symbols.Globals.Values)
            if (IsAmbientModuleSymbolName(symbol.Name) && seen.Add(symbol))
                result.Add(symbol);
        foreach (var pattern in program.Symbols.PatternModules)
            if (program.Symbols.Merger.GetMergedSymbol(pattern.Symbol) is { } symbol && seen.Add(symbol))
                result.Add(symbol);
        return result;
    }

    private static bool IsAmbientModuleSymbolName(Utf8String name)
    {
        if (name.Length >= 2 && name[0] == '"' && name[^1] == '"')
            return true;
        var prefix = Utf8String.Concat(Symbol.InternalPrefix, "\""u8);
        if (!name.Span.StartsWith(prefix.Span, StringComparison.Ordinal))
            return false;
        int marker = name.LastIndexOf("\"pattern@"u8, StringComparison.Ordinal);
        return marker > prefix.Length;
    }
}
