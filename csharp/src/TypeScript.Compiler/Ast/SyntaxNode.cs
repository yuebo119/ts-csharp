using System.Collections;
using System.Collections.Immutable;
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

public abstract class SyntaxNode(SyntaxKind kind)
{
    public SyntaxKind Kind { get; } = kind;
    public NodeFlags Flags { get; set; }
    public int Pos { get; set; } = -1;
    public int End { get; set; } = -1;
    public SyntaxNode? Parent { get; internal set; }
    [ThreadStatic] private static int identityBlock;
    [ThreadStatic] private static int identityOffset;
    private static int nextIdentityBlock;
    private int identityHash = NextIdentity();
    internal int CachedIdentityHash() => identityHash;

    // Default-comparer dictionaries over AST nodes (checker caches, binder maps) previously
    // called RuntimeHelpers.GetHashCode per probe; the identity value is already available.
    public override int GetHashCode() => identityHash;
    private static int NextIdentity()
    {
        // Thread-local sequential blocks: one shared Interlocked per node contends across the
        // parallel parse and emit threads, while the identity hash only needs distinct values.
        int offset = identityOffset;
        if (offset == 0 || offset == 0xFFFF)
        {
            identityBlock = Interlocked.Add(ref nextIdentityBlock, 1 << 16);
            offset = 1;
        }
        else offset++;
        identityOffset = offset;
        return identityBlock + offset;
    }
    internal virtual SyntaxNode? DeclarationName => null;
    internal virtual NodeList? ModifierList => null;
    internal virtual bool HasFunctionSignature => false;
    internal virtual bool IsDeclarationNode => false;
    internal virtual void SetChildParents() { }
    internal virtual void GetChildGroups(List<SyntaxChild> result) { }
    internal virtual NodeList? DocumentationComment => null;
    internal int BindingId;
    internal NodeFlags BindingFlags;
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
        BindingFlags = 0;
    }
    public abstract int ChildCount { get; }

    public abstract SyntaxNode GetChild(int index);

    internal abstract void RewriteChildren(IReadOnlyDictionary<SyntaxNode, SyntaxNode> copies);

    internal virtual SyntaxNode ShallowClone()
    {
        var clone = (SyntaxNode)MemberwiseClone();
        clone.ClearBindingState();
        // Clones are distinct identities; keep hashes spread across clones instead of copying.
        clone.identityHash = NextIdentity();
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
