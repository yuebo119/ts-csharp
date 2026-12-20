using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Programs;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Emission;

public readonly record struct EmitRange(int Pos, int End);
public sealed record SyntheticComment(SyntaxKind Kind, Utf8String Text, bool HasTrailingNewLine = false, bool HasLeadingNewLine = false);

/// <summary>Owns transformation metadata independently of immutable program syntax.</summary>
public sealed partial class EmitContext
{
    internal sealed class NodeData
    {
        internal EmitFlags Flags;
        internal EmitRange? CommentRange, SourceMapRange;
        internal Dictionary<SyntaxKind, EmitRange>? TokenRanges;
        internal List<SyntheticComment>? LeadingComments, TrailingComments;
        internal SyntaxNode? TextSource, AssignedName, ClassThis, Type;
        internal IdentifierNode? ExternalHelpersModuleName;
        internal List<EmitHelper>? Helpers;
        internal int? SnippetTabStop;

        internal NodeData Clone() => new()
        {
            Flags = Flags, CommentRange = CommentRange, SourceMapRange = SourceMapRange,
            TokenRanges = TokenRanges is null ? null : new(TokenRanges),
            ExternalHelpersModuleName = ExternalHelpersModuleName,
            Helpers = Helpers is null ? null : [.. Helpers], SnippetTabStop = SnippetTabStop
        };
    }

    private struct OverrideEntry
    {
        internal SyntaxNode? Key;
        internal byte Flags;
    }

    private readonly RefMap<SyntaxNode, SyntaxNode> originals = new();
    private readonly RefMap<SyntaxNode, NodeData> nodes = new();
    private RefMap<SyntaxNode, NodeList>? displayTypeArguments;
    private RefMap<SyntaxNode, NodeList>? modifiersOverrides;
    private OverrideEntry[]? overrideTable;
    private int overrideCount;
    internal const byte OmitTypeBit = 1;
    internal const byte OmitInitializerBit = 2;
    private readonly List<EmitHelper> helpers = [];
    private readonly HashSet<EmitHelper> helperSet = new(ReferenceEqualityComparer.Instance);
    public NodeFactory Factory { get; }
    internal CompilerProgram? Program { get; init; }

    public EmitContext() => Factory = new()
    {
        OnCreate = node => node.Flags |= NodeFlags.Synthesized,
        OnClone = CopyOriginal,
        OnUpdate = (node, original) => SetOriginal(node, original)
    };

    private void CopyOriginal(SyntaxNode node, SyntaxNode original)
    {
        SetOriginal(node, original);
        if (generatedNames.TryGetValue(original, out var generated))
            generatedNames[node] = generated;
    }

    private int nodeDataCount;

    internal int NodeDataCount => nodeDataCount;

    internal NodeData Data(SyntaxNode node)
    {
        ref var data = ref nodes.GetValueRefOrAddDefault(node, out bool exists);
        if (!exists)
        {
            Diagnostics.CompilationCapture.CountNodeData();
            data = new();
            nodeDataCount++;
        }
        return data!;
    }

    internal NodeData? TryData(SyntaxNode node) => nodeDataCount == 0 ? null : nodes.TryGet(node);

    public void SetOriginal(SyntaxNode node, SyntaxNode original, bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(original);
        if (ReferenceEquals(node, original))
            throw new ArgumentException("A node cannot be its own original", nameof(original));
        for (var ancestor = original; ancestor is not null; ancestor = originals.TryGet(ancestor))
            if (ancestor == node)
                throw new ArgumentException("Cyclic original-node association", nameof(original));
        if (originals.TryGet(node) is { } existing)
        {
            if (existing != original && !overwrite)
                throw new InvalidOperationException("Original node already set");
        }
        else if (nodes.TryGet(original) is { } data)
            nodes.Set(node, data.Clone());
        if (displayTypeArguments?.TryGet(original) is { } display)
            (displayTypeArguments ??= new()).Set(node, display);
        originals.Set(node, original);
    }

    // Display type arguments are printed with an identifier or signature node without
    // becoming part of the type syntax (for example, C<string>.x in hover text).
    public NodeList? DisplayTypeArguments(SyntaxNode node) => displayTypeArguments?.TryGet(node);

    public void SetDisplayTypeArguments(SyntaxNode node, NodeList typeArguments) =>
        (displayTypeArguments ??= new()).Set(node, typeArguments);

    public void ClearDisplayTypeArguments() => displayTypeArguments = null;

    // Transform-phase allocation attribution frames (diagnostics only).
    private readonly List<long> transformAllocationStack = [];

    internal void PushTransformAllocationFrame() => transformAllocationStack.Add(0);

    internal long PopTransformAllocationFrame(long mark)
    {
        long delta = GC.GetTotalAllocatedBytes() - mark;
        long children = transformAllocationStack[^1];
        transformAllocationStack.RemoveAt(transformAllocationStack.Count - 1);
        // Hand this subtree's total to the parent so a frame only reports what its children did not.
        if (transformAllocationStack.Count != 0)
            transformAllocationStack[^1] += delta;
        return Math.Max(0, delta - children);
    }

