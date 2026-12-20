using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Syntax;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TypeScript.Compiler.Text;
using K = TypeScript.Compiler.Syntax.SyntaxKind;

namespace TypeScript.Compiler.Emission;

public sealed record PrinterOptions
{
    public bool RemoveComments { get; init; }
    public Utf8String NewLine { get; init; } = Utf8Literals.NewLine;
    public bool OmitTrailingSemicolon { get; init; }
    public bool NoEmitHelpers { get; init; }
    public int TargetYear { get; init; } = 2015;
    public bool InlineSources { get; init; }
    public bool OmitBraceSourceMapPositions { get; init; }
    public bool OnlyPrintJSDocStyle { get; init; }
    public bool NeverAsciiEscape { get; init; }
    public bool PreserveSourceNewlines { get; init; }
    public bool TerminateUnterminatedLiterals { get; init; }
    // API printNode decodes factory nodes without parent links. The reference printer's
    // parentless source-file path therefore queries the first statement's leading comments
    // twice; keep that observable output instead of folding header comments on ResumePosition.
    internal bool ParentlessSourceComments { get; init; }
    public Func<Utf8String, bool>? HasGlobalName { get; init; }
    public Func<SourceFileNode, int, SourceMapPosition?>? MapSourcePosition { get; init; }
}

public readonly record struct SourceMapPosition(Utf8String FileName, SourceText Source, int Position);

/// <summary>Prints parsed and transformed trees without changing their parent or binding state.</summary>
public sealed partial class SyntaxPrinter(PrinterOptions? options = null, EmitContext? context = null, int pendingCapacity = 0)
{
    private readonly PrinterOptions options = options ?? new();
    private readonly EmitContext context = context ?? new();
    // The work stack's backing array is the printer's largest single allocation on a large file: it
    // grows by doubling, so a deep stack transiently allocates about twice its final size. Callers that
    // know how many statements they are about to push pass a capacity so the array is sized once.
    private readonly PartStack pending = new(pendingCapacity);
    private readonly Stack<NodeState> states = new(64);
    // Node states are strictly stack-disciplined, so a popped state can be reused instead of
    // allocating one per visited node (measured: 100 MB of 960 MB on the large-file fixture).
    private readonly Stack<NodeState> statePool = new(16);
    private PrinterWriter writer = null!;
    private SourceFileNode? sourceFile;
    // MostOriginal(sourceFile) cached for the run: OriginalText and InitializeNames consult it for
    // every identifier and literal, and the originals table probe was paid on each one.
    private SourceFileNode? mostOriginalSource;
    private Scanner? sourceScanner;
    private SourceMapGenerator? sourceMap;
    private SourceText? recipeSource;
    private Scanner? recipeScanner;
    private int sourceIndex;
    // Files without "//" or "/*" cannot contain source comments; the per-node comment scans are
    // skipped for them, which is the common case for generated or comment-free sources.
    private bool sourceHasComments;
    // True when recipes can bypass token scanning (no source map and no source comments).
    private bool fastCode;
    private PrintPositions? positions;
    private int snippetTabStop = -1;
    private CancellationToken cancellation;
    private bool commentsDisabled, mapsDisabled;
    private int containerPos, containerEnd, declarationListContainerEnd;
    private readonly Stack<(int Pos, int End)> detachedComments = new(8);

    /// <summary>
    /// One printer work item. Deliberately a hand-written struct instead of a record: a large file
    /// pushes about a million of these, so the layout is packed to 32 bytes (from 64): the one
    /// reference payload (node, part list or rare-payload object), the 16-byte text, a single int
    /// shared by the mutually exclusive comment/detached positions, and flag bits for the rest.
    /// </summary>
    private readonly struct Part
    {
        internal const uint NewLineFlag = 1u << 0, EndNodeFlag = 1u << 1, RawFlag = 1u << 2, ListCommentFlag = 1u << 3,
            TrailingCommentFlag = 1u << 4, TrailingSemicolonFlag = 1u << 5, EndPositionFlag = 1u << 6, TextSetFlag = 1u << 7,
            // Marks bracket text that the reference writes as punctuation: its tokens run no
            // comment queries, so a comment on the same line after a closing bracket is dropped.
            NoTokenCommentsFlag = 1u << 8,
            // A `.` that becomes `..` unless the writer just emitted a comment or trailing
            // whitespace (the reference guards the extra dot with HasTrailingComment/Whitespace).
            ConditionalDotDotFlag = 1u << 9,
            CommentFlag = 1u << 10,
            DetachedFlag = 1u << 11,
            IndentUpFlag = 1u << 12,
            IndentDownFlag = 1u << 13,
            NameScopePushFlag = 1u << 14,
            NameScopePopFlag = 1u << 15,
            GenerateListFlag = 1u << 16,
            GenerateNodeFlag = 1u << 17,
            HelpersFlag = 1u << 18,
            DirectivesFlag = 1u << 19,
            PositionTargetFlag = 1u << 20;

        internal readonly object? target;
        internal readonly Utf8String text;
        internal readonly int data;
        internal readonly uint flags;

        /// <summary>True for a value-initialized part: nothing to process.</summary>
        internal bool IsNone => flags == 0 && target is null;

        internal Part(SyntaxNode? Node = null, Utf8String? Text = null, object? Parts = null,
            int IndentationChange = 0, bool NewLine = false, bool EndNode = false, bool Raw = false, int? CommentPosition = null,
            bool ListComment = false, bool TrailingComment = false, bool NoTokenComments = false, bool ConditionalDotDot = false, int NameScopeChange = 0, NodeList? GenerateList = null,
            SyntaxNode? GenerateNode = null, bool TrailingSemicolon = false, SyntaxNode? Helpers = null, int? DetachedPosition = null,
            SourceFileNode? Directives = null, object? PositionTarget = null, bool EndPosition = false)
        {
            uint value = 0;
            if (NewLine) value |= NewLineFlag;
            if (EndNode) value |= EndNodeFlag;
            if (Raw) value |= RawFlag;
            if (ListComment) value |= ListCommentFlag;
            if (TrailingComment) value |= TrailingCommentFlag;
            if (TrailingSemicolon) value |= TrailingSemicolonFlag;
            if (EndPosition) value |= EndPositionFlag;
            if (Text is not null) value |= TextSetFlag;
            if (NoTokenComments) value |= NoTokenCommentsFlag;
            if (ConditionalDotDot) value |= ConditionalDotDotFlag;
            if (CommentPosition is >= 0) value |= CommentFlag;
            if (DetachedPosition is >= 0) value |= DetachedFlag;
            if (IndentationChange > 0) value |= IndentUpFlag;
            else if (IndentationChange < 0) value |= IndentDownFlag;
            if (NameScopeChange > 0) value |= NameScopePushFlag;
            else if (NameScopeChange < 0) value |= NameScopePopFlag;
            var target = (object?)Node ?? (object?)Parts;
            if (target is null)
            {
                if (GenerateList is not null) { target = GenerateList; value |= GenerateListFlag; }
                else if (GenerateNode is not null) { target = GenerateNode; value |= GenerateNodeFlag; }
                else if (Helpers is not null) { target = Helpers; value |= HelpersFlag; }
                else if (Directives is not null) { target = Directives; value |= DirectivesFlag; }
                else if (PositionTarget is not null) { target = PositionTarget; value |= PositionTargetFlag; }
            }
            this.target = target;
            text = Text ?? default;
            data = CommentPosition is >= 0 ? CommentPosition.Value : DetachedPosition is >= 0 ? DetachedPosition.Value : 0;
            flags = value;
        }
    }

    /// <summary>
    /// Structure-of-arrays work stack. A Stack&lt;Part&gt; copied a 32-byte struct through
    /// BulkMoveWithWriteBarrier on every push and TryPop (measured ~19% of CPU on the medium
    /// fixture); writing the fields into parallel arrays and reading them straight into locals
    /// keeps every store at an inline 8/4-byte move.
    /// </summary>
    private sealed class PartStack
    {
        private readonly int initialCapacity;
        internal object?[] targets = [];
        internal Utf8String[] texts = [];
        internal int[] data = [];
        internal uint[] flags = [];
        internal int count;

        internal PartStack(int capacity)
        {
            initialCapacity = capacity > 0 ? capacity : 64;
        }

        internal int highWater;

