using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Diagnostics;

namespace TypeScript.Compiler.Emission;

/// <summary>Rewrites typed children without changing nodes retained by a program.</summary>
public abstract partial class SyntaxRewriter(EmitContext context, CancellationToken cancellation = default)
{
    protected EmitContext Context { get; } = context;
    protected CancellationToken Cancellation { get; } = cancellation;

    public ValueTask<SyntaxNode?> VisitAsync(SyntaxNode? node)
    {
        var pending = VisitRawAsync(node);
        if (pending.IsCompletedSuccessfully)
        {
            var result = pending.Result;
            if (result is SyntaxListNode list)
            {
                if (list.Children.Length != 1 || list.Children[0] is SyntaxListNode)
                    return new(Task.FromException<SyntaxNode?>(new InvalidOperationException("A single-node replacement must contain exactly one node")));
                return ValueTask.FromResult<SyntaxNode?>(list.Children[0]);
            }
            return ValueTask.FromResult(result);
        }
        return AwaitVisitAsync(pending);
    }

    private async ValueTask<SyntaxNode?> AwaitVisitAsync(ValueTask<SyntaxNode?> pending)
    {
        var result = await pending.ConfigureAwait(false);
        if (result is SyntaxListNode list)
        {
            if (list.Children.Length != 1 || list.Children[0] is SyntaxListNode)
                throw new InvalidOperationException("A single-node replacement must contain exactly one node");
            return list.Children[0];
        }
        return result;
    }

