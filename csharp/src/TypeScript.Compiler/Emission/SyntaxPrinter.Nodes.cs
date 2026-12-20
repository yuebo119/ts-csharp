using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Emission;

public sealed partial class SyntaxPrinter
{
    // Keep each emitter's span temporaries out of the dispatcher's stack frame.
    private void Emit(SyntaxNode node)
    {
        // Kind jump table instead of a type-pattern chain: the previous switch tested up to ~140
        // sealed node classes sequentially per node (CastHelpers.IsInstanceOfClass measured ~6% of CPU).
        switch (node.Kind)
        {
                case K.Identifier:
            {
                var id = (IdentifierNode)node;
                Emit(id);
                break;
            }
                case K.PrivateIdentifier:
            {
                var id = (PrivateIdentifierNode)node;
                Emit(id);
                break;
            }
                case K.StringLiteral:
            {
                var literal = (StringLiteralNode)node;
                Emit(literal);
                break;
            }
                case K.NumericLiteral:
            {
                var literal = (NumericLiteralNode)node;
                Emit(literal);
                break;
            }
                case K.BigIntLiteral:
            {
                var literal = (BigIntLiteralNode)node;
                Emit(literal);
                break;
            }
                case K.RegularExpressionLiteral:
            {
                var literal = (RegularExpressionLiteralNode)node;
                Emit(literal);
                break;
            }
                case K.NoSubstitutionTemplateLiteral:
            {
                var literal = (NoSubstitutionTemplateLiteralNode)node;
                Emit(literal);
                break;
            }
                case K.TemplateHead:
            {
                var literal = (TemplateHeadNode)node;
                Emit(literal);
                break;
            }
                case K.TemplateMiddle:
            {
                var literal = (TemplateMiddleNode)node;
                Emit(literal);
                break;
            }
                case K.TemplateTail:
            {
                var literal = (TemplateTailNode)node;
                Emit(literal);
                break;
            }
                case K.ComputedPropertyName:
            {
                var computed = (ComputedPropertyNameNode)node;
                Emit(computed);
                break;
            }
                case K.QualifiedName:
            {
                var qualified = (QualifiedNameNode)node;
                Emit(qualified);
                break;
            }
                case K.MetaProperty:
            {
                var meta = (MetaPropertyNode)node;
                Emit(meta);
                break;
            }
                case K.PropertyAccessExpression:
            {
                var property = (PropertyAccessExpressionNode)node;
                Emit(property);
                break;
            }
                case K.ElementAccessExpression:
            {
                var element = (ElementAccessExpressionNode)node;
                Emit(element);
                break;
            }
                case K.CallExpression:
            {
                var call = (CallExpressionNode)node;
                Emit(call);
                break;
            }
                case K.NewExpression:
            {
                var call = (NewExpressionNode)node;
                Emit(call);
                break;
            }
                case K.TaggedTemplateExpression:
            {
                var tagged = (TaggedTemplateExpressionNode)node;
                Emit(tagged);
                break;
            }
                case K.TemplateExpression:
            {
                var template = (TemplateExpressionNode)node;
                Emit(template);
                break;
            }
                case K.TemplateSpan:
            {
                var span = (TemplateSpanNode)node;
                Emit(span);
                break;
            }
                case K.ParenthesizedExpression:
            {
                var paren = (ParenthesizedExpressionNode)node;
                Emit(paren);
                break;
            }
                case K.BinaryExpression:
            {
                var binary = (BinaryExpressionNode)node;
                Emit(binary);
                break;
            }
                case K.ConditionalExpression:
            {
                var conditional = (ConditionalExpressionNode)node;
                Emit(conditional);
                break;
            }
                case K.PrefixUnaryExpression:
            {
                var unary = (PrefixUnaryExpressionNode)node;
                Emit(unary);
                break;
            }
                case K.PostfixUnaryExpression:
            {
                var unary = (PostfixUnaryExpressionNode)node;
                Emit(unary);
                break;
            }
                case K.DeleteExpression:
            {
                var unary = (DeleteExpressionNode)node;
                Emit(unary);
                break;
            }
                case K.TypeOfExpression:
            {
                var unary = (TypeOfExpressionNode)node;
                Emit(unary);
                break;
            }
                case K.VoidExpression:
            {
                var unary = (VoidExpressionNode)node;
                Emit(unary);
                break;
            }
                case K.AwaitExpression:
            {
                var unary = (AwaitExpressionNode)node;
                Emit(unary);
                break;
            }
                case K.NonNullExpression:
            {
                var unary = (NonNullExpressionNode)node;
                Emit(unary);
                break;
            }
                case K.YieldExpression:
            {
                var yield = (YieldExpressionNode)node;
                Emit(yield);
                break;
            }
                case K.AsExpression:
            {
                var assertion = (AsExpressionNode)node;
                Emit(assertion);
                break;
            }
                case K.SatisfiesExpression:
            {
                var assertion = (SatisfiesExpressionNode)node;
                Emit(assertion);
                break;
            }
                case K.TypeAssertionExpression:
            {
                var assertion = (TypeAssertionNode)node;
                Emit(assertion);
                break;
            }
                case K.ExpressionWithTypeArguments:
            {
                var instantiation = (ExpressionWithTypeArgumentsNode)node;
                Emit(instantiation);
                break;
            }
                case K.ArrayLiteralExpression:
            {
                var array = (ArrayLiteralExpressionNode)node;
                Emit(array);
                break;
            }
                case K.OmittedExpression:
                break;
                case K.ObjectLiteralExpression:
            {
                var obj = (ObjectLiteralExpressionNode)node;
                Emit(obj);
                break;
            }
                case K.PropertyAssignment:
            {
                var property = (PropertyAssignmentNode)node;
                Emit(property);
                break;
            }
                case K.ShorthandPropertyAssignment:
            {
                var shorthand = (ShorthandPropertyAssignmentNode)node;
                Emit(shorthand);
                break;
            }
                case K.SpreadAssignment:
            {
                var spread = (SpreadAssignmentNode)node;
                Emit(spread);
                break;
            }
                case K.SpreadElement:
            {
                var spread = (SpreadElementNode)node;
                Emit(spread);
                break;
            }
                case K.ArrowFunction:
            {
                var arrow = (ArrowFunctionNode)node;
                Emit(arrow);
                break;
            }
                case K.FunctionExpression:
            {
                var function = (FunctionExpressionNode)node;
                Emit(function);
                break;
            }
                case K.FunctionDeclaration:
            {
                var function = (FunctionDeclarationNode)node;
                Emit(function);
                break;
            }
                case K.MethodDeclaration:
            {
                var method = (MethodDeclarationNode)node;
                Emit(method);
                break;
            }
                case K.GetAccessor:
            {
                var accessor = (GetAccessorDeclarationNode)node;
                Emit(accessor);
                break;
            }
                case K.SetAccessor:
            {
                var accessor = (SetAccessorDeclarationNode)node;
                Emit(accessor);
                break;
            }
                case K.Constructor:
            {
                var constructor = (ConstructorDeclarationNode)node;
                Emit(constructor);
                break;
            }
                case K.Parameter:
            {
                var parameter = (ParameterDeclarationNode)node;
                Emit(parameter);
                break;
            }
                case K.PropertyDeclaration:
            {
                var property = (PropertyDeclarationNode)node;
                Emit(property);
                break;
            }
                case K.ClassExpression:
            {
                var type = (ClassExpressionNode)node;
                Emit(type);
                break;
            }
                case K.ClassDeclaration:
            {
                var type = (ClassDeclarationNode)node;
                Emit(type);
                break;
            }
                case K.ClassStaticBlockDeclaration:
            {
                var block = (ClassStaticBlockDeclarationNode)node;
                Emit(block);
                break;
            }
                case K.HeritageClause:
            {
                var heritage = (HeritageClauseNode)node;
                Emit(heritage);
                break;
            }
                case K.Block:
            {
                var block = (BlockNode)node;
                Emit(block);
                break;
            }
                case K.ModuleBlock:
            {
                var block = (ModuleBlockNode)node;
                Emit(block);
                break;
            }
                case K.SourceFile:
            {
                var file = (SourceFileNode)node;
                Emit(file);
                break;
            }
                case K.ExpressionStatement:
            {
                var statement = (ExpressionStatementNode)node;
                Emit(statement);
                break;
            }
                case K.ReturnStatement:
            {
                var statement = (ReturnStatementNode)node;
                Emit(statement);
                break;
            }
                case K.ThrowStatement:
            {
                var statement = (ThrowStatementNode)node;
                Emit(statement);
                break;
            }
                case K.VariableStatement:
            {
                var statement = (VariableStatementNode)node;
                Emit(statement);
                break;
            }
                case K.VariableDeclarationList:
            {
                var list = (VariableDeclarationListNode)node;
                Emit(list);
                break;
            }
                case K.VariableDeclaration:
            {
                var variable = (VariableDeclarationNode)node;
                Emit(variable);
                break;
            }
                case K.ObjectBindingPattern:
                case K.ArrayBindingPattern:
            {
                var pattern = (BindingPatternNode)node;
                Emit(pattern);
                break;
            }
                case K.BindingElement:
            {
                var element = (BindingElementNode)node;
                Emit(element);
                break;
            }
                case K.IfStatement:
            {
                var statement = (IfStatementNode)node;
                Emit(statement);
                break;
            }
                case K.WhileStatement:
            {
                var statement = (WhileStatementNode)node;
                Emit(statement);
                break;
            }
                case K.DoStatement:
            {
                var statement = (DoStatementNode)node;
                Emit(statement);
                break;
            }
                case K.ForStatement:
            {
                var statement = (ForStatementNode)node;
                Emit(statement);
                break;
            }
                case K.ForInStatement:
                case K.ForOfStatement:
            {
                var statement = (ForInOrOfStatementNode)node;
                Emit(statement);
                break;
            }
                case K.BreakStatement:
            {
                var statement = (BreakStatementNode)node;
                Emit(statement);
                break;
            }
                case K.ContinueStatement:
            {
                var statement = (ContinueStatementNode)node;
                Emit(statement);
                break;
            }
                case K.LabeledStatement:
            {
                var statement = (LabeledStatementNode)node;
                Emit(statement);
                break;
            }
                case K.WithStatement:
            {
                var statement = (WithStatementNode)node;
                Emit(statement);
                break;
            }
                case K.SwitchStatement:
            {
                var statement = (SwitchStatementNode)node;
                Emit(statement);
                break;
            }
                case K.CaseBlock:
            {
                var block = (CaseBlockNode)node;
                Emit(block);
                break;
            }
                case K.CaseClause:
            {
                Emit((CaseClauseNode)node);
                break;
            }
                case K.DefaultClause:
            {
                Emit((DefaultClauseNode)node);
                break;
            }
                case K.TryStatement:
            {
                var statement = (TryStatementNode)node;
                Emit(statement);
                break;
            }
                case K.CatchClause:
            {
                var clause = (CatchClauseNode)node;
                Emit(clause);
                break;
            }
                case K.TypeAliasDeclaration:
                case K.JSTypeAliasDeclaration:
            {
                var alias = (TypeAliasDeclarationNode)node;
                Emit(alias);
                break;
            }
                case K.InterfaceDeclaration:
            {
                var type = (InterfaceDeclarationNode)node;
                Emit(type);
                break;
            }
                case K.EnumDeclaration:
            {
                var enumeration = (EnumDeclarationNode)node;
                Emit(enumeration);
                break;
            }
                case K.EnumMember:
            {
                var member = (EnumMemberNode)node;
                Emit(member);
                break;
            }
                case K.ModuleDeclaration:
            {
                var module = (ModuleDeclarationNode)node;
                Emit(module);
                break;
            }
                case K.ImportDeclaration:
                case K.JSImportDeclaration:
            {
                var import = (ImportDeclarationNode)node;
                Emit(import);
                break;
            }
                case K.ImportClause:
            {
                var clause = (ImportClauseNode)node;
                Emit(clause);
                break;
            }
                case K.NamespaceImport:
            {
                var import = (NamespaceImportNode)node;
                Emit(import);
                break;
            }
                case K.NamedImports:
            {
                var imports = (NamedImportsNode)node;
                Emit(imports);
                break;
            }
                case K.ImportSpecifier:
            {
                var import = (ImportSpecifierNode)node;
                Emit(import);
                break;
            }
                case K.ImportEqualsDeclaration:
            {
                var import = (ImportEqualsDeclarationNode)node;
                Emit(import);
                break;
            }
                case K.ExternalModuleReference:
            {
                var reference = (ExternalModuleReferenceNode)node;
                Emit(reference);
                break;
            }
                case K.ExportDeclaration:
            {
                var export = (ExportDeclarationNode)node;
                Emit(export);
                break;
            }
                case K.ExportAssignment:
            {
                var export = (ExportAssignmentNode)node;
                Emit(export);
                break;
            }
                case K.NamedExports:
            {
                var exports = (NamedExportsNode)node;
                Emit(exports);
                break;
            }
                case K.ExportSpecifier:
            {
                var export = (ExportSpecifierNode)node;
                Emit(export);
                break;
            }
                case K.NamespaceExport:
            {
                var export = (NamespaceExportNode)node;
                Emit(export);
                break;
            }
                case K.NamespaceExportDeclaration:
            {
                var export = (NamespaceExportDeclarationNode)node;
                Emit(export);
                break;
            }
                case K.ImportAttributes:
            {
                var attributes = (ImportAttributesNode)node;
                Emit(attributes);
                break;
            }
                case K.ImportAttribute:
            {
                var attribute = (ImportAttributeNode)node;
                Emit(attribute);
                break;
            }
                case K.Decorator:
            {
                var decorator = (DecoratorNode)node;
                Emit(decorator);
                break;
            }
                case K.TypeParameter:
            {
                var parameter = (TypeParameterDeclarationNode)node;
                Emit(parameter);
                break;
            }
                case K.TypeReference:
            {
                var reference = (TypeReferenceNode)node;
                Emit(reference);
                break;
            }
                case K.TypeQuery:
            {
                var query = (TypeQueryNode)node;
                Emit(query);
                break;
            }
                case K.TypeLiteral:
            {
                var literal = (TypeLiteralNode)node;
                Emit(literal);
                break;
            }
                case K.NotEmittedTypeElement:
                break;
                case K.ArrayType:
            {
                var array = (ArrayTypeNode)node;
                Emit(array);
                break;
            }
                case K.TupleType:
            {
                var tuple = (TupleTypeNode)node;
                Emit(tuple);
                break;
            }
                case K.NamedTupleMember:
            {
                var member = (NamedTupleMemberNode)node;
                Emit(member);
                break;
            }
                case K.OptionalType:
            {
                var optional = (OptionalTypeNode)node;
                Emit(optional);
                break;
            }
                case K.RestType:
            {
                var rest = (RestTypeNode)node;
                Emit(rest);
                break;
            }
                case K.UnionType:
            {
                var union = (UnionTypeNode)node;
                Emit(union);
                break;
            }
                case K.IntersectionType:
            {
                var intersection = (IntersectionTypeNode)node;
                Emit(intersection);
                break;
            }
                case K.ConditionalType:
            {
                var conditional = (ConditionalTypeNode)node;
                Emit(conditional);
                break;
            }
                case K.InferType:
            {
                var infer = (InferTypeNode)node;
                Emit(infer);
                break;
            }
                case K.ParenthesizedType:
            {
                var parenthesized = (ParenthesizedTypeNode)node;
                Emit(parenthesized);
                break;
            }
                case K.TypeOperator:
            {
                var operation = (TypeOperatorNode)node;
                Emit(operation);
                break;
            }
                case K.IndexedAccessType:
            {
                var indexed = (IndexedAccessTypeNode)node;
                Emit(indexed);
                break;
            }
                case K.ImportType:
            {
                var import = (ImportTypeNode)node;
                Emit(import);
                break;
            }
                case K.MappedType:
            {
                var mapped = (MappedTypeNode)node;
                Emit(mapped);
                break;
            }
                case K.LiteralType:
            {
                var literal = (LiteralTypeNode)node;
                Emit(literal);
                break;
            }
                case K.TypePredicate:
            {
                var predicate = (TypePredicateNode)node;
                Emit(predicate);
                break;
            }
                case K.FunctionType:
            {
                var function = (FunctionTypeNode)node;
                Emit(function);
                break;
            }
                case K.ConstructorType:
            {
                var function = (ConstructorTypeNode)node;
                Emit(function);
                break;
            }
                case K.PropertySignature:
            {
                var property = (PropertySignatureDeclarationNode)node;
                Emit(property);
                break;
            }
                case K.MethodSignature:
            {
                var method = (MethodSignatureDeclarationNode)node;
                Emit(method);
                break;
            }
                case K.CallSignature:
            {
                var signature = (CallSignatureDeclarationNode)node;
                Emit(signature);
                break;
            }
                case K.ConstructSignature:
            {
                var signature = (ConstructSignatureDeclarationNode)node;
                Emit(signature);
                break;
            }
                case K.IndexSignature:
            {
                var signature = (IndexSignatureDeclarationNode)node;
                Emit(signature);
                break;
            }
                case K.TemplateLiteralType:
            {
                var template = (TemplateLiteralTypeNode)node;
                Emit(template);
                break;
            }
                case K.TemplateLiteralTypeSpan:
            {
                var span = (TemplateLiteralTypeSpanNode)node;
                Emit(span);
                break;
            }
                case K.JsxElement:
            {
                var jsx = (JsxElementNode)node;
                Emit(jsx);
                break;
            }
                case K.JsxSelfClosingElement:
            {
                var jsx = (JsxSelfClosingElementNode)node;
                Emit(jsx);
                break;
            }
                case K.JsxOpeningElement:
            {
                var jsx = (JsxOpeningElementNode)node;
                Emit(jsx);
                break;
            }
                case K.JsxClosingElement:
            {
                var jsx = (JsxClosingElementNode)node;
                Emit(jsx);
                break;
            }
                case K.JsxAttributes:
            {
                var attributes = (JsxAttributesNode)node;
                Emit(attributes);
                break;
            }
                case K.JsxAttribute:
            {
                var attribute = (JsxAttributeNode)node;
                Emit(attribute);
                break;
            }
                case K.JsxSpreadAttribute:
            {
                var attribute = (JsxSpreadAttributeNode)node;
                Emit(attribute);
                break;
            }
                case K.JsxExpression:
            {
                var expression = (JsxExpressionNode)node;
                Emit(expression);
                break;
            }
                case K.JsxText:
            {
                var text = (JsxTextNode)node;
                Emit(text);
                break;
            }
                case K.JsxFragment:
            {
                var fragment = (JsxFragmentNode)node;
                Emit(fragment);
                break;
            }
                case K.JsxNamespacedName:
            {
                var name = (JsxNamespacedNameNode)node;
                Emit(name);
                break;
            }
                case K.JsxOpeningFragment:
                Literal("<>"u8);
                break;
                case K.JsxClosingFragment:
                Literal("</>"u8);
                break;
                case K.PartiallyEmittedExpression:
            {
                var expression = (PartiallyEmittedExpressionNode)node;
                var emitFlags = context.GetFlags(expression);
                Push(!fastCode && expression.Pos != expression.Expression!.Pos && (emitFlags & EmitFlags.NoLeadingComments) == 0
                        ? new(CommentPosition: expression.Expression.Pos, ListComment: true) : default,
                    N(expression.Expression),
                    !fastCode && expression.End != expression.Expression!.End && (emitFlags & EmitFlags.NoTrailingComments) == 0
                        ? new(CommentPosition: expression.Expression.End) : default);
                break;
            }
                case K.NotEmittedStatement:
                break;
                case K.ThisType:
                Literal("this"u8);
                break;
                case K.EmptyStatement:
                case K.SemicolonClassElement:
                if (node.Kind == K.EmptyStatement && states.Count > 1 && ParentState()!.Node is IfStatementNode or WhileStatementNode or DoStatementNode or ForStatementNode or ForInOrOfStatementNode or WithStatementNode)
                    Literal((byte)';');
                else
                    writer.WriteTrailingSemicolon();
                break;
                case K.DebuggerStatement:
                Literal("debugger"u8);
                writer.WriteTrailingSemicolon();
                break;
            default:
                Utf8String token = TokenFacts.Text(node.Kind);
                if (token.Length == 0)
                    throw new NotSupportedException($"Syntax printing requires {node.Kind}");
                Literal(token.Span);
                if (node.Kind == K.DebuggerStatement)
                    Literal((byte)';');
                break;
        }
    }

