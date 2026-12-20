using System.Buffers;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Semantics;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Emission;

internal sealed partial class DeclarationTransformer
{
    private SyntaxNode? cjsAssignment;
    private IdentifierNode? cjsAssignmentName;
    private readonly List<SyntaxNode> cjsExports = [];
    private readonly HashSet<Utf8String> witnessedExports = [];

    private async ValueTask CollectAssignmentsAsync(SourceFileNode file)
    {
        bool commonJs = checker.Symbols.Binding(file)?.CommonJSModuleIndicator is not null;
        // A single pre-order traversal stack reused by both passes replaces two DescendantsAndSelf
        // iterators per file and keeps the diagnostic context save/restore inside the matching
        // branches: the previous loop wrote and restored five context fields for every AST node
        // even when the node could not match an export or expando assignment.
        var pending = new Stack<SyntaxNode>(64);
        if (commonJs)
        {
            for (int i = file.ChildCount - 1; i >= 0; i--)
                pending.Push(file.GetChild(i));
            while (pending.TryPop(out var node))
            {
                Cancellation.ThrowIfCancellationRequested();
                if (node is BinaryExpressionNode { OperatorToken.Kind: K.EqualsToken, Left: { } left, Right: { } right }
                    && ModuleExports(left) && !IsExports(right))
                {
                    var saved = SaveContext();
                    try
                    {
                        SetDiagnosticContext(node);
                        if (await ExportAssignmentAsync(node.Parent!, node, right, true) is { } result)
                        { cjsAssignment = result; hasScopeMarker = hasModuleIndicator = true; }
                    }
                    finally { RestoreContext(saved); }
                }
                for (int i = node.ChildCount - 1; i >= 0; i--)
                    pending.Push(node.GetChild(i));
            }
            pending.Clear();
        }
        for (int i = file.ChildCount - 1; i >= 0; i--)
            pending.Push(file.GetChild(i));
        while (pending.TryPop(out var node))
        {
            Cancellation.ThrowIfCancellationRequested();
            if (node is BinaryExpressionNode { OperatorToken.Kind: K.EqualsToken, Left: { } left })
            {
                if (commonJs && ExportsBase(AccessBase(left)) && AccessName(left) is { } name)
                {
                    var saved = SaveContext();
                    try
                    {
                        SetDiagnosticContext(node);
                        if (await CommonJsExportAsync(node, PreferIdentifier(name)) is { } result) cjsExports.Add(result);
                    }
                    finally { RestoreContext(saved); }
                }
                else if (!ModuleExports(left) && AccessBase(left)?.Kind != K.ThisKeyword)
                {
                    var saved = SaveContext();
                    try
                    {
                        SetDiagnosticContext(node);
                        await ExpandoAssignmentAsync((BinaryExpressionNode)node);
                    }
                    finally { RestoreContext(saved); }
                }
            }
            else if (commonJs && node is CallExpressionNode { Expression: PropertyAccessExpressionNode { Expression: IdentifierNode { Text: var owner }, Name: IdentifierNode { Text: var method } }, Arguments: { Count: 3 } arguments }
                && owner == "Object"u8 && method == "defineProperty"u8 && ExportsBase(arguments[0]) && LiteralName(arguments[1]))
            {
                var saved = SaveContext();
                try
                {
                    SetDiagnosticContext(node);
                    if (await CommonJsExportAsync(node, PreferIdentifier(arguments[1])) is { } result) cjsExports.Add(result);
                }
                finally { RestoreContext(saved); }
            }
            for (int i = node.ChildCount - 1; i >= 0; i--)
                pending.Push(node.GetChild(i));
        }
    }

