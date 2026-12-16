using System.Globalization;
using System.Runtime.InteropServices;
using TypeScript.Compiler.Binding;

namespace TypeScript.Compiler.Checking;

/// <summary>Handle into <see cref="TypeStore"/>'s record area. Ids are per checker context.</summary>
internal readonly struct TypeId : IEquatable<TypeId>
{
    internal uint Value { get; }

    internal TypeId(uint value) => Value = value;

    internal bool IsNone => Value == 0;

    public bool Equals(TypeId other) => Value == other.Value;

    public override bool Equals(object? obj) => obj is TypeId other && Equals(other);

    public override int GetHashCode() => (int)Value;

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The 32-byte record of a <see cref="Type"/>: identity plus every field the checker reads through
/// the base class. Sixteen bytes of scalars and two references fill half a cache line, so a scanning
/// pass over records touches a quarter of the memory the object graph does.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct TypeRecord
{
    internal uint Id;
    internal TypeFlags Flags;
    internal ObjectFlags ObjectFlags;
    internal uint Reserved;
    internal Symbol? Symbol;
    internal TypeAlias? Alias;
}

/// <summary>
/// Record area for the type graph. Flags, object flags, symbol and alias live in 32-byte records
/// addressed by id; chunks are allocated on first touch (2048 records = 64 KiB), so an id range that
/// is never used costs nothing. Constituent lists are stored as TypeId sequences in a separate
/// chunked area and exposed through <see cref="ConstituentList"/>.
/// </summary>
internal sealed class TypeStore
{
    private const int RecordChunkShift = 11;                    // 2048 records per chunk
    private const int RecordsPerChunk = 1 << RecordChunkShift; // 2048 * 32 B = 64 KiB
    private const int RecordChunkMask = RecordsPerChunk - 1;

    private TypeRecord[]?[] recordChunks = new TypeRecord[]?[64];

    // id → Type 解析表：ConstituentList 按 id 取回对象，Type 构造时登记。
    private Type?[]? registry;
    private int[]?[]? idChunks;
    private int idChunksUsed;
    private int idCursor;
    private const int IdChunkShift = 14;                       // 16384 个 int 每块
    private const int IdPerChunk = 1 << IdChunkShift;          // 16384 * 4 B = 64 KiB
    private const int IdChunkMask = IdPerChunk - 1;

    /// <summary>Registers the object behind an id so handle consumers can resolve it.</summary>
    internal void Register(Type type)
    {
        uint id = type.Id;
        if (registry is null)
            registry = new Type?[Math.Max(16, (int)id + 1)];
        else if (id >= registry.Length)
        {
            int size = registry.Length;
            while (id >= size)
                size *= 2;
            Array.Resize(ref registry, size);
        }
        registry[id] = type;
    }

    internal Type TypeAt(TypeId id) => registry![id.Value]!;

    /// <summary>Copies a constituent list into the TypeId data area and returns the handle.
    /// Lists longer than one chunk get a dedicated block (negative count encodes it).</summary>
    internal (int Offset, int Count) AllocateIds(ReadOnlySpan<Type> types)
    {
        int length = types.Length;
        if (length == 0)
            return (0, 0);
        if (length > IdPerChunk)
        {
            var block = new int[length];
            for (int i = 0; i < length; i++)
                block[i] = (int)types[i].Id;
            largeIdBlocks.Add(block);
            return (largeIdBlocks.Count - 1, -length);
        }
        int index = idCursor >> IdChunkShift;
        int local = idCursor & IdChunkMask;
        if (idChunks is null || index >= idChunksUsed || local + length > IdPerChunk)
        {
            index = idChunksUsed++;
            EnsureIdChunk(index);
            idCursor = index << IdChunkShift;
            local = 0;
        }
        int slot = idCursor;
        var chunk = idChunks![slot >> IdChunkShift]!;
        for (int i = 0; i < length; i++)
            chunk[local + i] = (int)types[i].Id;
        idCursor = slot + length;
        return (slot, length);
    }

    private readonly List<int[]> largeIdBlocks = [];

    private void EnsureIdChunk(int index)
    {
        if (idChunks is null)
            idChunks = new int[8][];
        else if (index >= idChunks.Length)
            Array.Resize(ref idChunks, Math.Max(index + 1, idChunks.Length * 2));
        idChunks[index] ??= new int[IdPerChunk];
    }

    /// <summary>Handle read used by the id-backed views.</summary>
    internal Type ConstituentAt(int offset, int count, int index)
    {
        int id = count < 0 ? largeIdBlocks[offset][index]
            : idChunks![offset >> IdChunkShift]![(offset & IdChunkMask) + index];
        return TypeAt(new TypeId((uint)id));
    }

    /// <summary>Read-only view over a TypeId sequence in the data area.</summary>
    internal sealed class ConstituentList(TypeStore store, int offset, int count) : IReadOnlyList<Type>
    {
        public int Count => count < 0 ? -count : count;

        public Type this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count)
                    throw new ArgumentOutOfRangeException(nameof(index));
                return store.ConstituentAt(offset, count, index);
            }
        }

        public IEnumerator<Type> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
                yield return store.ConstituentAt(offset, count, i);
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // 记录的权威存储：每个 Type 只保留 Context 与 Id；Flags/ObjectFlags/Symbol/Alias 全部落在
    // 32 字节记录里。读路径多一次块寻址，换来对象从约 160 字节降到 32 字节与记录区的顺序布局。
    private ref TypeRecord RecordOf(TypeId id)
    {
        int chunk = (int)(id.Value >> RecordChunkShift);
        var chunkArray = chunk < recordChunks.Length ? recordChunks[chunk] : null;
        chunkArray ??= EnsureChunk(chunk);
        return ref chunkArray[id.Value & RecordChunkMask];
    }

    internal TypeFlags FlagsOf(TypeId id) => RecordOf(id).Flags;

    internal void SetFlags(TypeId id, TypeFlags value)
    {
        ref var record = ref RecordOf(id);
        record.Id = id.Value;
        record.Flags = value;
    }

    internal ObjectFlags ObjectFlagsOf(TypeId id) => RecordOf(id).ObjectFlags;

    internal void SetObjectFlags(TypeId id, ObjectFlags value)
    {
        ref var record = ref RecordOf(id);
        record.Id = id.Value;
        record.ObjectFlags = value;
    }

    internal Binding.Symbol? SymbolOf(TypeId id) => RecordOf(id).Symbol;

    internal void SetSymbol(TypeId id, Binding.Symbol? value)
    {
        ref var record = ref RecordOf(id);
        record.Id = id.Value;
        record.Symbol = value;
    }

    internal TypeAlias? AliasOf(TypeId id) => RecordOf(id).Alias;

    internal void SetAlias(TypeId id, TypeAlias? value)
    {
        ref var record = ref RecordOf(id);
        record.Id = id.Value;
        record.Alias = value;
    }

    private TypeRecord[] EnsureChunk(int chunk)
    {
        if (chunk >= recordChunks.Length)
        {
            int size = recordChunks.Length;
            while (chunk >= size)
                size *= 2;
            Array.Resize(ref recordChunks, size);
        }
        return recordChunks[chunk] ??= new TypeRecord[RecordsPerChunk];
    }
}