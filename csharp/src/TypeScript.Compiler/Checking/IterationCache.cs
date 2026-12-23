namespace TypeScript.Compiler.Checking;

/// <summary>Identity-keyed iteration protocol cache with an inline first entry.</summary>
internal sealed class IterationCache
{
    private struct Entry
    {
        internal Type? Type;
        internal IterationUse Use;
        internal IterationTypes Value;
        internal uint Hash;
        internal byte State;
    }

    private Type? singleType;
    private IterationUse singleUse;
    private IterationTypes singleValue;
    private Entry[]? entries;
    private int count;

    internal int Count => count;

    private static uint Hash(Type type, IterationUse use) =>
        unchecked(type.Id * 16777619u + (uint)use) ^ 0x9E3779B9u;

    internal bool TryGetValue(Type type, IterationUse use, out IterationTypes value)
    {
        if (entries is null)
        {
            if (count != 0 && ReferenceEquals(singleType, type) && singleUse == use)
            {
                value = singleValue;
                return true;
            }
            value = default;
            return false;
        }
        uint hash = Hash(type, use);
        int mask = entries.Length - 1;
        int index = (int)hash & mask;
        while (true)
        {
            ref var entry = ref entries[index];
            if (entry.State == 0)
            {
                value = default;
                return false;
            }
            if (entry.State == 1 && entry.Hash == hash && ReferenceEquals(entry.Type, type) && entry.Use == use)
            {
                value = entry.Value;
                return true;
            }
            index = (index + 1) & mask;
        }
    }

    internal void Set(Type type, IterationUse use, IterationTypes value)
    {
        if (entries is null)
        {
            if (count == 0)
            {
                singleType = type;
                singleUse = use;
                singleValue = value;
                count = 1;
                return;
            }
            if (ReferenceEquals(singleType, type) && singleUse == use)
            {
                singleValue = value;
                return;
            }
            var previousType = singleType!;
            var previousUse = singleUse;
            var previousValue = singleValue;
            singleType = null;
            singleValue = default;
            count = 0;
            entries = new Entry[4];
            Insert(previousType, previousUse, previousValue);
        }
        Insert(type, use, value);
    }

    private void Insert(Type type, IterationUse use, IterationTypes value)
    {
        var table = entries!;
        if ((count + 1) * 10 >= table.Length * 8)
        {
            Grow();
            table = entries!;
        }
        uint hash = Hash(type, use);
        int mask = table.Length - 1;
        int index = (int)hash & mask;
        while (true)
        {
            ref var entry = ref table[index];
            if (entry.State == 0)
            {
                entry.Type = type;
                entry.Use = use;
                entry.Value = value;
                entry.Hash = hash;
                entry.State = 1;
                count++;
                return;
            }
            if (entry.State == 1 && entry.Hash == hash && ReferenceEquals(entry.Type, type) && entry.Use == use)
            {
                entry.Value = value;
                return;
            }
            index = (index + 1) & mask;
        }
    }

    private void Grow()
    {
        var previous = entries!;
        var next = new Entry[previous.Length * 2];
        int live = 0;
        for (int i = 0; i < previous.Length; i++)
        {
            ref var entry = ref previous[i];
            if (entry.State != 1)
                continue;
            int mask = next.Length - 1;
            int index = (int)entry.Hash & mask;
            while (next[index].State != 0)
                index = (index + 1) & mask;
            next[index] = entry;
            live++;
        }
        entries = next;
        count = live;
    }
}
