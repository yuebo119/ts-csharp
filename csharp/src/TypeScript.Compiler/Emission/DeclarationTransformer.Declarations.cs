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
    private async ValueTask<SyntaxNode> TypeAliasAsync(TypeAliasDeclarationNode node)
    {
        needsDeclare = false;
        var modifiers = Modifiers(node);
        var typeParameters = await VisitListAsync(node.TypeParameters);
        var type = await VisitAsync(node.Type) ?? F.NewKeywordTypeNode(K.AnyKeyword);
        if (ReferenceEquals(modifiers, node.Modifiers) && ReferenceEquals(typeParameters, node.TypeParameters)
            && ReferenceEquals(type, node.Type))
            return node;
        var result = Context.Clone(node);
        result.Modifiers = modifiers;
        result.TypeParameters = typeParameters;
        result.Type = type;
        return result;
    }

    private async ValueTask<SyntaxNode> InterfaceAsync(InterfaceDeclarationNode node)
    {
        var modifiers = Modifiers(node);
        var typeParameters = await VisitListAsync(node.TypeParameters);
        var heritageClauses = await VisitListAsync(node.HeritageClauses);
        var members = await VisitListAsync(node.Members);
        if (ReferenceEquals(modifiers, node.Modifiers) && ReferenceEquals(typeParameters, node.TypeParameters)
            && ReferenceEquals(heritageClauses, node.HeritageClauses) && ReferenceEquals(members, node.Members))
            return node;
        var result = Context.Clone(node);
        result.Modifiers = modifiers;
        result.TypeParameters = typeParameters;
        result.HeritageClauses = heritageClauses;
        result.Members = members;
        return result;
    }

    private async ValueTask<SyntaxNode?> FunctionAsync(FunctionDeclarationNode node)
    {
        if (await checker.IsExpandoFunctionForEmitAsync(node, Cancellation)) await ReportExpandoErrorsAsync(node);
        return await SignatureAsync(node);
    }

    private async ValueTask<SyntaxNode?> VariablesAsync(VariableStatementNode node)
    {
        if (node.DeclarationList is not VariableDeclarationListNode list) return null;
        var sourceDeclarations = list.Declarations;
        NodeList? visitedImports = null;
        NodeList? declarations;
        if (checker.Symbols.Binding(source)?.CommonJSModuleIndicator is not null && sourceDeclarations is not null)
        {
            var imports = new List<SyntaxNode>();
            var partial = new List<VariableDeclarationNode>();
            var normal = new List<SyntaxNode>();
            for (int i = 0; i < sourceDeclarations.Count; i++)
            {
                var declaration = sourceDeclarations[i];
                if (!RequireVariable(declaration)) normal.Add(declaration);
                else if (declaration is VariableDeclarationNode variable && CanTransformCjsRequireToImport(variable)) imports.Add(declaration);
                else
                {
                    // dynamic, nested and rest bindings are declared as variables, and static identifier bindings are imported
                    normal.Add(declaration);
                    if (declaration is VariableDeclarationNode partialVariable) partial.Add(partialVariable);
                }
            }
            var importNodes = new List<SyntaxNode>();
            if (imports.Count != 0)
            {
                var visited = await VisitListAsync(new(imports.ToArray()));
                if (visited is not null)
                    for (int i = 0; i < visited.Count; i++) importNodes.Add(visited[i]);
            }
            foreach (var declaration in partial)
            {
                // match visitDeclarationSubtree's @internal and visibility checks
                if (StripInternal(declaration) || await InvisibleAsync(declaration)) continue;
                if (RequireImport(declaration) is { } import) importNodes.Add(import);
            }
            visitedImports = importNodes.Count == 0 ? null : new(importNodes.ToArray());
            declarations = await VisitListAsync(normal.Count == 0 ? new NodeList([]) : new(normal.ToArray()));
        }
        else
            declarations = await VisitListAsync(sourceDeclarations);
        if (declarations is null || declarations.Count == 0) return visitedImports is { Count: > 0 } ? F.NewSyntaxList(visitedImports.AsSpan().ToArray()) : null;
        var modifiers = Modifiers(node);
        var listChanged = (list.Flags & NodeFlags.Using) != 0 || !ReferenceEquals(declarations, sourceDeclarations);
        VariableDeclarationListNode updatedList;
        if (listChanged)
        {
            updatedList = Context.Clone(list);
            updatedList.Declarations = declarations;
            if ((list.Flags & NodeFlags.Using) != 0) updatedList.Flags = NodeFlags.Const;
        }
        else updatedList = list;
        var hasImports = visitedImports is { Count: > 0 };
        if (!hasImports && ReferenceEquals(updatedList, list))
        {
            if (ReferenceEquals(modifiers, node.Modifiers)) return node;
            // Only the modifier list differs (commonly the added declare keyword). Keep the
            // original statement and let the declaration printer read the replacement modifiers
            // from the emit context instead of cloning every variable statement in the file.
            Context.SetModifiersOverride(node, modifiers);
            return node;
        }
        var result = Context.Clone(node);
        result.Modifiers = modifiers;
        result.DeclarationList = updatedList;
        return hasImports ? F.NewSyntaxList([.. visitedImports!, result]) : result;
    }

    private async ValueTask<SyntaxNode?> VariableAsync(VariableDeclarationNode node)
    {
        if (checker.Symbols.Binding(source)?.CommonJSModuleIndicator is not null && RequireVariable(node))
        {
            if (CanTransformCjsRequireToImport(node)) return RequireImport(node);
            // Declare dynamic, nested and rest bindings with their types; the remaining bindings are imported by VariablesAsync.
            return await RecreateNonCjsRequireImportableAsync(node).ConfigureAwait(false);
        }
        if (node.Name is BindingPatternNode pattern)
        {
            var stack = ArrayPool<SyntaxNode>.Shared.Rent(16);
            bool hasInitializer = false;
            int candidateCount = 0;
            try
            {
                int top = 0;
                stack[top++] = pattern;
                while (top > 0)
                {
                    var child = stack[--top];
                    if (child is BindingElementNode element)
                    {
                        if (element.Initializer is not null) hasInitializer = true;
                        if (element.Name is not (null or BindingPatternNode)) candidateCount++;
                    }
                    for (int i = child.ChildCount - 1; i >= 0; i--)
                    {
                        if (top == stack.Length)
                        {
                            var larger = ArrayPool<SyntaxNode>.Shared.Rent(stack.Length * 2);
                            Array.Copy(stack, larger, top);
                            ArrayPool<SyntaxNode>.Shared.Return(stack, clearArray: true);
                            stack = larger;
                        }
                        stack[top++] = child.GetChild(i);
                    }
                }
                if (hasInitializer)
                {
                    if (candidateCount == 0) return null;
                    var results = new SyntaxNode[candidateCount];
                    int count = 0;
                    top = 0;
                    stack[top++] = pattern;
                    while (top > 0)
                    {
                        var child = stack[--top];
                        if (child is BindingElementNode element && element.Name is not (null or BindingPatternNode) && await BindingVisibleAsync(element))
                            results[count++] = F.NewVariableDeclaration(element.Name, null, await EnsureTypeAsync(element), null);
                        for (int i = child.ChildCount - 1; i >= 0; i--)
                        {
                            if (top == stack.Length)
                            {
                                var larger = ArrayPool<SyntaxNode>.Shared.Rent(stack.Length * 2);
                                Array.Copy(stack, larger, top);
                                ArrayPool<SyntaxNode>.Shared.Return(stack, clearArray: true);
                                stack = larger;
                            }
                            stack[top++] = child.GetChild(i);
                        }
                    }
                    if (count == 0) return null;
                    if (count != results.Length) Array.Resize(ref results, count);
                    return F.NewSyntaxList(results);
                }
            }
            finally { ArrayPool<SyntaxNode>.Shared.Return(stack, clearArray: true); }
        }
        suppressDiagnostics = true;
        var name = node.Name is IdentifierNode ? node.Name : await BindingNameAsync(node.Name);
        var type = await EnsureTypeAsync(node);
        var initializer = await InitializerAsync(node);
        if (node.ExclamationToken is null && ReferenceEquals(name, node.Name) && ReferenceEquals(type, node.Type)
            && (ReferenceEquals(initializer, node.Initializer) || initializer is null))
        {
            if (initializer is null && node.Initializer is not null)
                Context.SetOmitInitializer(node);
            return node;
        }
        var result = Context.Clone(node);
        result.Name = name;
        result.ExclamationToken = null;
        result.Type = type;
        result.Initializer = initializer;
        return result;
    }

    private async ValueTask<SyntaxNode> EnumAsync(EnumDeclarationNode node)
    {
        var sourceMembers = node.Members;
        var members = new SyntaxNode[sourceMembers?.Count ?? 0];
        int memberCount = 0;
        if (sourceMembers is not null)
            for (int i = 0; i < sourceMembers.Count; i++)
            {
                if (sourceMembers[i] is not EnumMemberNode member) continue;
                if (StripInternal(member)) continue;
                var value = await checker.GetEnumMemberValueForEmitAsync(member, Cancellation);
                if (options.IsolatedDeclarations == true && member.Initializer is not null && value.HasExternalReferences && member.Name is not ComputedPropertyNameNode)
                    Report(member, Messages.Enum_member_initializers_must_be_computable_without_references_to_external_symbols_with_isolatedDeclarations);
                var updated = Context.Clone(member);
                updated.Initializer = Context.ConstantExpression(value.Value);
                members[memberCount++] = updated;
            }
        if (memberCount != members.Length) Array.Resize(ref members, memberCount);
        var result = Context.Clone(node);
        result.Modifiers = Modifiers(node);
        result.Members = new(members);
        return result;
    }

    private async ValueTask<SyntaxNode> ModuleAsync(ModuleDeclarationNode node)
    {
        var result = Context.Clone(node);
        result.Modifiers = Modifiers(node);
        needsDeclare = false;
        if (node.Keyword != K.GlobalKeyword && node.Name is not StringLiteralNode) result.Keyword = K.NamespaceKeyword;
        result.Attributes = (TypeLiteralNode?)await VisitAsync(node.Attributes);
        if (node.Body is ModuleBlockNode block)
        {
            var saved = (needsScopeMarker, hasScopeMarker);
            try
            {
                needsScopeMarker = hasScopeMarker = false;
                var statements = await ReplaceLateAsync(await VisitListAsync(block.Statements));
                if ((node.Flags & NodeFlags.Ambient) != 0) needsScopeMarker = false;
                bool hasExport = false;
                if (statements is not null)
                    for (int i = 0; i < statements.Count; i++)
                        if (statements[i] is ExportDeclarationNode or ExportAssignmentNode) { hasExport = true; break; }
                if ((node.Flags & NodeFlags.Reparsed) == 0 && node.Keyword != K.GlobalKeyword && !hasScopeMarker && !hasExport)
                {
                    if (needsScopeMarker)
                        statements = new([.. statements ?? new([]), ModuleUtilities.EmptyExport(F)]);
                    else
                    {
                        var sourceStatements = statements ?? new NodeList([]);
                        var stripped = new SyntaxNode[sourceStatements.Count];
                        for (int i = 0; i < stripped.Length; i++)
                            stripped[i] = StripExport(sourceStatements[i]);
                        statements = new(stripped, statements?.Pos ?? -1, statements?.End ?? -1);
                    }
                }
                var updatedBlock = Context.Clone(block);
                updatedBlock.Statements = statements;
                result.Body = updatedBlock;
            }
            finally { (needsScopeMarker, hasScopeMarker) = saved; }
        }
        else if (node.Body is { } inner)
        {
            await VisitAsync(inner);
            lateStatements.Remove(Context.MostOriginal(inner), out var body);
            result.Body = body;
        }
        return result;
    }

    private SyntaxNode StripExport(SyntaxNode node)
    {
        if (node is ImportEqualsDeclarationNode || node is not IModifiedNode || (CombinedFlags(node) & ModifierFlags.Default) != 0
            || !SemanticSyntax.HasModifier(node, K.ExportKeyword)) return node;
        var result = Context.Clone(node);
        ((IModifiedNode)result).Modifiers = FromModifierFlags(CombinedFlags(node) & ~ModifierFlags.Export);
        return result;
    }

    private async ValueTask<NodeList> ClassMembersAsync(SyntaxNode node, NodeList? members)
    {
        ConstructorDeclarationNode? constructor = null;
        if (members is not null)
            for (int i = 0; i < members.Count; i++)
                if (members[i] is ConstructorDeclarationNode candidate && candidate.Body is not null)
                {
                    constructor = candidate;
                    break;
                }
        int propertyCount = 0;
        if (constructor?.Parameters is { } countParameters)
            for (int i = 0; i < countParameters.Count; i++)
            {
                var parameter = (ParameterDeclarationNode)countParameters[i];
                if ((CombinedFlags(parameter) & ModifierFlags.ParameterPropertyModifier) == 0 || StripInternal(parameter)) continue;
                if (parameter.Name is IdentifierNode) propertyCount++;
                else if (parameter.Name is BindingPatternNode pattern)
                    foreach (var child in pattern.DescendantsAndSelf())
                        if (child is BindingElementNode { Name: IdentifierNode }) propertyCount++;
            }
        var properties = new SyntaxNode[propertyCount];
        int propertyIndex = 0;
        var saved = tracker.Diagnostic;
        try
        {
            if (constructor?.Parameters is { } constructorParameters)
                for (int i = 0; i < constructorParameters.Count; i++)
                {
                    var parameter = constructorParameters[i];
                    if ((CombinedFlags(parameter) & ModifierFlags.ParameterPropertyModifier) == 0 || StripInternal(parameter)) continue;
                    var p = (ParameterDeclarationNode)parameter;
                    tracker.Diagnostic = new(p, null);
                    if (p.Name is IdentifierNode)
                        properties[propertyIndex++] = Located(F.NewPropertyDeclaration(Modifiers(p), p.Name, p.QuestionToken, await EnsureTypeAsync(p), await InitializerAsync(p)), p);
                    else if (p.Name is BindingPatternNode pattern)
                        foreach (var child in pattern.DescendantsAndSelf())
                            if (child is BindingElementNode element && element.Name is IdentifierNode)
                                properties[propertyIndex++] = F.NewPropertyDeclaration(Modifiers(p), element.Name, p.QuestionToken, await EnsureTypeAsync(element), await InitializerAsync(element));
                }
        }
        finally { tracker.Diagnostic = saved; }
        bool hasPrivateName = false;
        if (members is not null)
            for (int i = 0; i < members.Count; i++)
                if (SemanticSyntax.Name(members[i]) is PrivateIdentifierNode) { hasPrivateName = true; break; }
        var indexes = await checker.CreateLateBoundIndexesForEmitAsync(node, enclosing, Context, BuilderFlags, tracker, InternalFlags, Cancellation);
        await FlushInferenceAsync();
        IReadOnlyList<SyntaxNode>? extra = (node.Flags & NodeFlags.JavaScriptFile) != 0
            ? await ThisPropertiesAsync(node, members) : null;
        var visited = await VisitListAsync(members);
        int resultCount = (hasPrivateName ? 1 : 0) + (indexes?.Count ?? 0) + properties.Length + (extra?.Count ?? 0) + (visited?.Count ?? 0);
        if (resultCount == 0) return new NodeList([]);
        var result = new SyntaxNode[resultCount];
        int index = 0;
        if (hasPrivateName)
            result[index++] = F.NewPropertyDeclaration(null, F.NewPrivateIdentifier("#private"u8), null, null, null);
        if (indexes is not null)
            for (int i = 0; i < indexes.Count; i++) result[index++] = indexes[i];
        for (int i = 0; i < properties.Length; i++) result[index++] = properties[i];
        if (extra is not null)
            for (int i = 0; i < extra.Count; i++) result[index++] = extra[i];
        if (visited is not null)
            for (int i = 0; i < visited.Count; i++) result[index++] = visited[i];
        return new(result);
    }

    private async ValueTask<SyntaxNode> ClassAsync(ClassDeclarationNode node)
    {
        tracker.ErrorName = node.Name;
        tracker.PushErrorFallbackNode(node);
        try
        {
            var result = Context.Clone(node);
            result.Modifiers = Modifiers(node);
            result.TypeParameters = await TypeParametersAsync(node, node.TypeParameters);
            result.Members = await ClassMembersAsync(node, node.Members);
            HeritageClauseNode? extendsClause = null;
            if (node.HeritageClauses is { } heritageClauses)
                for (int i = 0; i < heritageClauses.Count; i++)
                    if (heritageClauses[i] is HeritageClauseNode clause && clause.Token == K.ExtendsKeyword)
                    {
                        extendsClause = clause;
                        break;
                    }
            if ((extendsClause?.Types is { Count: > 0 } extendsTypes ? extendsTypes[0] : null) is ExpressionWithTypeArgumentsNode { Expression: { } expression } baseType
                && !ConstantEvaluator.EntityName(expression) && expression.Kind != K.NullKeyword)
            {
                tracker.ReportInferenceFallback(expression);
                var name = Context.NewUniqueName(Utf8String.FromString((node.Name?.Text.ToString() ?? "default") + "_base"), new(GeneratedIdentifierFlags.Optimistic));
                tracker.Diagnostic = new(null, _ => new(baseType, Messages.X_extends_clause_of_exported_class_0_has_or_is_using_private_name_1, node.Name));
                var type = await checker.CreateExpressionTypeForEmitAsync(expression, node, Context, BuilderFlags, tracker, InternalFlags, Cancellation);
                await FlushInferenceAsync();
                var statement = F.NewVariableStatement(needsDeclare ? new([F.NewToken(K.DeclareKeyword)]) : null,
                    F.NewVariableDeclarationList(new([F.NewVariableDeclaration(name, null, type, null)]), NodeFlags.Const));
                var updatedBase = Context.Clone(baseType);
                updatedBase.Expression = name;
                updatedBase.TypeArguments = await VisitListAsync(baseType.TypeArguments);
                var updatedExtends = Context.Clone(extendsClause!);
                updatedExtends.Types = new([updatedBase]);
                result.HeritageClauses = new([updatedExtends, .. await VisitListAsync(node.HeritageClauses) ?? new([])]);
                return F.NewSyntaxList([statement, result]);
            }
            result.HeritageClauses = await VisitListAsync(node.HeritageClauses);
            return result;
        }
        finally { tracker.PopErrorFallbackNode(); }
    }

    private async ValueTask<SyntaxNode> ClassExpressionAsync(ClassExpressionNode node, IdentifierNode name, NodeList? modifiers)
    {
        var saved = (enclosing, classExpression);
        try
        {
            enclosing = node; classExpression = true;
            var members = await ClassMembersAsync(node, node.Members);
            return F.NewClassDeclaration(modifiers, name, await TypeParametersAsync(node, node.TypeParameters), await VisitListAsync(node.HeritageClauses), members);
        }
        finally { (enclosing, classExpression) = saved; }
    }

    private async ValueTask<SyntaxNode?> ImportEqualsAsync(ImportEqualsDeclarationNode node)
    {
        if (!await checker.IsDeclarationVisibleAsync(node, Cancellation)) return null;
        if (node.ModuleReference is ExternalModuleReferenceNode external)
        {
            hasModuleIndicator = true;
            var updatedExpression = RewriteModuleSpecifier(external.Expression);
            if (!ReferenceEquals(updatedExpression, external.Expression))
            {
                var updatedReference = Context.Clone(external);
                updatedReference.Expression = updatedExpression;
                var updatedNode = Context.Clone(node);
                updatedNode.ModuleReference = updatedReference;
                return updatedNode;
            }
        }
        else if (node.ModuleReference is { } reference)
        {
            var saved = tracker.Diagnostic;
            try { tracker.Diagnostic = new(node, null); await CheckEntityAsync(reference); }
            finally { tracker.Diagnostic = saved; }
        }
        return node;
    }

    private async ValueTask<SyntaxNode?> ImportAsync(ImportDeclarationNode node)
    {
        var clause = node.ImportClause;
        ImportClauseNode? updatedClause = null;
        if (clause is not null)
        {
            var name = clause.Name is not null && await checker.IsDeclarationVisibleAsync(clause, Cancellation) ? clause.Name : null;
            SyntaxNode? bindings = null;
            if (clause.NamedBindings is NamespaceImportNode space && await checker.IsDeclarationVisibleAsync(space, Cancellation)) bindings = space;
            else if (clause.NamedBindings is NamedImportsNode imports)
            {
                if (imports.Elements is { Count: > 0 } importElements)
                {
                    var elements = new SyntaxNode[importElements.Count];
                    int elementCount = 0;
                    for (int i = 0; i < importElements.Count; i++)
                    {
                        var element = importElements[i];
                        if (await checker.IsDeclarationVisibleAsync(element, Cancellation)) elements[elementCount++] = element;
                    }
                    if (elementCount > 0)
                    {
                        if (elementCount != elements.Length) Array.Resize(ref elements, elementCount);
                        var updated = Context.Clone(imports);
                        updated.Elements = new(elements);
                        bindings = updated;
                    }
                }
            }
            if (name is not null || bindings is not null)
            {
                updatedClause = Context.Clone(clause);
                updatedClause.Name = name; updatedClause.NamedBindings = bindings;
                if (updatedClause.PhaseModifier == K.DeferKeyword) updatedClause.PhaseModifier = K.Unknown;
            }
            else
            {
                if (clause.NamedBindings is not NamedImportsNode || !await checker.IsImportRequiredByAugmentationAsync(node, Cancellation)) return null;
                if (options.IsolatedDeclarations == true)
                    Report(node, Messages.Declaration_emit_for_this_file_requires_preserving_this_import_for_augmentations_This_is_not_supported_with_isolatedDeclarations);
            }
        }
        hasModuleIndicator = true;
        return F.Update(node, F.NewImportDeclaration(K.ImportDeclaration, node.Modifiers, updatedClause,
            RewriteModuleSpecifier(node.ModuleSpecifier), node.Attributes));
    }

    private async ValueTask<SyntaxNode?> ExportAssignmentAsync(SyntaxNode input, SyntaxNode assignment, SyntaxNode expression, bool exportEquals)
    {
        if (StripInternal(input)) return null;
        if (input.Parent is SourceFileNode) hasModuleIndicator = true;
        hasScopeMarker = true;
        if (expression is IdentifierNode && input.Parent is SourceFileNode or ModuleBlockNode)
        {
            var exportAssignment = Located(F.NewExportAssignment(null, exportEquals, null, expression), input);
            Context.SetSourceMapRange(exportAssignment, new(input.Pos, input.End));
            return exportAssignment;
        }
        var unwrapped = Unwrap(expression);
        if (exportEquals && (source.Flags & NodeFlags.JavaScriptFile) != 0)
            while (unwrapped is BinaryExpressionNode { OperatorToken.Kind: K.EqualsToken, Right: { } assigned }) unwrapped = Unwrap(assigned);
        var nameText = unwrapped is PropertyAccessExpressionNode ? Utf8String.Empty : SemanticSyntax.Name(unwrapped) is IdentifierNode declarationName ? declarationName.Text
            : unwrapped is IdentifierNode identifier ? identifier.Text : Utf8String.Empty;
        IdentifierNode name;
        if (nameText.Length != 0 && nameText != "default"u8)
            name = await checker.IsNameResolvableForEmitAsync(enclosing, nameText, Cancellation)
                ? Context.NewUniqueName(nameText, new(GeneratedIdentifierFlags.Optimistic)) : F.NewIdentifier(nameText);
        else name = Context.NewUniqueName(exportEquals && (source.Flags & NodeFlags.JavaScriptFile) != 0 ? "_exports"u8 : "_default"u8, new(GeneratedIdentifierFlags.Optimistic));
        cjsAssignmentName = name;
        var modifiers = needsDeclare ? new NodeList([F.NewToken(K.DeclareKeyword)]) : null;
        var saved = SaveContext();
        tracker.PushErrorFallbackNode(assignment);
        try
        {
            tracker.Diagnostic = new(null, _ => new(input, Messages.Default_export_of_the_module_has_or_is_using_private_name_0));
            if (unwrapped is ClassExpressionNode type)
            {
                var declaration = Located(await ClassExpressionAsync(type, name, modifiers), input);
                var export = F.NewExportAssignment(null, exportEquals, null, name);
                Context.SetSourceMapRange(export, new(input.Pos, input.End));
                Context.AddFlags(export, EmitFlags.NoComments);
                return F.NewSyntaxList([export, declaration]);
            }
            if (unwrapped.HasFunctionSignature)
            {
                var declaration = Located(await PromoteFunctionAsync(unwrapped, name, modifiers, (assignment as ITypedNode)?.Type), input);
                var export = F.NewExportAssignment(null, exportEquals, null, name);
                Context.SetSourceMapRange(export, new(input.Pos, input.End));
                Context.AddFlags(export, EmitFlags.NoComments);
                return F.NewSyntaxList([export, declaration]);
            }
            var initializer = Primitive(unwrapped) ? await checker.CreateLiteralConstForEmitAsync(assignment, Context, Cancellation) : null;
            var inferredType = initializer is null ? await EnsureTypeAsync(assignment) : null;
            var statement = Located(F.NewVariableStatement(modifiers,
                F.NewVariableDeclarationList(new([F.NewVariableDeclaration(name, null, inferredType, initializer)]), NodeFlags.Const)), input);
            var exportAssignmentResult = F.NewExportAssignment(null, exportEquals, null, name);
            Context.SetSourceMapRange(exportAssignmentResult, new(input.Pos, input.End));
            return F.NewSyntaxList([statement, exportAssignmentResult]);
        }
        finally { tracker.PopErrorFallbackNode(); RestoreContext(saved); }
    }

    private async ValueTask<SyntaxNode> PromoteFunctionAsync(SyntaxNode node, IdentifierNode name, NodeList? modifiers, SyntaxNode? fullSignature)
    {
        var signature = (IFunctionSignature)node;
        fullSignature = (node as IFullSignatureNode)?.FullSignature ?? fullSignature;
        if (fullSignature is not null)
            return F.NewVariableStatement(modifiers, F.NewVariableDeclarationList(new([F.NewVariableDeclaration(name, null, await VisitAsync(fullSignature), null)]), NodeFlags.Const));
        return F.NewFunctionDeclaration(modifiers, null, name, await TypeParametersAsync(node, signature.TypeParameters),
            await ParametersAsync(node, signature.Parameters), await EnsureTypeAsync(node), null, null);
    }
}
