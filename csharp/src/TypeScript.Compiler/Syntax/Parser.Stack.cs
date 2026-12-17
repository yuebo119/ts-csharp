using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Diagnostics;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Syntax;

public sealed partial class Parser
{
    private readonly Stack<List<SyntaxNode>> nodeLists = [];
    private readonly Stack<NodeBuilder> nodeBuilderPool = [];

    private List<SyntaxNode> RentNodeList() => nodeLists.TryPop(out var list) ? list : [];

    private void ReturnNodeList(List<SyntaxNode> list)
    {
        list.Clear();
        nodeLists.Push(list);
    }

    private NodeBuilder RentNodeBuilder() => nodeBuilderPool.TryPop(out var builder) ? builder : new NodeBuilder();

    private void ReturnNodeBuilder(NodeBuilder builder)
    {
        builder.Clear();
        nodeBuilderPool.Push(builder);
    }

    // Growable array builder that hands its backing array to NodeList with an explicit count:
    // a List's internal array cannot be detached, so every parsed list paid a ToArray copy.
    private sealed class NodeBuilder
    {
        internal SyntaxNode[] Items = [];
        internal int Count;

        internal void Add(SyntaxNode node)
        {
            int count = Count;
            if (count == Items.Length)
                Array.Resize(ref Items, count == 0 ? 4 : count * 2);
            Items[count] = node;
            Count = count + 1;
        }

        internal void Clear()
        {
            if (Count > 0)
            {
                Array.Clear(Items, 0, Count);
                Count = 0;
            }
        }

        internal SyntaxNode[] Detach(out int count)
        {
            var items = Items;
            count = Count;
            Items = [];
            Count = 0;
            return items;
        }
    }

    // BCL continuation scheduling provides a fresh stack only when the runtime's
    // stack-space check requires one. The common path completes synchronously.
    private ConfiguredTaskAwaitable ParseStack => Task.CompletedTask.ConfigureAwait(
        RuntimeHelpers.TryEnsureSufficientExecutionStack() ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);

    // Every suspended production uses ConfigureAwait(false), so this facade also
    // works when its caller owns a single-threaded SynchronizationContext.
    internal static T RunParse<T>(ValueTask<T> operation) => operation.IsCompletedSuccessfully
        ? operation.Result : operation.AsTask().GetAwaiter().GetResult();

    private async ValueTask<NodeList> DelimitedCore(
        K end,
        Func<ValueTask<SyntaxNode>> element,
        bool semicolons = false,
        Func<bool>? stop = null,
        Func<bool>? startsElement = null,
        DiagnosticMessage? elementExpected = null,
        Action? reportInvalidElement = null,
        Func<bool>? recoveryBoundary = null)
    {
        await ParseStack;
        int start = Pos;
        var nodes = RentNodeBuilder();
        try
        {
            // Speculative productions must keep their delimiters so a failed arrow
            // or type-argument parse can return to the surrounding expression.
            bool recoveringReparse = reparsingTopLevelAwait && speculationDepth == 0;
            while (Token != end && Token != K.EndOfFile && stop?.Invoke() != true)
            {
                if (startsElement?.Invoke() == false)
                {
                    if (reportInvalidElement is not null)
                        reportInvalidElement();
                    else
                        Error(elementExpected!);
                    if ((context & NodeFlags.JSDoc) != 0
                        || (recoveryBoundary?.Invoke() ?? !recoveringReparse && Token != K.SemicolonToken && StartsStatement())
                        || variableDeclarationDepth != 0 && Token == K.EqualsGreaterThanToken
                        || !recoveringReparse && Token is K.CloseBraceToken or K.CloseParenToken or K.CloseBracketToken)
                        break;
                    Next();
                    continue;
                }
                int before = Pos;
                nodes.Add(await element().ConfigureAwait(false));
                if (Token == end || Token == K.EndOfFile || stop?.Invoke() == true)
                    break;
                if (!Take(K.CommaToken) && !(semicolons && (Take(K.SemicolonToken) || LineBreak)))
                {
                    Error(Messages.X_0_expected, semicolons ? Utf8Literals.Semicolon : Utf8Literals.Comma);
                    if (!recoveringReparse && Token is K.CloseBraceToken or K.CloseParenToken or K.CloseBracketToken)
                        break;
                }
                if (Pos == before)
                    Next();
            }
            return new(nodes.Detach(out int count), start, Pos, count: count);
        }
        finally
        {
            ReturnNodeBuilder(nodes);
        }
    }

    private async ValueTask<NodeList> ListCore(
        K end,
        Func<ValueTask<SyntaxNode>> element,
        bool statementList = false,
        Func<bool>? stop = null,
        bool typeMembers = false)
    {
        await ParseStack;
        int start = Pos;
        var nodes = RentNodeBuilder();
        var outerReparses = reparsedStatements;
        reparsedStatements = RentNodeList();
        try
        {
            while (Token != end && Token != K.EndOfFile && stop?.Invoke() != true)
            {
                if (typeMembers && !Peek(static parser => parser.ScanTypeMemberStart()))
                {
                    Error(Messages.Property_or_signature_expected);
                    if ((context & NodeFlags.JSDoc) != 0
                        || Token is K.CloseParenToken or K.CloseBracketToken || Token != K.SemicolonToken && StartsStatement())
                        break;
                    Next();
                    continue;
                }
                if (statementList && !StartsStatement())
                {
                    Error(Messages.Declaration_or_statement_expected);
                    if (classMemberBodyDepth != 0 && Peek(static parser => parser.StartsClassMember()))
                        break;
                    Next();
                    continue;
                }
                int before = Pos;
                SyntaxNode node = await element().ConfigureAwait(false);
                foreach (SyntaxNode reparse in reparsedStatements)
                    if (!statementList && reparse.Kind is K.JSTypeAliasDeclaration or K.JSImportDeclaration)
                        outerReparses.Add(reparse);
                    else
                        nodes.Add(reparse);
                reparsedStatements.Clear();
                nodes.Add(node);
                if (Pos == before)
                {
                    Error(Messages.Declaration_or_statement_expected);
                    Next();
                }
            }
            return new(nodes.Detach(out int count), start, Pos, count: count);
        }
        finally
        {
            ReturnNodeBuilder(nodes);
            ReturnNodeList(reparsedStatements);
            reparsedStatements = outerReparses;
        }
    }

}
