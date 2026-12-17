using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.LanguageServices;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Emission;

public sealed partial class SyntaxPrinter
{
    private static readonly Utf8String DisplayTextRole = "text"u8;
    private static readonly Utf8String DisplayParameterNameRole = "parameter name"u8;
    private static readonly Utf8String DisplayPropertyNameRole = "property name"u8;
    private static readonly Utf8String DisplayWhitespaceRole = "whitespace"u8;
    private static readonly Utf8String DisplayStringRole = "string"u8;
    private static readonly Utf8String DisplayOperatorRole = "operator"u8;
    private static readonly Utf8String DisplayKeywordRole = "keyword"u8;
    private static readonly Utf8String DisplayPunctuationRole = "punctuation"u8;

    internal static IReadOnlyList<ClassifiedTextRun> PrintDisplay(SyntaxNode node, SourceFileNode? source,
        IReadOnlyDictionary<SyntaxNode, Symbol> symbols, EmitContext context, CancellationToken cancellation)
    {
        var positions = new PrintPositions();
        var printer = new SyntaxPrinter(context: context) { positions = positions };
        var writer = new EmitTextWriter(inlineDisplay: true);
        printer.Write(node, source, writer, cancellation: cancellation);
        var text = writer.Text;
        var scanner = new Scanner(new(text), false);
        Dictionary<int, Utf8String> identifiers = [];
        Dictionary<SyntaxNode, Utf8String> roles = [];
        foreach (var child in node.DescendantsAndSelf())
        {
            if (child is IdentifierNode && !roles.ContainsKey(child)) roles[child] = DisplayTextRole;
            if (child is ParameterDeclarationNode { Name: { } name })
                foreach (var binding in name.DescendantsAndSelf())
                    if (binding is IdentifierNode) roles[binding] = DisplayParameterNameRole;
            var property = child switch
            {
                PropertySignatureDeclarationNode n => n.Name, PropertyDeclarationNode n => n.Name,
                MethodSignatureDeclarationNode n => n.Name, MethodDeclarationNode n => n.Name,
                GetAccessorDeclarationNode n => n.Name, SetAccessorDeclarationNode n => n.Name,
                PropertyAssignmentNode n => n.Name, ShorthandPropertyAssignmentNode n => n.Name,
                BindingElementNode n => n.PropertyName, _ => null,
            };
            if (property is IdentifierNode) roles[property] = DisplayPropertyNameRole;
        }
        foreach (var (identifier, role) in roles)
            if (positions.TryGetRange(identifier, out var range) && range.End > range.Start)
                identifiers[new Scanner(new(text)).SkipTriviaAt(range.Start)] = role;
        foreach (var (identifier, symbol) in symbols)
            if (identifier is IdentifierNode && positions.TryGetRange(identifier, out var range) && range.End > range.Start)
                identifiers[new Scanner(new(text)).SkipTriviaAt(range.Start)] = DisplayParts.Classify(symbol);
        List<ClassifiedTextRun> result = [];
        for (var token = scanner.Scan(); token != SyntaxKind.EndOfFile; token = scanner.Scan())
        {
            cancellation.ThrowIfCancellationRequested();
            var value = text[scanner.TokenStart..scanner.Position];
            Utf8String classification = token switch
            {
                SyntaxKind.WhitespaceTrivia or SyntaxKind.NewLineTrivia => DisplayWhitespaceRole,
                SyntaxKind.StringLiteral or SyntaxKind.NoSubstitutionTemplateLiteral or SyntaxKind.NumericLiteral or SyntaxKind.BigIntLiteral
                    or SyntaxKind.TemplateHead or SyntaxKind.TemplateMiddle or SyntaxKind.TemplateTail => DisplayStringRole,
                SyntaxKind.Identifier => identifiers.GetValueOrDefault(scanner.TokenStart, DisplayTextRole),
                SyntaxKind.EqualsToken or SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.AsteriskToken => DisplayOperatorRole,
                >= SyntaxKind.FirstKeyword and <= SyntaxKind.LastKeyword => identifiers.GetValueOrDefault(scanner.TokenStart, DisplayKeywordRole),
                SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia => DisplayTextRole,
                _ => DisplayPunctuationRole,
            };
            result.Add(new(classification, value));
        }
        return result;
    }
}