    public SyntaxNode? Original(SyntaxNode node) => originals.TryGet(node);
    public void UnsetOriginal(SyntaxNode node) => originals.Remove(node);

    public SyntaxNode MostOriginal(SyntaxNode node)
    {
        while (originals.TryGet(node) is { } original)
            node = original;
        return node;
    }

    public SyntaxNode? ParseNode(SyntaxNode node)
    {
        node = MostOriginal(node);
        return (node.Flags & NodeFlags.Synthesized) == 0 ? node : null;
    }

    public T Clone<T>(T node) where T : SyntaxNode
    {
        var result = (T)node.ShallowClone();
        Factory.Cloned(result, node);
        if (overrideTable is not null)
        {
            byte flags = Overrides(node);
            if (flags != 0) SetOverride(result, flags);
        }
        if (modifiersOverrides is not null && modifiersOverrides.TryGet(node) is { } modifiers)
            (modifiersOverrides ??= new()).Set(result, modifiers);
        return result;
    }

    public EmitFlags GetFlags(SyntaxNode node) => TryData(node)?.Flags ?? 0;
    public void SetFlags(SyntaxNode node, EmitFlags flags) => Data(node).Flags = flags;
    public void AddFlags(SyntaxNode node, EmitFlags flags) => Data(node).Flags |= flags;
    internal byte Overrides(SyntaxNode node)
    {
        var table = overrideTable;
        if (table is null) return 0;
        int mask = table.Length - 1;
        int index = IdentityKeys.Hash(node) & mask;
        while (true)
        {
            var existing = table[index].Key;
            if (existing is null) return 0;
            if (ReferenceEquals(existing, node)) return table[index].Flags;
            index = (index + 1) & mask;
        }
    }

    internal void SetOmitType(SyntaxNode node) => SetOverride(node, OmitTypeBit);
    internal void SetOmitInitializer(SyntaxNode node) => SetOverride(node, OmitInitializerBit);

    private void SetOverride(SyntaxNode node, byte flags)
    {
        var table = overrideTable;
        if (table is null)
        {
            table = new OverrideEntry[16];
            overrideTable = table;
        }
        if ((overrideCount + 1) * 3 > table.Length * 2)
        {
            var grown = new OverrideEntry[table.Length * 2];
            int grownMask = grown.Length - 1;
            for (int i = 0; i < table.Length; i++)
            {
                if (table[i].Key is not { } key) continue;
                int slot = IdentityKeys.Hash(key) & grownMask;
                while (grown[slot].Key is not null) slot = (slot + 1) & grownMask;
                grown[slot] = table[i];
            }
            overrideTable = table = grown;
        }
        int mask = table.Length - 1;
        int index = IdentityKeys.Hash(node) & mask;
        while (table[index].Key is { } existing)
        {
            if (ReferenceEquals(existing, node))
            {
                table[index].Flags |= flags;
                return;
            }
            index = (index + 1) & mask;
        }
        table[index].Key = node;
        table[index].Flags = flags;
        overrideCount++;
    }

    internal NodeList? ModifiersOverride(SyntaxNode node) => modifiersOverrides?.TryGet(node);
    internal void SetModifiersOverride(SyntaxNode node, NodeList? modifiers)
    {
        (modifiersOverrides ??= new()).Set(node, modifiers ?? new NodeList([]));
    }
    public EmitRange GetCommentRange(SyntaxNode node) => TryData(node)?.CommentRange ?? new(node.Pos, node.End);
    public void SetCommentRange(SyntaxNode node, EmitRange range) => Data(node).CommentRange = range;
    public EmitRange GetSourceMapRange(SyntaxNode node) => TryData(node)?.SourceMapRange ?? new(node.Pos, node.End);
    public void SetSourceMapRange(SyntaxNode node, EmitRange range) => Data(node).SourceMapRange = range;
    public EmitRange? GetTokenSourceMapRange(SyntaxNode node, SyntaxKind token) =>
        TryData(node)?.TokenRanges is { } ranges && ranges.TryGetValue(token, out var range) ? range : null;
    public void SetTokenSourceMapRange(SyntaxNode node, SyntaxKind token, EmitRange range) => (Data(node).TokenRanges ??= [])[token] = range;
    public IReadOnlyList<SyntheticComment> LeadingComments(SyntaxNode node) => TryData(node)?.LeadingComments ?? [];
    public IReadOnlyList<SyntheticComment> TrailingComments(SyntaxNode node) => TryData(node)?.TrailingComments ?? [];
    private int commentCount;
    private bool anyHelper;

    /// <summary>Number of synthetic comments attached to nodes; the printer reports it for segmented-print eligibility.</summary>
    internal int CommentCount => Volatile.Read(ref commentCount);

    /// <summary>True once any emit helper was requested or attached to a node.</summary>
    internal bool HasHelpers => anyHelper || generatedNames.Count != 0;

    /// <summary>Number of generated identifiers created for this file.</summary>
    internal int GeneratedNameCount => generatedNames.Count;