    private static SyntaxNode? AccessBase(SyntaxNode? node) => node switch
    {
        PropertyAccessExpressionNode property => property.Expression,
        ElementAccessExpressionNode element => element.Expression,
        _ => null
    };
    private static SyntaxNode? AccessName(SyntaxNode node) => node switch
    {
        PropertyAccessExpressionNode property => property.Name,
        ElementAccessExpressionNode { ArgumentExpression: { } argument } => Unwrap(argument),
        _ => null
    };
    private static bool IsExports(SyntaxNode? node) => node is IdentifierNode { Text: var text } && text == "exports"u8;
    private static Utf8String PropertyText(SyntaxNode? node) => node switch
    {
        StringLiteralNode literal => literal.Text,
        NumericLiteralNode literal => literal.Text,
        NoSubstitutionTemplateLiteralNode literal => literal.Text,
        _ => SyntaxNameText.Get(node)
    };
    private static bool ExportsBase(SyntaxNode? node) => IsExports(node) || ModuleExports(node);
    private static bool ModuleExports(SyntaxNode? node) => AccessBase(node) is IdentifierNode { Text: var text } && text == "module"u8
        && PropertyText(AccessName(node!)!) == "exports"u8;
    private SyntaxNode PreferIdentifier(SyntaxNode node)
    {
        if (node is NumericLiteralNode numeric) node = F.NewStringLiteral(numeric.Text, TokenFlags.None);
        if (node is StringLiteralNode or NoSubstitutionTemplateLiteralNode)
        {
            var name = PropertyText(node);
            if (TokenFacts.IsIdentifierText(name) && TokenFacts.FromText(name.Span) is K.Unknown or K.DefaultKeyword)
            {
                var result = F.NewIdentifier(name);
                result.Parent = node.Parent;
                result.Flags &= ~NodeFlags.Synthesized;
                return result;
            }
        }
        if (node is NoSubstitutionTemplateLiteralNode template)
            // template literals aren't valid module export names
            return F.NewStringLiteral(template.Text, TokenFlags.None);
        return node;
    }
    private static bool RequireVariable(SyntaxNode node) => node is VariableDeclarationNode { Initializer: CallExpressionNode
        { Expression: IdentifierNode { Text: var text }, Arguments: { Count: 1 } arguments } } && text == "require"u8 && LiteralName(arguments[0]);
    private static bool CanTransformCjsRequireToImport(VariableDeclarationNode node)
    {
        if (node.Name is not BindingPatternNode { Kind: K.ObjectBindingPattern } pattern) return true;
        if (pattern.Elements is { } elements)
            for (int i = 0; i < elements.Count; i++)
                if (!IsCjsRequireImportableBinding(elements[i])) return false;
        return true;
    }
    private static bool IsCjsRequireImportableBinding(SyntaxNode? element) =>
        element is BindingElementNode { Name: IdentifierNode, DotDotDotToken: null } binding
        && (binding.PropertyName is null || !IsDynamicName(binding.PropertyName));
    private static bool IsDynamicName(SyntaxNode name)
    {
        SyntaxNode? expression = name switch
        {
            ComputedPropertyNameNode computed => computed.Expression,
            ElementAccessExpressionNode { ArgumentExpression: { } argument } => Unwrap(argument),
            _ => null
        };
        if (name is not (ComputedPropertyNameNode or ElementAccessExpressionNode)) return false;
        return expression is null || expression is not (StringLiteralNode or NumericLiteralNode or NoSubstitutionTemplateLiteralNode)
            && !IsSignedNumericLiteral(expression);
    }
    private static bool IsSignedNumericLiteral(SyntaxNode node) =>
        node is PrefixUnaryExpressionNode { Operator: K.PlusToken or K.MinusToken, Operand: NumericLiteralNode };
    private static Utf8String PropertyNameForNameNode(SyntaxNode name) => name switch
    {
        IdentifierNode identifier => identifier.Text,
        PrivateIdentifierNode privateIdentifier => privateIdentifier.Text,
        StringLiteralNode or NoSubstitutionTemplateLiteralNode or NumericLiteralNode => PropertyText(name),
        BigIntLiteralNode bigint => bigint.Text,
        ComputedPropertyNameNode { Expression: { } expression } when IsSignedNumericLiteral(expression) =>
            ((PrefixUnaryExpressionNode)expression).Operator == K.MinusToken
                ? Utf8String.Concat("-"u8, ((NumericLiteralNode)((PrefixUnaryExpressionNode)expression).Operand!).Text)
                : ((NumericLiteralNode)((PrefixUnaryExpressionNode)expression).Operand!).Text,
        ComputedPropertyNameNode { Expression: { } expression } when expression is StringLiteralNode or NumericLiteralNode or NoSubstitutionTemplateLiteralNode =>
            PropertyText(expression),
        _ => Symbol.InternalMissing
    };
    private SyntaxNode? RequireImport(VariableDeclarationNode node)
    {
        var specifier = RewriteModuleSpecifier(((CallExpressionNode)node.Initializer!).Arguments![0])!;
        hasModuleIndicator = true;
        if (node.Name is IdentifierNode name) return F.NewImportEqualsDeclaration(null, false, name, F.NewExternalModuleReference(specifier));
        if (node.Name is not BindingPatternNode { Kind: K.ObjectBindingPattern } pattern) return null;
        bool importsAllBindings = CanTransformCjsRequireToImport(node);
        var specifiers = new List<SyntaxNode>();
        if (pattern.Elements is { } elements)
            for (int i = 0; i < elements.Count; i++)
            {
                if (elements[i] is not BindingElementNode binding || binding.Name is not IdentifierNode local) continue;
                if (!importsAllBindings && !IsCjsRequireImportableBinding(binding)) continue;
                SyntaxNode? propertyName = binding.PropertyName;
                if (propertyName is not null && propertyName is not (IdentifierNode or StringLiteralNode))
                {
                    // numeric and literal computed keys aren't valid import names, so normalize them to an identifier or string
                    var text = PropertyNameForNameNode(propertyName);
                    if (propertyName is ComputedPropertyNameNode { Expression: { } keyExpression } && IsSignedNumericLiteral(keyExpression))
                        // the property key is the string form of the number, so `[-0]` names property "0"
                        text = TokenFacts.NumberText(JsNumber.FromString(text));
                    propertyName = TokenFacts.IsIdentifierText(text)
                        ? F.NewIdentifier(text)
                        : F.NewStringLiteral(text, TokenFlags.None);
                }
                specifiers.Add(F.NewImportSpecifier(false, propertyName, local));
            }
        if (!importsAllBindings && specifiers.Count == 0) return null;
        return F.NewImportDeclaration(K.ImportDeclaration, null,
            F.NewImportClause(K.Unknown, null, F.NewNamedImports(new(specifiers.ToArray()))), specifier, null);
    }
    private async ValueTask<SyntaxNode?> RecreateNonCjsRequireImportableAsync(VariableDeclarationNode node)
    {
        if (node.Name is not BindingPatternNode { Elements: { } elements }) return null;
        List<SyntaxNode> filtered = [];
        for (int i = 0; i < elements.Count; i++)
            if (!IsCjsRequireImportableBinding(elements[i])) filtered.Add(elements[i]);
        return await RecreateBindingElementsAsync(filtered).ConfigureAwait(false);
    }
    private async ValueTask<SyntaxNode?> RecreateBindingElementsAsync(IReadOnlyList<SyntaxNode> elements)
    {
        List<SyntaxNode> results = [];
        foreach (var element in elements)
        {
            if (element is not BindingElementNode binding || binding.Name is null) continue;
            if (binding.Name is BindingPatternNode pattern)
            {
                if (pattern.Elements is not { } nestedElements) continue;
                if (await RecreateBindingElementsAsync(nestedElements).ConfigureAwait(false) is { } nested)
                {
                    if (nested is SyntaxListNode nestedList) results.AddRange(nestedList.Children);
                    else results.Add(nested);
                }
            }
            else if (await BindingVisibleAsync(binding).ConfigureAwait(false))
                results.Add(F.NewVariableDeclaration(binding.Name, null, await EnsureTypeAsync(binding).ConfigureAwait(false), null));
        }
        return results.Count switch
        {
            0 => null,
            1 => results[0],
            _ => F.NewSyntaxList(results.ToArray())
        };
    }