        internal void Clear()
        {
            if (highWater > 0)
            {
                Array.Clear(targets, 0, highWater);
                Array.Clear(texts, 0, highWater);
                highWater = 0;
            }
            count = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Reserve()
        {
            int index = count;
            if (index == targets.Length)
            {
                int size = targets.Length == 0 ? initialCapacity : targets.Length * 2;
                if (size < 4) size = 4;
                Array.Resize(ref targets, size);
                Array.Resize(ref texts, size);
                Array.Resize(ref data, size);
                Array.Resize(ref flags, size);
            }
            count = index + 1;
            if (count > highWater) highWater = count;
            return index;
        }

        internal void Push(in Part part)
        {
            if (part.IsNone) return;
            uint f = part.flags;
            int index = Reserve();
            targets[index] = part.target;
            if ((f & Part.TextSetFlag) != 0)
                texts[index] = part.text;
            data[index] = part.data;
            flags[index] = f;
        }

        internal void PushNode(SyntaxNode? node)
        {
            if (node is null) return;
            int index = Reserve();
            targets[index] = node;
            data[index] = 0;
            flags[index] = 0;
        }

        internal void PushText(in Utf8String text, uint extra = 0)
        {
            if (text.IsEmpty) return;
            int index = Reserve();
            targets[index] = null;
            texts[index] = text;
            data[index] = 0;
            flags[index] = Part.TextSetFlag | extra;
        }

        internal void PushSimple(uint flag)
        {
            int index = Reserve();
            targets[index] = null;
            data[index] = 0;
            flags[index] = flag;
        }

        internal void PushIndent(int change, bool newLine = false)
        {
            if (change == 0 && !newLine) return;
            uint flag = newLine ? Part.NewLineFlag : 0;
            if (change > 0) flag |= Part.IndentUpFlag;
            else if (change < 0) flag |= Part.IndentDownFlag;
            PushSimple(flag);
        }

        internal void PushNameScope(int change)
        {
            if (change == 0) return;
            PushSimple(change > 0 ? Part.NameScopePushFlag : Part.NameScopePopFlag);
        }

        internal void PushComment(int position, bool list = false, bool trailing = false)
        {
            if (position < 0) return;
            int index = Reserve();
            targets[index] = null;
            data[index] = position;
            flags[index] = Part.CommentFlag | (list ? Part.ListCommentFlag : 0) | (trailing ? Part.TrailingCommentFlag : 0);
        }

        internal void PushDetached(int position)
        {
            if (position < 0) return;
            int index = Reserve();
            targets[index] = null;
            data[index] = position;
            flags[index] = Part.DetachedFlag;
        }

        internal void PushGenerateList(NodeList? list)
        {
            if (list is null) return;
            int index = Reserve();
            targets[index] = list;
            data[index] = 0;
            flags[index] = Part.GenerateListFlag;
        }

        internal void PushGenerateNode(SyntaxNode? node)
        {
            if (node is null) return;
            int index = Reserve();
            targets[index] = node;
            data[index] = 0;
            flags[index] = Part.GenerateNodeFlag;
        }

        internal void PushHelpers(SyntaxNode node)
        {
            int index = Reserve();
            targets[index] = node;
            data[index] = 0;
            flags[index] = Part.HelpersFlag;
        }

        internal void PushDirectives(SourceFileNode file)
        {
            int index = Reserve();
            targets[index] = file;
            data[index] = 0;
            flags[index] = Part.DirectivesFlag;
        }

        internal void PushPositionTarget(object? target, bool end)
        {
            if (target is null) return;
            int index = Reserve();
            targets[index] = target;
            data[index] = 0;
            flags[index] = Part.PositionTargetFlag | (end ? Part.EndPositionFlag : 0);
        }

        internal void PushBlockReversed(PartBlock block)
        {
            for (int i = block.count - 1; i >= 0; i--)
            {
                uint f = block.flags[i];
                var blockTarget = block.targets[i];
                if (f == 0 && blockTarget is null) continue;
                int index = Reserve();
                targets[index] = blockTarget;
                if ((f & Part.TextSetFlag) != 0)
                    texts[index] = block.texts[i];
                data[index] = block.data[i];
                flags[index] = f;
            }
        }
    }

    /// <summary>
    /// SoA container for list-shaped nodes: replaces List&lt;Part&gt; + ToArray copies (each 32-byte
    /// Part.Add went through BulkMoveWithWriteBarrier). Blocks are pooled per printer and returned
    /// when DrainPending expands them.
    /// </summary>
    private sealed class PartBlock
    {
        internal object?[] targets;
        internal Utf8String[] texts;
        internal int[] data;
        internal uint[] flags;
        internal int count;

        internal PartBlock(int capacity)
        {
            int size = capacity > 4 ? capacity : 4;
            targets = new object?[size];
            texts = new Utf8String[size];
            data = new int[size];
            flags = new uint[size];
        }

        internal void EnsureCapacity(int capacity)
        {
            if (capacity <= targets.Length) return;
            int size = Math.Max(capacity, targets.Length * 2);
            Array.Resize(ref targets, size);
            Array.Resize(ref texts, size);
            Array.Resize(ref data, size);
            Array.Resize(ref flags, size);
        }

