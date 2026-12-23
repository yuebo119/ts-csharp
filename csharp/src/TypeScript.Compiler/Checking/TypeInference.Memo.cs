using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TypeScript.Compiler.Checking;

// Port of tsrs's inference walk memo (infermemo.rs): a top-level inferFromTypes walk
// with the same inputs writes the same inference info outcomes. Only walks that are
// read-only with respect to types, signatures, instantiations and diagnostics are stored.
internal sealed partial class TypeInference
{
    private const int MemoMaxInfos = 8;
    private static readonly int MemoMinSteps = ReadMemoMinSteps();
    private static readonly InferMemoMode MemoMode = ReadMemoMode();
    private readonly InferenceMemo inferMemo = new(MemoMode, MemoMinSteps);

    private enum InferMemoMode : byte
    {
        Off,
        On,
        Shadow,
    }

    private static InferMemoMode ReadMemoMode() => Environment.GetEnvironmentVariable("TSHARP_INFER_MEMO") switch
    {
        "0" or "off" => InferMemoMode.Off,
        "shadow" => InferMemoMode.Shadow,
        _ => InferMemoMode.On,
    };

    private static int ReadMemoMinSteps()
        => int.TryParse(Environment.GetEnvironmentVariable("TSHARP_INFER_MEMO_MIN_STEPS"), out var value) && value > 0
            ? value : 16;

    private readonly struct MemoInfoOutcome
    {
        internal readonly Type[] Candidates;
        internal readonly Type[] ContraCandidates;
        internal readonly InferencePriority Priority;
        internal readonly bool TopLevel;

        internal MemoInfoOutcome(Type[] candidates, Type[] contraCandidates, InferencePriority priority, bool topLevel)
        {
            Candidates = candidates;
            ContraCandidates = contraCandidates;
            Priority = priority;
            TopLevel = topLevel;
        }
    }

    private sealed class MemoEntry
    {
        internal readonly MemoInfoOutcome[] Infos;
        internal readonly bool Cleared;
        internal readonly int Steps;

        internal MemoEntry(MemoInfoOutcome[] infos, bool cleared, int steps)
        {
            Infos = infos;
            Cleared = cleared;
            Steps = steps;
        }
    }

    private sealed class InferenceMemo
    {
        internal static long Lookups;
        internal static long Hits;
        internal static long Stores;
        internal static long SkippedSteps;
        internal static long ShortMisses;
        internal static long EffectMisses;

        internal readonly InferMemoMode Mode;
        internal readonly int MinSteps;
        internal int Steps;
        internal readonly HashSet<Type> LongTargets = new(IdentityKeyComparer<Type>.Instance);
        private int[][] keys = new int[64][];
        private MemoEntry?[] values = new MemoEntry?[64];
        private uint[] hashes = new uint[64];
        private int count;
        private readonly Stack<List<int>> keyPool = new();

        internal InferenceMemo(InferMemoMode mode, int minSteps)
        {
            Mode = mode;
            MinSteps = minSteps;
        }

        internal List<int> RentKey() => keyPool.Count != 0 ? keyPool.Pop() : new List<int>(64);

        internal void ReturnKey(List<int> key)
        {
            key.Clear();
            if (keyPool.Count < 16)
                keyPool.Push(key);
        }

        private static uint HashKey(ReadOnlySpan<int> key)
        {
            uint hash = 2166136261u;
            for (int i = 0; i < key.Length; i++)
            {
                hash ^= (uint)key[i];
                hash *= 16777619u;
            }
            hash ^= hash >> 16;
            return hash;
        }

        private static bool KeyEquals(int[] stored, List<int> key)
        {
            if (stored.Length != key.Count)
                return false;
            for (int i = 0; i < stored.Length; i++)
                if (stored[i] != key[i])
                    return false;
            return true;
        }

        private static bool KeyEquals(int[] left, int[] right) => left.AsSpan().SequenceEqual(right);

        internal bool TryGet(List<int> key, out MemoEntry entry)
        {
            uint hash = HashKey(CollectionsMarshal.AsSpan(key));
            int mask = keys.Length - 1;
            int index = (int)hash & mask;
            while (true)
            {
                var stored = keys[index];
                if (stored is null)
                {
                    entry = null!;
                    return false;
                }
                if (hashes[index] == hash && KeyEquals(stored, key))
                {
                    entry = values[index]!;
                    return true;
                }
                index = (index + 1) & mask;
            }
        }

