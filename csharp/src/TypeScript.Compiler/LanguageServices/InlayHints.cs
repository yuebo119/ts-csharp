using System.Text;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Emission;
using TypeScript.Compiler.Mapping;
using TypeScript.Compiler.Projects;
using TypeScript.Compiler.Programs;
using TypeScript.Compiler.Semantics;
using TypeScript.Compiler.Syntax;
using K = TypeScript.Compiler.Syntax.SyntaxKind;
using Type = TypeScript.Compiler.Checking.Type;

namespace TypeScript.Compiler.LanguageServices;

public sealed record InlayHintLabelPart(Utf8String Value, DocumentLocation? Location = null);
public sealed record InlayHint(DocumentPosition Position, Utf8String Label, IReadOnlyList<InlayHintLabelPart>? Parts = null,
    int? Kind = null, bool? PaddingLeft = null, bool? PaddingRight = null);

public sealed partial class LanguageServiceDocument
{
    public async ValueTask<IReadOnlyList<InlayHint>?> GetInlayHintsAsync(ProjectSnapshot project, DocumentRange range,
        UserPreferences? preferences = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        preferences ??= new();
        if (!preferences.InlayHints.Enabled) return null;
        if (project.Program is null) throw new ArgumentException("Project has no program", nameof(project));
        List<InlayHint> result = [];
        using var request = new ProjectRequest(cancellation);
        char quote = RenameQuote(projections[0].File, preferences) == "'"u8 ? '\'' : '"';
        foreach (var projection in projections)
            foreach (var span in projection.FromRange(range, MappingFeature.InlayHints))
            {
                using var lease = await project.Resource!.Checkers.AcquireAsync(ProjectCheckerLifetime.Query, request, projection.File).ConfigureAwait(false);
                var query = new InlayHintQuery(lease.Checker, projection, preferences.InlayHints, quote,
                    source => ProjectionForFile(project.Program, source), cancellation);
                result.AddRange(await query.GetAsync(span.Start, span.End));
            }
        return result;
    }

    // Harness entry point used by checkorder=editorfirst queries: runs the same query
    // logic against a checker supplied by the caller instead of the project checker pool.
    internal async ValueTask<IReadOnlyList<InlayHint>?> GetInlayHintsForCheckerAsync(CompilerProgram program, Checker checker,
        DocumentRange range, UserPreferences? preferences = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        preferences ??= new();
        if (!preferences.InlayHints.Enabled) return null;
        List<InlayHint> result = [];
        char quote = RenameQuote(projections[0].File, preferences) == "'"u8 ? '\'' : '"';
        foreach (var projection in projections)
            foreach (var span in projection.FromRange(range, MappingFeature.InlayHints))
            {
                var query = new InlayHintQuery(checker, projection, preferences.InlayHints, quote,
                    source => ProjectionForFile(program, source), cancellation);
                result.AddRange(await query.GetAsync(span.Start, span.End));
            }
        return result;
    }