        internal void Clear()
        {
            if (count > 0)
            {
                Array.Clear(targets, 0, count);
                Array.Clear(texts, 0, count);
                count = 0;
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private int Reserve()
        {
            int index = count;
            if (index == targets.Length)
                EnsureCapacity(targets.Length * 2);
            count = index + 1;
            return index;
        }

        internal void Add(in Part part)
        {
            if (part.IsNone) return;
            uint f = part.flags;
            int index = Reserve();
            targets[index] = part.target;
            if ((f & Part.TextSetFlag) != 0)
                texts[index] = part.text;
            data[index] = part.data;
            flags[index] = f;
        }

        internal void AddNode(SyntaxNode? node)
        {
            if (node is null) return;
            int index = Reserve();
            targets[index] = node;
            data[index] = 0;
            flags[index] = 0;
        }

        internal void AddText(in Utf8String text, uint extra = 0)
        {
            if (text.IsEmpty) return;
            int index = Reserve();
            targets[index] = null;
            texts[index] = text;
            data[index] = 0;
            flags[index] = Part.TextSetFlag | extra;
        }

        internal void AddSimple(uint flag)
        {
            int index = Reserve();
            targets[index] = null;
            data[index] = 0;
            flags[index] = flag;
        }

        internal void AddIndent(int change, bool newLine = false)
        {
            if (change == 0 && !newLine) return;
            uint flag = newLine ? Part.NewLineFlag : 0;
            if (change > 0) flag |= Part.IndentUpFlag;
            else if (change < 0) flag |= Part.IndentDownFlag;
            AddSimple(flag);
        }

        internal void AddComment(int position, bool list = false, bool trailing = false)
        {
            if (position < 0) return;
            int index = Reserve();
            targets[index] = null;
            data[index] = position;
            flags[index] = Part.CommentFlag | (list ? Part.ListCommentFlag : 0) | (trailing ? Part.TrailingCommentFlag : 0);
        }
    }

    private sealed class NodeState
    {
        internal SyntaxNode Node = null!;
        internal EmitContext.NodeData? Data;
        internal EmitFlags Flags;
        internal int Cursor;
        internal bool Comments, Maps, OldCommentsDisabled, OldMapsDisabled, Parenthesized, InExtends, FunctionBody;
        internal int ContainerPos, ContainerEnd, DeclarationListContainerEnd;
        internal EmitRange CommentRange, MapRange;

        /// <summary>Prepares a pooled instance for reuse; every field is overwritten.</summary>
        internal void Reset(SyntaxNode node, EmitFlags flags, int cursor)
        {
            Node = node;
            Data = null;
            Flags = flags;
            Cursor = cursor;
            Comments = Maps = OldCommentsDisabled = OldMapsDisabled = Parenthesized = InExtends = FunctionBody = false;
            ContainerPos = ContainerEnd = DeclarationListContainerEnd = 0;
            CommentRange = default;
            MapRange = default;
        }
    }

    public Utf8String Print(SyntaxNode node, SourceFileNode? source = null, SourceMapGenerator? map = null,
        CancellationToken cancellation = default)
    {
        var output = new EmitTextWriter(options.NewLine);
        Write(node, source, output, map, cancellation);
        return output.Text;
    }

    public void Write(SyntaxNode node, SourceFileNode? source, EmitTextWriter output, SourceMapGenerator? map = null,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(output);
        BeginWrite(node, source, output, map, cancellation);
        pending.Push(N(node));
        try
        {
            InitializeNames();
            DrainPending();
        }
        finally
        {
            EndWrite();
        }
    }

    /// <summary>Per-run printer state (writer, root file, scanner, flags). Shared by the serial and segmented paths.</summary>
    private void BeginWrite(SyntaxNode node, SourceFileNode? source, EmitTextWriter output, SourceMapGenerator? map,
        CancellationToken cancellation)
    {
        this.cancellation = cancellation;
        writer = new(output, options.OmitTrailingSemicolon, positions is not null);
        writer.Clear();
        sourceFile = node as SourceFileNode ?? source;
        mostOriginalSource = sourceFile is null ? null : (SourceFileNode)context.MostOriginal(sourceFile);
        sourceHasComments = sourceFile is not null && HasSourceComments(sourceFile.Source.Text);
        sourceScanner = sourceFile is null ? null : new(sourceFile.Source);
        sourceMap = map;
        // Token boundaries only matter for comment placement and source-map positions. Without
        // either, recipes can be written verbatim instead of being re-scanned token by token.
        commentsDisabled = options.RemoveComments;
        fastCode = map is null && (!sourceHasComments || commentsDisabled);
        mapsDisabled = sourceFile?.ScriptKind == ScriptKind.JSON;
        // Line and column are only read by MapPosition, which needs all three of a source, a file
        // and an enabled map; otherwise the writer keeps just its O(1) line-start state.
        output.TrackLineStarts = map is not null && sourceFile is not null && !mapsDisabled;
        containerPos = containerEnd = declarationListContainerEnd = -1;
        columnSource = null;
        columnLine = columnOffset = columnValue = 0;
        if (sourceFile is not null && map is not null && !mapsDisabled)
        {
            sourceIndex = map.AddSource(sourceFile.FileName);
            if (options.InlineSources)
                map.SetSourceContent(sourceIndex, sourceFile.Source.Text);
        }
        pending.Clear();
        states.Clear();
        detachedComments.Clear();
        snippetTabStop = -1;
        cancellationBudget = 128;
    }

    private void EndWrite()
    {
        pending.Clear();
        states.Clear();
        sourceScanner = null;
        sourceFile = null;
        mostOriginalSource = null;
        sourceMap = null;
        nameGenerator = null!;
    }

    private int cancellationBudget;

    private void DrainPending()
    {
        while (pending.count > 0)
        {
            int index = --pending.count;
            var target = pending.targets[index];
            uint flags = pending.flags[index];
            int data = pending.data[index];
            Utf8String partText = default;
            if ((flags & Part.TextSetFlag) != 0)
                partText = pending.texts[index];
            if (flags == 0 && target is null) continue;
            // A large file drains millions of parts; testing the token on every one costs more than
            // it protects. Checking every 128 parts still bounds cancellation latency to a few
            // microseconds of print work.
            if (--cancellationBudget <= 0)
            {
                cancellationBudget = 128;
                cancellation.ThrowIfCancellationRequested();
            }
            // The token stream is dominated by plain text, node headers and end markers; handle
            // the exact flag values before the general multi-flag cascade.
            if (flags == Part.EndNodeFlag)
            {
                EndNode();
                continue;
            }
            if (flags == Part.TextSetFlag)
            {
                Code(partText, false);
                continue;
            }
            if (flags == (Part.TextSetFlag | Part.RawFlag))
            {
                writer.Write(partText);
                continue;
            }
            if (flags == Part.NewLineFlag)
            {
                writer.WriteLine();
                continue;
            }
            if (flags == Part.TrailingSemicolonFlag)
            {
                writer.WriteTrailingSemicolon();
                continue;
            }
            if (flags == 0 && target is SyntaxNode childNode)
            {
                BeginNode(childNode);
                pending.Push(new(EndNode: true));
                if (snippetTabStop >= 0)
                    pending.Push(new(Text: Utf8String.FromString("$" + snippetTabStop.ToString(System.Globalization.CultureInfo.InvariantCulture)), Raw: true));
                else
                    Emit(childNode);
                continue;
            }
            if ((flags & (Part.IndentUpFlag | Part.IndentDownFlag)) != 0)
            {
                if ((flags & Part.IndentUpFlag) != 0)
                    writer.IncreaseIndent();
                else
                    writer.DecreaseIndent();
            }
            if ((flags & (Part.PositionTargetFlag | Part.GenerateListFlag | Part.GenerateNodeFlag | Part.HelpersFlag | Part.DirectivesFlag)) != 0)
            {
                if ((flags & Part.PositionTargetFlag) != 0)
                    positions?.Record(target!, writer.LastNonTriviaPosition, (flags & Part.EndPositionFlag) != 0);
                else if ((flags & Part.GenerateListFlag) != 0)
                {
                    foreach (var declaration in (NodeList)target!)
                        GenerateNames(declaration);
                }
                else if ((flags & Part.GenerateNodeFlag) != 0)
                    GenerateNames((SyntaxNode)target!);
                else if ((flags & Part.HelpersFlag) != 0)
                    WriteHelpers((SyntaxNode)target!);
                else if ((flags & Part.DirectivesFlag) != 0)
                    WriteDirectives((SourceFileNode)target!);
            }
            else if ((flags & (Part.NameScopePushFlag | Part.NameScopePopFlag)) != 0)
            {
                bool reuse = (states.Peek().Flags & EmitFlags.ReuseTempVariableScope) != 0;
                if ((flags & Part.NameScopePushFlag) != 0)
                    nameGenerator.PushScope(reuse);
                else
                    nameGenerator.PopScope(reuse);
            }
            else if ((flags & Part.EndNodeFlag) != 0)
                EndNode();
            else if ((flags & Part.TrailingSemicolonFlag) != 0)
                writer.WriteTrailingSemicolon();
            else if ((flags & Part.DetachedFlag) != 0)
                DetachedComments(data);
            else if ((flags & Part.NewLineFlag) != 0)
                writer.WriteLine();
            else if ((flags & Part.CommentFlag) != 0)
            {
                int position = data;
                if ((flags & Part.ListCommentFlag) != 0)
                    ListComments(position);
                else if ((flags & Part.TrailingCommentFlag) != 0)
                    TrailingComments(position);
                else
                    LeadingComments(position);
                if (states.TryPeek(out var owner))
                    owner.Cursor = Math.Max(owner.Cursor, SkipTrivia(position));
            }
            else if ((flags & Part.TextSetFlag) != 0)
            {
                var text = partText;
                if ((flags & Part.RawFlag) != 0)
                    writer.Write(text);
                else if ((flags & Part.ConditionalDotDotFlag) != 0)
                    writer.Write(writer.HasTrailingComment || writer.HasTrailingWhitespace ? Utf8Literals.Dot : Utf8Literals.ParentDirectory);
                else
                    Code(text, (flags & Part.NoTokenCommentsFlag) != 0);
            }
            else if (target is PartBlock block)
            {
                pending.PushBlockReversed(block);
                ReturnPartBlock(block);
            }
            else if (target is Part[] partArray)
            {
                for (int i = partArray.Length - 1; i >= 0; i--)
                {
                    ref readonly var element = ref partArray[i];
                    if (!element.IsNone)
                        pending.Push(in element);
                }
            }
            else if (target is List<Part> partList)
            {
                var span = CollectionsMarshal.AsSpan(partList);
                for (int i = span.Length - 1; i >= 0; i--)
                {
                    ref readonly var element = ref span[i];
                    if (!element.IsNone)
                        pending.Push(in element);
                }
            }
            else if (target is IReadOnlyList<Part> parts)
            {
                for (int i = parts.Count - 1; i >= 0; i--)
                {
                    var element = parts[i];
                    if (!element.IsNone)
                        pending.Push(in element);
                }
            }
            else if (target is SyntaxNode child)
            {
                BeginNode(child);
                pending.Push(new(EndNode: true));
                if (snippetTabStop >= 0)
                    pending.Push(new(Text: Utf8String.FromString("$" + snippetTabStop.ToString(System.Globalization.CultureInfo.InvariantCulture)), Raw: true));
                else
                    Emit(child);
            }
        }
    }

    /// <summary>
    /// The enclosing node's state (second from the top). Stack enumeration uses a struct
    /// enumerator, so this replaces the per-call LINQ iterators that previously showed up as
    /// allocation in the printer's hottest path.
    /// </summary>
    private NodeState? ParentState()
    {
        int index = 0;
        foreach (var state in states)
            if (index++ == 1)
                return state;
        return null;
    }

    private static bool HasSourceComments(Utf8String text) =>
        text.Span.IndexOf("//"u8) >= 0 || text.Span.IndexOf("/*"u8) >= 0;

    private void BeginNode(SyntaxNode node)
    {
        // One side-table probe per node carries every metadata field read below; the previous
        // shape probed the reference dictionary up to four times for the same node.
        var data = context.TryData(node);
        var flags = data?.Flags ?? 0;
        NodeState? enclosing = null;
        bool functionBody = false, parenthesized = false;
        if (states.TryPeek(out var topState))
        {
            enclosing = topState;
            functionBody = node is BlockNode && topState.Node is IFunctionSignature or ClassStaticBlockDeclarationNode;
            parenthesized = NeedsParentheses(topState.Node, node);
        }
        bool arrowBody = parenthesized && enclosing?.Node is ArrowFunctionNode { Body: { } body } && body == node;
        if (parenthesized && !arrowBody)
            writer.Write("("u8);
        if (node is not SourceFileNode) positions?.Record(node, writer.LastNonTriviaPosition, false);
        var state = statePool.Count != 0 ? statePool.Pop() : new NodeState();
        state.Reset(node, flags, node.Pos);
        state.Data = data;
        state.Parenthesized = parenthesized;
        state.FunctionBody = functionBody;
        state.InExtends = !parenthesized && enclosing is not null && InExtendsForChild(enclosing.Node, node);
        // Without source comments or synthetic comments the per-node comment side-table probes
        // below can only return empty lists; fold both into the state flag.
        state.Comments = !functionBody && !commentsDisabled && node is not SourceFileNode
            && (sourceFile is not null && sourceHasComments || context.CommentCount != 0);
        state.Maps = !functionBody && !mapsDisabled && sourceFile is not null && sourceMap is not null && node is not SourceFileNode;
        state.OldCommentsDisabled = commentsDisabled;
        state.OldMapsDisabled = mapsDisabled;
        state.ContainerPos = containerPos;
        state.ContainerEnd = containerEnd;
        state.DeclarationListContainerEnd = declarationListContainerEnd;
        state.CommentRange = data?.CommentRange ?? new(node.Pos, node.End);
        state.MapRange = data?.SourceMapRange ?? new(node.Pos, node.End);
        snippetTabStop = data?.SnippetTabStop ?? -1;
        states.Push(state);
        if ((flags & EmitFlags.Indented) != 0 && node is not ClassDeclarationNode and not ClassExpressionNode)
            writer.IncreaseIndent();
        if (state.Comments)
        {
            // A file without "//" or "/*" can never yield a source comment, so the whole scan is
            // skipped; synthetic comments (added by transforms) are emitted either way.
            if (sourceHasComments)
            {
                var range = state.CommentRange;
                if ((range.Pos >= 0 || range.End >= 0) && range.Pos != range.End && node.Kind != K.JsxText)
                {
                    if ((flags & EmitFlags.NoLeadingComments) == 0)
                        LeadingComments(range.Pos, node.Kind == K.NotEmittedStatement);
                    if (range.Pos >= 0)
                        containerPos = range.Pos;
                    if (range.End >= 0)
                    {
                        containerEnd = range.End;
                        if (node.Kind == K.VariableDeclarationList)
                            declarationListContainerEnd = range.End;
                    }
                }
            }
            foreach (var comment in context.LeadingComments(node))
                SyntheticComment(comment, leading: true);
            commentsDisabled |= (flags & EmitFlags.NoNestedComments) != 0;
        }
        if (arrowBody) writer.Write("("u8);
        if (state.Maps)
        {
            if (node.Kind != K.NotEmittedStatement && (flags & EmitFlags.NoLeadingSourceMap) == 0)
                MapPosition(SkipTrivia(state.MapRange.Pos));
            mapsDisabled |= (flags & EmitFlags.NoNestedSourceMaps) != 0;
        }
    }

    private void EndNode()
    {
        var state = states.Pop();
        mapsDisabled = state.OldMapsDisabled;
        if (state.Maps && state.Node.Kind != K.NotEmittedStatement && (state.Flags & EmitFlags.NoTrailingSourceMap) == 0)
            MapPosition(state.MapRange.End);
        commentsDisabled = state.OldCommentsDisabled;
        if (state.Comments)
        {
            foreach (var comment in context.TrailingComments(state.Node))
                SyntheticComment(comment, leading: false);
            containerPos = state.ContainerPos;
            containerEnd = state.ContainerEnd;
            declarationListContainerEnd = state.DeclarationListContainerEnd;
            if (sourceHasComments && (state.Flags & EmitFlags.NoTrailingComments) == 0 && state.Node.Kind is not (K.JsxText or K.NotEmittedStatement))
            {
                TrailingComments(state.CommentRange.End);
                if (state.Data?.Type is { } type)
                    TrailingComments(type.End);
            }
        }
        if ((state.Flags & EmitFlags.Indented) != 0 && state.Node is not ClassDeclarationNode and not ClassExpressionNode)
            writer.DecreaseIndent();
        if (state.Node is not SourceFileNode) positions?.Record(state.Node, writer.LastNonTriviaPosition, true);
        if (state.Parenthesized)
            writer.Write(")"u8);
        if (!fastCode && states.TryPeek(out var parent) && state.Node.End >= 0 && state.Node.End <= parent.Node.End)
            parent.Cursor = Math.Max(parent.Cursor, Math.Max(state.Node.End, context.GetTypeNode(state.Node)?.End ?? -1));
        if (statePool.Count < 64)
            statePool.Push(state);
    }

    private void MapPosition(int position)
    {
        if (mapsDisabled || sourceFile is null || sourceMap is null || position < 0)
            return;
        var source = sourceFile.Source;
        int index = sourceIndex;
        if (options.MapSourcePosition is { } mapPosition)
        {
            if (mapPosition(sourceFile, position) is not { } mapped)
            {
                sourceMap.AddGeneratedMapping(writer.Line, writer.Column);
                return;
            }
            source = mapped.Source;
            position = mapped.Position;
            index = sourceMap.AddSource(mapped.FileName);
            if (options.InlineSources) sourceMap.SetSourceContent(index, source.Text);
        }
        int end = Math.Min(position, source.Length);
        var (line, _) = source.GetLineAndCharacter(end);
        int column = SourceColumn(source, line, end) + position - end;
        sourceMap.AddSourceMapping(writer.Line, writer.Column, index, line, column);
    }

    // Source positions advance with the print, so the column scan continues from the previous
    // mapping on the same line instead of rescanning from the line start every time.
    private SourceText? columnSource;
    private int columnLine, columnOffset, columnValue;

    private int SourceColumn(SourceText source, int line, int end)
    {
        int lineStart = source.LineStarts[line];
        if (!ReferenceEquals(columnSource, source) || line != columnLine || end < columnOffset)
        {
            columnSource = source;
            columnLine = line;
            columnOffset = lineStart;
            columnValue = 0;
        }
        columnValue += EmitTextWriter.Utf16Length(source.Text.Span[columnOffset..end]);
        columnOffset = end;
        return columnValue;
    }

    private int SkipTrivia(int position)
    {
        if (position < 0 || sourceScanner is null || position > sourceScanner.End)
            return position;
        sourceScanner.ResetPosition(position);
        sourceScanner.Scan();
        return sourceScanner.TokenStart;
    }

    private void Code(Utf8String text, bool noTokenComments = false)
    {
        if (fastCode)
        {
            writer.Write(text);
            return;
        }
        // Recipes contain only punctuation, keywords, and spaces. Literal and JSX
        // text use Literal, so embedded comment-like text is never scanned here.
        // The scanner and its source text are reused: constructing them per call cost one
        // text copy, one scanner and two lists for every punctuation/keyword written.
        var recipeText = recipeSource ??= new SourceText([]);
        recipeText.Reset(text.Span);
        var scanner = recipeScanner ??= new Scanner(recipeText);
        scanner.Reset(recipeText);
        int previous = 0;
        while (scanner.Scan() != K.EndOfFile)
        {
            writer.Write(text.Span[previous..scanner.TokenStart]);
            bool matched = false;
            int start = -1, end = -1;
            NodeState? state = states.TryPeek(out var current) ? current : null;
            if (state is not null && sourceScanner is not null && state.Cursor >= 0 && state.Cursor <= sourceScanner.End)
            {
                sourceScanner.ResetPosition(state.Cursor);
                if (sourceScanner.Scan() == scanner.Kind)
                {
                    start = sourceScanner.TokenStart;
                    end = sourceScanner.Position;
                    matched = end <= state.Node.End;
                    if (!noTokenComments && sourceHasComments && matched && TokenComments(state.Node, scanner.Kind) && context.ParseNode(state.Node)?.Kind == state.Node.Kind && state.Cursor != state.Node.Pos)
                        LeadingComments(state.Cursor);
                }
            }
            var range = state is null ? null : context.GetTokenSourceMapRange(state.Node, scanner.Kind);
            bool braceMap = state is not null && (matched || range is not null || (state.Node.Flags & NodeFlags.Synthesized) != 0 || context.Original(state.Node) is not null)
                && scanner.Kind is K.OpenBraceToken or K.CloseBraceToken && !options.OmitBraceSourceMapPositions
                && (state.Node is JsxExpressionNode or ModuleBlockNode or CaseBlockNode || state.Node is BlockNode
                    && (scanner.Kind == K.CloseBraceToken || !state.FunctionBody));
            if (braceMap && (!matched || state!.Node is BlockNode && scanner.Kind == K.CloseBraceToken))
            {
                int position = scanner.Kind == K.OpenBraceToken ? state!.Node.Pos : state!.Node switch
                {
                    BlockNode n => n.Statements?.End ?? -1,
                    ModuleBlockNode n => n.Statements?.End ?? -1,
                    CaseBlockNode n => n.Clauses?.End ?? -1,
                    JsxExpressionNode n => n.Expression?.End ?? n.Pos + 1,
                    _ => -1
                };
                start = SkipTrivia(position);
                end = start < 0 ? start : start + scanner.TokenText.Length;
            }
            if (braceMap && (state!.Flags & EmitFlags.NoTokenLeadingSourceMaps) == 0)
                MapPosition(SkipTrivia(range?.Pos ?? start));
            writer.Write(scanner.TokenText);
            if (braceMap && (state!.Flags & EmitFlags.NoTokenTrailingSourceMaps) == 0)
                MapPosition(range?.End ?? end);
            if (matched)
            {
                state!.Cursor = end;
                if (!noTokenComments && sourceHasComments && end != state.Node.End && TokenComments(state.Node, scanner.Kind))
                    TrailingComments(end, state.Node.Kind != K.JsxExpression);
            }
            previous = scanner.Position;
        }
        writer.Write(text.Span[previous..]);
    }

    private void Literal(Utf8String text) => writer.WriteLiteral(text.Span);
    private void Literal(ReadOnlySpan<byte> text) => writer.WriteLiteral(text);
    private void Literal(byte value) => writer.WriteLiteral([value]);
    private static bool TokenComments(SyntaxNode node, K token) => token switch
    {
        K.FunctionKeyword when node is FunctionDeclarationNode or FunctionExpressionNode => false,
        K.ColonToken when node is VariableDeclarationNode => false,
        K.OpenParenToken when node is ForInOrOfStatementNode { AwaitModifier: not null } => false,
        K.OpenParenToken or K.CommaToken when node is IFunctionSignature or CallExpressionNode or NewExpressionNode
            or VariableDeclarationListNode or ArrayLiteralExpressionNode or ObjectLiteralExpressionNode or BindingPatternNode => false,
        K.ConstKeyword or K.LetKeyword or K.VarKeyword or K.UsingKeyword when node is VariableDeclarationListNode => false,
        K.OpenBracketToken when node is ArrayLiteralExpressionNode or BindingPatternNode => false,
        K.OpenBracketToken when node is IndexSignatureDeclarationNode => false,
        K.LessThanToken when node is IFunctionSignature or ClassDeclarationNode or ClassExpressionNode or InterfaceDeclarationNode => false,
        K.OpenBraceToken or K.CloseBraceToken when node is ClassDeclarationNode or ClassExpressionNode or InterfaceDeclarationNode
            or TypeLiteralNode or ObjectLiteralExpressionNode or BindingPatternNode or MappedTypeNode or EnumDeclarationNode => false,
        K.OpenBraceToken or K.CloseBraceToken when node is BlockNode { Parent: IFunctionSignature or ClassStaticBlockDeclarationNode } => false,
        _ => true
    };
    private static Part N(SyntaxNode? node) => new(Node: node);
    private static Part T(Utf8String text) => text.IsEmpty ? default : new(Text: text);
    private static Part Semicolon() => new(TrailingSemicolon: true);
    private static Part S(params ReadOnlySpan<Part> parts)
    {
        return new(Parts: parts.ToArray());
    }
    // Scoped wraps a node in name-scope markers. The small-arity overloads build an exact-size
    // array instead of copying the caller's parts into a parts.Length + 2 array: a container
    // element expands to the same sequence, so nesting the inner container is equivalent and
    // avoids copying every part of large lists (object literals, type literals) a second time.
    private static Part Scoped(Part inner) => new(Parts: new Part[] { new(NameScopeChange: 1), inner, new(NameScopeChange: -1) });
    private static Part Scoped(Part first, Part second) =>
        new(Parts: new Part[] { new(NameScopeChange: 1), first, second, new(NameScopeChange: -1) });
    private static Part Scoped(params ReadOnlySpan<Part> parts)
    {
        var result = new Part[parts.Length + 2];
        result[0] = new(NameScopeChange: 1);
        parts.CopyTo(result.AsSpan(1));
        result[^1] = new(NameScopeChange: -1);
        return new(Parts: result);
    }
    private static Part Generate(NodeList? list) => new(GenerateList: list);
    // Fixed-arity overloads avoid the compiler-lowered InlineArray<Part> buffer that a
    // params ReadOnlySpan<Part> call materializes on the stack: copying ref-containing Part
    // values into that buffer ran through BulkMoveWithWriteBarrier on every emitter call
    // (VariableDeclaration + TypeOperator alone measured ~8.5% of managed CPU).
    private void Push(in Part part) => pending.Push(in part);
    private void Push(in Part a, in Part b)
    {
        pending.Push(in b);
        pending.Push(in a);
    }
    private void Push(in Part a, in Part b, in Part c)
    {
        pending.Push(in c);
        pending.Push(in b);
        pending.Push(in a);
    }
    private void Push(in Part a, in Part b, in Part c, in Part d)
    {
        pending.Push(in d);
        pending.Push(in c);
        pending.Push(in b);
        pending.Push(in a);
    }
    private void Push(in Part a, in Part b, in Part c, in Part d, in Part e)
    {
        pending.Push(in e);
        pending.Push(in d);
        pending.Push(in c);
        pending.Push(in b);
        pending.Push(in a);
    }
    private void Push(in Part a, in Part b, in Part c, in Part d, in Part e, in Part f)
    {
        pending.Push(in f);
        pending.Push(in e);
        pending.Push(in d);
        pending.Push(in c);
        pending.Push(in b);
        pending.Push(in a);
    }
    private void Push(in Part a, in Part b, in Part c, in Part d, in Part e, in Part f, in Part g)
    {
        pending.Push(in g);
        pending.Push(in f);
        pending.Push(in e);
        pending.Push(in d);
        pending.Push(in c);
        pending.Push(in b);
        pending.Push(in a);
    }
    private void Push(in Part a, in Part b, in Part c, in Part d, in Part e, in Part f, in Part g, in Part h)
    {
        pending.Push(in h);
        pending.Push(in g);
        pending.Push(in f);
        pending.Push(in e);
        pending.Push(in d);
        pending.Push(in c);
        pending.Push(in b);
        pending.Push(in a);
    }
    private void Push(params ReadOnlySpan<Part> parts)
    {
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            ref readonly var part = ref parts[i];
            if (!part.IsNone)
                pending.Push(in part);
        }
    }

