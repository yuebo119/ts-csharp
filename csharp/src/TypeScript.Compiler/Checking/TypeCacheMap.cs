namespace TypeScript.Compiler.Checking;

/// <summary>
/// Compact cache keyed by <see cref="TypeCacheKey"/>. Most instantiation and union caches hold
/// one or two entries, which stay inline without allocating a table; larger caches use an
/// open-addressed table and pass the 64-byte key by readonly reference on every probe.
/// </summary>
internal sealed class TypeCacheMap<TValue> where TValue : class
{
    private struct Entry
    {
        internal TypeCacheKey Key;
        internal TValue? Value;
        internal int Hash;
        internal byte State;
    }

    private TypeCacheKey key0, key1;
    private TValue? value0, value1;
    private Entry[]? entries;
    private int count;

    internal TypeCacheMap() { }

    internal int Count => count;

    internal bool TryGetValue(in TypeCacheKey key, out TValue value)
    {
        if (entries is null)
        {
            if (count != 0 && key0.EqualsRef(in key))
            {
                value = value0!;
                return true;
            }
            if (count > 1 && key1.EqualsRef(in key))
            {
                value = value1!;
                return true;
            }
            value = null!;
            return false;
        }
        int hash = key.GetHashCode();
        int mask = entries.Length - 1;
        int index = hash & mask;
        while (true)
        {
            ref var entry = ref entries[index];
            if (entry.State == 0)
            {
                value = null!;
                return false;
            }
            if (entry.State == 1 && entry.Hash == hash && entry.Key.EqualsRef(in key))
            {
                value = entry.Value!;
                return true;
            }
            index = (index + 1) & mask;
        }
    }

    internal bool ContainsKey(in TypeCacheKey key) => TryGetValue(in key, out _);

    internal TValue? GetValueOrDefault(in TypeCacheKey key) =>
        TryGetValue(in key, out var value) ? value : null;

    internal void Add(in TypeCacheKey key, TValue value) => Set(in key, value);

    internal void Set(in TypeCacheKey key, TValue value)
    {
        if (entries is null)
        {
            if (count != 0 && key0.EqualsRef(in key))
            {
                value0 = value;
                return;
            }
            if (count > 1 && key1.EqualsRef(in key))
            {
                value1 = value;
                return;
            }
            if (count == 0)
            {
                key0 = key;
                value0 = value;
                count = 1;
                return;
            }
            if (count == 1)
            {
                key1 = key;
                value1 = value;
                count = 2;
                return;
            }
            var firstKey = key0;
            var firstValue = value0!;
            var secondKey = key1;
            var secondValue = value1!;
            key0 = default;
            key1 = default;
            value0 = value1 = null;
            count = 0;
            entries = new Entry[4];
            Insert(firstKey, firstValue);
            Insert(secondKey, secondValue);
        }
        Insert(key, value);
    }

    internal TValue? this[TypeCacheKey key]
    {
        get => TryGetValue(in key, out var value) ? value : null;
        set
        {
            if (value is not null)
                Set(in key, value);
            else
                Remove(in key);
        }
    }

    internal bool Remove(in TypeCacheKey key)
    {
        if (entries is null)
        {
            if (count != 0 && key0.EqualsRef(in key))
            {
                if (count > 1)
                {
                    key0 = key1;
                    value0 = value1;
                    key1 = default;
                    value1 = null;
                    count = 1;
                }
                else
                {
                    key0 = default;
                    value0 = null;
                    count = 0;
                }
                return true;
            }
            if (count > 1 && key1.EqualsRef(in key))
            {
                key1 = default;
                value1 = null;
                count = 1;
                return true;
            }
            return false;
        }
        int hash = key.GetHashCode();
        int mask = entries.Length - 1;
        int index = hash & mask;
        while (true)
        {
            ref var entry = ref entries[index];
            if (entry.State == 0)
                return false;
            if (entry.State == 1 && entry.Hash == hash && entry.Key.EqualsRef(in key))
            {
                entry.State = 2;
                entry.Value = null;
                entry.Key = default;
                count--;
                if (count == 0)
                    entries = null;
                return true;
            }
            index = (index + 1) & mask;
        }
    }

    internal void Clear()
    {
        entries = null;
        key0 = key1 = default;
        value0 = value1 = null;
        count = 0;
    }

    private void Insert(in TypeCacheKey key, TValue value)
    {
        var table = entries;
        if (table is null)
        {
            Set(in key, value);
            return;
        }
        if ((count + 1) * 10 >= table.Length * 8)
        {
            Grow();
            table = entries!;
        }
        int hash = key.GetHashCode();
        int mask = table.Length - 1;
        int index = hash & mask;
        int insertIndex = -1;
        while (true)
        {
            ref var entry = ref table[index];
            if (entry.State == 0)
            {
                int target = insertIndex >= 0 ? insertIndex : index;
                ref var slot = ref table[target];
                slot.Key = key;
                slot.Value = value;
                slot.Hash = hash;
                slot.State = 1;
                count++;
                return;
            }
            if (entry.State == 1 && entry.Hash == hash && entry.Key.EqualsRef(in key))
            {
                entry.Value = value;
                return;
            }
            if (entry.State == 2 && insertIndex < 0)
                insertIndex = index;
            index = (index + 1) & mask;
        }
    }

    private void Grow()
    {
        var previous = entries!;
        var next = new Entry[previous.Length * 2];
        int live = 0;
        foreach (ref var entry in previous.AsSpan())
        {
            if (entry.State != 1)
                continue;
            int mask = next.Length - 1;
            int index = entry.Hash & mask;
            while (next[index].State != 0)
                index = (index + 1) & mask;
            next[index] = entry;
            live++;
        }
        entries = next;
        count = live;
    }
}
