using System.Collections;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Text;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Ast;

public interface ITypedNode { SyntaxNode? Type { get; set; } }
public interface IInitializedNode { SyntaxNode? Initializer { get; set; } }
public interface IFullSignatureNode { SyntaxNode? FullSignature { get; set; } }
public interface ITypeExpressionNode { SyntaxNode? TypeExpression { get; set; } }
public interface IFunctionSignature : ITypedNode
{
    NodeList? TypeParameters { get; set; }
    NodeList? Parameters { get; set; }
}
public interface IModifiedNode { NodeList? Modifiers { get; set; } }
public interface INamedNode { SyntaxNode? Name { get; } }
internal readonly record struct SyntaxChild(SyntaxNode? Node, NodeList? List);

public abstract class SyntaxNode
{
    // Kind (9 bits), the owning BoundSourceFile id (22 bits) and a BindingFlags-override bit
    // share one word. Binding flag overrides are rare (mutations of the parser flags), so the
    // top bit avoids the weak-table probe on the common read; the reserved all-ones id falls
    // back to a weak side table for the practically unreachable overflow.
    private const int KindBits = 9;
    private const uint KindMask = (1u << KindBits) - 1;
    private const int BindingIdBits = 22;
    private const uint BindingIdMask = (1u << BindingIdBits) - 1;
    private const int BindingIdOverflow = (int)BindingIdMask;
    private const uint BindingFlagsOverrideBit = 1u << 31;
    private uint kindAndBinding;
    private NodeFlags bindingFlags;

    public SyntaxKind Kind => (SyntaxKind)(kindAndBinding & KindMask);
    public NodeFlags Flags { get; set; }
    public int Pos { get; set; } = -1;
    public int End { get; set; } = -1;
    public SyntaxNode? Parent { get; internal set; }
    public override bool Equals(object? obj) => ReferenceEquals(this, obj);

    // Stable per-node identity hash for reference-keyed tables. Position, extent, kind and owning
    // bound file avoid a runtime GetHashCode call on the checker's hottest map probes; reference
    // equality still decides collisions.
    public override int GetHashCode() => CachedIdentityHash();

    internal int CachedIdentityHash()
    {
        unchecked
        {
            uint hash = (uint)Pos;
            hash = hash * 0x9E3779B1u + (uint)End;
            hash = hash * 0x85EBCA6Bu + (uint)Kind;
            hash = hash * 0xC2B2AE35u + (uint)BindingId;
            hash ^= hash >> 16;
            return (int)hash;
        }
    }

    private sealed class OverflowBindingId(int value)
    {
        internal int Value = value;
    }

    private static readonly ConditionalWeakTable<SyntaxNode, OverflowBindingId> OverflowBindingIds = new();

    protected SyntaxNode(SyntaxKind kind)
    {
        if ((uint)kind > KindMask)
            throw new ArgumentOutOfRangeException(nameof(kind));
        kindAndBinding = (uint)kind;
    }

    internal int BindingId
    {
        get
        {
            uint encoded = (kindAndBinding >> KindBits) & BindingIdMask;
            if (encoded != (uint)BindingIdOverflow)
                return (int)encoded;
            return OverflowBindingIds.TryGetValue(this, out var box) ? box.Value : 0;
        }
        set
        {
            uint encoded = (kindAndBinding >> KindBits) & BindingIdMask;
            if (encoded == (uint)BindingIdOverflow)
                OverflowBindingIds.Remove(this);
            uint preserved = kindAndBinding & (KindMask | BindingFlagsOverrideBit);
            if ((uint)value < (uint)BindingIdOverflow)
                kindAndBinding = preserved | ((uint)value << KindBits);
            else
            {
                kindAndBinding = preserved | ((uint)BindingIdOverflow << KindBits);
                if (OverflowBindingIds.TryGetValue(this, out var overflow))
                    overflow.Value = value;
                else
                    OverflowBindingIds.Add(this, new OverflowBindingId(value));
            }
        }
    }

    internal NodeFlags BindingFlags
    {
        get => (kindAndBinding & BindingFlagsOverrideBit) == 0 ? Flags : bindingFlags;
        set
        {
            if (value == Flags)
            {
                if ((kindAndBinding & BindingFlagsOverrideBit) != 0)
                {
                    kindAndBinding &= ~BindingFlagsOverrideBit;
                    bindingFlags = 0;
                }
                return;
            }
            bindingFlags = value;
            kindAndBinding |= BindingFlagsOverrideBit;
        }
    }