    // Part blocks are pooled per printer. A container block is returned when its parts have been
    // expanded onto the work stack; Clear() drops references so a pooled block cannot keep a tree
    // alive.
    private readonly Stack<PartBlock> partBlockPool = new(8);

    private PartBlock RentPartBlock(int capacity)
    {
        if (partBlockPool.TryPop(out var block))
        {
            block.Clear();
            block.EnsureCapacity(capacity);
            return block;
        }
        return new PartBlock(capacity);
    }

    private void ReturnPartBlock(PartBlock block)
    {
        block.Clear();
        if (partBlockPool.Count < 8)
            partBlockPool.Push(block);
    }

    private Part List(IReadOnlyList<SyntaxNode>? nodes, Utf8String before, Utf8String separator, Utf8String after, bool required = false, bool indent = false, bool emptyComments = true)
    {
        if (nodes is null && !required)
            return default;
        if (nodes is { Count: 0 } && before == Utf8Literals.Space && after.Length == 0)
            return S(ListPosition(nodes as NodeList), ListPosition(nodes as NodeList, true));
        var parts = RentPartBlock(4 * (nodes?.Count ?? 0) + 8);
        BuildList(parts, nodes, before, separator, after, indent, emptyComments);
        return new(Parts: parts);
    }

    /// <summary>
    /// Composes the same parts as <see cref="List"/> but pushes them straight onto the work stack
    /// instead of materializing a container. A container would be filled (copying every part) and
    /// then expanded (copying them all again); pushing in reverse yields the identical order.
    /// </summary>
    private void PushList(IReadOnlyList<SyntaxNode>? nodes, Utf8String before, Utf8String separator, Utf8String after, bool required = false, bool indent = false, bool emptyComments = true)
    {
        if (nodes is null && !required)
            return;
        if (nodes is { Count: 0 } && before == Utf8Literals.Space && after.Length == 0)
        {
            pending.Push(ListPosition(nodes as NodeList, true));
            pending.Push(ListPosition(nodes as NodeList));
            return;
        }
        // Single-element lists with no surrounding text are the dominant shape for variable
        // declaration lists; skip the temporary PartBlock round-trip entirely.
        if (fastCode && positions is null && !indent && nodes is NodeList { Count: 1 } single && before.Length == 0 && after.Length == 0)
        {
            var only = single[0];
            if (separator == Utf8Literals.CommaSpace && (context.GetFlags(only) & EmitFlags.StartOnNewLine) != 0)
            {
                pending.PushIndent(-1);
                pending.PushNode(only);
                pending.PushSimple(Part.NewLineFlag);
                pending.PushIndent(1);
            }
            else
                pending.PushNode(only);
            return;
        }
        var parts = RentPartBlock(4 * (nodes?.Count ?? 0) + 8);
        try
        {
            BuildList(parts, nodes, before, separator, after, indent, emptyComments);
            pending.PushBlockReversed(parts);
        }
        finally
        {
            ReturnPartBlock(parts);
        }
    }

