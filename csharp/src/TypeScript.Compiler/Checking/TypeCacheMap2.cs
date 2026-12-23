namespace TypeScript.Compiler.Checking;

/// <summary>
/// Same layout as <see cref="TypeCacheMap{TValue}"/> with one extra key component.
/// The extra component is usually a small flag value or an object reference.
/// </summary>
internal sealed class TypeCacheMap2<TExtra, TValue> where TValue : class
{
    private struct Entry
    {
        internal TypeCacheKey Key;
        internal TExtra Extra;
        internal TValue? Value;
        internal int Hash;
        internal byte State;
    }

    private static readonly EqualityComparer<TExtra> extraComparer = EqualityComparer<TExtra>.Default;

    private TypeCacheKey singleKey;
    private TExtra singleExtra = default!;
    private TValue? singleValue;
    private Entry[]? entries;
    private int count;

    internal TypeCacheMap2() { }

    internal int Count => count;

    internal bool TryGetValue(in TypeCacheKey key, in TExtra extra, out TValue value)
    {
        if (entries is null)
        {
            if (count != 0 && singleKey.EqualsRef(in key) && extraComparer.Equals(singleExtra, extra))
            {
                value = singleValue!;
                return true;
            }
            value = null!;
            return false;
        }
        int hash = ComputeHash(in key, in extra);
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
            if (entry.State == 1 && entry.Hash == hash && entry.Key.EqualsRef(in key)
                && extraComparer.Equals(entry.Extra, extra))
            {
                value = entry.Value!;
                return true;
            }
            index = (index + 1) & mask;
        }
    }

    internal bool ContainsKey(in TypeCacheKey key, in TExtra extra) => TryGetValue(in key, in extra, out _);

    internal TValue? GetValueOrDefault(in TypeCacheKey key, in TExtra extra) =>
        TryGetValue(in key, in extra, out var value) ? value : null;

    internal void Add(in TypeCacheKey key, in TExtra extra, TValue value) => Set(in key, in extra, value);

    internal void Set(in TypeCacheKey key, in TExtra extra, TValue value)
    {
        if (entries is null)
        {
            if (count == 0)
            {
                singleKey = key;
                singleExtra = extra;
                singleValue = value;
                count = 1;
                return;
            }
            if (singleKey.EqualsRef(in key) && extraComparer.Equals(singleExtra, extra))
            {
                singleValue = value;
                return;
            }
            var previousKey = singleKey;
            var previousExtra = singleExtra;
            var previousValue = singleValue!;
            singleKey = default;
            singleExtra = default!;
            singleValue = null;
            count = 0;
            entries = new Entry[4];
            Insert(previousKey, previousExtra, previousValue);
        }
        Insert(key, extra, value);
    }

    internal bool Remove(in TypeCacheKey key, in TExtra extra)
    {
        if (entries is null)
        {
            if (count != 0 && singleKey.EqualsRef(in key) && extraComparer.Equals(singleExtra, extra))
            {
                singleKey = default;
                singleExtra = default!;
                singleValue = null;
                count = 0;
                return true;
            }
            return false;
        }
        int hash = ComputeHash(in key, in extra);
        int mask = entries.Length - 1;
        int index = hash & mask;
        while (true)
        {
            ref var entry = ref entries[index];
            if (entry.State == 0)
                return false;
            if (entry.State == 1 && entry.Hash == hash && entry.Key.EqualsRef(in key)
                && extraComparer.Equals(entry.Extra, extra))
            {
                entry.State = 2;
                entry.Extra = default!;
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
        singleKey = default;
        singleExtra = default!;
        singleValue = null;
        count = 0;
    }

    private static int ComputeHash(in TypeCacheKey key, in TExtra extra)
    {
        uint hash = (uint)key.GetHashCode();
        int extraHash = extra is null ? 0 : extraComparer.GetHashCode(extra);
        hash = (hash ^ (uint)extraHash) * 16777619u;
        return (int)(hash ^ (hash >> 16));
    }

    private void Insert(in TypeCacheKey key, in TExtra extra, TValue value)
    {
        var table = entries;
        if (table is null)
        {
            Set(in key, in extra, value);
            return;
        }
        if ((count + 1) * 10 >= table.Length * 7)
        {
            Grow();
            table = entries!;
        }
        int hash = ComputeHash(in key, in extra);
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
                slot.Extra = extra;
                slot.Value = value;
                slot.Hash = hash;
                slot.State = 1;
                count++;
                return;
            }
            if (entry.State == 1 && entry.Hash == hash && entry.Key.EqualsRef(in key)
                && extraComparer.Equals(entry.Extra, extra))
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