    public void AddLeadingComment(SyntaxNode node, SyntheticComment comment)
    {
        Interlocked.Increment(ref commentCount);
        Diagnostics.CompilationCapture.CountCommentAdd();
        (Data(node).LeadingComments ??= []).Add(comment);
    }

    public void AddTrailingComment(SyntaxNode node, SyntheticComment comment)
    {
        Interlocked.Increment(ref commentCount);
        Diagnostics.CompilationCapture.CountCommentAdd();
        (Data(node).TrailingComments ??= []).Add(comment);
    }

    public void SetLeadingComments(SyntaxNode node, IEnumerable<SyntheticComment> comments)
    {
        Interlocked.Increment(ref commentCount);
        Diagnostics.CompilationCapture.CountCommentSet();
        Data(node).LeadingComments = [.. comments];
    }

    public void SetTrailingComments(SyntaxNode node, IEnumerable<SyntheticComment> comments)
    {
        Interlocked.Increment(ref commentCount);
        Diagnostics.CompilationCapture.CountCommentSet();
        Data(node).TrailingComments = [.. comments];
    }

    public void RequestHelper(EmitHelper helper)
    {
        anyHelper = true;
        var visiting = new HashSet<EmitHelper>(ReferenceEqualityComparer.Instance);
        var work = new Stack<(EmitHelper Helper, bool Visited)>();
        work.Push((helper, false));
        while (work.TryPop(out var item))
        {
            if (helperSet.Contains(item.Helper))
                continue;
            if (item.Helper.Scoped)
                throw new ArgumentException("Scoped helpers must be attached to their containing node", nameof(helper));
            if (item.Visited)
            {
                visiting.Remove(item.Helper);
                helperSet.Add(item.Helper);
                helpers.Add(item.Helper);
                continue;
            }
            if (!visiting.Add(item.Helper))
                throw new ArgumentException("Cyclic emit-helper dependency", nameof(helper));
            work.Push((item.Helper, true));
            for (int i = item.Helper.Dependencies.Count - 1; i >= 0; i--)
                work.Push((item.Helper.Dependencies[i], false));
        }
    }

    public IReadOnlyList<EmitHelper> ReadHelpers()
    {
        var result = helpers.ToArray();
        helpers.Clear();
        helperSet.Clear();
        return result;
    }

    public void AddHelper(SyntaxNode node, EmitHelper helper)
    {
        anyHelper = true;
        var items = Data(node).Helpers ??= [];
        if (!items.Contains(helper))
            items.Add(helper);
    }

    public IReadOnlyList<EmitHelper> GetHelpers(SyntaxNode node) => TryData(node)?.Helpers ?? [];
    public IdentifierNode? GetExternalHelpersModuleName(SyntaxNode node) => TryData(MostOriginal(node))?.ExternalHelpersModuleName;
    public void SetExternalHelpersModuleName(SyntaxNode node, IdentifierNode? name) => Data(MostOriginal(node)).ExternalHelpersModuleName = name;
    public bool HasRecordedExternalHelpers(SyntaxNode node) => (GetFlags(MostOriginal(node)) & EmitFlags.ExternalHelpers) != 0
        || GetExternalHelpersModuleName(node) is not null;
    public SyntaxNode? GetTextSource(SyntaxNode node) => TryData(node)?.TextSource;
    public void SetTextSource(SyntaxNode node, SyntaxNode source) => Data(node).TextSource = source;
    internal int? GetSnippetTabStop(SyntaxNode node) => TryData(node)?.SnippetTabStop;
    internal void SetSnippetTabStop(EmptyStatementNode node, int order) => Data(node).SnippetTabStop = order;
    public SyntaxNode? GetAssignedName(SyntaxNode node) => TryData(node)?.AssignedName;
    public void SetAssignedName(SyntaxNode node, SyntaxNode name) => Data(node).AssignedName = name;
    public SyntaxNode? GetClassThis(SyntaxNode node) => TryData(node)?.ClassThis;
    public void SetClassThis(SyntaxNode node, SyntaxNode expression) => Data(node).ClassThis = expression;
    public SyntaxNode? GetTypeNode(SyntaxNode node) => TryData(node)?.Type;
    public void SetTypeNode(SyntaxNode node, SyntaxNode? type) => Data(node).Type = type;
}

public sealed class EmitHelper(Utf8String name, Utf8String importName, Utf8String text, bool scoped = false,
    int? priority = null, IReadOnlyList<EmitHelper>? dependencies = null, Func<Func<Utf8String, Utf8String>, Utf8String>? textFactory = null)
{
    public Utf8String Name { get; } = name;
    public Utf8String ImportName { get; } = importName;
    public Utf8String Text { get; } = text;
    public bool Scoped { get; } = scoped;
    public int? Priority { get; } = priority;
    public IReadOnlyList<EmitHelper> Dependencies { get; } = dependencies?.ToArray() ?? [];
    public Func<Func<Utf8String, Utf8String>, Utf8String>? TextFactory { get; } = textFactory;
}