    private void Emit(IdentifierNode id)
    {
        Literal(HelperText(id));
        if (context.DisplayTypeArguments(id) is { } display)
            Push(TypeArguments(display));
    }

    private void Emit(PrivateIdentifierNode id) =>
        Literal(nameGenerator.GenerateName(id));

    private void Emit(StringLiteralNode literal) =>
        Literal(StringText(literal));

    private void Emit(NumericLiteralNode literal) =>
        Literal(NumberText(literal).Span);

    private void Emit(BigIntLiteralNode literal) =>
        Literal(literal.Text.Span);

    private void Emit(RegularExpressionLiteralNode literal) =>
        Literal(options.TerminateUnterminatedLiterals && IsUnterminated(literal)
            ? literal.Text + (literal.Text.EndsWith("\\"u8, StringComparison.Ordinal) ? " /"u8 : "/"u8) : literal.Text);

    private void Emit(NoSubstitutionTemplateLiteralNode literal) =>
        Literal(
            OriginalText(literal) ?? Checker.QuoteSymbolText(
                literal.Text,
                (byte)'`',
                !options.NeverAsciiEscape && (context.GetFlags(literal) & EmitFlags.NoAsciiEscaping) == 0).Span);

    private void Emit(TemplateHeadNode literal) =>
        Literal(Utf8String.Concat("`"u8,
            TemplateText(literal.Text, literal.RawText, (context.GetFlags(literal) & EmitFlags.NoAsciiEscaping) != 0).Span, "${"u8));