    private async ValueTask<SyntaxNode?> CommonJsExportAsync(SyntaxNode node, SyntaxNode name)
    {
        var result = await CommonJsExportWorkerAsync(node, name);
        if (result is null || cjsAssignmentName is null) return result;
        SyntaxNode[] stripped;
        if (result is SyntaxListNode list)
        {
            var children = list.Children;
            stripped = new SyntaxNode[children.Length];
            for (int i = 0; i < children.Length; i++) stripped[i] = StripDeclare(children[i]);
        }
        else stripped = [StripDeclare(result)];
        return F.NewModuleDeclaration(needsDeclare ? new([F.NewToken(K.DeclareKeyword)]) : null, K.NamespaceKeyword, cjsAssignmentName, null,
            F.NewModuleBlock(new(stripped)));
    }

    private SyntaxNode StripDeclare(SyntaxNode node)
    {
        if (node is not IModifiedNode { Modifiers: { } modifiers }) return node;
        bool hasDeclare = false;
        for (int i = 0; i < modifiers.Count; i++)
            if (modifiers[i].Kind == K.DeclareKeyword) { hasDeclare = true; break; }
        if (!hasDeclare) return node;
        var result = Context.Clone(node);
        int count = 0;
        for (int i = 0; i < modifiers.Count; i++)
            if (modifiers[i].Kind != K.DeclareKeyword) count++;
        if (count == modifiers.Count) return result;
        var kept = new SyntaxNode[count];
        int index = 0;
        for (int i = 0; i < modifiers.Count; i++)
            if (modifiers[i].Kind != K.DeclareKeyword) kept[index++] = modifiers[i];
        ((IModifiedNode)result).Modifiers = new(kept);
        return result;
    }