        internal void Set(List<int> key, MemoEntry entry)
        {
            if ((count + 1) * 10 > keys.Length * 7)
                Grow();
            uint hash = HashKey(CollectionsMarshal.AsSpan(key));
            int mask = keys.Length - 1;
            int index = (int)hash & mask;
            while (keys[index] is not null)
            {
                if (hashes[index] == hash && KeyEquals(keys[index], key))
                {
                    values[index] = entry;
                    return;
                }
                index = (index + 1) & mask;
            }
            var owned = new int[key.Count];
            for (int i = 0; i < owned.Length; i++)
                owned[i] = key[i];
            keys[index] = owned;
            values[index] = entry;
            hashes[index] = hash;
            count++;
        }

        private void Grow()
        {
            int capacity = keys.Length * 2;
            var grownKeys = new int[capacity][];
            var grownValues = new MemoEntry?[capacity];
            var grownHashes = new uint[capacity];
            int mask = capacity - 1;
            for (int i = 0; i < keys.Length; i++)
            {
                var key = keys[i];
                if (key is null)
                    continue;
                uint hash = hashes[i];
                int index = (int)hash & mask;
                while (grownKeys[index] is not null)
                    index = (index + 1) & mask;
                grownKeys[index] = key;
                grownValues[index] = values[i];
                grownHashes[index] = hash;
            }
            keys = grownKeys;
            values = grownValues;
            hashes = grownHashes;
        }
    }

    private async ValueTask FromRootAsync(State state, Type source, Type target, CancellationToken cancellation)
    {
        var memo = inferMemo;
        if (memo.Mode == InferMemoMode.Off)
        {
            await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
            return;
        }
        if (!memo.LongTargets.Contains(target))
        {
            // The first long walk to a target only marks it; short walks stay unmemoized.
            int stepsBefore = memo.Steps;
            await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
            if (unchecked(memo.Steps - stepsBefore) >= memo.MinSteps)
                memo.LongTargets.Add(target);
            return;
        }
        if (host.HasSkippedInferenceNodes)
        {
            await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
            return;
        }
        var inference = state.Context;
        var infos = inference.Inferences;
        var key = memo.RentKey();
        if (!TryBuildMemoKey(key, infos, source, target, state.Priority, state.Contravariant))
        {
            memo.ReturnKey(key);
            await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
            return;
        }
        System.Threading.Interlocked.Increment(ref InferenceMemo.Lookups);
        if (memo.TryGet(key, out var entry))
        {
            System.Threading.Interlocked.Increment(ref InferenceMemo.Hits);
            System.Threading.Interlocked.Add(ref InferenceMemo.SkippedSteps, entry.Steps);
            if (memo.Mode == InferMemoMode.Shadow)
            {
                await VerifyMemoEntryAsync(state, infos, source, target, key, entry, cancellation).ConfigureAwait(false);
                memo.ReturnKey(key);
                return;
            }
            ApplyMemoEntry(inference, infos, entry);
            memo.ReturnKey(key);
            return;
        }
        var metaBefore = new int[infos.Length * 2];
        for (int i = 0; i < infos.Length; i++)
        {
            metaBefore[i * 2] = infos[i].IsFixed ? 1 : 0;
            metaBefore[i * 2 + 1] = infos[i].ImpliedArity;
        }
        bool inInstantiation = instantiation.ActiveMappers != 0;
        uint typesBefore = context.TypeCount;
        uint signaturesBefore = context.SignatureCount;
        long totalInstantiationsBefore = instantiation.TotalCount;
        long resetBefore = instantiation.ResetVersion;
        long diagnosticsBefore = host.DiagnosticVersion;
        int clearBefore = inference.ClearVersion;
        int stepsStart = memo.Steps;
        await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
        int steps = unchecked(memo.Steps - stepsStart);
        bool cleared = inference.ClearVersion != clearBefore;
        bool effects = inInstantiation
            || context.TypeCount != typesBefore
            || context.SignatureCount != signaturesBefore
            || instantiation.TotalCount != totalInstantiationsBefore
            || instantiation.ResetVersion != resetBefore
            || instantiation.ActiveMappers != 0
            || host.DiagnosticVersion != diagnosticsBefore
            || host.HasSkippedInferenceNodes;
        if (!effects)
        {
            for (int i = 0; i < infos.Length; i++)
            {
                if ((infos[i].IsFixed ? 1 : 0) != metaBefore[i * 2]
                    || infos[i].ImpliedArity != metaBefore[i * 2 + 1])
                {
                    effects = true;
                    break;
                }
            }
        }
        if (steps < memo.MinSteps || effects)
        {
            if (steps < memo.MinSteps)
                System.Threading.Interlocked.Increment(ref InferenceMemo.ShortMisses);
            else
                System.Threading.Interlocked.Increment(ref InferenceMemo.EffectMisses);
            memo.ReturnKey(key);
            return;
        }
        System.Threading.Interlocked.Increment(ref InferenceMemo.Stores);
        memo.Set(key, CaptureMemoEntry(infos, cleared, steps));
        memo.ReturnKey(key);
    }