    private ValueTask<SyntaxNode?> VisitRawAsync(SyntaxNode? node)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (node is null)
            return ValueTask.FromResult<SyntaxNode?>(null);
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return VisitRawYieldedAsync(node);
        var depth = Context.EnvironmentDepth;
        // Allocation attribution for the transform phase (diagnostics only): each visited node
        // reports its own share, i.e. the subtree total minus what its children already claimed.
        // This is the transform-side counterpart of the checker accounting and only runs while a
        // capture is active, so the shipping path is untouched; the static gate avoids reading the
        // transform-depth AsyncLocal per node when no capture exists.
        var capture = CompilationCapture.ProbesEnabled && CompilationCapture.InTransformPhase
            ? CompilationCapture.Current : null;
        long allocationMark = capture is not null ? GC.GetTotalAllocatedBytes() : 0;
        if (capture is not null)
            Context.PushTransformAllocationFrame();
        ValueTask<SyntaxNode?> pending;
        try { pending = VisitNodeAsync(node); }
        catch
        {
            Context.RestoreEnvironmentDepth(depth);
            if (capture is not null)
                capture.NoteTransformKind((int)node.Kind, Context.PopTransformAllocationFrame(allocationMark));
            throw;
        }
        if (pending.IsCompletedSuccessfully)
        {
            var result = pending.Result;
            if (capture is not null)
                capture.NoteTransformKind((int)node.Kind, Context.PopTransformAllocationFrame(allocationMark));
            return ValueTask.FromResult(result);
        }
        return AwaitVisitNodeAsync(node, pending, depth, capture, allocationMark);
    }

    private async ValueTask<SyntaxNode?> VisitRawYieldedAsync(SyntaxNode node)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await VisitRawAsync(node).ConfigureAwait(false);
    }

    private async ValueTask<SyntaxNode?> AwaitVisitNodeAsync(SyntaxNode node, ValueTask<SyntaxNode?> pending, (int Variables, int Lexical) depth,
        CompilationCapture? capture, long allocationMark)
    {
        try { return await pending.ConfigureAwait(false); }
        catch { Context.RestoreEnvironmentDepth(depth); throw; }
        finally
        {
            if (capture is not null)
                capture.NoteTransformKind((int)node.Kind, Context.PopTransformAllocationFrame(allocationMark));
        }
    }

    protected virtual ValueTask<SyntaxNode?> VisitNodeAsync(SyntaxNode node) => VisitEachChildAsync(node);

    protected virtual async ValueTask<NodeList?> VisitListAsync(NodeList? nodes)
    {
        if (nodes is null)
            return null;
        // Array builder with an explicit count returned through NodeList: the previous List-based
        // shape copied every rewritten list again in ToArray (measured at ~5% of emit CPU).
        SyntaxNode[]? result = null;
        int count = 0;
        for (int i = 0; i < nodes.Count; i++)
        {
            var visited = await VisitRawAsync(nodes[i]).ConfigureAwait(false);
            if (result is null)
            {
                if (visited == nodes[i])
                    continue;
                result = new SyntaxNode[Math.Max(nodes.Count, 4)];
                for (int j = 0; j < i; j++)
                    result[j] = nodes[j];
                count = i;
            }
            if (visited is SyntaxListNode list)
            {
                var children = list.Children;
                int need = count + children.Length;
                if (need > result.Length)
                    Array.Resize(ref result, Math.Max(need, result.Length * 2));
                children.CopyTo(result, count);
                count = need;
            }
            else if (visited is not null)
            {
                if (count == result.Length)
                    Array.Resize(ref result, result.Length * 2);
                result[count++] = visited;
            }
        }
        return result is null ? nodes : new NodeList(result, nodes.Pos, nodes.End, nodes.IsMissing, nodes.HasTrailingComma, count);
    }

    protected async ValueTask<SyntaxNode[]> VisitArrayAsync(SyntaxNode[] nodes)
    {
        var list = new NodeList(nodes);
        var result = await VisitListAsync(list).ConfigureAwait(false);
        return ReferenceEquals(result, list) ? nodes : result?.ToArray() ?? [];
    }

    protected virtual async ValueTask<NodeList?> VisitTopLevelStatementsAsync(NodeList? nodes)
    {
        Context.StartVariableEnvironment();
        var updated = await VisitListAsync(nodes).ConfigureAwait(false);
        return Context.MergeEnvironment(updated, Context.EndVariableEnvironment());
    }

    protected virtual async ValueTask<NodeList?> VisitParametersAsync(NodeList? nodes)
    {
        Context.BeginParameters();
        return Context.EndParameters(await VisitListAsync(nodes).ConfigureAwait(false));
    }

    protected virtual async ValueTask<SyntaxNode?> VisitFunctionBodyAsync(SyntaxNode? node)
    {
        var updated = await VisitAsync(node).ConfigureAwait(false);
        var declarations = Context.EndVariableEnvironment();
        if (declarations.Count == 0)
            return updated;
        if (updated is null)
            return Context.Factory.NewBlock(new(declarations.ToArray()), true);
        if (updated is not BlockNode)
            Context.AddFlags(updated, EmitFlags.NoComments);
        var block = Context.ConvertToFunctionBlock(updated);
        var result = Context.Clone(block);
        result.Statements = Context.MergeEnvironment(block.Statements, declarations);
        return result;
    }

    protected virtual async ValueTask<SyntaxNode?> VisitEmbeddedStatementAsync(SyntaxNode? node)
    {
        if (node is null)
            return null;
        var updated = await VisitRawAsync(node).ConfigureAwait(false);
        if (updated is SyntaxListNode list)
            updated = list.Children.Length switch
            {
                0 => null,
                1 => list.Children[0],
                _ => Context.Factory.NewBlock(new(list.Children), true)
            };
        if (updated is null or NotEmittedStatementNode)
        {
            updated = EmitContext.CopyRange(Context.Factory.NewEmptyStatement(), node);
            Context.SetOriginal(updated, node);
            Context.SetCommentRange(updated, new(node.Pos, node.End));
        }
        return updated;
    }

    protected virtual async ValueTask<SyntaxNode?> VisitIterationBodyAsync(SyntaxNode? node)
    {
        if (node is null)
            return null;
        Context.StartLexicalEnvironment();
        var updated = (await VisitEmbeddedStatementAsync(node).ConfigureAwait(false))!;
        var declarations = Context.EndLexicalEnvironment();
        if (declarations.Count == 0)
            return updated;
        if (updated is BlockNode block)
        {
            var result = Context.Clone(block);
            result.Statements = new([.. declarations, .. block.Statements ?? new([])], block.Statements?.Pos ?? -1, block.Statements?.End ?? -1);
            return result;
        }
        return Context.Factory.NewBlock(new([.. declarations, updated]), true);
    }
}
