using System.Runtime.CompilerServices;

namespace TypeScript.Compiler;

/// <summary>Identity hash for hot reference-keyed objects without a runtime hash call.</summary>
internal static class IdentityKeys
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Hash<T>(T key) where T : class
    {
        uint hash = key switch
        {
            Binding.Symbol symbol => (uint)symbol.Id,
            Checking.Type type => type.Id,
            Ast.SyntaxNode node => (uint)node.CachedIdentityHash(),
            Binding.FlowNode flow => (uint)flow.IdentityHash,
            _ => (uint)RuntimeHelpers.GetHashCode(key)
        };
        // Avalanche the high bits (thread identity blocks differ above bit 16) into the low mask
        // bits the open-addressing tables index with.
        hash ^= hash >> 16;
        hash *= 0x7FEB352DU;
        hash ^= hash >> 15;
        return (int)hash;
    }
}

/// <summary>Comparer for BCL dictionaries keyed by compiler identity objects.</summary>
internal sealed class IdentityKeyComparer<T> : IEqualityComparer<T> where T : class
{
    internal static readonly IdentityKeyComparer<T> Instance = new();
    public bool Equals(T? x, T? y) => ReferenceEquals(x, y);
    public int GetHashCode(T obj) => IdentityKeys.Hash(obj);
}

/// <summary>
/// Open-addressing map keyed by object identity. Both hot consumers (the checker's per-object
/// link stores and the emitter's side tables) probe the same kind of table millions of times;
/// skipping Dictionary's comparer dispatch and entry indirection makes each probe a single masked
/// index plus a reference comparison. Values are never null while an entry exists.
/// </summary>
internal sealed class RefMap<TKey, TValue> where TKey : class where TValue : class
{
    private struct Entry
    {
        internal TKey? Key;
        internal TValue? Value;
    }

    private const int MinCapacity = 16;
    private Entry[]? entries;
    private int count;

    internal int Count => count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Hash(TKey key) => IdentityKeys.Hash(key);

    private void Initialize() => entries = new Entry[MinCapacity];

    internal TValue? TryGet(TKey key)
    {
        var table = entries;
        if (table is null) return null;
        int mask = table.Length - 1;
        int index = Hash(key) & mask;
        while (true)
        {
            var existing = table[index].Key;
            if (existing is null) return null;
            if (ReferenceEquals(existing, key)) return table[index].Value;
            index = (index + 1) & mask;
        }
    }

    internal bool ContainsKey(TKey key) => TryGet(key) is not null;

    internal void Add(TKey key, TValue value)
    {
        ref var slot = ref GetValueRefOrAddDefault(key, out bool exists);
        if (exists)
            throw new ArgumentException("An item with the same key has already been added.", nameof(key));
        slot = value;
    }

    internal void Set(TKey key, TValue value) => GetValueRefOrAddDefault(key, out _) = value;

    internal ref TValue? GetValueRefOrAddDefault(TKey key, out bool exists)
    {
        if (entries is null)
            Initialize();
        var table = entries!;
        int mask = table.Length - 1;
        int hash = Hash(key);
        int index = hash & mask;
        while (table[index].Key is { } existing)
        {
            if (ReferenceEquals(existing, key))
            {
                exists = true;
                return ref table[index].Value;
            }
            index = (index + 1) & mask;
        }
        if ((count + 1) * 5 > table.Length * 4)
        {
            Grow();
            table = entries!;
            mask = table.Length - 1;
            index = hash & mask;
            while (table[index].Key is { } existing)
            {
                if (ReferenceEquals(existing, key))
                {
                    exists = true;
                    return ref table[index].Value;
                }
                index = (index + 1) & mask;
            }
        }
        table[index].Key = key;
        table[index].Value = null;
        count++;
        exists = false;
        return ref table[index].Value;
    }

    internal bool Remove(TKey key)
    {
        var table = entries;
        if (table is null) return false;
        int mask = table.Length - 1;
        int index = Hash(key) & mask;
        while (true)
        {
            var existing = table[index].Key;
            if (existing is null) return false;
            if (ReferenceEquals(existing, key)) break;
            index = (index + 1) & mask;
        }
        // Backward-shift deletion keeps probe chains intact without tombstones.
        int hole = index;
        int next = (hole + 1) & mask;
        while (table[next].Key is { } moved)
        {
            int home = Hash(moved) & mask;
            if (((hole - home) & mask) < ((next - home) & mask))
            {
                table[hole] = table[next];
                hole = next;
            }
            next = (next + 1) & mask;
        }
        table[hole].Key = null;
        table[hole].Value = null;
        count--;
        return true;
    }

    private void Grow()
    {
        var old = entries!;
        var grown = new Entry[old.Length * 2];
        int mask = grown.Length - 1;
        for (int i = 0; i < old.Length; i++)
        {
            var entry = old[i];
            if (entry.Key is not { } key) continue;
            int index = Hash(key) & mask;
            while (grown[index].Key is not null)
                index = (index + 1) & mask;
            grown[index] = entry;
        }
        entries = grown;
    }
}
