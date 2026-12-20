using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Semantics;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Emission;

internal sealed partial class DeclarationTransformer : SyntaxRewriter
{
    private readonly Checker checker;
    private readonly CompilerOptions options;
    private readonly Utf8String declarationFilePath;
    private readonly DeclarationSymbolTracker tracker;
    private readonly Dictionary<SyntaxNode, SyntaxNode?> lateStatements = [];
    private readonly List<(SyntaxNode Node, int DiagnosticIndex)> inferenceFallbacks = [];
    private SourceFileNode source = null!;
    private SyntaxNode enclosing = null!;
    private bool needsDeclare, needsScopeMarker, hasScopeMarker, hasModuleIndicator, suppressDiagnostics, classExpression;
    private NodeFactory F => Context.Factory;
    private const NodeBuilderFlags BuilderFlags = NodeBuilderFlags.MultilineObjectLiterals | NodeBuilderFlags.WriteClassExpressionAsTypeLiteral
        | NodeBuilderFlags.UseTypeOfFunction | NodeBuilderFlags.UseStructuralFallback | NodeBuilderFlags.AllowEmptyTuple
        | NodeBuilderFlags.GenerateNamesForShadowedTypeParams | NodeBuilderFlags.NoTruncation;
    private const NodeBuilderInternalFlags InternalFlags = NodeBuilderInternalFlags.AllowUnresolvedNames;
    private NodeBuilderFlags CurrentBuilderFlags => classExpression ? BuilderFlags & ~NodeBuilderFlags.WriteClassExpressionAsTypeLiteral : BuilderFlags;
    internal IReadOnlyList<Diagnostic> Diagnostics => tracker.Diagnostics;

    internal DeclarationTransformer(EmitContext context, Checker checker, CompilerOptions options, CancellationToken cancellation = default,
        Utf8String declarationFilePath = default)
        : base(context, cancellation)
    {
        this.checker = checker;
        this.options = options;
        this.declarationFilePath = declarationFilePath;
        tracker = new(QueueInferenceFallback);
    }

    protected override ValueTask<SyntaxNode?> VisitNodeAsync(SyntaxNode node)
    {
        // Keyword types are leaves with no visibility check or transformation; skipping the subtree
        // pipeline for them removes async frames and context saves for every primitive annotation.
        if (node is KeywordTypeNode && options.StripInternal != true)
            return ValueTask.FromResult<SyntaxNode?>(node);
        return node switch
        {
            SourceFileNode file => SourceAsync(file),
            ExportDeclarationNode export => ExportAsync(export),
            NamespaceExportDeclarationNode export => ValueTask.FromResult<SyntaxNode?>(StripInternal(export) ? null : export),
            ExportAssignmentNode export => ExportAssignmentAsync(export, export, export.Expression!, export.IsExportEquals),
            _ when LateStatement(node) => DeferAsync(node),
            _ when TypeNodeFlow.Statement(node) => ValueTask.FromResult<SyntaxNode?>(null),
            _ => SubtreeAsync(node)
        };
    }

    protected override ValueTask<NodeList?> VisitParametersAsync(NodeList? nodes) => VisitListAsync(nodes);
    protected override ValueTask<SyntaxNode?> VisitFunctionBodyAsync(SyntaxNode? node) => ValueTask.FromResult<SyntaxNode?>(null);