    private void BuildList(PartBlock parts, IReadOnlyList<SyntaxNode>? nodes, Utf8String before, Utf8String separator,
        Utf8String after, bool indent, bool emptyComments = true)
    {
        parts.AddText(before);
        var listPos = ListPosition(nodes as NodeList);
        parts.Add(in listPos);
        if (separator == Utf8Literals.CommaSpace && nodes is not null)
            for (int i = 0; i < nodes.Count; i++)
                if ((context.GetFlags(nodes[i]) & EmitFlags.StartOnNewLine) != 0)
                {
                    indent = true;
                    break;
                }
        if (indent)
            parts.AddIndent(1);
        // The empty-list comment belongs to lists that carry their own brackets, mirroring the
        // reference list format (LFObjectLiteralExpressionProperties and family have LFBraces).
        // Block statements do not: their braces are tokens, and the reference emits the inner
        // comment as the opening brace's trailing comment. Emitting it here as well printed
        // `catch { /* ignore */ /* ignore */ }` twice (measured on the catch-korean fixture).
        if (!fastCode && emptyComments && nodes is NodeList { Count: 0 } empty && before.Length != 0 && before[0] is (byte)'(' or (byte)'[' or (byte)'{')
            parts.AddComment(empty.Pos, trailing: true);
        if (nodes is not null)
            for (int i = 0; i < nodes.Count; i++)
            {
                bool newLine = separator == Utf8Literals.CommaSpace && (context.GetFlags(nodes[i]) & EmitFlags.StartOnNewLine) != 0;
                if (i != 0)
                    parts.AddText(newLine ? Utf8Literals.Comma : separator);
                if (newLine) parts.AddSimple(Part.NewLineFlag);
                if (!fastCode && (separator == Utf8Literals.CommaSpace || separator == Utf8Literals.UnionSeparator
                    || separator == Utf8Literals.IntersectionSeparator || before == Utf8Literals.OpenParen || before == Utf8Literals.OpenBraceSpace))
                    parts.AddComment((context.GetFlags(nodes[i]) & EmitFlags.NoLeadingComments) == 0 ? context.GetCommentRange(nodes[i]).Pos : -1, list: true);
                parts.AddNode(nodes[i]);
            }
        if (indent)
            parts.AddIndent(-1);
        bool closingLine = (options.PreserveSourceNewlines || states.Peek().Node is ImportAttributesNode) && nodes is { Count: > 0 }
            && after.Length != 0 && ClosingLines(states.Peek().Node, nodes[^1], (nodes as NodeList)?.End ?? -1) > 0;
        bool bracketList = before.Length != 0 && before[0] is (byte)'(' or (byte)'[' or (byte)'{';
        if (nodes is NodeList { Count: > 0 } list && after.Length > 1 && after[0] == ',')
        {
            parts.AddText(Utf8Literals.Comma);
            if (!fastCode)
            {
                parts.AddComment(list.End, trailing: true);
                // The reference emits the comments before the closing bracket from the list tail, as a
                // leading query; the bracket itself is punctuation and runs no token queries.
                if (bracketList) parts.AddComment(list.End);
            }
            var tailPos = ListPosition(nodes as NodeList, true);
            parts.Add(in tailPos);
            if (closingLine) parts.AddSimple(Part.NewLineFlag);
            parts.AddText(closingLine ? after[1..].TrimStart((byte)' ') : after[1..], Part.NoTokenCommentsFlag);
        }
        else
        {
            var tailPos = ListPosition(nodes as NodeList, true);
            parts.Add(in tailPos);
            // Without a trailing comma the tail position is the last element's end, matching the
            // reference's `previousSibling.End()` choice.
            if (!fastCode && bracketList && nodes is NodeList { Count: > 0 } tail && tail[^1].End > 0)
                parts.AddComment(tail[^1].End);
            // An empty bracketed list gets the same pair of queries in the reference: a trailing one
            // at the list start (added above) and a leading one at the list end, which is what emits
            // a comment sitting on its own line inside the braces.
            else if (!fastCode && bracketList && nodes is NodeList { Count: 0 } emptyEnd && emptyEnd.End > 0)
                parts.AddComment(emptyEnd.End);
            if (closingLine) parts.AddSimple(Part.NewLineFlag);
            parts.AddText(closingLine ? after.TrimStart((byte)' ') : after, Part.NoTokenCommentsFlag);
        }
    }

