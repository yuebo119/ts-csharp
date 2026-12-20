using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Emission;

internal static class ModuleUtilities
{
    internal static SyntaxNode? RewriteSpecifier(EmitContext context, SyntaxNode? node, CompilerOptions options, SourceFileNode? sourceFile = null)
    {
        if (options.RewriteRelativeImportExtensions != true
            || node is not (StringLiteralNode or NoSubstitutionTemplateLiteralNode)) return node;
        Utf8String text;
        TokenFlags tokenFlags;
        if (node is StringLiteralNode literal) { text = literal.Text; tokenFlags = literal.TokenFlags; }
        else { var template = (NoSubstitutionTemplateLiteralNode)node; text = template.Text; tokenFlags = template.TemplateFlags; }
        var program = context.Program;
        bool caseSensitive = program?.UseCaseSensitiveFileNames ?? true;
        var allRewrites = program?.ContentMapperExtensionRewrites ?? [];
        Func<Utf8String, Utf8String>? extensionLookup = program is null ? null : program.ContentMapperExtensionForFileName;
        var rewrites = sourceFile is null ? allRewrites
            : ContentMapperRewrites.ForImport(allRewrites, sourceFile.FileName, text,
                extensionLookup, caseSensitive);
        if (!ContentMapperRewrites.ShouldRewriteExtension(text, rewrites, caseSensitive))
            return node;
        Utf8String updated;
        if (ContentMapperRewrites.TryFind(rewrites, text, caseSensitive, out var rewrite)
            && !ContentMapperRewrites.IsIdentity(rewrite, caseSensitive))
            updated = Utf8String.Concat(text[..(text.Length - rewrite.Source.Length)], rewrite.Target);
        else
        {
            int length;
            Utf8String extension;
            if (text.EndsWith(".tsx"u8)) { length = 4; extension = options.Jsx == JsxEmit.Preserve ? ".jsx"u8 : ".js"u8; }
            else if (text.EndsWith(".mts"u8)) { length = 4; extension = ".mjs"u8; }
            else if (text.EndsWith(".cts"u8)) { length = 4; extension = ".cjs"u8; }
            else if (text.EndsWith(".ts"u8)) { length = 3; extension = ".js"u8; }
            else return node;
            updated = text[..^length] + extension;
        }
        if (updated == text)
            return node;
        SyntaxNode result = node is NoSubstitutionTemplateLiteralNode
            ? context.Factory.NewNoSubstitutionTemplateLiteral(updated, tokenFlags)
            : context.Factory.NewStringLiteral(updated, tokenFlags);
        context.SetOriginal(result, node);
        context.SetCommentRange(result, new(node.Pos, node.End));
        context.SetSourceMapRange(result, new(node.Pos, node.End));
        return result;
    }

    internal static SyntaxNode RewriteDynamicSpecifier(EmitContext context, SyntaxNode argument, CompilerOptions options,
        SourceFileNode? sourceFile = null)
    {
        if (argument is StringLiteralNode or NoSubstitutionTemplateLiteralNode)
            return RewriteSpecifier(context, argument, options, sourceFile)!;
        var rewrites = context.Program?.ContentMapperExtensionRewrites ?? [];
        if (!ContentMapperRewrites.HasRuntimeRewrites(rewrites))
            return context.HelperCall(EmitHelpers.RewriteRelativeImportExtensions, "__rewriteRelativeImportExtension"u8,
                options.Jsx == JsxEmit.Preserve ? [argument, context.Factory.NewKeywordExpression(K.TrueKeyword)] : [argument]);
        var f = context.Factory;
        List<SyntaxNode> arguments =
        [
            argument,
            f.NewKeywordExpression(options.Jsx == JsxEmit.Preserve ? K.TrueKeyword : K.FalseKeyword)
        ];
        var properties = rewrites.Where(rewrite => rewrite.Runtime && rewrite.Source != rewrite.Target)
            .Select(rewrite => (SyntaxNode)f.NewPropertyAssignment(null,
                f.NewStringLiteral(rewrite.Source, TokenFlags.None), null, null,
                f.NewStringLiteral(rewrite.Target, TokenFlags.None))).ToArray();
        arguments.Add(f.NewObjectLiteralExpression(new(properties), false));
        if (!(context.Program?.UseCaseSensitiveFileNames ?? true))
            arguments.Add(f.NewKeywordExpression(K.TrueKeyword));
        return context.HelperCall(EmitHelpers.RewriteRelativeImportExtensions, "__rewriteRelativeImportExtension"u8, arguments.ToArray());
    }