    private async ValueTask<SyntaxNode?> SourceAsync(SourceFileNode file)
    {
        if (file.IsDeclarationFile) return file;
        source = file; enclosing = file;
        needsDeclare = true;
        needsScopeMarker = hasScopeMarker = hasModuleIndicator = suppressDiagnostics = classExpression = false;
        lateStatements.Clear();
        if (file.Statements is { Count: > 0 } topLevelStatements)
            lateStatements.EnsureCapacity(topLevelStatements.Count);
        tracker.LateStatements.Clear(); tracker.Diagnostics.Clear(); inferenceFallbacks.Clear();
        expandoHosts.Clear(); expandoMembers.Clear(); deferredExpandos.Clear(); witnessedExports.Clear(); cjsExports.Clear();
        cjsAssignment = null; cjsAssignmentName = null;
        tracker.Diagnostic = default; tracker.ErrorName = null;
        await checker.PrecalculateDeclarationEmitVisibilityAsync((SourceFileNode)Context.MostOriginal(file), Cancellation);
        try
        {
            await CollectAssignmentsAsync(file);
            var statements = await ReplaceLateAsync(await VisitListAsync(file.Statements));
            if (cjsAssignment is not null || cjsExports.Count != 0)
            {
                int total = cjsAssignment is null ? 0 : PartCount(cjsAssignment);
                for (int i = 0; i < cjsExports.Count; i++) total += PartCount(cjsExports[i]);
                total += statements?.Count ?? 0;
                var combined = new SyntaxNode[total];
                int index = 0;
                if (cjsAssignment is not null) index = CopyParts(cjsAssignment, combined, index);
                for (int i = 0; i < cjsExports.Count; i++) index = CopyParts(cjsExports[i], combined, index);
                if (statements is not null)
                    for (int i = 0; i < statements.Count; i++) combined[index++] = statements[i];
                statements = new(combined, statements?.Pos ?? -1, statements?.End ?? -1);
            }
            if ((file.Flags & NodeFlags.JavaScriptFile) != 0 && checker.Symbols.Binding(file)?.Symbol?.Exports.GetValueOrDefault("export="u8) is { Declarations.Length: > 1 } exportEquals)
                foreach (var declaration in exportEquals.Declarations)
                    Report(declaration, Messages.Multiple_module_exports_assignments_cannot_be_serialized_for_declaration_emit);
            if ((file.ExternalModuleIndicator is not null || checker.Symbols.Binding(file)?.CommonJSModuleIndicator is not null)
                && (!hasModuleIndicator || needsScopeMarker && !hasScopeMarker))
                statements = new([.. statements ?? new([]), ModuleUtilities.EmptyExport(F)], statements?.Pos ?? -1, statements?.End ?? -1);
            var result = Context.Clone(file);
            result.Statements = statements;
            result.IsDeclarationFile = true;
            result.ReferencedFiles = References(file);
            result.TypeReferenceDirectives = CopyReferenceDirectives(file.TypeReferenceDirectives);
            result.LibReferenceDirectives = CopyReferenceDirectives(file.LibReferenceDirectives);
            await FlushInferenceAsync();
            return result;
        }
        finally { source = null!; enclosing = null!; tracker.Diagnostic = default; tracker.ErrorName = null; }
    }

    private ValueTask<SyntaxNode?> ExportAsync(ExportDeclarationNode node)
    {
        if (StripInternal(node)) return ValueTask.FromResult<SyntaxNode?>(null);
        if (node.Parent is SourceFileNode) hasModuleIndicator = true;
        hasScopeMarker = true;
        if (node.ModuleSpecifier is { } specifier)
        {
            var updatedSpecifier = RewriteModuleSpecifier(specifier);
            if (!ReferenceEquals(updatedSpecifier, specifier))
            {
                var updated = Context.Clone(node);
                updated.ModuleSpecifier = updatedSpecifier;
                return ValueTask.FromResult<SyntaxNode?>(updated);
            }
        }
        return ValueTask.FromResult<SyntaxNode?>(node);
    }

    private SyntaxNode? RewriteModuleSpecifier(SyntaxNode? input)
    {
        if (input is not StringLiteralNode literal || options.RewriteRelativeImportExtensions != true
            || Context.Program is not { } program)
            return input;
        bool caseSensitive = program.UseCaseSensitiveFileNames;
        var rewrites = ContentMapperRewrites.ForImport(program.ContentMapperExtensionRewrites, source.FileName,
            literal.Text, program.ContentMapperExtensionForFileName, caseSensitive);
        if (!ContentMapperRewrites.ShouldRewriteExtension(literal.Text, rewrites, caseSensitive))
            return input;
        if (!ContentMapperRewrites.TryFind(rewrites, literal.Text, caseSensitive, out var rewrite)
            || ContentMapperRewrites.IsIdentity(rewrite, caseSensitive))
            return input;
        var result = F.NewStringLiteral(
            Utf8String.Concat(literal.Text[..(literal.Text.Length - rewrite.Source.Length)], rewrite.Target), literal.TokenFlags);
        Context.SetOriginal(result, literal);
        Context.AssignCommentAndSourceMapRanges(result, literal);
        return result;
    }