    private void Emit(TemplateMiddleNode literal) =>
        Literal(Utf8String.Concat("}"u8,
            TemplateText(literal.Text, literal.RawText, (context.GetFlags(literal) & EmitFlags.NoAsciiEscaping) != 0).Span, "${"u8));

    private void Emit(TemplateTailNode literal) =>
        Literal(Utf8String.Concat("}"u8,
            TemplateText(literal.Text, literal.RawText, (context.GetFlags(literal) & EmitFlags.NoAsciiEscaping) != 0).Span, "`"u8));

    private void Emit(ComputedPropertyNameNode computed) =>
        Push(T(Utf8Literals.OpenBracket), N(computed.Expression), T(Utf8Literals.CloseBracket));

    private void Emit(QualifiedNameNode qualified) =>
        Push(N(qualified.Left), T(Utf8Literals.Dot), N(qualified.Right));

    private void Emit(MetaPropertyNode meta) =>
        Push(T(meta.KeywordToken == K.NewKeyword ? Utf8Literals.NewDot : Utf8Literals.ImportDot), N(meta.Name));

    private void Emit(PropertyAccessExpressionNode property)
    {
        int dotStart = SkipTrivia(property.Expression!.End);
        bool positioned = property.Pos >= 0 && property.End >= 0 && property.Expression is { Pos: >= 0, End: >= 0 };
        bool before = positioned && LineOf(property.Expression.End) != LineOf(dotStart);
        bool after = positioned && property.Name is { Pos: >= 0 } && LineOf(dotStart) != LineOf(SkipTrivia(property.Name.Pos));
        // A numeric literal needs a second dot (1..toString()) unless the writer just emitted a
        // comment or trailing whitespace, which the reference guards with HasTrailingComment and
        // HasTrailingWhitespace; the choice therefore happens when the part is drained, not here.
        bool conditionalDotDot = property.Expression is NumericLiteralNode number && (number.TokenFlags & TokenFlags.WithSpecifier) == 0
            && NumberText(number).Span.IndexOfAny([(byte)'.', (byte)'e', (byte)'E']) < 0;
        Push(N(property.Expression), Separator(before, false), property.QuestionDotToken is not null ? N(property.QuestionDotToken) : new Part(Text: Utf8Literals.Dot, ConditionalDotDot: conditionalDotDot),
            Separator(after, false), N(property.Name), EndSeparator(after), EndSeparator(before));
    }

    private void Emit(ElementAccessExpressionNode element) =>
        Push(N(element.Expression), N(element.QuestionDotToken), T(Utf8Literals.OpenBracket), N(element.ArgumentExpression), T(Utf8Literals.CloseBracket));

    private void Emit(CallExpressionNode call) =>
        Push(IndirectTarget(call, call.Expression), N(call.QuestionDotToken), TypeArguments(call.TypeArguments), Parameters(call.Arguments));

    private void Emit(NewExpressionNode call) =>
        Push(T(Utf8Literals.NewPrefix), N(call.Expression), TypeArguments(call.TypeArguments), List(call.Arguments, Utf8Literals.OpenParen, Utf8Literals.CommaSpace, Utf8Literals.CloseParen));

    private void Emit(TaggedTemplateExpressionNode tagged) =>
        Push(IndirectTarget(tagged, tagged.Tag), N(tagged.QuestionDotToken), TypeArguments(tagged.TypeArguments), T(Utf8Literals.Space), N(tagged.Template));

    private Part IndirectTarget(SyntaxNode owner, SyntaxNode? expression) => (context.GetFlags(owner) & EmitFlags.IndirectCall) != 0
        ? new(Parts: new Part[] { T(Utf8Literals.ZeroCommaPrefix), N(expression), T(Utf8Literals.CloseParen) }) : N(expression);

    private void Emit(TemplateExpressionNode template) =>
        Push(N(template.Head), List(template.TemplateSpans, Utf8String.Empty, Utf8String.Empty, Utf8String.Empty));

    private void Emit(TemplateSpanNode span) =>
        Push(N(span.Expression), N(span.Literal));

    private void Emit(ParenthesizedExpressionNode paren) =>
        Push(T(Utf8Literals.OpenParen), N(paren.Expression), options.PreserveSourceNewlines && ClosingLines(paren, paren.Expression) > 0
            ? new(NewLine: true) : default, T(Utf8Literals.CloseParen));

    private void Emit(BinaryExpressionNode binary)
    {
        bool before = NewLineBetween(binary.Left, binary.OperatorToken), after = NewLineBetween(binary.OperatorToken, binary.Right);
        Push(N(binary.Left), Annotation(binary.Type), Separator(before, binary.OperatorToken?.Kind != K.CommaToken),
            Token(binary.OperatorToken!), Separator(after), N(binary.Right), EndSeparator(after), EndSeparator(before));
    }

    private void Emit(ConditionalExpressionNode conditional)
    {
        bool beforeQuestion = NewLineBetween(conditional.Condition, conditional.QuestionToken);
        bool afterQuestion = NewLineBetween(conditional.QuestionToken, conditional.WhenTrue);
        bool beforeColon = NewLineBetween(conditional.WhenTrue, conditional.ColonToken);
        bool afterColon = NewLineBetween(conditional.ColonToken, conditional.WhenFalse);
        Push(N(conditional.Condition), Separator(beforeQuestion), N(conditional.QuestionToken), Separator(afterQuestion), N(conditional.WhenTrue),
            EndSeparator(afterQuestion), EndSeparator(beforeQuestion), Separator(beforeColon), N(conditional.ColonToken),
            Separator(afterColon), N(conditional.WhenFalse), EndSeparator(afterColon), EndSeparator(beforeColon));
    }

    private void Emit(PrefixUnaryExpressionNode unary) =>
        Push(T(TokenFacts.Text(unary.Operator)), T(UnarySpace(unary) ? Utf8Literals.Space : Utf8String.Empty), N(unary.Operand));

    private void Emit(PostfixUnaryExpressionNode unary) =>
        Push(N(unary.Operand), T(TokenFacts.Text(unary.Operator)));

    private void Emit(DeleteExpressionNode unary) =>
        Push(T(Utf8Literals.Delete), N(unary.Expression));

    private void Emit(TypeOfExpressionNode unary) =>
        Push(T(Utf8Literals.Typeof), N(unary.Expression));