    private NodeList? ModifiersOf(SyntaxNode node) => context.ModifiersOverride(node) ?? (node as IModifiedNode)?.Modifiers;

    private Part Modifiers(SyntaxNode node)
    {
        var modifiers = ModifiersOf(node);
        if (modifiers is not { Count: > 0 })
            return default;
        if (options.PreserveSourceNewlines)
        {
            var preserved = RentPartBlock(3 * modifiers.Count + 4);
            for (int start = 0; start < modifiers.Count;)
            {
                bool decorators = modifiers[start] is DecoratorNode;
                int end = start + 1;
                while (end < modifiers.Count && (modifiers[end] is DecoratorNode) == decorators) end++;
                if (!decorators || node is ClassDeclarationNode or ClassExpressionNode or PropertyDeclarationNode or MethodDeclarationNode
                    or GetAccessorDeclarationNode or SetAccessorDeclarationNode or ParameterDeclarationNode)
                {
                    for (int i = start; i < end; i++)
                    {
                        preserved.Add(ListBoundary(node, i == start ? null : modifiers[i - 1], modifiers[i], decorators && (i != start || node is not ParameterDeclarationNode), !decorators && i != start));
                        preserved.AddNode(modifiers[i]);
                    }
                    int listEnd = start == 0 && end == modifiers.Count || end == modifiers.Count - 1 ? modifiers.End : -1;
                    if (ClosingLines(node, modifiers[end - 1], listEnd, decorators) > 0)
                        preserved.AddSimple(Part.NewLineFlag);
                    else
                        preserved.AddText(Utf8Literals.Space);
                }
                start = end;
            }
            return S(ListPosition(modifiers), new(Parts: preserved), ListPosition(modifiers, true));
        }
        var parts = RentPartBlock(3 * modifiers.Count + 1);
        foreach (var modifier in modifiers)
        {
            if (modifier is DecoratorNode)
            {
                if (node is not (ClassDeclarationNode or ClassExpressionNode or PropertyDeclarationNode or MethodDeclarationNode
                    or GetAccessorDeclarationNode or SetAccessorDeclarationNode or ParameterDeclarationNode))
                    continue;
                parts.AddSimple(Part.NewLineFlag);
                parts.AddNode(modifier);
                parts.AddSimple(Part.NewLineFlag);
            }
            else
            {
                parts.AddNode(modifier);
                parts.AddText(Utf8Literals.Space);
            }
        }
        return new(Parts: parts);
    }
    private static Part Annotation(SyntaxNode? type) => type is null ? default : S(T(Utf8Literals.ColonSpace), N(type));
    private static Part Initializer(SyntaxNode? value) => value is null ? default : S(T(Utf8Literals.AssignmentSeparator), N(value));
    // Container-free counterparts of the two helpers above. The printer's work stack is
    // last-in-first-out, so a caller pushes the trailing group first and the leading group last; the
    // parts then pop in source order.
    private void PushAnnotation(SyntaxNode? type)
    {
        if (type is not null)
        {
            pending.PushNode(type);
            pending.PushText(Utf8Literals.ColonSpace);
        }
    }

    private void PushInitializer(SyntaxNode? value)
    {
        if (value is not null)
        {
            pending.PushNode(value);
            pending.PushText(Utf8Literals.AssignmentSeparator);
        }
    }
    private Part Parameters(NodeList? nodes) => List(nodes, Utf8Literals.OpenParen, Utf8Literals.CommaSpace, Utf8Literals.CloseParen, true);
    private Part TypeArguments(NodeList? nodes) => List(nodes, Utf8Literals.LessThan, Utf8Literals.CommaSpace, Utf8Literals.GreaterThan);
    private Part SignatureTypeArgumentsOrParameters(SyntaxNode node, NodeList? typeParameters) =>
        TypeArguments(context.DisplayTypeArguments(node) ?? typeParameters);
    private Part Braces(NodeList? nodes, Utf8String separator, bool spaceWhenEmpty = false, bool emptyComments = true) => nodes is { Count: > 0 }
        ? List(nodes, Utf8Literals.OpenBraceSpace, separator, Utf8Literals.SpaceCloseBrace)
        : List(nodes, Utf8Literals.OpenBrace, default, spaceWhenEmpty ? Utf8Literals.SpaceCloseBrace : Utf8Literals.CloseBrace, true, emptyComments: emptyComments);
    private static Part Body(SyntaxNode? body) => body is null ? Semicolon() : S(T(Utf8Literals.Space), N(body));
    private void PushTypeMembers(TypeLiteralNode node)
    {
        pending.PushNameScope(-1);
        if ((context.GetFlags(node) & EmitFlags.SingleLine) != 0 || node.Members is not { Count: > 0 })
            PushBraces(node.Members, Utf8Literals.Space);
        else
            PushBlockMembers(node.Members);
        pending.PushGenerateList(node.Members);
        pending.PushNameScope(1);
    }