    private async ValueTask<SyntaxNode?> DeferAsync(SyntaxNode node)
    {
        if (StripInternal(node)) return null;
        var original = Context.MostOriginal(node);
        if (!lateStatements.ContainsKey(original)) lateStatements[original] = await TopLevelAsync(node);
        return node;
    }

    private async ValueTask<NodeList?> ReplaceLateAsync(NodeList? statements)
    {
        while (tracker.LateStatements.Count != 0)
        {
            Cancellation.ThrowIfCancellationRequested();
            var next = tracker.LateStatements[0];
            tracker.LateStatements.RemoveAt(0);
            var saved = needsDeclare;
            try { needsDeclare = next.Parent is SourceFileNode; lateStatements[Context.MostOriginal(next)] = await TopLevelAsync(next); }
            finally { needsDeclare = saved; }
        }
        if (statements is null) return null;
        int outputCount = 0;
        for (int i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            if (!LateStatement(statement)) { outputCount++; continue; }
            var original = Context.MostOriginal(statement);
            if (!lateStatements.TryGetValue(original, out var replacement)) { outputCount++; continue; }
            if (replacement is null) continue;
            outputCount += PartCount(replacement);
        }
        if (outputCount == 0)
            return new NodeList([], statements.Pos, statements.End);
        var results = new SyntaxNode[outputCount];
        int output = 0;
        for (int i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            if (!LateStatement(statement)) { results[output++] = statement; continue; }
            var original = Context.MostOriginal(statement);
            if (!lateStatements.Remove(original, out var replacement)) { results[output++] = statement; continue; }
            if (replacement is null) continue;
            if (replacement is SyntaxListNode list)
            {
                var children = list.Children;
                for (int j = 0; j < children.Length; j++)
                {
                    var part = children[j];
                    needsScopeMarker |= part is not (ImportDeclarationNode or ImportEqualsDeclarationNode or ExportDeclarationNode or ExportAssignmentNode)
                        && !SemanticSyntax.HasModifier(part, K.ExportKeyword) && part is not ModuleDeclarationNode { Name: StringLiteralNode }
                        && part is not ModuleDeclarationNode { Keyword: K.GlobalKeyword };
                    hasModuleIndicator |= statement.Parent is SourceFileNode && ModuleUtilities.IsIndicator(part);
                    results[output++] = part;
                }
            }
            else
            {
                var part = replacement;
                needsScopeMarker |= part is not (ImportDeclarationNode or ImportEqualsDeclarationNode or ExportDeclarationNode or ExportAssignmentNode)
                    && !SemanticSyntax.HasModifier(part, K.ExportKeyword) && part is not ModuleDeclarationNode { Name: StringLiteralNode }
                    && part is not ModuleDeclarationNode { Keyword: K.GlobalKeyword };
                hasModuleIndicator |= statement.Parent is SourceFileNode && ModuleUtilities.IsIndicator(part);
                results[output++] = part;
            }
        }
        return new(results, statements.Pos, statements.End);
    }

    private static int PartCount(SyntaxNode node) => node is SyntaxListNode list ? list.Children.Length : 1;

    private static int CopyParts(SyntaxNode node, SyntaxNode[] destination, int index)
    {
        if (node is SyntaxListNode list)
        {
            var children = list.Children;
            Array.Copy(children, 0, destination, index, children.Length);
            return index + children.Length;
        }
        destination[index] = node;
        return index + 1;
    }