    private void Emit(VoidExpressionNode unary) =>
        Push(T(Utf8Literals.Void), N(unary.Expression));

    private void Emit(AwaitExpressionNode unary) =>
        Push(T(Utf8Literals.AwaitPrefix), N(unary.Expression));

    private void Emit(NonNullExpressionNode unary) =>
        Push(N(unary.Expression), T(Utf8Literals.Exclamation));

    private void Emit(YieldExpressionNode yield) =>
        Push(T(Utf8Literals.Yield), N(yield.AsteriskToken), T(yield.Expression is null ? Utf8String.Empty : Utf8Literals.Space), N(ProtectFromAsi(yield.Expression)));

    private void Emit(AsExpressionNode assertion) =>
        Push(N(assertion.Expression), T(Utf8Literals.As), N(assertion.Type));

    private void Emit(SatisfiesExpressionNode assertion) =>
        Push(N(assertion.Expression), T(Utf8Literals.Satisfies), N(assertion.Type));

    private void Emit(TypeAssertionNode assertion) =>
        Push(T(Utf8Literals.LessThan), N(assertion.Type), T(Utf8Literals.GreaterThan), N(assertion.Expression));

    private void Emit(ExpressionWithTypeArgumentsNode instantiation) =>
        Push(N(instantiation.Expression), TypeArguments(instantiation.TypeArguments));

    private void Emit(ArrayLiteralExpressionNode array)
    {
        if (array.Elements is not { Count: > 0 })
        {
            Push(List(array.Elements, Utf8Literals.OpenBracket, Utf8Literals.CommaSpace, Utf8Literals.CloseBracket, true));
            return;
        }
        bool preserveLines = false;
        if (array.Pos >= 0 && array.Elements is { Count: > 1 } originalElements)
            for (int i = 1; i < originalElements.Count; i++)
            {
                var previous = originalElements[i - 1];
                var current = originalElements[i];
                if (context.MostOriginal(current).Parent is ArrayLiteralExpressionNode parent
                    && parent == context.MostOriginal(previous).Parent && NewLineBetween(previous, current))
                {
                    preserveLines = true;
                    break;
                }
            }
        // The array list format carries LFPreserveLines (but not LFMultiLine), so the closing
        // bracket follows the source even when the printer option is off: an array whose `]` sits
        // on its own line takes the multi-line path, while `array.MultiLine` alone forces the break
        // through the LFPreferNewLine equivalent. Only a bracket on the last element line may use
        // the single-line list.
        bool multiLine = array.MultiLine || (context.GetFlags(array) & EmitFlags.MultiLine) != 0;
        if (!multiLine && !preserveLines && ClosingLines(array, array.Elements?.LastOrDefault(), array.Elements?.End ?? -1) == 0)
        {
            Push(List(array.Elements, Utf8Literals.OpenBracket, Utf8Literals.CommaSpace, HasTrailingComma(array.Elements) ? Utf8Literals.CommaCloseBracket : Utf8Literals.CloseBracket, true, indent: true));
            return;
        }
        var parts = RentPartBlock(4 * (array.Elements?.Count ?? 0) + 8);
        parts.AddText(Utf8Literals.OpenBracket);
        parts.Add(ListPosition(array.Elements));
        parts.AddIndent(1, multiLine);
        if (array.Elements is { } elements)
            for (int i = 0; i < elements.Count; i++)
            {
                if (i != 0)
                {
                    var previous = elements[i - 1];
                    var next = elements[i];
                    bool sameLine = previous.Pos >= 0 && previous.End >= 0 && next.Pos >= 0 && next.End >= 0
                        && context.MostOriginal(previous).Parent is { } parent && parent == context.MostOriginal(next).Parent && !NewLineBetween(previous, next);
                    parts.AddText(sameLine ? Utf8Literals.CommaSpace : Utf8Literals.Comma);
                    // The next element's comment position sits on its leading trivia, which starts with
                    // the comment, so the query must run before the line break to keep it on the same
                    // line as the delimiter (the reference printer emits "comma, comment, newline").
                    if (!fastCode && (context.GetFlags(next) & EmitFlags.NoLeadingComments) == 0 && context.GetCommentRange(next).Pos >= 0)
                        parts.AddComment(context.GetCommentRange(next).Pos, trailing: true);
                    if (!sameLine) parts.AddSimple(Part.NewLineFlag);
                }
                // The reference suppresses intervening comments for a first element that starts on a
                // line of its own: that element's leading-trivia position sits at the opening
                // bracket, so querying there pulls in a comment belonging to the bracket line
                // (measured: `const f = [  // after bracket` printed it before the first element).
                else if (!fastCode && (context.GetFlags(elements[i]) & EmitFlags.NoLeadingComments) == 0
                    && elements[i].Pos >= 0 && array.Pos >= 0 && LineOf(array.Pos) == LineOf(SkipTrivia(elements[i].Pos)))
                    parts.AddComment(context.GetCommentRange(elements[i]).Pos, trailing: true);
                parts.AddNode(elements[i]);
            }
        if (HasTrailingComma(array.Elements)) parts.AddText(Utf8Literals.Comma);
        if (array.Elements is { Count: > 0 } arrayElements)
        {
            // The reference writes the trailing comma as a token whose context is the last element,
            // so a comment on that element's line is the comma's own trailing comment; a synthesized
            // last element (a const-enum inlined value) has no range, which makes that token query a
            // no-op and drops the comment. The list-end leading query is independent of the element:
            // it only needs the list end itself to be real, and it takes the run of own-line comments
            // before the closing bracket. In this printer the two scans cannot reach the same comment
            // (a trailing scan stops at the first line break, a leading scan only collects after one).
            bool trailingComma = HasTrailingComma(array.Elements) && arrayElements.End > 0;
            if (!fastCode)
            {
                if (trailingComma && arrayElements[^1].End >= 0)
                    parts.AddComment(arrayElements.End, trailing: true);
                if (trailingComma)
                    parts.AddComment(arrayElements.End);
                else if (arrayElements[^1].End >= 0)
                    parts.AddComment(arrayElements[^1].End);
            }
        }
        // The closing bracket follows the source unless the array itself starts on a new line: the
        // reference sets LFPreferNewLine from the array's MultiLine flag (a line break right after
        // `[`) and otherwise decides from the source lines, so `five, five]);` stays on one line
        // while `[\n 1,\n 2];` breaks before the bracket. The object path keeps a constant break.
        parts.AddIndent(-1, newLine: multiLine || ClosingLines(array, array.Elements?.LastOrDefault(), array.Elements?.End ?? -1) > 0);
        parts.Add(ListPosition(array.Elements, true));
        parts.AddText(Utf8Literals.CloseBracket);
        Push(new Part(Parts: parts));
    }

    private void Emit(ObjectLiteralExpressionNode obj)
    {
        if ((obj.MultiLine || (context.GetFlags(obj) & EmitFlags.MultiLine) != 0) && obj.Properties is { Count: > 0 })
        {
            // Pushed straight onto the work stack in reverse order instead of building a parts list:
            // a container would have to be filled (copying every part), then expanded (copying them
            // all again), and this shape is one of the printer's largest allocation sources.
            pending.Push(new(NameScopeChange: -1));
            pending.Push(T(Utf8Literals.CloseBrace));
            pending.Push(ListPosition(obj.Properties, true));
            pending.Push(new(IndentationChange: -1, NewLine: true));
            // Same model as the array path: the comma token's trailing comment needs the last
            // property to keep a source range, while the list-end leading query only needs the
            // property list end to be real, so an own-line run survives a replaced initializer.
            bool trailingCommaProperties = HasTrailingComma(obj.Properties) && sourceFile is { ScriptKind: not ScriptKind.JSON };
            if (trailingCommaProperties)
            {
                if (!fastCode)
                {
                    pending.Push(new(CommentPosition: obj.Properties!.End));
                    if (obj.Properties![^1].End >= 0)
                        pending.Push(new(CommentPosition: obj.Properties.End, TrailingComment: true));
                }
                pending.Push(T(Utf8Literals.Comma));
            }
            else if (!fastCode && obj.Properties is { Count: > 0 } lastProperties && lastProperties[^1].End >= 0)
                pending.Push(new(CommentPosition: lastProperties[^1].End));
            if (obj.Properties is { } properties)
                for (int i = properties.Count - 1; i >= 0; i--)
                {
                    pending.Push(N(properties[i]));
                    if (i == 0)
                    {
                        if (!fastCode)
                            pending.Push(new(CommentPosition: (context.GetFlags(properties[i]) & EmitFlags.NoLeadingComments) == 0
                                && properties[i].Pos >= 0 && obj.Pos >= 0 && LineOf(obj.Pos) == LineOf(SkipTrivia(properties[i].Pos))
                                ? context.GetCommentRange(properties[i]).Pos : -1, ListComment: true));
                    }
                    else
                    {
                        var previous = properties[i - 1];
                        var next = properties[i];
                        bool sameLine = previous.Pos >= 0 && previous.End >= 0 && next.Pos >= 0 && next.End >= 0
                            && context.MostOriginal(previous).Parent is { } parent && parent == context.MostOriginal(next).Parent && !NewLineBetween(previous, next);
                        if (!sameLine) pending.Push(new(NewLine: true));
                        if (!fastCode)
                            pending.Push(new(CommentPosition: (context.GetFlags(next) & EmitFlags.NoLeadingComments) == 0
                                ? context.GetCommentRange(next).Pos : -1, TrailingComment: true));
                        pending.Push(T(sameLine ? Utf8Literals.CommaSpace : Utf8Literals.Comma));
                    }
                }
            pending.Push(new(IndentationChange: 1, NewLine: true));
            pending.Push(ListPosition(obj.Properties));
            pending.Push(T(Utf8Literals.OpenBrace));
            pending.Push(Generate(obj.Properties));
            pending.Push(new(NameScopeChange: 1));
            return;
        }
        pending.Push(new(NameScopeChange: -1));
        if (obj.Properties is { Count: > 0 })
            PushList(
                obj.Properties,
                Utf8Literals.OpenBraceSpace,
                Utf8Literals.CommaSpace,
                HasTrailingComma(obj.Properties) && sourceFile is { ScriptKind: not ScriptKind.JSON } ? Utf8Literals.CommaSpaceCloseBrace : Utf8Literals.SpaceCloseBrace, indent: true);
        else
            PushList(obj.Properties, Utf8Literals.OpenBrace, default, Utf8Literals.CloseBrace, required: true);
        pending.Push(Generate(obj.Properties));
        pending.Push(new(NameScopeChange: 1));
    }