    private async ValueTask<SyntaxNode?> CommonJsExportWorkerAsync(SyntaxNode node, SyntaxNode name)
    {
        var text = name is IdentifierNode or StringLiteralNode ? PropertyText(name) : Utf8String.Empty;
        if (text.Length != 0 && !witnessedExports.Add(text)) return null;
        hasModuleIndicator = hasScopeMarker = true;
        if (node is BinaryExpressionNode { Right: IdentifierNode } binary && checker.Symbols.Declaration(node)?.Declarations.Length == 1
            && node.Parent is ExpressionStatementNode { Parent: SourceFileNode }) return await AliasExportAsync(binary, name);
        if (node is BinaryExpressionNode { Right: { } right } && Unwrap(right) is ClassExpressionNode type)
            return await CommonJsClassAsync(type, node, name);
        IdentifierNode local;
        bool inline = false;
        if (name is IdentifierNode identifier && identifier.Text != "default"u8)
        {
            var referenced = await checker.GetReferencedValueForEmitAsync(identifier, Cancellation);
            inline = referenced is null || referenced == node;
        }
        if (inline) local = (IdentifierNode)name;
        else local = Context.NewUniqueName(text == "default"u8 ? "_default"u8 : "_exported"u8, new(GeneratedIdentifierFlags.Optimistic));
        if (!inline) tracker.Diagnostic = new(null, _ => new(node, Messages.Default_export_of_the_module_has_or_is_using_private_name_0));
        tracker.PushErrorFallbackNode(node);
        SyntaxNode? inferredType;
        try { inferredType = await EnsureTypeAsync(node); }
        finally { tracker.PopErrorFallbackNode(); }
        var modifiers = FromModifierFlags((needsDeclare ? ModifierFlags.Ambient : 0) | (inline ? ModifierFlags.Export : 0));
        var statement = F.NewVariableStatement(modifiers, F.NewVariableDeclarationList(new([F.NewVariableDeclaration(local, null, inferredType, null)]), inline ? NodeFlags.None : NodeFlags.Const));
        if (inline) return statement;
        Located(statement, node);
        var export = text == "default"u8 ? (SyntaxNode)F.NewExportAssignment(node.ModifierList, false, null, local) : NamedExport(local, name);
        Context.AddFlags(export, EmitFlags.NoComments);
        return F.NewSyntaxList([statement, export]);
    }

    private ExportDeclarationNode NamedExport(SyntaxNode local, SyntaxNode name) => F.NewExportDeclaration(null, false,
        F.NewNamedExports(new([F.NewExportSpecifier(false, local, name)])), null, null);

    private async ValueTask<SyntaxNode> AliasExportAsync(BinaryExpressionNode node, SyntaxNode name)
    {
        await CheckEntityAsync(node.Right!);
        return F.NewExportDeclaration(null, false, F.NewNamedExports(new([
            F.NewExportSpecifier(false, name is IdentifierNode && PropertyText(node.Right!) == PropertyText(name) ? null : node.Right, name)])), null, null);
    }