    /// <summary>Container-free modifier sequence pushed straight onto the work stack.</summary>
    private void PushModifiers(SyntaxNode node)
    {
        var modifiers = ModifiersOf(node);
        if (modifiers is not { Count: > 0 })
            return;
        if (options.PreserveSourceNewlines)
        {
            var part = Modifiers(node);
            if (!part.IsNone) pending.Push(part);
            return;
        }
        for (int i = modifiers.Count - 1; i >= 0; i--)
        {
            var modifier = modifiers[i];
            if (modifier is DecoratorNode)
            {
                if (node is not (ClassDeclarationNode or ClassExpressionNode or PropertyDeclarationNode or MethodDeclarationNode
                    or GetAccessorDeclarationNode or SetAccessorDeclarationNode or ParameterDeclarationNode))
                    continue;
                pending.PushSimple(Part.NewLineFlag);
                pending.PushNode(modifier);
                pending.PushSimple(Part.NewLineFlag);
            }
            else
            {
                pending.PushText(Utf8Literals.Space);
                if (fastCode && positions is null && modifier is TokenNode token)
                    pending.PushText(Syntax.TokenFacts.Text(token.Kind));
                else
                    pending.PushNode(modifier);
            }
        }
    }

    /// <summary>Container-free counterpart of <see cref="Braces"/>.</summary>
    private void PushBraces(NodeList? nodes, Utf8String separator, bool spaceWhenEmpty = false, bool emptyComments = true)
    {
        if (nodes is { Count: > 0 })
            PushList(nodes, Utf8Literals.OpenBraceSpace, separator, Utf8Literals.SpaceCloseBrace);
        else
            PushList(nodes, Utf8Literals.OpenBrace, default, spaceWhenEmpty ? Utf8Literals.SpaceCloseBrace : Utf8Literals.CloseBrace, required: true, emptyComments: emptyComments);
    }
    private bool SingleLine(SyntaxNode node) => (context.GetFlags(node) & EmitFlags.SingleLine) != 0
        || (context.GetFlags(node) & EmitFlags.MultiLine) == 0 && sourceFile is not null && node.Pos >= 0 && node.End >= 0
            && LineOf(SkipTrivia(node.Pos)) == LineOf(node.End);

    private Part BlockBody(BlockNode block)
    {
        bool functionBody = states.Count > 1 && ParentState()!.Node is IFunctionSignature or ClassStaticBlockDeclarationNode;
        bool singleLine = (context.GetFlags(block) & EmitFlags.SingleLine) != 0
            || functionBody && !block.MultiLine && (SingleLine(block) || block.Pos < 0 || sourceFile is null)
            || block.Statements is not { Count: > 0 } && !block.MultiLine;
        if (functionBody && options.PreserveSourceNewlines && (context.GetFlags(block) & EmitFlags.SingleLine) == 0
            && (LeadingLines(block, block.Statements?.FirstOrDefault()) > 0 || ClosingLines(block, block.Statements?.LastOrDefault(), block.Statements?.End ?? -1) > 0))
            singleLine = false;
        if ((context.GetFlags(block) & EmitFlags.SingleLine) == 0 && block.Statements is { } startOnNewLineCheck)
        {
            foreach (var statement in startOnNewLineCheck)
                if ((context.GetFlags(statement) & EmitFlags.StartOnNewLine) != 0)
                {
                    singleLine = false;
                    break;
                }
        }
        if (!functionBody)
            return singleLine ? Braces(block.Statements, Utf8Literals.Space, true, emptyComments: false) : BlockMembers(block.Statements, endComments: true);
        var parts = new List<Part>(3 * (block.Statements?.Count ?? 0) + 10) { new(GenerateNode: block), T(Utf8Literals.OpenBrace), new(IndentationChange: 1), new(DetachedPosition: block.Statements?.Pos ?? block.Pos) };
        int offset = AddPrologues(parts, block.Statements);
        parts.Add(new(Helpers: block));
        if (offset != 0)
            singleLine = false;
        else if (HasHelperText(block))
            singleLine = false;
        if (singleLine)
            parts.Add(new(IndentationChange: -1));
        parts.Add(ListPosition(block.Statements));
        if (block.Statements is { } statements)
            for (int i = offset; i < statements.Count; i++)
            {
                parts.Add(options.PreserveSourceNewlines ? ListBoundary(block, i == offset ? null : statements[i - 1], statements[i], !singleLine, singleLine)
                    : singleLine ? T(Utf8Literals.Space) : new(NewLine: true));
                if (singleLine && !fastCode)
                    parts.Add(new(CommentPosition: (context.GetFlags(statements[i]) & EmitFlags.NoLeadingComments) == 0 ? context.GetCommentRange(statements[i]).Pos : -1, ListComment: true));
                parts.Add(N(statements[i]));
            }
        if (singleLine)
        {
            parts.Add(T(Utf8Literals.Space));
            parts.Add(new(IndentationChange: 1));
        }
        parts.Add(ListPosition(block.Statements, true));
        if (!fastCode) parts.Add(new(CommentPosition: block.Statements?.End ?? block.End));
        parts.Add(new(IndentationChange: -1, NewLine: options.PreserveSourceNewlines
            ? ClosingLines(block, block.Statements?.LastOrDefault(), block.Statements?.End ?? -1, !singleLine) > 0 : !singleLine));
        parts.Add(T(Utf8Literals.CloseBrace));
        return new(Parts: parts);
    }

    /// <summary>
    /// Container-free counterpart of <see cref="BlockMembers"/>: identical part sequence, pushed in
    /// reverse order so the work stack processes it in the same order without a parts container.
    /// </summary>
    private void PushBlockMembers(NodeList? nodes, bool comma = false, bool endComments = false,
        Utf8String open = default, Utf8String close = default, bool trailingComma = true)
    {
        bool closingLine = !options.PreserveSourceNewlines
            || ClosingLines(states.Peek().Node, nodes?.LastOrDefault(), nodes?.End ?? -1, true) > 0;
        pending.PushText(close.Length == 0 ? Utf8Literals.CloseBrace : close);
        pending.PushIndent(-1, closingLine);
        if (!fastCode && nodes is not null && endComments)
            pending.PushComment(nodes.End);
        pending.Push(ListPosition(nodes, true));
        if (nodes is not null)
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                if (comma && (i + 1 < nodes.Count || trailingComma && nodes.HasTrailingComma))
                    pending.PushText(Utf8Literals.Comma);
                pending.PushNode(nodes[i]);
                if (options.PreserveSourceNewlines)
                {
                    if (!fastCode) pending.PushComment(nodes[i].Pos, list: true);
                    pending.Push(ListBoundary(states.Peek().Node, i == 0 ? null : nodes[i - 1], nodes[i], true,
                        comma && i != 0 && states.Peek().Node is TupleTypeNode));
                }
                else
                    pending.PushSimple(Part.NewLineFlag);
            }
        pending.PushIndent(1);
        pending.Push(ListPosition(nodes));
        pending.PushText(open.Length == 0 ? Utf8Literals.OpenBrace : open);
    }

    private void PushBlockBody(BlockNode block)
    {
        bool functionBody = states.Count > 1 && ParentState()!.Node is IFunctionSignature or ClassStaticBlockDeclarationNode;
        bool singleLine = (context.GetFlags(block) & EmitFlags.SingleLine) != 0
            || functionBody && !block.MultiLine && (SingleLine(block) || block.Pos < 0 || sourceFile is null)
            || block.Statements is not { Count: > 0 } && !block.MultiLine;
        if (functionBody && options.PreserveSourceNewlines && (context.GetFlags(block) & EmitFlags.SingleLine) == 0
            && (LeadingLines(block, block.Statements?.FirstOrDefault()) > 0 || ClosingLines(block, block.Statements?.LastOrDefault(), block.Statements?.End ?? -1) > 0))
            singleLine = false;
        if ((context.GetFlags(block) & EmitFlags.SingleLine) == 0 && block.Statements is { } startOnNewLineCheck)
        {
            foreach (var statement in startOnNewLineCheck)
                if ((context.GetFlags(statement) & EmitFlags.StartOnNewLine) != 0)
                {
                    singleLine = false;
                    break;
                }
        }
        if (!functionBody)
        {
            if (singleLine)
                PushBraces(block.Statements, Utf8Literals.Space, true, emptyComments: false);
            else
                PushBlockMembers(block.Statements, endComments: true);
            return;
        }
        var statements = block.Statements;
        int offset = 0;
        if (statements is not null)
            while (offset < statements.Count && statements[offset] is ExpressionStatementNode { Expression: StringLiteralNode })
                offset++;
        if (offset != 0)
            singleLine = false;
        else if (HasHelperText(block))
            singleLine = false;
        bool preserve = options.PreserveSourceNewlines;
        pending.PushText(Utf8Literals.CloseBrace);
        pending.PushIndent(-1, preserve
            ? ClosingLines(block, statements?.LastOrDefault(), statements?.End ?? -1, !singleLine) > 0 : !singleLine);
        if (!fastCode)
            pending.PushComment(statements?.End ?? block.End);
        pending.Push(ListPosition(statements, true));
        if (singleLine)
        {
            pending.PushIndent(1);
            pending.PushText(Utf8Literals.Space);
        }
        if (statements is not null)
            for (int i = statements.Count - 1; i >= offset; i--)
            {
                pending.PushNode(statements[i]);
                if (singleLine && !fastCode)
                    pending.PushComment((context.GetFlags(statements[i]) & EmitFlags.NoLeadingComments) == 0
                        ? context.GetCommentRange(statements[i]).Pos : -1, list: true);
                pending.Push(preserve
                    ? ListBoundary(block, i == offset ? null : statements[i - 1], statements[i], !singleLine, singleLine)
                    : singleLine ? T(Utf8Literals.Space) : new(NewLine: true));
            }
        pending.Push(ListPosition(statements));
        if (singleLine)
            pending.PushIndent(-1);
        pending.PushHelpers(block);
        if (statements is not null)
            for (int j = offset - 1; j >= 0; j--)
            {
                pending.PushNode(statements[j]);
                pending.PushSimple(Part.NewLineFlag);
            }
        pending.PushDetached(statements?.Pos ?? block.Pos);
        pending.PushIndent(1);
        pending.PushText(Utf8Literals.OpenBrace);
        pending.PushGenerateNode(block);
    }