    private void Emit(PropertyAssignmentNode property)
    {
        pending.PushNode(property.Initializer);
        pending.PushText(Utf8Literals.ColonSpace);
        PushAnnotation(property.Type);
        pending.PushNode(property.PostfixToken);
        pending.PushNode(property.Name);
        PushModifiers(property);
    }

    private void Emit(ShorthandPropertyAssignmentNode shorthand) =>
        Push(
            N(shorthand.Name),
            shorthand.ObjectAssignmentInitializer is null ? default : S(T(Utf8Literals.AssignmentSeparator), N(shorthand.ObjectAssignmentInitializer)));

    private void Emit(SpreadAssignmentNode spread) =>
        Push(T(Utf8Literals.Ellipsis), N(spread.Expression));

    private void Emit(SpreadElementNode spread) =>
        Push(T(Utf8Literals.Ellipsis), N(spread.Expression));

    private void Emit(ArrowFunctionNode arrow) =>
        Push(
            Modifiers(arrow),
            Scoped(Generate(arrow.Parameters), TypeArguments(arrow.TypeParameters),
            SimpleArrow(arrow) ? N(arrow.Parameters![0]) : Parameters(arrow.Parameters),
            Annotation(arrow.Type),
            T(Utf8Literals.Space), N(arrow.EqualsGreaterThanToken), T(Utf8Literals.Space),
            N(arrow.Body)));

    private void Emit(FunctionExpressionNode function) =>
        Push(
            Modifiers(function),
            T(Utf8Literals.Function),
            N(function.AsteriskToken),
            T(Utf8Literals.Space),
            N(function.Name),
            Scoped(Generate(function.Parameters), SignatureTypeArgumentsOrParameters(function, function.TypeParameters), Parameters(function.Parameters),
                Annotation(function.Type), Body(function.Body)));

    private void Emit(FunctionDeclarationNode function) =>
        Push(
            Modifiers(function),
            T(Utf8Literals.Function),
            N(function.AsteriskToken),
            T(Utf8Literals.Space),
            N(function.Name),
            Scoped(Generate(function.Parameters), SignatureTypeArgumentsOrParameters(function, function.TypeParameters), Parameters(function.Parameters),
                Annotation(function.Type), Body(function.Body)));

    private void Emit(MethodDeclarationNode method) =>
        Push(
            Modifiers(method),
            N(method.AsteriskToken),
            N(method.Name),
            N(method.PostfixToken),
            Scoped(Generate(method.Parameters), SignatureTypeArgumentsOrParameters(method, method.TypeParameters), Parameters(method.Parameters),
                Annotation(method.Type), Body(method.Body)));

    private void Emit(GetAccessorDeclarationNode accessor) =>
        Push(
            Modifiers(accessor),
            T(Utf8Literals.GetPrefix),
            N(accessor.Name),
            Scoped(Generate(accessor.Parameters), SignatureTypeArgumentsOrParameters(accessor, accessor.TypeParameters), Parameters(accessor.Parameters),
                Annotation(accessor.Type), Body(accessor.Body)));

    private void Emit(SetAccessorDeclarationNode accessor) =>
        Push(
            Modifiers(accessor),
            T(Utf8Literals.SetPrefix),
            N(accessor.Name),
            Scoped(Generate(accessor.Parameters), SignatureTypeArgumentsOrParameters(accessor, accessor.TypeParameters), Parameters(accessor.Parameters),
                Annotation(accessor.Type), Body(accessor.Body)));

    private void Emit(ConstructorDeclarationNode constructor) =>
        Push(
            Modifiers(constructor),
            T(Utf8Literals.Constructor),
            Scoped(Generate(constructor.Parameters), SignatureTypeArgumentsOrParameters(constructor, constructor.TypeParameters), Parameters(constructor.Parameters),
                Annotation(constructor.Type), Body(constructor.Body)));

    private void Emit(ParameterDeclarationNode parameter)
    {
        PushInitializer(parameter.Initializer);
        PushAnnotation(parameter.Type);
        Push(Modifiers(parameter), N(parameter.DotDotDotToken), N(parameter.Name), N(parameter.QuestionToken));
    }

    private void Emit(PropertyDeclarationNode property) =>
        Push(
            Modifiers(property),
            N(property.Name),
            N(property.PostfixToken),
            Annotation(property.Type),
            Initializer(property.Initializer),
            Semicolon());

    private void PushClass(SyntaxNode type, IdentifierNode? name, NodeList? typeParameters, NodeList? heritageClauses, NodeList? members)
    {
        bool indented = (context.GetFlags(type) & EmitFlags.Indented) != 0;
        pending.PushIndent(indented ? -1 : 0);
        pending.PushNameScope(-1);
        PushBlockMembers(members);
        pending.PushGenerateList(members);
        pending.PushNameScope(1);
        pending.PushText(Utf8Literals.Space);
        PushList(heritageClauses, default, default, default);
        pending.PushIndent(indented ? 1 : 0);
        PushList(typeParameters, Utf8Literals.LessThan, Utf8Literals.CommaSpace, Utf8Literals.GreaterThan);
        pending.PushNode(name);
        pending.PushText(name is null ? Utf8String.Empty : Utf8Literals.Space);
        pending.PushText(Utf8Literals.Class);
        PushModifiers(type);
    }

    private void Emit(ClassExpressionNode type) =>
        PushClass(type, type.Name, type.TypeParameters, type.HeritageClauses, type.Members);

    private void Emit(ClassDeclarationNode type) =>
        PushClass(type, type.Name, type.TypeParameters, type.HeritageClauses, type.Members);

    private void Emit(ClassStaticBlockDeclarationNode block) =>
        Push(T(Utf8Literals.StaticPrefix), Scoped(N(block.Body)));

    private void Emit(HeritageClauseNode heritage) =>
        Push(T(heritage.Token == K.ExtendsKeyword ? Utf8Literals.ExtendsClause : Utf8Literals.ImplementsClause), List(heritage.Types, Utf8String.Empty, Utf8Literals.CommaSpace, Utf8String.Empty));

    private void Emit(BlockNode block) =>
        PushBlockBody(block);

    private void Emit(ModuleBlockNode block)
    {
        if (block.Statements is not { Count: > 0 } && SingleLine(block))
            PushBraces(block.Statements, default, true);
        else
            PushBlockMembers(block.Statements, endComments: true);
    }

    private void Emit(SourceFileNode file) =>
        EmitSourceFile(file);

    private void Emit(ExpressionStatementNode statement) =>
        Push(N(statement.Expression), sourceFile?.ScriptKind == ScriptKind.JSON && (statement.Expression!.Flags & NodeFlags.Synthesized) == 0 ? default : Semicolon());

    private void Emit(ReturnStatementNode statement) =>
        Push(T(Utf8Literals.Return), T(statement.Expression is null ? Utf8String.Empty : Utf8Literals.Space), N(ProtectFromAsi(statement.Expression)), Semicolon());

    private void Emit(ThrowStatementNode statement) =>
        Push(T(Utf8Literals.Throw), N(ProtectFromAsi(statement.Expression)), Semicolon());

    private void Emit(VariableStatementNode statement)
    {
        pending.PushSimple(Part.TrailingSemicolonFlag);
        pending.PushNode(statement.DeclarationList);
        PushModifiers(statement);
    }

    private void Emit(VariableDeclarationListNode list)
    {
        PushList(list.Declarations, Utf8String.Empty, Utf8Literals.CommaSpace, Utf8String.Empty);
        pending.Push(T(VariableKind(list.Flags)));
    }

    private void Emit(VariableDeclarationNode variable)
    {
        var overrides = context.Overrides(variable);
        if ((overrides & EmitContext.OmitInitializerBit) == 0)
            PushInitializer(variable.Initializer);
        if ((overrides & EmitContext.OmitTypeBit) == 0)
        {
            PushAnnotation(variable.Type);
            pending.PushNode(variable.ExclamationToken);
        }
        pending.PushNode(variable.Name);
    }