    private async ValueTask<SyntaxNode?> TopLevelAsync(SyntaxNode node)
    {
        tracker.LateStatements.RemoveAll(candidate => candidate == node);
        if (StripInternal(node)) return null;
        if (node is ImportDeclarationNode import) return await ImportAsync(import);
        if (node is ImportEqualsDeclarationNode alias) return await ImportEqualsAsync(alias);
        if (await InvisibleAsync(node) || node.HasFunctionSignature && await checker.IsImplementationOfOverloadAsync(node, Cancellation)) return null;
        var original = Context.MostOriginal(node);
        if (expandoHosts.ContainsKey(original) || deferredExpandos.ContainsKey(original)) return await FullExpandoAsync(original);
        var saved = SaveContext();
        try
        {
            if (Enclosing(node)) enclosing = node;
            SetDiagnosticContext(node, force: true);
            return node switch
            {
                TypeAliasDeclarationNode type => await TypeAliasAsync(type),
                InterfaceDeclarationNode type => await InterfaceAsync(type),
                FunctionDeclarationNode function => await FunctionAsync(function),
                ModuleDeclarationNode module => await ModuleAsync(module),
                ClassDeclarationNode type => await ClassAsync(type),
                VariableStatementNode variables => await VariablesAsync(variables),
                EnumDeclarationNode enumeration => await EnumAsync(enumeration),
                _ => throw new InvalidOperationException($"Unhandled declaration statement: {node.Kind}")
            };
        }
        finally { RestoreContext(saved); }
    }

    private async ValueTask<SyntaxNode?> SubtreeAsync(SyntaxNode node)
    {
        if (StripInternal(node) || await InvisibleAsync(node) || node is SemicolonClassElementNode) return null;
        if (SemanticSyntax.Name(node) is ComputedPropertyNameNode { Expression: { } expression } && !LiteralName(expression))
        {
            if (options.IsolatedDeclarations == true)
            {
                if (!await checker.IsGlobalSymbolObjectReferenceAsync(expression, Cancellation))
                {
                    if (node.Parent is ClassDeclarationNode or ObjectLiteralExpressionNode)
                    {
                        Report(node, Messages.Computed_property_names_on_class_or_object_literals_cannot_be_inferred_with_isolatedDeclarations);
                        return null;
                    }
                    if (node.Parent is InterfaceDeclarationNode or TypeLiteralNode && !ConstantEvaluator.EntityName(expression))
                    {
                        Report(node, Messages.Computed_properties_must_be_number_or_string_literals_variables_or_dotted_expressions_with_isolatedDeclarations);
                        return null;
                    }
                }
            }
            else if (!await checker.IsLateBoundDeclarationAsync(node, Cancellation) || !ConstantEvaluator.EntityName(expression)) return null;
        }
        if (node.HasFunctionSignature && await checker.IsImplementationOfOverloadAsync(node, Cancellation)) return null;
        var saved = SaveContext();
        try
        {
            if (Enclosing(node)) enclosing = node;
            SetDiagnosticContext(node);
            if (node is TypeLiteralNode or MappedTypeNode && node.Parent is not TypeAliasDeclarationNode) suppressDiagnostics = true;
            var result = await SubtreeWorkerAsync(node);
            if (result is not null && CanDiagnose(node) && SemanticSyntax.Name(node) is ComputedPropertyNameNode { Expression: { } name } && !LiteralName(name))
                await CheckNameAsync(node, name);
            return result;
        }
        finally { RestoreContext(saved); }
    }

