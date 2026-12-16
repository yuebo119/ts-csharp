namespace TypeScript.Compiler.Checking;

/// <summary>
/// Open-addressed table for <see cref="RelationKey"/> to comparison result. Relations only insert,
/// overwrite and clear wholesale, so linear probing without tombstones stays simple and the entry
/// lives next to its hash instead of in a separate bucket array. The default comparer path of
/// Dictionary costs a bucket indirection on every probe, and relation lookups happen tens of
/// millions of times on a large project (r90 T2-3). Capacity is a power of two, load factor 0.7.
/// </summary>
internal sealed class PackedMap
{
    private struct Slot
    {
        internal RelationKey Key;
        internal RelationComparisonResult Value;
        internal int Hash;
        internal bool Used;
    }

    private const int InitialCapacity = 1024;
    private Slot[] slots = new Slot[InitialCapacity];
    private int count;

    internal int Count => count;

    internal RelationComparisonResult Get(in RelationKey key)
    {
        int hash = key.GetHashCode();
        int mask = slots.Length - 1;
        int index = hash & mask;
        while (true)
        {
            ref var slot = ref slots[index];
            if (!slot.Used)
                return 0;
            if (slot.Hash == hash && slot.Key.EqualsRef(in key))
                return slot.Value;
            index = (index + 1) & mask;
        }
    }

    internal void Set(in RelationKey key, RelationComparisonResult value)
    {
        if ((count + 1) * 10 >= slots.Length * 7)
        {
            Grow();
            Insert(key, value);
            return;
        }
        int hash = key.GetHashCode();
        int mask = slots.Length - 1;
        int index = hash & mask;
        while (true)
        {
            ref var slot = ref slots[index];
            if (!slot.Used)
            {
                slot.Key = key;
                slot.Value = value;
                slot.Hash = hash;
                slot.Used = true;
                count++;
                return;
            }
            if (slot.Hash == hash && slot.Key.EqualsRef(in key))
            {
                slot.Value = value;
                return;
            }
            index = (index + 1) & mask;
        }
    }

    internal void Clear()
    {
        if (count == 0)
            return;
        Array.Clear(slots);
        count = 0;
    }

    private void Insert(in RelationKey key, RelationComparisonResult value)
    {
        int hash = key.GetHashCode();
        int mask = slots.Length - 1;
        int index = hash & mask;
        while (slots[index].Used)
        {
            if (slots[index].Hash == hash && slots[index].Key.EqualsRef(in key))
            {
                slots[index].Value = value;
                return;
            }
            index = (index + 1) & mask;
        }
        slots[index].Key = key;
        slots[index].Value = value;
        slots[index].Hash = hash;
        slots[index].Used = true;
        count++;
    }

    private void Grow()
    {
        var previous = slots;
        slots = new Slot[previous.Length * 2];
        count = 0;
        foreach (var slot in previous)
            if (slot.Used)
                Insert(slot.Key, slot.Value);
    }
}