    private void Emit(BindingPatternNode pattern) =>
        Push(
            pattern.Kind == K.ObjectBindingPattern
                ? pattern.Elements is { Count: > 0, HasTrailingComma: true }
                    ? List(pattern.Elements, Utf8Literals.OpenBraceSpace, Utf8Literals.CommaSpace, Utf8Literals.CommaSpaceCloseBrace)
                    : Braces(pattern.Elements, Utf8Literals.CommaSpace)
                : List(pattern.Elements, Utf8Literals.OpenBracket, Utf8Literals.CommaSpace,
                    pattern.Elements is { Count: > 0 } elements && (elements.HasTrailingComma || elements[^1] is OmittedExpressionNode or BindingElementNode { Name: null })
                        ? Utf8Literals.CommaCloseBracket : Utf8Literals.CloseBracket, true));

    private void Emit(BindingElementNode element) =>
        Push(
            N(element.DotDotDotToken),
            element.PropertyName is null ? default : S(N(element.PropertyName), T(Utf8Literals.ColonSpace)),
            N(element.Name),
            Initializer(element.Initializer));

    private void Emit(IfStatementNode statement) =>
        Push(
            T(Utf8Literals.If),
            N(statement.Expression),
            T(Utf8Literals.CloseParen),
            Embedded(statement.ThenStatement),
            statement.ElseStatement is null ? default : S(options.PreserveSourceNewlines
                ? LineOrSpace(statement, statement.ThenStatement!, statement.ElseStatement) : new(NewLine: true), T(Utf8Literals.ElseKeyword),
                statement.ElseStatement is IfStatementNode ? S(T(Utf8Literals.Space), N(statement.ElseStatement)) : Embedded(statement.ElseStatement)));

    private void Emit(WhileStatementNode statement) =>
        Push(T(Utf8Literals.While), N(statement.Expression), T(Utf8Literals.CloseParen), Embedded(statement.Statement));

    private void Emit(DoStatementNode statement) =>
        Push(T(Utf8Literals.DoKeyword), Embedded(statement.Statement), options.PreserveSourceNewlines
            ? LineOrSpace(statement, statement.Statement!, statement.Expression!) : statement.Statement is BlockNode ? T(Utf8Literals.Space) : new(NewLine: true),
            T(Utf8Literals.While), N(statement.Expression), T(Utf8Literals.CloseParen), Semicolon());

    private void Emit(ForStatementNode statement) =>
        Push(T(Utf8Literals.ForStatementPrefix), N(statement.Initializer), T(statement.Condition is null ? Utf8Literals.Semicolon : Utf8Literals.SemicolonSpace), N(statement.Condition),
            T(statement.Incrementor is null ? Utf8Literals.Semicolon : Utf8Literals.SemicolonSpace), N(statement.Incrementor), T(Utf8Literals.CloseParen), Embedded(statement.Statement));

    private void Emit(ForInOrOfStatementNode statement) =>
        Push(
            T(Utf8Literals.ForPrefix),
            statement.AwaitModifier is null ? default : S(N(statement.AwaitModifier), T(Utf8Literals.Space)),
            T(Utf8Literals.OpenParen),
            N(statement.Initializer),
            T(statement.Kind == K.ForOfStatement ? Utf8Literals.Of : Utf8Literals.In),
            N(statement.Expression),
            T(Utf8Literals.CloseParen),
            Embedded(statement.Statement));

    private void Emit(BreakStatementNode statement) =>
        Push(T(Utf8Literals.Break), statement.Label is null ? default : S(T(Utf8Literals.Space), N(statement.Label)), Semicolon());

    private void Emit(ContinueStatementNode statement) =>
        Push(T(Utf8Literals.Continue), statement.Label is null ? default : S(T(Utf8Literals.Space), N(statement.Label)), Semicolon());

    private void Emit(LabeledStatementNode statement) =>
        Push(N(statement.Label), T(Utf8Literals.ColonSpace), N(statement.Statement));

    private void Emit(WithStatementNode statement) =>
        Push(T(Utf8Literals.WithStatementPrefix), N(statement.Expression), T(Utf8Literals.CloseParen), Embedded(statement.Statement));

    private void Emit(SwitchStatementNode statement) =>
        Push(T(Utf8Literals.Switch), N(statement.Expression), T(Utf8Literals.CloseParenSpace), N(statement.CaseBlock));

    private void Emit(CaseBlockNode block) =>
        // The clause list carries the comments before the closing brace: without the list-end
        // query they fall through to the `}` token query, which runs after the indent has been
        // decreased and prints them one level too shallow.
        PushBlockMembers(block.Clauses, endComments: true);

    private void Emit(CaseClauseNode clause) => EmitClause(clause, clause.Expression, clause.Statements);

    private void Emit(DefaultClauseNode clause) => EmitClause(clause, null, clause.Statements);

    private void EmitClause(SyntaxNode clause, SyntaxNode? expression, NodeList? statements)
    {
        bool single = statements is { Count: 1 } && (sourceFile is null || clause.Pos < 0 || clause.End < 0
            || statements[0].Pos < 0 || statements[0].End < 0 || LineOf(SkipTrivia(clause.Pos)) == LineOf(SkipTrivia(statements[0].Pos)));
        bool preserve = options.PreserveSourceNewlines;
        pending.Push(ListPosition(statements, true));
        if (!single)
            pending.PushIndent(-1);
        if (statements is not null)
            for (int i = statements.Count - 1; i >= 0; i--)
            {
                pending.PushNode(statements[i]);
                pending.Push(preserve
                    ? ListBoundary(clause, i == 0 ? null : statements[i - 1], statements[i], !single, single)
                    : single ? T(Utf8Literals.Space) : new(NewLine: true));
            }
        pending.Push(ListPosition(statements));
        if (!single)
            pending.PushIndent(1);
        pending.PushText(Utf8Literals.Colon);
        if (expression is null)
            pending.PushText(Utf8Literals.Default);
        else
        {
            pending.PushNode(expression);
            pending.PushText(Utf8Literals.Case);
        }
    }

    private void Emit(TryStatementNode statement) =>
        Push(
            T(Utf8Literals.Try),
            N(statement.TryBlock),
            statement.CatchClause is null ? default : S(LineOrSpace(statement, statement.TryBlock!, statement.CatchClause), N(statement.CatchClause)),
            statement.FinallyBlock is null ? default : S(LineOrSpace(statement, (SyntaxNode?)statement.CatchClause ?? statement.TryBlock!, statement.FinallyBlock), T(Utf8Literals.FinallySpace), N(statement.FinallyBlock)));

    private void Emit(CatchClauseNode clause) =>
        Push(
            T(Utf8Literals.Catch),
            clause.VariableDeclaration is null ? default : S(T(Utf8Literals.SpaceOpenParen), N(clause.VariableDeclaration), T(Utf8Literals.CloseParen)),
            T(Utf8Literals.Space),
            N(clause.Block));

    private void Emit(TypeAliasDeclarationNode alias)
    {
        pending.PushSimple(Part.TrailingSemicolonFlag);
        pending.PushNode(alias.Type);
        pending.PushText(Utf8Literals.AssignmentSeparator);
        if (alias.TypeParameters is not null)
            PushList(alias.TypeParameters, Utf8Literals.LessThan, Utf8Literals.CommaSpace, Utf8Literals.GreaterThan);
        pending.PushNode(alias.Name);
        pending.PushText(Utf8Literals.TypePrefix);
        PushModifiers(alias);
    }

    private void Emit(InterfaceDeclarationNode type)
    {
        pending.PushNameScope(-1);
        PushBlockMembers(type.Members);
        pending.PushGenerateList(type.Members);
        pending.PushNameScope(1);
        pending.PushText(Utf8Literals.Space);
        if (type.HeritageClauses is not null)
            PushList(type.HeritageClauses, default, default, default);
        if (type.TypeParameters is not null)
            PushList(type.TypeParameters, Utf8Literals.LessThan, Utf8Literals.CommaSpace, Utf8Literals.GreaterThan);
        pending.PushNode(type.Name);
        pending.PushText(Utf8Literals.InterfacePrefix);
        PushModifiers(type);
    }

    private void Emit(EnumDeclarationNode enumeration)
    {
        PushBlockMembers(enumeration.Members, comma: true);
        pending.PushText(Utf8Literals.Space);
        pending.PushNode(enumeration.Name);
        pending.PushText(Utf8Literals.Enum);
        PushModifiers(enumeration);
    }

    private void Emit(EnumMemberNode member) =>
        Push(N(member.Name), Initializer(member.Initializer));

    private void Emit(ModuleDeclarationNode module) =>
        EmitModule(module);

    private void Emit(ImportDeclarationNode import) =>
        Push(
            Modifiers(import),
            T(Utf8Literals.ImportPrefix),
            N(import.ImportClause),
            import.ImportClause is null ? default : T(Utf8Literals.From),
            N(import.ModuleSpecifier),
            import.Attributes is null ? default : S(T(Utf8Literals.Space), N(import.Attributes)), Semicolon());

    private void Emit(ImportClauseNode clause) =>
        Push(clause.PhaseModifier == K.Unknown ? default : T(clause.PhaseModifier switch
        {
            K.TypeKeyword => Utf8Literals.TypePrefix,
            K.SourceKeyword => Utf8Literals.SourcePrefix,
            _ => Utf8Literals.DeferPrefix
        }), N(clause.Name),
            clause.Name is not null && clause.NamedBindings is not null ? T(Utf8Literals.CommaSpace) : default, N(clause.NamedBindings));

    private void Emit(NamespaceImportNode import) =>
        Push(T(Utf8Literals.NamespaceImportPrefix), N(import.Name));

    private void Emit(NamedImportsNode imports) =>
        Push(NamedBindings(imports, imports.Elements));