    private bool TryBuildMemoKey(List<int> key, InferenceInfo[] infos, Type source, Type target,
        InferencePriority priority, bool contravariant)
    {
        if (infos.Length > MemoMaxInfos)
            return false;
        key.Clear();
        key.Add(unchecked((int)source.Id));
        key.Add(unchecked((int)target.Id));
        key.Add((int)priority);
        key.Add(contravariant ? 1 : 0);
        key.Add(infos.Length);
        for (int i = 0; i < infos.Length; i++)
        {
            var info = infos[i];
            key.Add(unchecked((int)info.Parameter.Id));
            key.Add((int)info.Priority);
            key.Add((info.TopLevel ? 1 : 0) | (info.IsFixed ? 2 : 0));
            key.Add(info.ImpliedArity);
            var candidates = info.RawCandidates;
            key.Add(candidates?.Count ?? 0);
            if (candidates is not null)
                for (int j = 0; j < candidates.Count; j++)
                    key.Add(unchecked((int)candidates[j].Id));
            var contraCandidates = info.RawContraCandidates;
            key.Add(contraCandidates?.Count ?? 0);
            if (contraCandidates is not null)
                for (int j = 0; j < contraCandidates.Count; j++)
                    key.Add(unchecked((int)contraCandidates[j].Id));
        }
        return true;
    }

    private static MemoEntry CaptureMemoEntry(InferenceInfo[] infos, bool cleared, int steps)
    {
        var outcomes = new MemoInfoOutcome[infos.Length];
        for (int i = 0; i < infos.Length; i++)
        {
            var info = infos[i];
            outcomes[i] = new MemoInfoOutcome(
                info.SnapshotCandidates(),
                info.SnapshotContraCandidates(),
                info.Priority,
                info.TopLevel);
        }
        return new(outcomes, cleared, steps);
    }

    private static void ApplyMemoEntry(InferenceContext inference, InferenceInfo[] infos, MemoEntry entry)
    {
        for (int i = 0; i < infos.Length; i++)
        {
            var outcome = entry.Infos[i];
            infos[i].RestoreOutcome(outcome.Candidates, outcome.ContraCandidates, outcome.Priority, outcome.TopLevel);
        }
        if (entry.Cleared)
            inference.ClearCached();
    }

    private async ValueTask VerifyMemoEntryAsync(State state, InferenceInfo[] infos, Type source, Type target,
        List<int> key, MemoEntry stored, CancellationToken cancellation)
    {
        var inference = state.Context;
        bool inInstantiation = instantiation.ActiveMappers != 0;
        uint typesBefore = context.TypeCount;
        uint signaturesBefore = context.SignatureCount;
        long totalInstantiationsBefore = instantiation.TotalCount;
        long resetBefore = instantiation.ResetVersion;
        long diagnosticsBefore = host.DiagnosticVersion;
        int clearBefore = inference.ClearVersion;
        await FromAsync(state, source, target, cancellation).ConfigureAwait(false);
        var actual = CaptureMemoEntry(infos, inference.ClearVersion != clearBefore, 0);
        bool effects = inInstantiation
            || context.TypeCount != typesBefore
            || context.SignatureCount != signaturesBefore
            || instantiation.TotalCount != totalInstantiationsBefore
            || instantiation.ResetVersion != resetBefore
            || instantiation.ActiveMappers != 0
            || host.DiagnosticVersion != diagnosticsBefore
            || host.HasSkippedInferenceNodes;
        bool same = actual.Cleared == stored.Cleared && actual.Infos.Length == stored.Infos.Length;
        if (same)
        {
            for (int i = 0; i < actual.Infos.Length; i++)
            {
                var left = actual.Infos[i];
                var right = stored.Infos[i];
                if (left.Priority != right.Priority || left.TopLevel != right.TopLevel
                    || !left.Candidates.AsSpan().SequenceEqual(right.Candidates)
                    || !left.ContraCandidates.AsSpan().SequenceEqual(right.ContraCandidates))
                {
                    same = false;
                    break;
                }
            }
        }
        if (effects || !same)
            throw new InvalidOperationException(
                $"TSHARP_INFER_MEMO=shadow mismatch for {source.Id}->{target.Id}: effects={effects}, same={same}, "
                + $"steps={stored.Steps}, keyLength={key.Count}");
    }
}