    private sealed partial class InlayHintQuery(Checker checker, DocumentProjection projection, InlayHintPreferences preferences,
        char quote, Func<SourceFileNode, DocumentProjection> project, CancellationToken cancellation)
    {
        private readonly List<InlayHint> result = [];
        private SourceFileNode File => projection.File;

        internal async ValueTask<IReadOnlyList<InlayHint>> GetAsync(int start, int end)
        {
            Stack<SyntaxNode> nodes = new(); nodes.Push(File);
            while (nodes.TryPop(out var node))
            {
                cancellation.ThrowIfCancellationRequested();
                if (node.End == node.Pos || (node.Flags & NodeFlags.Reparsed) != 0 || node.Pos > end || node.End < start
                    || SemanticSyntax.TypeNode(node)) continue;
                if (preferences.VariableTypes == true && node is VariableDeclarationNode
                    || preferences.PropertyTypes == true && node is PropertyDeclarationNode) await VariableAsync(node);
                else if (preferences.EnumValues == true && node is EnumMemberNode { Initializer: null } member)
                {
                    if (await checker.GetConstantValueForEmitAsync(member, cancellation) is { } value)
                        Add(member.End, "= "u8 + ConstantEvaluator.ToText(value), null, null, true, null);
                }
                else if (preferences.ParameterNames == "all"u8 || preferences.ParameterNames == "literals"u8)
                {
                    if (node is CallExpressionNode or NewExpressionNode) await ArgumentsAsync(node);
                    else await FunctionAsync(node);
                }
                else await FunctionAsync(node);
                for (int i = node.ChildCount - 1; i >= 0; i--) nodes.Push(node.GetChild(i));
            }
            return result;
        }

        private async ValueTask FunctionAsync(SyntaxNode node)
        {
            if (!SemanticSyntax.FunctionDeclarationLike(node)) return;
            var function = (IFunctionSignature)node;
            var parameters = function.Parameters;
            if (preferences.ParameterTypes == true && function.TypeParameters is null
                && (parameters?.Any(p => p is ITypedNode { Type: null }) == true
                    || node is not ArrowFunctionNode && (parameters is null or { Count: 0 } || !ThisParameter(parameters[0]))
                        && (node.Flags & NodeFlags.ContainsThis) != 0))
            {
                var signature = await checker.Signatures.FromDeclarationAsync(node, cancellation);
                int index = 0;
                foreach (var parameter in (IReadOnlyList<SyntaxNode>?)parameters ?? [])
                {
                    var symbol = ThisParameter(parameter) ? signature.ThisParameter : signature.Parameters.ElementAtOrDefault(index++);
                    if (HintableDeclaration(parameter) && parameter is ParameterDeclarationNode { Type: null } declaration
                        && symbol?.ValueDeclaration is ParameterDeclarationNode valueDeclaration)
                    {
                        var type = await checker.GetTypeOfSymbolAtLocationAsync(symbol, valueDeclaration, cancellation);
                        if (!Module(type)) AddType(declaration.QuestionToken?.End ?? declaration.Name!.End, await TypePartsAsync(type));
                    }
                }
            }
            if (preferences.ReturnTypes != true || node.Kind is not (K.ArrowFunction or K.FunctionExpression or K.FunctionDeclaration or K.MethodDeclaration or K.GetAccessor)
                || function.Type is not null || SemanticSyntax.Body(node) is null) return;
            if (node is ArrowFunctionNode && await SyntaxNavigation.FindChildOfKindAsync(node, K.OpenParenToken, File, cancellation) is null) return;
            var returnSignature = await checker.Signatures.FromDeclarationAsync(node, cancellation);
            var predicate = await checker.PredicateAsync(returnSignature, cancellation);
            IReadOnlyList<InlayHintLabelPart> parts;
            if (predicate?.Type is not null) parts = await TypePartsAsync(null, predicate);
            else
            {
                var type = await checker.GetReturnTypeOfSignatureAsync(returnSignature, cancellation);
                if (Module(type)) return;
                parts = await TypePartsAsync(type);
            }
            AddType((await SyntaxNavigation.FindChildOfKindAsync(node, K.CloseParenToken, File, cancellation))?.End ?? parameters!.End, parts);
        }

        private async ValueTask VariableAsync(SyntaxNode node)
        {
            var name = node.DeclarationName!;
            if (((IInitializedNode)node).Initializer is null && !(node is PropertyDeclarationNode
                    && ((await checker.GetTypeAtLocationAsync(node, cancellation)).Flags & TypeFlags.Any) == 0)
                || name.Kind is K.ArrayBindingPattern or K.ObjectBindingPattern || node is VariableDeclarationNode && !HintableDeclaration(node)
                || ((ITypedNode)node).Type is not null) return;
            var type = await checker.GetTypeAtLocationAsync(node, cancellation);
            if (Module(type)) return;
            var parts = await TypePartsAsync(type);
            if (preferences.VariableTypesWhenNameMatches != true && name is not ComputedPropertyNameNode
                && GoUnicode.EqualFold(GoUnicode.Runes(Text(name)), GoUnicode.Runes(Utf8String.Concat(parts.Select(part => part.Value))))) return;
            AddType(name.End, parts);
        }

        private async ValueTask ArgumentsAsync(SyntaxNode node)
        {
            var arguments = node is CallExpressionNode call ? call.Arguments : ((NewExpressionNode)node).Arguments;
            if (arguments is null or { Count: 0 }) return;
            var signature = await checker.GetResolvedSignatureAsync(node, cancellation);
            if (signature is null) return;
            // A spread makes the effective argument count unknown, but explicit arguments after the last
            // spread still have a known offset from the end.
            int argumentCount = arguments.Count;
            int lastSpreadIndex = -1;
            for (int i = 0; i < arguments.Count; i++)
                if (SkipParentheses(arguments[i]) is SpreadElementNode)
                {
                    argumentCount = -1;
                    lastSpreadIndex = i;
                }
            int index = 0;
            bool hasUncertainTupleSpread = false;
            for (int i = 0; i < arguments.Count; i++)
            {
                var original = arguments[i];
                var argument = SkipParentheses(original);
                int spread = 0;
                bool skipSpreadHint = false;
                if (argument is SpreadElementNode expression && await checker.GetTypeAtLocationAsync(expression.Expression!, cancellation) is TypeReference { Target: TupleType tuple })
                {
                    spread = RequiredTupleElementCount(tuple);
                    // Optional or variable tuple elements make subsequent positional hints ambiguous.
                    hasUncertainTupleSpread |= spread < tuple.ElementInfos.Count;
                    skipSpreadHint = tuple.FixedLength == 0;
                }
                if (preferences.ParameterNames == "literals"u8 && !HintableLiteral(argument)) { index++; continue; }
                if (skipSpreadHint) continue;
                int offsetFromEnd = lastSpreadIndex >= 0 && i > lastSpreadIndex ? arguments.Count - i : -1;
                var info = await ParameterAsync(signature, index, argumentCount, offsetFromEnd, hasUncertainTupleSpread && argument is not SpreadElementNode);
                index += spread > 0 ? spread : 1;
                if (info is null) continue;
                var (parameter, name, rest) = info.Value;
                if (preferences.ParameterNamesWhenArgumentMatches != true && !rest
                    && (argument is IdentifierNode id && id.Text == name || argument is PropertyAccessExpressionNode access && Text(access.Name!) == name)) continue;
                if (HasParameterComment(argument, name)) continue;
                Add(await SyntaxNavigation.GetStartAsync(original, File, cancellation: cancellation), default,
                    [NodePart(rest ? "..."u8 + name : name, parameter), new(":"u8)], 2, null, true);
            }
        }

        private static int RequiredTupleElementCount(TupleType tuple)
        {
            int fixedLength = tuple.FixedLength;
            var elements = tuple.ElementInfos;
            for (int i = 0; i < fixedLength && i < elements.Count; i++)
                if ((elements[i].Flags & ElementFlags.Required) == 0) return i;
            return fixedLength;
        }

        private static int EndElementCount(TupleType tuple, ElementFlags flags)
        {
            var elements = tuple.ElementInfos;
            for (int i = elements.Count; i > 0; i--)
                if ((elements[i - 1].Flags & flags) == 0)
                    return elements.Count - i;
            return elements.Count;
        }

        private async ValueTask<(SyntaxNode Node, Utf8String Name, bool IsRest)?> ParameterAsync(Signature signature, int index,
            int argumentCount, int offsetFromEnd, bool uncertainTupleSpread)
        {
            int count = signature.Parameters.Count - (signature.HasRestParameter ? 1 : 0);
            if (index < count)
            {
                // In g(a, b?, ...rest), g(...x, "end") can't assign "end" to b when x is [number, number?].
                if (uncertainTupleSpread) return null;
                return signature.Parameters[index].ValueDeclaration is ParameterDeclarationNode { Name: IdentifierNode name } ? (name, name.Text, false) : null;
            }
            if (count == signature.Parameters.Count || signature.Parameters[count].ValueDeclaration is not ParameterDeclarationNode { Name: IdentifierNode restName }) return null;
            var symbol = signature.Parameters[count];
            var type = await checker.GetTypeOfSymbolAtLocationAsync(symbol, null, cancellation);
            if (type is TypeReference { Target: TupleType tuple })
            {
                var elementInfos = tuple.ElementInfos;
                int tupleIndex = index - count;
                int restArgumentCount = argumentCount - count;
                int firstVariableIndex = tuple.FixedLength;
                int trailingFixedCount = EndElementCount(tuple, ElementFlags.Fixed);
                // Optional trailing elements may be omitted, so only required ones can be aligned from the end.
                int requiredTrailingCount = EndElementCount(tuple, ElementFlags.Required);
                // With [...head: T, first?: number], optional<T>(...x, 1) might consume 1 in T.
                if (uncertainTupleSpread && (offsetFromEnd <= 0 || offsetFromEnd > requiredTrailingCount)) return null;
                int variableCount = elementInfos.Count - firstVariableIndex - trailingFixedCount;
                if (trailingFixedCount > 0 && variableCount > 0)
                {
                    if (offsetFromEnd > 0 && offsetFromEnd <= requiredTrailingCount)
                        // In [...middle: string[], last: string], f(...xs, "end") has a known last argument.
                        tupleIndex = elementInfos.Count - offsetFromEnd;
                    else if (offsetFromEnd > trailingFixedCount)
                        // In f(...xs, "middle", "end"), "middle" cannot be the trailing last element.
                        return null;
                    else if (argumentCount >= 0 && restArgumentCount >= firstVariableIndex + trailingFixedCount)
                    {
                        // With no spread, [...middle: string[], last: string] assigns the last argument to last.
                        int trailingStart = restArgumentCount - trailingFixedCount;
                        if (tupleIndex >= trailingStart)
                            // fn(true, 1, "a", "b", "end") associates "end" with last, not middle.
                            tupleIndex = elementInfos.Count - (restArgumentCount - tupleIndex);
                        // In [...middle: string[], last: string], only the first middle argument gets a hint;
                        // with multiple variadics, none can be assigned to a particular rest element.
                        else if (tupleIndex >= firstVariableIndex && (variableCount > 1 || tupleIndex > firstVariableIndex))
                            return null;
                    }
                }
                if (tupleIndex >= 0 && tupleIndex < elementInfos.Count && elementInfos[tupleIndex].LabeledDeclaration is { DeclarationName: IdentifierNode name } declaration)
                    return (name, name.Text, declaration is NamedTupleMemberNode { DotDotDotToken: not null } or ParameterDeclarationNode { DotDotDotToken: not null });
                return null;
            }
            // In g(...x, "end") with x: [number, number?], the rest position of "end" is uncertain.
            if (uncertainTupleSpread) return null;
            return index == count ? (restName, symbol.Name, true) : null;
        }

        private bool HasParameterComment(SyntaxNode node, Utf8String name)
        {
            bool first = true;
            foreach (var rune in name.ToString().EnumerateRunes())
            {
                if (first ? !TokenFacts.IsIdentifierStart(rune.Value) : !TokenFacts.IsIdentifierPart(rune.Value)) return false;
                first = false;
            }
            if (first) return false;
            foreach (var comment in SyntaxPrinter.CommentRanges(File.Source.Text, node.Pos, false))
            {
                var text = File.Source.Text[comment.Pos..comment.End].ToString();
                int start = 0, end = text.Length;
                while (start < end && Trim(text[start])) start++;
                while (end > start && Trim(text[end - 1])) end--;
                if (text.AsSpan(start, end - start).SequenceEqual(name.ToString())) return true;
            }
            return false;
            static bool Trim(char ch) => char.IsWhiteSpace(ch) || ch is '/' or '*';
        }

        private void AddType(int position, IReadOnlyList<InlayHintLabelPart> parts) => Add(position, default, [new(": "u8), .. parts], 1, true, null);
        private void Add(int position, Utf8String label, IReadOnlyList<InlayHintLabelPart>? parts, int? kind, bool? left, bool? right)
        {
            var mapped = projection.ToRange(position, position, MappingFeature.InlayHints);
            if (mapped.Fidelity != MappingFidelity.None) result.Add(new(mapped.Range.Start, label, parts, kind, left, right));
        }
        private InlayHintLabelPart NodePart(Utf8String text, SyntaxNode node)
        {
            var source = SemanticSyntax.Source(node)!;
            var target = project(source);
            var range = target.ToRange(new Scanner(source.Source).SkipTriviaAt(node.Pos, inJSDoc: (node.Flags & NodeFlags.JSDoc) != 0), node.End, MappingFeature.InlayHints);
            return new(text, range.Fidelity is MappingFidelity.Exact or MappingFidelity.Atom
                ? new(DocumentUris.FromFileName(target.OriginalFileName), range.Range) : null);
        }
        private async ValueTask<IReadOnlyList<InlayHintLabelPart>> TypePartsAsync(Type? type, TypePredicate? predicate = null)
        {
            var syntax = await checker.GetInlayHintTypeSyntaxAsync(type, predicate, cancellation);
            return DisplayParts(syntax.Node, syntax.Symbols);
        }
        private static bool Module(Type type) => type.Symbol is { } symbol && (symbol.Flags & SymbolFlags.Module) != 0;
        private static bool ThisParameter(SyntaxNode node) => node is ParameterDeclarationNode { Name: IdentifierNode { Text: var text } } && text == "this"u8;
        private static SyntaxNode SkipParentheses(SyntaxNode node)
        { while (node is ParenthesizedExpressionNode expression) node = expression.Expression!; return node; }
        private static bool HintableDeclaration(SyntaxNode node) => node is not IInitializedNode { Initializer: { } initializer }
            || !(node is ParameterDeclarationNode || node is VariableDeclarationNode && (node.Parent!.Flags & NodeFlags.Const) != 0)
            || SkipParentheses(initializer) is var value && !HintableLiteral(value) && value.Kind is not (K.NewExpression or K.ObjectLiteralExpression or K.AsExpression or K.TypeAssertionExpression);
        private static bool Literal(SyntaxNode node) => node.Kind is >= K.FirstLiteralToken and <= K.LastLiteralToken;
        private static bool HintableLiteral(SyntaxNode node) => node switch
        {
            PrefixUnaryExpressionNode { Operand: { } operand } => Literal(operand) || operand is IdentifierNode && Infinity(Text(operand)),
            IdentifierNode name => name.Text == "undefined"u8 || Infinity(name.Text),
            _ => Literal(node) || node.Kind is K.TrueKeyword or K.FalseKeyword or K.NullKeyword or K.NoSubstitutionTemplateLiteral or K.TemplateExpression,
        };
        private static bool Infinity(Utf8String text) => text == "Infinity"u8 || text == "-Infinity"u8 || text == "NaN"u8;
        private static Utf8String Text(SyntaxNode node) => node switch
        {
            IdentifierNode n => n.Text, PrivateIdentifierNode n => n.Text, StringLiteralNode n => n.Text,
            NumericLiteralNode n => n.Text, BigIntLiteralNode n => n.Text, RegularExpressionLiteralNode n => n.Text,
            NoSubstitutionTemplateLiteralNode n => n.Text, TemplateHeadNode n => n.Text, TemplateMiddleNode n => n.Text, TemplateTailNode n => n.Text,
            _ => default,
        };
    }
}