    private void Emit(ImportSpecifierNode import) =>
        Push(
            import.IsTypeOnly ? T(Utf8Literals.TypePrefix) : default,
            import.PropertyName is null ? default : S(N(import.PropertyName), T(Utf8Literals.As)),
            N(import.Name));

    private void Emit(ImportEqualsDeclarationNode import) =>
        Push(
            Modifiers(import),
            T(import.IsTypeOnly ? Utf8Literals.ImportType : Utf8Literals.ImportPrefix),
            N(import.Name),
            T(Utf8Literals.AssignmentSeparator),
            N(import.ModuleReference),
            Semicolon());

    private void Emit(ExternalModuleReferenceNode reference) =>
        Push(T(Utf8Literals.Require), N(reference.Expression), T(Utf8Literals.CloseParen));

    private void Emit(ExportDeclarationNode export) =>
        Push(
            Modifiers(export),
            T(export.IsTypeOnly ? Utf8Literals.ExportType : Utf8Literals.ExportPrefix),
            export.ExportClause is null ? T(Utf8Literals.Asterisk) : N(export.ExportClause),
            export.ModuleSpecifier is null ? default : S(T(Utf8Literals.From), N(export.ModuleSpecifier)),
            export.Attributes is null ? default : S(T(Utf8Literals.Space), N(export.Attributes)), Semicolon());

    private void Emit(ExportAssignmentNode export) =>
        Push(Modifiers(export), T(export.IsExportEquals ? Utf8Literals.ExportAssignmentPrefix : Utf8Literals.ExportDefault), N(export.Expression), Semicolon());

    private void Emit(NamedExportsNode exports) =>
        Push(NamedBindings(exports, exports.Elements));

    private Part NamedBindings(SyntaxNode parent, NodeList? nodes)
    {
        if (!options.PreserveSourceNewlines || nodes is not { Count: > 0 })
            return nodes is { Count: > 0, HasTrailingComma: true }
                ? List(nodes, Utf8Literals.OpenBraceSpace, Utf8Literals.CommaSpace, Utf8Literals.CommaSpaceCloseBrace) : Braces(nodes, Utf8Literals.CommaSpace);
        bool multiLine = (context.GetFlags(parent) & EmitFlags.MultiLine) != 0;
        var parts = RentPartBlock(4 * nodes.Count + 8);
        parts.AddText(Utf8Literals.OpenBrace);
        parts.Add(ListPosition(nodes));
        if (multiLine) parts.AddIndent(1);
        for (int i = 0; i < nodes.Count; i++)
        {
            if (i > 0) parts.AddText(Utf8Literals.Comma);
            bool newLine = i == 0 ? multiLine || LeadingLines(parent, nodes[i]) > 0 : SeparatingLines(nodes[i - 1], nodes[i], multiLine) > 0;
            bool indent = newLine && i > 0 && !multiLine;
            if (indent) parts.AddIndent(1);
            if (newLine) parts.AddSimple(Part.NewLineFlag);
            else parts.AddText(Utf8Literals.Space);
            if (!fastCode) parts.AddComment((context.GetFlags(nodes[i]) & EmitFlags.NoLeadingComments) == 0 ? context.GetCommentRange(nodes[i]).Pos : -1, list: true);
            parts.AddNode(nodes[i]);
            if (indent) parts.AddIndent(-1);
        }
        if (nodes.HasTrailingComma) parts.AddText(Utf8Literals.Comma);
        if (!fastCode) parts.AddComment(nodes.HasTrailingComma && nodes.End > 0 ? nodes.End : nodes[^1].End);
        parts.Add(ListPosition(nodes, true));
        if (multiLine) parts.AddIndent(-1);
        if (multiLine || ClosingLines(parent, nodes[^1], nodes.End) > 0) parts.AddSimple(Part.NewLineFlag);
        else parts.AddText(Utf8Literals.Space);
        parts.AddText(Utf8Literals.CloseBrace);
        return new(Parts: parts);
    }

    private void Emit(ExportSpecifierNode export) =>
        Push(
            export.IsTypeOnly ? T(Utf8Literals.TypePrefix) : default,
            export.PropertyName is null ? default : S(N(export.PropertyName), T(Utf8Literals.As)),
            N(export.Name));

    private void Emit(NamespaceExportNode export) =>
        Push(T(Utf8Literals.NamespaceImportPrefix), N(export.Name));

    private void Emit(NamespaceExportDeclarationNode export) =>
        Push(T(Utf8Literals.ExportAsNamespace), N(export.Name), Semicolon());

    private void Emit(ImportAttributesNode attributes)
    {
        if (ParentState()?.Node is ImportTypeNode)
            Push(T(attributes.Token == K.AssertKeyword ? Utf8Literals.AssertPrefix : Utf8Literals.WithPrefix), Braces(attributes.Attributes, Utf8Literals.CommaSpace), T(Utf8Literals.SpaceCloseBrace));
        else
            Push(T(attributes.Token == K.AssertKeyword ? Utf8Literals.AssertSpace : Utf8Literals.WithSpace), Braces(attributes.Attributes, Utf8Literals.CommaSpace));
    }

    private void Emit(ImportAttributeNode attribute) =>
        Push(N(attribute.Name), T(Utf8Literals.ColonSpace), N(attribute.Value));

    private void Emit(DecoratorNode decorator) =>
        Push(T(Utf8Literals.At), N(decorator.Expression));

    private void Emit(TypeParameterDeclarationNode parameter) =>
        Push(
            Modifiers(parameter),
            N(parameter.Name),
            parameter.Constraint is null ? default : S(T(Utf8Literals.Extends), N(parameter.Constraint)),
            Initializer(parameter.DefaultType));

    private void Emit(TypeReferenceNode reference) =>
        Push(N(reference.TypeName), TypeArguments(reference.TypeArguments));

    private void Emit(TypeQueryNode query) =>
        Push(T(Utf8Literals.Typeof), N(query.ExprName), query.TypeArguments is { Count: > 0 } ? TypeArguments(query.TypeArguments) : default);

    private void Emit(TypeLiteralNode literal) =>
        PushTypeMembers(literal);

    private void Emit(ArrayTypeNode array) =>
        Push(N(array.ElementType), T(Utf8Literals.EmptyBrackets));

    private void Emit(TupleTypeNode tuple)
    {
        if ((context.GetFlags(tuple) & EmitFlags.SingleLine) != 0)
            PushList(tuple.Elements, Utf8Literals.OpenBracket, Utf8Literals.CommaSpace, Utf8Literals.CloseBracket, required: true);
        else
            PushBlockMembers(tuple.Elements, comma: true, open: Utf8Literals.OpenBracket, close: Utf8Literals.CloseBracket, trailingComma: false);
    }

    private void Emit(NamedTupleMemberNode member) =>
        Push(N(member.DotDotDotToken), N(member.Name), N(member.QuestionToken), T(Utf8Literals.ColonSpace), N(member.Type));

    private void Emit(OptionalTypeNode optional) =>
        Push(N(optional.Type), T(Utf8Literals.QuestionMark));

    private void Emit(RestTypeNode rest) =>
        Push(T(Utf8Literals.Ellipsis), N(rest.Type));

    private void Emit(UnionTypeNode union) =>
        Push(List(union.Types, Utf8String.Empty, Utf8Literals.UnionSeparator, Utf8String.Empty));

    private void Emit(IntersectionTypeNode intersection) =>
        Push(List(intersection.Types, Utf8String.Empty, Utf8Literals.IntersectionSeparator, Utf8String.Empty));

    private void Emit(ConditionalTypeNode conditional) =>
        Push(
            N(conditional.CheckType),
            T(Utf8Literals.Extends),
            N(conditional.ExtendsType),
            T(Utf8Literals.QuestionSeparator),
            N(conditional.TrueType),
            T(Utf8Literals.ColonSeparator),
            N(conditional.FalseType));

    private void Emit(InferTypeNode infer) =>
        Push(T(Utf8Literals.Infer), N(infer.TypeParameter));

    private void Emit(ParenthesizedTypeNode parenthesized) =>
        Push(T(Utf8Literals.OpenParen), N(parenthesized.Type), T(Utf8Literals.CloseParen));

    private void Emit(TypeOperatorNode operation)
    {
        pending.PushNode(operation.Type);
        pending.PushText(operation.Operator switch
        {
            K.KeyOfKeyword => Utf8Literals.KeyOfSpace,
            K.UniqueKeyword => Utf8Literals.UniqueSpace,
            _ => Utf8Literals.ReadonlySpace,
        });
    }

    private void Emit(IndexedAccessTypeNode indexed) =>
        Push(N(indexed.ObjectType), T(Utf8Literals.OpenBracket), N(indexed.IndexType), T(Utf8Literals.CloseBracket));

    private void Emit(ImportTypeNode import) =>
        Push(T(import.IsTypeOf ? Utf8Literals.TypeofImport : Utf8Literals.ImportCallPrefix), N(import.Argument),
            import.Attributes is null
                ? default
                : S(T(Utf8Literals.CommaSpace), N(import.Attributes)),
            T(Utf8Literals.CloseParen),
            import.Qualifier is null ? default : S(T(Utf8Literals.Dot), N(import.Qualifier)), TypeArguments(import.TypeArguments));

