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

    private NodeBuilder RentNodeBuilder(int initialCapacity)
    {
        var builder = nodeBuilderPool.TryPop(out var pooled) ? pooled : new NodeBuilder();
        if (builder.Items.Length < initialCapacity)
            builder.Items = new SyntaxNode[initialCapacity];
        return builder;
    }

    private void ReturnNodeBuilder(NodeBuilder builder)
    {
        builder.Clear();
        nodeBuilderPool.Push(builder);
    }

    // Growable builder that grows through pooled buffers and hands NodeList an exact-size array.
    // The previous geometric Array.Resize chain allocated and copied every intermediate capacity
    // (measured as 11.6% of managed CPU in NodeBuilder.Add on the medium fixture); a pooled
    // buffer amortizes growth allocations and Detach copies the logical count once.
    private sealed class NodeBuilder
    {
        private const int InitialCapacity = 8;
        internal SyntaxNode[] Items;
        internal int Count;

        internal NodeBuilder()
        {
            Items = new SyntaxNode[InitialCapacity];
        }

        internal void Add(SyntaxNode node)
        {
            int count = Count;
            var items = Items;
            if ((uint)count >= (uint)items.Length)
            {
                var grown = new SyntaxNode[Math.Max(InitialCapacity, items.Length * 2)];
                Array.Copy(items, 0, grown, 0, count);
                Items = items = grown;
            }
            items[count] = node;
            Count = count + 1;
        }

        internal void AddRange(List<SyntaxNode> nodes)
        {
            for (int i = 0; i < nodes.Count; i++)
                Add(nodes[i]);
        }

        internal void Clear()
        {
            int count = Count;
            if (count != 0)
            {
                Array.Clear(Items, 0, count);
                Count = 0;
            }
        }

        internal SyntaxNode[] Detach(out int count)
        {
            count = Count;
            if (count == 0)
                return [];
            var items = Items;
            // Small lists dominate the per-list count: a direct element copy avoids the
            // Array.Copy/Array.Clear call overhead that the trace attributed to this path.
            if (count <= 8)
            {
                var small = new SyntaxNode[count];
                for (int i = 0; i < count; i++)
                {
                    small[i] = items[i];
                    items[i] = null!;
                }
                Count = 0;
                return small;
            }
            var result = new SyntaxNode[count];
            Array.Copy(items, result, count);
            Array.Clear(items, 0, count);
            Count = 0;
            return result;
        }

        internal NodeList ToNodeList(int start, int end)
        {
            int count = Count;
            if (count == 0)
            {
                Count = 0;
                return new NodeList(Array.Empty<SyntaxNode>(), start, end, count: 0);
            }
            if (count == 1)
            {
                var node = Items[0];
                Items[0] = null!;
                Count = 0;
                return new NodeList(node, start, end);
            }
            var items = Detach(out int detachedCount);
            return new NodeList(items, start, end, count: detachedCount);
        }
    }

    // Every recursive parser production starts with `await ParseStack`. The common path only needs
    // the stack probe and completes synchronously; a custom awaitable avoids materializing a
    // ConfiguredTaskAwaitable/TaskAwaiter for each of the hundreds of thousands of parse calls, and
    // schedules a force-yield continuation only when the stack-space check actually fails.
    private ParseStackAwaitable ParseStack => default;

    private readonly struct ParseStackAwaitable
    {
        public Awaiter GetAwaiter() => default;

        internal readonly struct Awaiter : INotifyCompletion
        {
            public bool IsCompleted => RuntimeHelpers.TryEnsureSufficientExecutionStack();
            public void GetResult() { }
            public void OnCompleted(Action continuation) =>
                Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding).GetAwaiter().OnCompleted(continuation);
        }
    }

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
            return nodes.ToNodeList(start, Pos);
        }
        finally
        {
            ReturnNodeBuilder(nodes);
        }
    }

    private async ValueTask<NodeList> DelimitedCore<TState>(
        TState state,
        K end,
        Func<TState, ValueTask<SyntaxNode>> element,
        bool semicolons = false,
        Func<TState, bool>? stop = null,
        Func<TState, bool>? startsElement = null,
        DiagnosticMessage? elementExpected = null,
        Action<TState>? reportInvalidElement = null,
        Func<TState, bool>? recoveryBoundary = null)
    {
        await ParseStack;
        int start = Pos;
        var nodes = RentNodeBuilder();
        try
        {
            bool recoveringReparse = reparsingTopLevelAwait && speculationDepth == 0;
            while (Token != end && Token != K.EndOfFile && stop?.Invoke(state) != true)
            {
                if (startsElement?.Invoke(state) == false)
                {
                    if (reportInvalidElement is not null)
                        reportInvalidElement(state);
                    else
                        Error(elementExpected!);
                    if ((context & NodeFlags.JSDoc) != 0
                        || (recoveryBoundary?.Invoke(state) ?? !recoveringReparse && Token != K.SemicolonToken && StartsStatement())
                        || variableDeclarationDepth != 0 && Token == K.EqualsGreaterThanToken
                        || !recoveringReparse && Token is K.CloseBraceToken or K.CloseParenToken or K.CloseBracketToken)
                        break;
                    Next();
                    continue;
                }
                int before = Pos;
                nodes.Add(await element(state).ConfigureAwait(false));
                if (Token == end || Token == K.EndOfFile || stop?.Invoke(state) == true)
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
            return nodes.ToNodeList(start, Pos);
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
                if (typeMembers && !(Token == K.Identifier && NextSignificantByte() == (byte)':')
                    && !Peek(static parser => parser.ScanTypeMemberStart()))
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
            return nodes.ToNodeList(start, Pos);
        }
        finally
        {
            ReturnNodeBuilder(nodes);
            ReturnNodeList(reparsedStatements);
            reparsedStatements = outerReparses;
        }
    }

    private async ValueTask<NodeList> ListCore<TState>(
        TState state,
        K end,
        Func<TState, ValueTask<SyntaxNode>> element,
        bool statementList = false,
        Func<TState, bool>? stop = null,
        bool typeMembers = false)
    {
        await ParseStack;
        int start = Pos;
        var nodes = RentNodeBuilder();
        var outerReparses = reparsedStatements;
        reparsedStatements = RentNodeList();
        try
        {
            while (Token != end && Token != K.EndOfFile && stop?.Invoke(state) != true)
            {
                if (typeMembers && !(Token == K.Identifier && NextSignificantByte() == (byte)':')
                    && !Peek(static parser => parser.ScanTypeMemberStart()))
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
                SyntaxNode node = await element(state).ConfigureAwait(false);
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
            return nodes.ToNodeList(start, Pos);
        }
        finally
        {
            ReturnNodeBuilder(nodes);
            ReturnNodeList(reparsedStatements);
            reparsedStatements = outerReparses;
        }
    }

}