    private async ValueTask<SyntaxNode> CommonJsClassAsync(ClassExpressionNode node, SyntaxNode assignment, SyntaxNode exportName)
    {
        if (node.Name is { Text.Length: > 0 } originalName)
        {
            tracker.WatchedClassSymbol = checker.Symbols.Declaration(node);
            tracker.ClassSymbolTracked = false;
            try
            {
                var name = F.NewIdentifier(originalName.Text);
                var declaration = (ClassDeclarationNode)Located(await ClassExpressionAsync(node, name, new([F.NewToken(K.ExportKeyword)])), assignment);
                if (exportName is not IdentifierNode identifier || identifier.Text != originalName.Text || tracker.ClassSymbolTracked)
                {
                    var spaceName = Context.NewUniqueName("_ns"u8, new(GeneratedIdentifierFlags.Optimistic));
                    var space = F.NewModuleDeclaration(needsDeclare ? new([F.NewToken(K.DeclareKeyword)]) : null, K.NamespaceKeyword, spaceName, null,
                        F.NewModuleBlock(new([declaration])));
                    Utf8String baseName = exportName is IdentifierNode ? Utf8String.Concat("_"u8, PropertyText(exportName)) : "_exported"u8;
                    var alias = Context.NewUniqueName(baseName, new(GeneratedIdentifierFlags.Optimistic));
                    var import = F.NewImportEqualsDeclaration(null, false, alias, F.NewQualifiedName(spaceName, name));
                    var export = NamedExport(alias, exportName);
                    Context.AddFlags(export, EmitFlags.NoComments);
                    return F.NewSyntaxList([space, import, export]);
                }
                declaration.Modifiers = FromModifierFlags(ModifierFlags.Export | (needsDeclare ? ModifierFlags.Ambient : 0));
                return declaration;
            }
            finally { tracker.WatchedClassSymbol = null; tracker.ClassSymbolTracked = false; }
        }
        var className = exportName as IdentifierNode ?? Context.NewUniqueName("_class"u8, new(GeneratedIdentifierFlags.Optimistic));
        var result = Located(await ClassExpressionAsync(node, className, FromModifierFlags(ModifierFlags.Export | (needsDeclare ? ModifierFlags.Ambient : 0))), assignment);
        if (exportName is IdentifierNode) return result;
        var exported = NamedExport(className, exportName);
        Context.AddFlags(exported, EmitFlags.NoComments);
        return F.NewSyntaxList([result, exported]);
    }