    internal static SyntaxNode? ExternalModuleName(NodeFactory factory, SyntaxNode node)
    {
        var name = node switch
        {
            ImportDeclarationNode import => import.ModuleSpecifier,
            ExportDeclarationNode export => export.ModuleSpecifier,
            ImportEqualsDeclarationNode { ModuleReference: ExternalModuleReferenceNode reference } => reference.Expression,
            CallExpressionNode { Arguments.Count: > 0 } call => call.Arguments[0],
            _ => null
        };
        return name is StringLiteralNode literal ? factory.NewStringLiteral(literal.Text, TokenFlags.None) : null;
    }

    internal static SyntaxNode? HelpersImport(EmitContext context, SourceFileNode source, CompilerOptions options, ModuleKind format,
        bool exportStars = false, bool importStar = false, bool importDefault = false)
    {
        if (options.ImportHelpers != true || !(source.ExternalModuleIndicator is not null || options.IsolatedModules == true || options.VerbatimModuleSyntax == true)) return null;
        var helpers = context.GetHelpers(source).Where(helper => !helper.Scoped).ToArray();
        var f = context.Factory;
        SyntaxNode? result;
        if (format == ModuleKind.CommonJS || format == ModuleKind.None && options.EmitModule == ModuleKind.CommonJS)
        {
            var name = context.GetExternalHelpersModuleName(source);
            if (name is null && (helpers.Length > 0 || (exportStars || importStar || importDefault) && format < ModuleKind.System))
            {
                name = context.NewUniqueName("tslib"u8);
                context.SetExternalHelpersModuleName(source, name);
            }
            if (name is null) return null;
            result = f.NewImportEqualsDeclaration(null, false, name, f.NewExternalModuleReference(f.NewStringLiteral("tslib"u8, TokenFlags.None)));
        }
        else
        {
            var names = helpers.Select(helper => helper.ImportName).Where(name => name.Length > 0).Distinct().Order(Utf8StringComparer.Ordinal).ToArray();
            if (names.Length == 0) return null;
            var identifiers = context.MostOriginal(source).DescendantsAndSelf().OfType<IdentifierNode>().Select(node => node.Text).ToHashSet();
            var specifiers = names.Select(name =>
            {
                var identifier = f.NewIdentifier(name);
                bool conflict = identifiers.Contains(name);
                if (conflict) context.AddFlags(identifier, EmitFlags.HelperName);
                return (SyntaxNode)f.NewImportSpecifier(false, conflict ? f.NewIdentifier(name) : null, identifier);
            }).ToArray();
            context.AddFlags(context.MostOriginal(source), EmitFlags.ExternalHelpers);
            result = f.NewImportDeclaration(K.ImportDeclaration, null, f.NewImportClause(K.Unknown, null, f.NewNamedImports(new(specifiers))),
                f.NewStringLiteral("tslib"u8, TokenFlags.None), null);
        }
        context.AddFlags(result, EmitFlags.CustomPrologue);
        return result;
    }

    internal static bool IsIndicator(SyntaxNode node) => node is ImportDeclarationNode or ExportDeclarationNode or ExportAssignmentNode
        || node is ImportEqualsDeclarationNode { ModuleReference: ExternalModuleReferenceNode } || SemanticSyntax.HasModifier(node, K.ExportKeyword);
    internal static ExportDeclarationNode EmptyExport(NodeFactory f) => f.NewExportDeclaration(null, false, f.NewNamedExports(new([])), null, null);
}