    private Part BlockMembers(NodeList? nodes, bool comma = false, bool endComments = false,
        Utf8String open = default, Utf8String close = default, bool trailingComma = true)
    {
        var parts = new List<Part>(4 * (nodes?.Count ?? 0) + 7) { T(open.Length == 0 ? Utf8Literals.OpenBrace : open), ListPosition(nodes), new(IndentationChange: 1) };
        if (nodes is not null)
            for (int i = 0; i < nodes.Count; i++)
            {
                parts.Add(options.PreserveSourceNewlines ? ListBoundary(states.Peek().Node, i == 0 ? null : nodes[i - 1], nodes[i], true,
                    comma && i != 0 && states.Peek().Node is TupleTypeNode) : new(NewLine: true));
                if (!fastCode && options.PreserveSourceNewlines) parts.Add(new(CommentPosition: nodes[i].Pos, ListComment: true));
                parts.Add(N(nodes[i]));
                if (comma && (i + 1 < nodes.Count || trailingComma && nodes.HasTrailingComma))
                    parts.Add(T(Utf8Literals.Comma));
            }
        parts.Add(ListPosition(nodes, true));
        if (!fastCode && nodes is not null && endComments)
            parts.Add(new(CommentPosition: nodes.End));
        parts.Add(new(IndentationChange: -1, NewLine: !options.PreserveSourceNewlines
            || ClosingLines(states.Peek().Node, nodes?.LastOrDefault(), nodes?.End ?? -1, true) > 0));
        parts.Add(T(close.Length == 0 ? Utf8Literals.CloseBrace : close));
        return new(Parts: parts);
    }

    private Part Embedded(SyntaxNode? node) => node is BlockNode || (context.GetFlags(states.Peek().Node) & EmitFlags.SingleLine) != 0
        || options.PreserveSourceNewlines && LeadingLines(states.Peek().Node, node) == 0 ? S(T(Utf8Literals.Space), N(node))
        : S(new(IndentationChange: 1, NewLine: true), N(node), new(IndentationChange: -1));

    private bool NewLineBetween(SyntaxNode? left, SyntaxNode? right) => right is not null && (context.GetFlags(right) & EmitFlags.StartOnNewLine) != 0
        || left is not null && right is not null && left.End >= 0 && right.Pos >= 0
        && LineOf(left.End) != LineOf(SkipTrivia(right.Pos));
    private static Part Separator(bool newLine, bool space = true) => newLine ? new(IndentationChange: 1, NewLine: true)
        : space ? T(Utf8Literals.Space) : default;
    private static Part EndSeparator(bool newLine) => newLine ? new(IndentationChange: -1) : default;

    private Utf8String? OriginalText(SyntaxNode node)
    {
        if (sourceFile is null || node.Parent is null || (node.Flags & (NodeFlags.Synthesized | NodeFlags.Reparsed | NodeFlags.JSDoc)) != 0 || node.Pos < 0 || node.End < node.Pos)
            return null;
        var original = sourceFile.Source.Text.Span;
        if (node is IdentifierNode or PrivateIdentifierNode)
        {
            if (SemanticSyntax.Source(node) != mostOriginalSource)
                return null;
        }
        else if (options.TerminateUnterminatedLiterals && IsUnterminated(node))
            return null;
        if (node.Pos == node.End)
            return Utf8String.Empty;
        int start = node.Pos;
        if ((uint)start < (uint)original.Length)
        {
            // ASCII non-trivia starts cannot be preceded by trivia at this position. Plain ASCII
            // whitespace (the overwhelmingly common leading trivia) is skipped in place; only
            // comments and non-ASCII trivia need the scanner.
            byte first = original[start];
            if (first is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\v' or (byte)'\f')
            {
                int position = start + 1;
                while (position < original.Length && original[position] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\v' or (byte)'\f')
                    position++;
                byte next = position < original.Length ? original[position] : (byte)0;
                start = next is (byte)'/' or >= 0x80 ? SkipTrivia(position) : position;
            }
            else if (first is (byte)'/' or >= 0x80)
                start = SkipTrivia(start);
        }
        return start <= node.End && node.End <= original.Length ? sourceFile!.Source.Text[start..node.End] : null;
    }

    private Utf8String NumberText(NumericLiteralNode literal) => (literal.TokenFlags & TokenFlags.IsInvalid) == 0
        && ((literal.TokenFlags & TokenFlags.ContainsSeparator) == 0 || options.TargetYear >= 2021)
        ? OriginalText(literal) ?? literal.Text : literal.Text;
    private static bool IsUnterminated(SyntaxNode node) => ((node switch
    {
        StringLiteralNode literal => literal.TokenFlags, NumericLiteralNode literal => literal.TokenFlags,
        BigIntLiteralNode literal => literal.TokenFlags, RegularExpressionLiteralNode literal => literal.TokenFlags,
        NoSubstitutionTemplateLiteralNode literal => literal.TemplateFlags, TemplateHeadNode literal => literal.TemplateFlags,
        TemplateMiddleNode literal => literal.TemplateFlags, TemplateTailNode literal => literal.TemplateFlags, _ => TokenFlags.None,
    }) & TokenFlags.Unterminated) != 0;
    private static bool HasTrailingComma(NodeList? nodes) => nodes?.HasTrailingComma == true;

    private void EmitSourceFile(SourceFileNode file)
    {
        writer.WriteLine();
        if (file.Pos >= 0 && file.End >= 0 && file.ScriptKind != ScriptKind.JSON && file.Source.Text.Span.StartsWith("#!"u8))
        {
            int end = file.Source.Text.Span.IndexOfAny((byte)'\r', (byte)'\n');
            writer.Write(file.Source.Text.Span[..(end < 0 ? file.Source.Length : end)]);
            writer.WriteLine();
        }
        var statements = file.Statements;
        int offset = 0;
        if (file.ScriptKind != ScriptKind.JSON && statements is not null)
            while (offset < statements.Count && statements[offset] is ExpressionStatementNode { Expression: StringLiteralNode })
                offset++;
        bool detached = statements is not { Count: > 0 } || statements[0] is not ExpressionStatementNode { Expression: StringLiteralNode }
            || (statements[0].Flags & NodeFlags.Synthesized) != 0;
        bool preserve = options.PreserveSourceNewlines;
        pending.PushNameScope(-1);
        if (!preserve || ClosingLines(file, statements?.LastOrDefault(), statements?.End ?? -1, true) > 0)
            pending.PushSimple(Part.NewLineFlag);
        if (!fastCode && detached)
            pending.PushComment(statements?.End ?? file.End);
        pending.Push(ListPosition(statements, true));
        if (statements is not null)
            for (int i = statements.Count - 1; i >= offset; i--)
            {
                if (!preserve)
                    pending.PushSimple(Part.NewLineFlag);
                pending.PushNode(statements[i]);
                if (!fastCode && preserve)
                    pending.PushComment(statements[i].Pos, list: true);
                pending.Push(preserve
                    ? ListBoundary(file, i == offset ? null : statements[i - 1], statements[i], true)
                    : new(NewLine: true));
            }
        pending.Push(ListPosition(statements));
        if (file.ScriptKind != ScriptKind.JSON)
        {
            if (file.IsDeclarationFile)
                pending.PushDirectives(file);
            pending.PushHelpers(file);
        }
        if (detached)
            pending.PushDetached(statements?.Pos ?? 0);
        pending.PushSimple(Part.NewLineFlag);
        if (statements is not null)
            for (int j = offset - 1; j >= 0; j--)
            {
                pending.PushNode(statements[j]);
                pending.PushSimple(Part.NewLineFlag);
            }
        pending.PushGenerateList(statements);
        pending.PushNameScope(1);
    }
}
