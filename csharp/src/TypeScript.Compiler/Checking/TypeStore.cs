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
/// The 32-byte mirror of a <see cref="Type"/>: identity plus every field the checker reads through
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
/// Record area for the type graph (r90 T3-1). Every type double-writes its identity and scalar
/// fields here; the chunked layout is 64 KiB at a time (2048 records of 32 bytes), allocated on
/// first touch, so an id range that is never used costs nothing.
///
/// This stage is deliberately a mirror, not the authority. <c>TSHARP_TYPESTORE=1</c> switches it on
/// and <c>TSHARP_TYPESTORE_VERIFY=1</c> additionally compares every write against the live object,
/// which is how "double-write with zero divergence" is measured on an AOT build where Debug.Assert
/// is compiled out. Both default to off: the double-write measured +2.7% on d149 (12 pairs, 10/12
/// slower) and +177 MB, and slice 1 of T3-2 was measured at +1.5% and reverted, so the mirror is a
/// parked prototype until a consumer pays for it. Design notes: docs/csharp-perf-report-r90.md §6.
/// </summary>
internal sealed class TypeStore
{
    internal const int RecordBytes = 32;
    private const int RecordChunkShift = 11;                    // 2048 records per chunk
    internal const int RecordsPerChunk = 1 << RecordChunkShift; // 2048 * 32 B = 64 KiB
    private const int RecordChunkMask = RecordsPerChunk - 1;

    private static readonly bool verify =
        Environment.GetEnvironmentVariable("TSHARP_TYPESTORE_VERIFY") == "1";
    private static readonly bool enabled = verify
        || Environment.GetEnvironmentVariable("TSHARP_TYPESTORE") == "1";
    private static long mismatches;

    internal static bool Enabled => enabled;
    internal static bool Verifying => verify;
    internal static long Mismatches => Interlocked.Read(ref mismatches);

    private TypeRecord[]?[] recordChunks = new TypeRecord[]?[64];
    private int records;

    // r90 全量迁移的脚手架：id → Type 解析表与 TypeId 数据区。迁移完成后（记录成为权威、
    // 消费方直接按 id 读）这张表会被删掉；它是中间态必需品，因为 541 处 `.Types` 仍要拿到对象。
    private Type?[]? registry;
    private int[]?[]? idChunks;
    private int idChunksUsed;
    private int idCursor;
    private const int IdChunkShift = 14;                       // 16384 个 int 每块
    private const int IdPerChunk = 1 << IdChunkShift;          // 16384 * 4 B = 64 KiB
    private const int IdChunkMask = IdPerChunk - 1;

    internal int RecordCount => records;

    /// <summary>Registers the object behind an id so handle consumers can resolve it during migration.</summary>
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

    /// <summary>Read-only view over a TypeId sequence in the data area. During migration it resolves
    /// ids through the registry; once records become authoritative the resolver goes away and the
    /// hot consumers read ids directly.</summary>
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

    // ---- 记录即权威（r90 全量迁移切片 2）----
    // 每个 Type 只保留 Context 与 Id；Flags/ObjectFlags/Symbol/Alias 全部落在 32 字节记录里。
    // 读路径多一次块寻址，换来对象从约 160 字节降到 32 字节与记录区的顺序布局。
    private ref TypeRecord RecordOf(TypeId id)
    {
        int chunk = (int)(id.Value >> RecordChunkShift);
        var chunkArray = chunk < recordChunks.Length ? recordChunks[chunk] : null;
        chunkArray ??= EnsureChunk(chunk);
        if ((int)id.Value >= records)
            records = (int)id.Value + 1;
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

    /// <summary>Mirrors one type into its record. Called from the <see cref="Type"/> constructor and
    /// again whenever Symbol, Alias or (while verifying) Flags/ObjectFlags change.</summary>
    internal void Write(Type type)
    {
        if (!enabled)
            return;
        uint id = type.Id;
        int chunk = (int)(id >> RecordChunkShift);
        var recordsInChunk = EnsureChunk(chunk);
        ref var record = ref recordsInChunk[id & RecordChunkMask];
        record.Id = id;
        record.Flags = type.Flags;
        record.ObjectFlags = type.ObjectFlags;
        record.Symbol = type.Symbol;
        record.Alias = type.Alias;
        if ((int)id >= records)
            records = (int)id + 1;
        if (verify)
            VerifyWrite(type, recordsInChunk, (int)(id & RecordChunkMask));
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

    private static void VerifyWrite(Type type, TypeRecord[] recordsInChunk, int slot)
    {
        var record = recordsInChunk[slot];
        if (record.Id == type.Id && record.Flags == type.Flags
            && record.ObjectFlags == type.ObjectFlags
            && ReferenceEquals(record.Symbol, type.Symbol)
            && ReferenceEquals(record.Alias, type.Alias))
            return;
        Interlocked.Increment(ref mismatches);
        Console.Error.WriteLine(
            $"typestore-mismatch: id={type.Id} record=({record.Id},{record.Flags},{record.ObjectFlags}) "
            + $"live=({type.Id},{type.Flags},{type.ObjectFlags}) symbol={ReferenceEquals(record.Symbol, type.Symbol)} "
            + $"alias={ReferenceEquals(record.Alias, type.Alias)}");
    }

    internal static void Report(TextWriter output)
        => output.WriteLine(verify
            ? $"TypeStore: verify=on mismatches={Mismatches}"
            : "TypeStore: verify=off");
}