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

    internal int RecordCount => records;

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