    private (SyntaxNode Enclosing, DeclarationSymbolTracker.DiagnosticContext Diagnostic, SyntaxNode? Name, bool Suppress, bool Declare) SaveContext() =>
        (enclosing, tracker.Diagnostic, tracker.ErrorName, suppressDiagnostics, needsDeclare);
    private void RestoreContext((SyntaxNode Enclosing, DeclarationSymbolTracker.DiagnosticContext Diagnostic, SyntaxNode? Name, bool Suppress, bool Declare) saved) =>
        (enclosing, tracker.Diagnostic, tracker.ErrorName, suppressDiagnostics, needsDeclare) = saved;
    private void SetDiagnosticContext(SyntaxNode node, bool force = false)
    {
        if (CanDiagnose(node) && (force || !suppressDiagnostics)) tracker.Diagnostic = new(node, null);
    }
    private async ValueTask CheckNameAsync(SyntaxNode node, SyntaxNode name)
    {
        var saved = SaveContext();
        try
        {
            if (!suppressDiagnostics) tracker.Diagnostic = new(node, null, true);
            tracker.ErrorName = SemanticSyntax.Name(node);
            await CheckEntityAsync(name);
        }
        finally { RestoreContext(saved); }
    }
    private async ValueTask CheckEntityAsync(SyntaxNode name) => tracker.HandleAccessibility(await checker.GetEntityNameVisibilityAsync(name, enclosing, Cancellation));
    private void Report(SyntaxNode node, DiagnosticMessage message, params Utf8String[] arguments) => tracker.Diagnostics.Add(CheckerDiagnostic.Create(node, message, arguments));
    private void QueueInferenceFallback(SyntaxNode node)
    {
        if (options.IsolatedDeclarations == true) inferenceFallbacks.Add((node, tracker.Diagnostics.Count));
    }
    private async ValueTask FlushInferenceAsync()
    {
        var pending = inferenceFallbacks.ToArray();
        inferenceFallbacks.Clear();
        int inserted = 0;
        foreach (var (node, index) in pending)
        {
            if (SemanticSyntax.Source(node) != source) continue;
            int start = tracker.Diagnostics.Count;
            if (await checker.IsExpandoFunctionForEmitAsync(node, Cancellation)) await ReportExpandoErrorsAsync(node);
            if (!await ChildOfExpandoAsync(node)) tracker.Diagnostics.Add(await IsolatedDeclarationDiagnostics.CreateAsync(node, checker, Cancellation));
            var diagnostics = tracker.Diagnostics.GetRange(start, tracker.Diagnostics.Count - start);
            tracker.Diagnostics.RemoveRange(start, diagnostics.Count);
            tracker.Diagnostics.InsertRange(index + inserted, diagnostics);
            inserted += diagnostics.Count;
        }
    }
    private static bool LateStatement(SyntaxNode node) => node is FunctionDeclarationNode or ModuleDeclarationNode or ImportEqualsDeclarationNode
        or InterfaceDeclarationNode or ClassDeclarationNode or TypeAliasDeclarationNode or EnumDeclarationNode or VariableStatementNode or ImportDeclarationNode;
    private static bool Enclosing(SyntaxNode node) => node is SourceFileNode or TypeAliasDeclarationNode or ModuleDeclarationNode or ClassDeclarationNode
        or InterfaceDeclarationNode or IndexSignatureDeclarationNode or MappedTypeNode or VariableDeclarationNode || node.HasFunctionSignature;
    private static bool CanDiagnose(SyntaxNode node) => node is VariableDeclarationNode or PropertyDeclarationNode or PropertySignatureDeclarationNode
        or BindingElementNode or GetAccessorDeclarationNode or SetAccessorDeclarationNode or ConstructSignatureDeclarationNode or CallSignatureDeclarationNode
        or MethodDeclarationNode or MethodSignatureDeclarationNode or FunctionDeclarationNode or ParameterDeclarationNode or TypeParameterDeclarationNode
        or ExpressionWithTypeArgumentsNode
        || node is TypeReferenceNode && node.Parent is HeritageClauseNode && node.Parent.Parent is not ClassExpressionNode
        || node is ImportEqualsDeclarationNode or TypeAliasDeclarationNode or ConstructorDeclarationNode or IndexSignatureDeclarationNode
        or PropertyAccessExpressionNode or ElementAccessExpressionNode or BinaryExpressionNode or CallExpressionNode;
    private static bool LiteralName(SyntaxNode node) => node is StringLiteralNode or NumericLiteralNode
        or PrefixUnaryExpressionNode { Operator: K.PlusToken or K.MinusToken, Operand: NumericLiteralNode } || node.Kind == K.NoSubstitutionTemplateLiteral;
    private ValueTask<bool> InvisibleAsync(SyntaxNode node) => node switch
    {
        FunctionDeclarationNode or ModuleDeclarationNode or InterfaceDeclarationNode or ClassDeclarationNode or TypeAliasDeclarationNode or EnumDeclarationNode =>
            InvisibleDeclarationAsync(node),
        VariableDeclarationNode => InvisibleBindingAsync(node),
        ClassStaticBlockDeclarationNode => ValueTask.FromResult(true),
        _ => ValueTask.FromResult(false)
    };
    private async ValueTask<bool> InvisibleDeclarationAsync(SyntaxNode node)
        => !await checker.IsDeclarationVisibleAsync(Context.MostOriginal(node), Cancellation).ConfigureAwait(false);
    private async ValueTask<bool> InvisibleBindingAsync(SyntaxNode node)
        => !await BindingVisibleAsync(node).ConfigureAwait(false);
    private async ValueTask<bool> BindingVisibleAsync(SyntaxNode node)
    {
        // The common binding is a plain identifier; the previous shape allocated a Stack for every
        // variable declaration even when it only ever held one element.
        var first = SemanticSyntax.Name(node);
        if (first is not BindingPatternNode)
            return first is not null && await checker.IsDeclarationVisibleAsync(node, Cancellation).ConfigureAwait(false);
        var stack = System.Buffers.ArrayPool<SyntaxNode>.Shared.Rent(8);
        int count = 0;
        try
        {
            stack[count++] = node;
            while (count > 0)
            {
                var current = stack[--count];
                Cancellation.ThrowIfCancellationRequested();
                var name = SemanticSyntax.Name(current);
                if (name is BindingPatternNode pattern)
                {
                    if (pattern.Elements is { Count: > 0 } elements)
                        for (int i = 0; i < elements.Count; i++)
                        {
                            if (count == stack.Length)
                            {
                                var larger = System.Buffers.ArrayPool<SyntaxNode>.Shared.Rent(stack.Length * 2);
                                Array.Copy(stack, larger, count);
                                System.Buffers.ArrayPool<SyntaxNode>.Shared.Return(stack, clearArray: true);
                                stack = larger;
                            }
                            stack[count++] = elements[i];
                        }
                }
                else if (name is not null && await checker.IsDeclarationVisibleAsync(current, Cancellation).ConfigureAwait(false))
                    return true;
            }
            return false;
        }
        finally { System.Buffers.ArrayPool<SyntaxNode>.Shared.Return(stack, clearArray: true); }
    }
    private bool StripInternal(SyntaxNode node)
    {
        if (options.StripInternal != true || source is null || Context.ParseNode(node) is not { } original) return false;
        IReadOnlyList<SourceCommentRange> comments;
        if (original is ParameterDeclarationNode && original.Parent is IFunctionSignature { Parameters: { } parameters })
        {
            var index = parameters.IndexOf(original);
            int pos = index > 0 ? parameters[index - 1].End + 1 : original.Pos;
            var bytes = source.Source.Text.Span;
            while (pos >= 0 && pos < bytes.Length && bytes[pos] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') pos++;
            var trailing = SyntaxPrinter.CommentRanges(source.Source.Text, pos, trailing: true);
            var leading = index > 0 ? SyntaxPrinter.CommentRanges(source.Source.Text, original.Pos, trailing: false) : [];
            comments = leading.Count != 0 ? [leading[^1]] : trailing.Count != 0 ? [trailing[^1]] : [];
        }
        else comments = SyntaxPrinter.CommentRanges(source.Source.Text, original.Pos, trailing: false);
        for (int i = 0; i < comments.Count; i++)
        {
            var comment = comments[i];
            if (source.Source.Text.Span[comment.Pos..comment.End].IndexOf("@internal"u8) >= 0) return true;
        }
        return false;
    }

    private static FileReference[] CopyReferenceDirectives(IReadOnlyList<FileReference> references)
    {
        int count = 0;
        for (int i = 0; i < references.Count; i++)
            if (references[i].Preserve) count++;
        if (count == 0) return [];
        var result = new FileReference[count];
        int index = 0;
        for (int i = 0; i < references.Count; i++)
        {
            var reference = references[i];
            if (reference.Preserve) result[index++] = reference with { Pos = -1, End = -1 };
        }
        return result;
    }
}