    private void Emit(MappedTypeNode mapped)
    {
        bool single = (context.GetFlags(mapped) & EmitFlags.SingleLine) != 0;
        Push(
            T(Utf8Literals.OpenBrace), single ? T(Utf8Literals.Space) : new(IndentationChange: 1, NewLine: true),
            mapped.ReadonlyToken is null
                ? default
                : S(N(mapped.ReadonlyToken), T(mapped.ReadonlyToken.Kind is K.PlusToken or K.MinusToken ? Utf8Literals.ReadonlySpace : Utf8Literals.Space)),
            T(Utf8Literals.OpenBracket),
            positions is null ? default : new(PositionTarget: mapped.TypeParameter),
            N(mapped.TypeParameter?.Name),
            T(Utf8Literals.In),
            N(mapped.TypeParameter?.Constraint),
            positions is null ? default : new(PositionTarget: mapped.TypeParameter, EndPosition: true),
            mapped.NameType is null ? default : S(T(Utf8Literals.As), N(mapped.NameType)),
            T(Utf8Literals.CloseBracket),
            mapped.QuestionToken is null
                ? default
                : S(N(mapped.QuestionToken), mapped.QuestionToken.Kind is K.PlusToken or K.MinusToken ? T(Utf8Literals.QuestionMark) : default),
            Annotation(mapped.Type), Semicolon(),
            mapped.Members is { Count: > 0 } ? S(single ? T(Utf8Literals.Space) : new(NewLine: true),
                List(mapped.Members, default, single ? Utf8Literals.Space : Utf8Literals.NewLine, default)) : default,
            single ? T(Utf8Literals.Space) : new(IndentationChange: -1, NewLine: true), T(Utf8Literals.CloseBrace));
    }

    private void Emit(LiteralTypeNode literal) =>
        Push(N(literal.Literal));

    private void Emit(TypePredicateNode predicate) =>
        Push(
            predicate.AssertsModifier is null ? default : S(N(predicate.AssertsModifier), T(Utf8Literals.Space)),
            N(predicate.ParameterName),
            predicate.Type is null ? default : S(T(Utf8Literals.Is), N(predicate.Type)));

    private void Emit(FunctionTypeNode function) =>
        Push(Scoped(Generate(function.Parameters), SignatureTypeArgumentsOrParameters(function, function.TypeParameters), Parameters(function.Parameters), T(Utf8Literals.ArrowSeparator), N(function.Type)));

    private void Emit(ConstructorTypeNode function) =>
        Push(
            Modifiers(function),
            T(Utf8Literals.NewPrefix),
            Scoped(Generate(function.Parameters), SignatureTypeArgumentsOrParameters(function, function.TypeParameters),
            Parameters(function.Parameters),
            T(Utf8Literals.ArrowSeparator),
            N(function.Type)));

    private void Emit(PropertySignatureDeclarationNode property)
    {
        pending.PushSimple(Part.TrailingSemicolonFlag);
        PushInitializer(property.Initializer);
        PushAnnotation(property.Type);
        pending.PushNode(property.PostfixToken);
        pending.PushNode(property.Name);
        PushModifiers(property);
    }

    private void Emit(MethodSignatureDeclarationNode method) =>
        Push(
            Modifiers(method),
            N(method.Name),
            N(method.PostfixToken),
            Scoped(Generate(method.Parameters), SignatureTypeArgumentsOrParameters(method, method.TypeParameters),
            Parameters(method.Parameters),
            Annotation(method.Type),
            Semicolon()));

    private void Emit(CallSignatureDeclarationNode signature) =>
        Push(Scoped(Generate(signature.Parameters), SignatureTypeArgumentsOrParameters(signature, signature.TypeParameters), Parameters(signature.Parameters), Annotation(signature.Type), Semicolon()));

    private void Emit(ConstructSignatureDeclarationNode signature) =>
        Push(
            T(Utf8Literals.NewPrefix),
            Scoped(Generate(signature.Parameters), SignatureTypeArgumentsOrParameters(signature, signature.TypeParameters),
            Parameters(signature.Parameters),
            Annotation(signature.Type),
            Semicolon()));

    private void Emit(IndexSignatureDeclarationNode signature) =>
        Push(Modifiers(signature), Scoped(Generate(signature.Parameters), List(signature.Parameters, Utf8Literals.OpenBracket, Utf8Literals.CommaSpace, Utf8Literals.CloseBracket, true), Annotation(signature.Type), Semicolon()));

    private void Emit(TemplateLiteralTypeNode template) =>
        Push(N(template.Head), List(template.TemplateSpans, Utf8String.Empty, Utf8String.Empty, Utf8String.Empty));

    private void Emit(TemplateLiteralTypeSpanNode span) =>
        Push(N(span.Type), N(span.Literal));

    private void Emit(JsxElementNode jsx) =>
        Push(N(jsx.OpeningElement), List(jsx.Children, Utf8String.Empty, Utf8String.Empty, Utf8String.Empty), N(jsx.ClosingElement));

    private void Emit(JsxSelfClosingElementNode jsx) =>
        Push(T(Utf8Literals.LessThan), N(jsx.TagName), TypeArguments(jsx.TypeArguments),
            T(Utf8Literals.Space), N(jsx.Attributes), T(Utf8Literals.JsxSelfClosingTagEnd));

    private void Emit(JsxOpeningElementNode jsx) =>
        Push(T(Utf8Literals.LessThan), N(jsx.TagName), TypeArguments(jsx.TypeArguments),
            jsx.Attributes is JsxAttributesNode { Properties.Count: > 0 } ? T(Utf8Literals.Space) : default, N(jsx.Attributes),
            options.PreserveSourceNewlines && ClosingLines(jsx, jsx.Attributes) > 0 ? new(NewLine: true) : default, T(Utf8Literals.GreaterThan));

    private void Emit(JsxClosingElementNode jsx) =>
        Push(T(Utf8Literals.JsxClosingTagPrefix), N(jsx.TagName), T(Utf8Literals.GreaterThan));

    private void Emit(JsxAttributesNode attributes) =>
        Push(List(attributes.Properties, default, Utf8Literals.Space, default));

    private void Emit(JsxAttributeNode attribute) =>
        Push(N(attribute.Name), attribute.Initializer is null ? default : S(T(Utf8Literals.EqualsToken), N(attribute.Initializer)));

    private void Emit(JsxSpreadAttributeNode attribute) =>
        Push(T(Utf8Literals.OpenBraceEllipsis), N(attribute.Expression), T(Utf8Literals.CloseBrace));

    private void Emit(JsxExpressionNode expression)
    {
        bool indent = !SingleLine(expression);
        Push(indent ? new(IndentationChange: 1) : default, T(Utf8Literals.OpenBrace), N(expression.DotDotDotToken),
            N(expression.Expression), T(Utf8Literals.CloseBrace), indent ? new(IndentationChange: -1) : default);
    }

    private void Emit(JsxTextNode text) =>
        Literal(text.Text.Span);

    private void Emit(JsxFragmentNode fragment) =>
        Push(N(fragment.OpeningFragment), List(fragment.Children, Utf8String.Empty, Utf8String.Empty, Utf8String.Empty), N(fragment.ClosingFragment));

    private void Emit(JsxNamespacedNameNode name) =>
        Push(N(name.Namespace), T(Utf8Literals.Colon), N(name.Name));

    private void EmitModule(ModuleDeclarationNode module)
    {
        var parts = RentPartBlock(8);
        parts.Add(Modifiers(module));
        if (module.Keyword != K.GlobalKeyword)
            parts.AddText(module.Keyword == K.NamespaceKeyword ? Utf8Literals.Namespace : Utf8Literals.ModulePrefix);
        parts.AddNode(module.Name);
        var body = module.Body;
        while (body is ModuleDeclarationNode nested)
        {
            cancellation.ThrowIfCancellationRequested();
            parts.AddText(Utf8Literals.Dot);
            parts.AddNode(nested.Name);
            body = nested.Body;
        }
        if (module.Attributes is not null)
            parts.Add(S(T(Utf8Literals.WithSeparator), N(module.Attributes)));
        parts.Add(Body(body));
        pending.Push(new(Parts: parts));
    }

    private Utf8String TemplateText(Utf8String text, Utf8String raw, bool noAscii = false)
    {
        if (raw.Length != 0 || text.Length == 0)
            return raw;
        return Checker.QuoteSymbolText(text, '`', !options.NeverAsciiEscape && !noAscii)[1..^1];
    }

    private static bool UnarySpace(PrefixUnaryExpressionNode node) => node.Operator is K.PlusToken or K.MinusToken
                && node.Operand is PrefixUnaryExpressionNode operand
                && (operand.Operator == node.Operator || node.Operator == K.PlusToken && operand.Operator == K.PlusPlusToken
                    || node.Operator == K.MinusToken && operand.Operator == K.MinusMinusToken);

    private static bool SimpleArrow(ArrowFunctionNode node) => node.TypeParameters is null && node.Type is null
                && node.Modifiers is null or { Count: 0 } && node.Parameters is { Count: 1, HasTrailingComma: false } parameters
                && parameters[0] is ParameterDeclarationNode { Name: IdentifierNode, Modifiers: null, DotDotDotToken: null, QuestionToken: null, Type: null, Initializer: null } parameter
                && parameter.Pos == node.Pos;

    private static Utf8String VariableKind(NodeFlags flags) => (flags & NodeFlags.AwaitUsing) == NodeFlags.AwaitUsing ? Utf8Literals.AwaitUsingPrefix
                : (flags & NodeFlags.Using) != 0 ? Utf8Literals.UsingPrefix : (flags & NodeFlags.Const) != 0 ? Utf8Literals.ConstPrefix
                : (flags & NodeFlags.Let) != 0 ? Utf8Literals.LetPrefix : Utf8Literals.Var;
}