    internal virtual SyntaxNode? DeclarationName => null;
    internal virtual NodeList? ModifierList => null;
    internal virtual bool HasFunctionSignature => false;
    internal virtual bool IsDeclarationNode => false;
    internal virtual void SetChildParents() { }
    internal virtual void GetChildGroups(List<SyntaxChild> result) { }
    internal virtual NodeList? DocumentationComment => null;
    internal virtual Symbol? BindingSymbol
    {
        get => null;
        set { if (value is not null) throw new InvalidOperationException($"{Kind} has no Symbol binding slot"); }
    }
    internal virtual Symbol? BindingLocalSymbol
    {
        get => null;
        set { if (value is not null) throw new InvalidOperationException($"{Kind} has no LocalSymbol binding slot"); }
    }
    internal virtual FlowNode? BindingFlow
    {
        get => null;
        set { if (value is not null) throw new InvalidOperationException($"{Kind} has no Flow binding slot"); }
    }
    internal virtual FlowNode? BindingEndFlow
    {
        get => null;
        set { if (value is not null) throw new InvalidOperationException($"{Kind} has no EndFlow binding slot"); }
    }
    internal virtual FlowNode? BindingReturnFlow
    {
        get => null;
        set { if (value is not null) throw new InvalidOperationException($"{Kind} has no ReturnFlow binding slot"); }
    }
    internal virtual SymbolTable? BindingLocals
    {
        get => null;
        set { if (value is not null) throw new InvalidOperationException($"{Kind} has no Locals binding slot"); }
    }

    internal virtual void ClearBindingState()
    {
        BindingId = 0;
        if ((kindAndBinding & BindingFlagsOverrideBit) != 0)
        {
            kindAndBinding &= ~BindingFlagsOverrideBit;
            bindingFlags = 0;
        }
        if (this is SourceFileNode source)
        {
            source.CachedBinding = null;
            source.BindingGate = null;
        }
        patternIdentity = 0;
    }

    private static long nextPatternIdentity;
    private long patternIdentity;
    internal long EnsurePatternIdentity()
    {
        long value = patternIdentity;
        if (value != 0)
            return value;
        value = Interlocked.Increment(ref nextPatternIdentity);
        patternIdentity = value;
        return value;
    }
    public abstract int ChildCount { get; }

    public abstract SyntaxNode GetChild(int index);

    internal abstract void RewriteChildren(IReadOnlyDictionary<SyntaxNode, SyntaxNode> copies);

    internal virtual SyntaxNode ShallowClone()
    {
        var clone = (SyntaxNode)MemberwiseClone();
        clone.ClearBindingState();
        return clone;
    }

    public IEnumerable<SyntaxNode> DescendantsAndSelf()
    {
        var stack = new Stack<SyntaxNode>();
        stack.Push(this);
        while (stack.TryPop(out SyntaxNode? node))
        {
            yield return node;
            for (int i = node.ChildCount - 1; i >= 0; i--)
                stack.Push(node.GetChild(i));
        }
    }

    public void SetParents()
    {
        foreach (SyntaxNode node in DescendantsAndSelf())
            for (int i = 0; i < node.ChildCount; i++)
                node.GetChild(i).Parent = node;
    }

    public T DeepClone<T>(NodeFactory? factory = null) where T : SyntaxNode
    {
        var copies = new Dictionary<SyntaxNode, SyntaxNode>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(SyntaxNode Node, bool Visited)>();
        stack.Push((this, false));
        while (stack.TryPop(out var item))
        {
            if (!item.Visited)
            {
                stack.Push((item.Node, true));
                for (int i = item.Node.ChildCount - 1; i >= 0; i--)
                    stack.Push((item.Node.GetChild(i), false));
                continue;
            }
            var clone = item.Node.ShallowClone();
            clone.Parent = null;
            clone.RewriteChildren(copies);
            // Type serialization can share a child between separate syntax branches.
            // Each completed branch keeps its own clone when a later occurrence replaces this entry.
            copies[item.Node] = clone;
            factory?.Cloned(clone, item.Node);
        }
        var result = (T)copies[this];
        result.SetParents();
        if (this is SourceFileNode originalFile && result is SourceFileNode clonedFile)
        {
            clonedFile.ReparsedClones = originalFile.ReparsedClones.Where(copies.ContainsKey).Select(n => copies[n]).ToArray();
            clonedFile.RemapSourceMetadata(originalFile, copies);
        }
        return result;
    }
}

