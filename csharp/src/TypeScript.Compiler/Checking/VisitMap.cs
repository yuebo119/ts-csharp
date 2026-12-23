namespace TypeScript.Compiler.Checking;

/// <summary>
/// Open-addressed visit map for one inference walk. Clearing bumps an epoch instead of
/// zeroing the backing arrays, which dominated inference time on large union targets.
/// </summary>
internal sealed class VisitMap
{
    private struct Entry
    {
        internal TypeInference.VisitKey Key;
        internal InferencePriority Priority;
    }

    private Entry[] entries = new Entry[32];
    private int[] stamps = new int[32];
    private int generation = 1;
    private int count;

    internal int Count => count;

    internal void Clear()
    {
        count = 0;
        if (++generation == int.MaxValue)
        {
            Array.Clear(stamps);
            generation = 1;
        }
    }

    internal bool TryGetValue(TypeInference.VisitKey key, out InferencePriority value)
    {
        int mask = entries.Length - 1;
        int index = key.GetHashCode() & mask;
        while (true)
        {
            if (stamps[index] != generation)
            {
                value = default;
                return false;
            }
            if (entries[index].Key.Equals(key))
            {
                value = entries[index].Priority;
                return true;
            }
            index = (index + 1) & mask;
        }
    }

    internal void Set(TypeInference.VisitKey key, InferencePriority value)
    {
        if ((count + 1) * 10 >= entries.Length * 7)
            Grow();
        int mask = entries.Length - 1;
        int index = key.GetHashCode() & mask;
        while (stamps[index] == generation)
        {
            if (entries[index].Key.Equals(key))
            {
                entries[index].Priority = value;
                return;
            }
            index = (index + 1) & mask;
        }
        stamps[index] = generation;
        entries[index] = new Entry { Key = key, Priority = value };
        count++;
    }

    private void Grow()
    {
        var oldEntries = entries;
        var oldStamps = stamps;
        int oldGeneration = generation;
        entries = new Entry[oldEntries.Length * 2];
        stamps = new int[oldEntries.Length * 2];
        generation = 1;
        count = 0;
        for (int i = 0; i < oldEntries.Length; i++)
            if (oldStamps[i] == oldGeneration)
                Set(oldEntries[i].Key, oldEntries[i].Priority);
    }
}