    private async ValueTask<IReadOnlyList<SyntaxNode>> ThisPropertiesAsync(SyntaxNode type, NodeList? members)
    {
        var seen = new HashSet<(Utf8String Name, SyntaxNode? Node, bool Static, bool Private)>();
        if (members is not null)
            for (int i = 0; i < members.Count; i++)
            {
                var member = members[i];
                if (SemanticSyntax.Name(member) is { } name) seen.Add(PropertyKey(name, member, SemanticSyntax.HasModifier(member, K.StaticKeyword)));
            }
        SyntaxNode[]? properties = null;
        int propertyCount = 0;
        var stack = ArrayPool<SyntaxNode>.Shared.Rent(16);
        try
        {
            if (members is not null)
                for (int m = 0; m < members.Count; m++)
                {
                    int top = 0;
                    stack[top++] = members[m];
                    while (top > 0)
                    {
                        var node = stack[--top];
                        for (int i = node.ChildCount - 1; i >= 0; i--)
                        {
                            if (top == stack.Length)
                            {
                                var larger = ArrayPool<SyntaxNode>.Shared.Rent(stack.Length * 2);
                                Array.Copy(stack, larger, top);
                                ArrayPool<SyntaxNode>.Shared.Return(stack, clearArray: true);
                                stack = larger;
                            }
                            stack[top++] = node.GetChild(i);
                        }
                        Cancellation.ThrowIfCancellationRequested();
                        if (node is not BinaryExpressionNode { OperatorToken.Kind: K.EqualsToken, Left: { } left } || AccessBase(left)?.Kind != K.ThisKeyword) continue;
                        var container = node.Parent;
                        while (container is not null && container is not ClassStaticBlockDeclarationNode && (!SemanticSyntax.FunctionDeclarationLike(container) || container is ArrowFunctionNode)) container = container.Parent;
                        if (container?.Parent != type || AccessName(left) is not { } name) continue;
                        bool isStatic = container is ClassStaticBlockDeclarationNode || SemanticSyntax.HasModifier(container, K.StaticKeyword);
                        if (await checker.GetReferencedMemberForEmitAsync(node, Cancellation) is null || !seen.Add(PropertyKey(name, node, isStatic))) continue;
                        var heritage = type is ClassDeclarationNode declaration ? declaration.HeritageClauses : ((ClassExpressionNode)type).HeritageClauses;
                        bool hasNullExtends = false;
                        if (heritage is not null)
                            for (int i = 0; i < heritage.Count; i++)
                                if (heritage[i] is HeritageClauseNode clause && clause.Token == K.ExtendsKeyword
                                    && clause.Types is { Count: 1 } clauseTypes
                                    && clauseTypes[0] is ExpressionWithTypeArgumentsNode { Expression.Kind: K.NullKeyword })
                                {
                                    hasNullExtends = true;
                                    break;
                                }
                        if (heritage is { Count: > 0 } && !hasNullExtends)
                        {
                            tracker.ReportInferenceFallback(type);
                            if (await checker.IsThisPropertyAssignmentRedundantForEmitAsync(node, Cancellation)) continue;
                        }
                        if (left is ElementAccessExpressionNode && !LiteralName(name) && name is not PrefixUnaryExpressionNode { Operator: K.PlusToken or K.MinusToken, Operand: NumericLiteralNode })
                        {
                            if (name is IdentifierNode || !Primitive(name) && name.Kind is not (>= K.FirstKeyword and <= K.LastKeyword)) continue;
                            await CheckNameAsync(node, name);
                            name = F.NewComputedPropertyName(name);
                        }
                        if (PropertyText(name) == "constructor"u8) continue;
                        if (name is PrefixUnaryExpressionNode) name = F.NewComputedPropertyName(name);
                        if (name is IdentifierNode identifier && !TokenFacts.IsIdentifierText(identifier.Text)) name = F.NewStringLiteral(identifier.Text, TokenFlags.None);
                        var modifierFlags = CombinedFlags(node) & ~(ModifierFlags.Public | ModifierFlags.Async | ModifierFlags.Override);
                        if (node.Parent is not SourceFileNode) modifierFlags &= ~ModifierFlags.Ambient;
                        if (isStatic) modifierFlags |= ModifierFlags.Static;
                        var property = F.NewPropertyDeclaration(FromModifierFlags(modifierFlags), name, null, await EnsureTypeAsync(node), null);
                        if (node.Parent is ExpressionStatementNode statement) Located(property, statement);
                        if (properties is null) properties = new SyntaxNode[4];
                        else if (propertyCount == properties.Length) Array.Resize(ref properties, properties.Length * 2);
                        properties[propertyCount++] = property;
                    }
                }
        }
        finally { ArrayPool<SyntaxNode>.Shared.Return(stack, clearArray: true); }
        if (propertyCount == 0) return [];
        if (propertyCount != properties!.Length) Array.Resize(ref properties, propertyCount);
        return properties;
    }

    private static (Utf8String Name, SyntaxNode? Node, bool Static, bool Private) PropertyKey(SyntaxNode name, SyntaxNode node, bool isStatic)
    {
        var value = name is ComputedPropertyNameNode computed ? computed.Expression : name;
        bool known = name is IdentifierNode or PrivateIdentifierNode || value is StringLiteralNode or NumericLiteralNode or NoSubstitutionTemplateLiteralNode;
        if (value is PrefixUnaryExpressionNode { Operator: K.PlusToken or K.MinusToken, Operand: NumericLiteralNode operand } signed)
            return (signed.Operator == K.MinusToken && operand.Text != "0"u8 ? "-"u8 + operand.Text : operand.Text, null, isStatic, false);
        return known ? (PropertyText(value!), null, isStatic, name is PrivateIdentifierNode) : (Utf8String.Empty, node, isStatic, name is PrivateIdentifierNode);
    }
}