public sealed class NodeList : IReadOnlyList<SyntaxNode>
{
    // Either SyntaxNode[] (count >= 2), a single SyntaxNode (count == 1) or an empty array.
    // Keeping single-element lists in this reference slot avoids the wrapper's array allocation
    // without growing the NodeList object; the slot holds the node reference directly.
    private object? storage;
    private readonly int count;
    private readonly bool? trailingComma;
    public int Pos { get; private set; }
    public int End { get; private set; }
    internal void SetRange(int start, int end) { Pos = start; End = end; }
    public bool IsMissing { get; }
    public bool HasTrailingComma => trailingComma ?? (count != 0 && this[count - 1].End < End);
    public int Count => count;
    public SyntaxNode this[int index]
    {
        get
        {
            if (storage is SyntaxNode[] array)
                return array[index];
            if (index == 0 && storage is SyntaxNode single)
                return single;
            throw new ArgumentOutOfRangeException(nameof(index));
        }
    }

    public NodeList(SyntaxNode[] nodes, int pos = -1, int end = -1, bool isMissing = false, bool? trailingComma = null, int count = -1)
    {
        storage = nodes;
        this.count = count < 0 ? nodes.Length : count;
        this.trailingComma = trailingComma;
        Pos = pos;
        End = end;
        IsMissing = isMissing;
    }

    public NodeList(SyntaxNode first, int pos = -1, int end = -1, bool isMissing = false, bool? trailingComma = null)
    {
        storage = first;
        count = 1;
        this.trailingComma = trailingComma;
        Pos = pos;
        End = end;
        IsMissing = isMissing;
    }

    public int IndexOf(SyntaxNode node)
    {
        if (storage is SyntaxNode[] array)
            return Array.IndexOf(array, node, 0, count);
        return ReferenceEquals(storage, node) ? 0 : -1;
    }

    public ReadOnlySpan<SyntaxNode> AsSpan()
    {
        if (storage is SyntaxNode[] array)
            return array.AsSpan(0, count);
        if (storage is SyntaxNode)
            return MemoryMarshal.CreateReadOnlySpan(
                ref System.Runtime.CompilerServices.Unsafe.As<object?, SyntaxNode>(ref storage), 1);
        return ReadOnlySpan<SyntaxNode>.Empty;
    }

    public ReadOnlySpan<SyntaxNode>.Enumerator GetEnumerator() => AsSpan().GetEnumerator();

    IEnumerator<SyntaxNode> IEnumerable<SyntaxNode>.GetEnumerator()
    {
        if (storage is SyntaxNode[] array)
            return new ArraySegment<SyntaxNode>(array, 0, count).GetEnumerator();
        if (storage is SyntaxNode single)
            return ((IEnumerable<SyntaxNode>)new[] { single }).GetEnumerator();
        return ((IEnumerable<SyntaxNode>)Array.Empty<SyntaxNode>()).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<SyntaxNode>)this).GetEnumerator();

    internal NodeList Map(IReadOnlyDictionary<SyntaxNode, SyntaxNode> copies)
    {
        if (count == 0)
            return new(Array.Empty<SyntaxNode>(), Pos, End, IsMissing, HasTrailingComma, 0);
        if (count == 1)
            return new(copies[this[0]], Pos, End, IsMissing, HasTrailingComma);
        var mapped = new SyntaxNode[count];
        for (int i = 0; i < count; i++)
            mapped[i] = copies[this[i]];
        return new(mapped, Pos, End, IsMissing, HasTrailingComma, count);
    }
}

public sealed partial class NodeFactory
{
    public Action<SyntaxNode>? OnCreate { get; init; }
    public Action<SyntaxNode, SyntaxNode>? OnClone { get; init; }
    public Action<SyntaxNode, SyntaxNode>? OnUpdate { get; init; }
    public int NodeCount { get; private set; }

    private T Created<T>(T node) where T : SyntaxNode
    {
        NodeCount++;
        OnCreate?.Invoke(node);
        return node;
    }

    internal void Cloned(SyntaxNode clone, SyntaxNode original)
    {
        NodeCount++;
        OnClone?.Invoke(clone, original);
    }

    public T Update<T>(T original, T replacement) where T : SyntaxNode
    {
        if (ReferenceEquals(original, replacement))
            return original;
        replacement.Pos = original.Pos;
        replacement.End = original.End;
        replacement.Flags = original.Flags;
        OnUpdate?.Invoke(replacement, original);
        return replacement;
    }
}
