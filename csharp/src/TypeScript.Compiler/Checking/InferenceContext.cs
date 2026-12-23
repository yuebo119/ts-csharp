using TypeScript.Compiler.Ast;

namespace TypeScript.Compiler.Checking;

internal sealed class InferenceInfo(Type parameter)
{
    private List<Type>? candidates;
    private List<Type>? contraCandidates;
    private bool candidatesFrozen, contraCandidatesFrozen;
    private List<Type>? savedCandidates, savedContraCandidates;
    private Type? savedInferredType;
    private InferencePriority savedPriority;
    private bool savedTopLevel, savedIsFixed;
    private int savedImpliedArity;
    internal Type Parameter { get; } = parameter;
    internal List<Type> Candidates
    {
        get
        {
            if (candidates is null) return candidates = [];
            if (candidatesFrozen)
            {
                candidates = new List<Type>(candidates);
                candidatesFrozen = false;
            }
            return candidates;
        }
        set { candidates = value; candidatesFrozen = false; }
    }
    internal List<Type> ContraCandidates
    {
        get
        {
            if (contraCandidates is null) return contraCandidates = [];
            if (contraCandidatesFrozen)
            {
                contraCandidates = new List<Type>(contraCandidates);
                contraCandidatesFrozen = false;
            }
            return contraCandidates;
        }
        set { contraCandidates = value; contraCandidatesFrozen = false; }
    }
    internal int CandidateCount => candidates?.Count ?? 0;
    internal int ContraCandidateCount => contraCandidates?.Count ?? 0;
    internal List<Type>? RawCandidates => candidates;
    internal List<Type>? RawContraCandidates => contraCandidates;
    internal IReadOnlyList<Type> CandidatesView => candidates ?? (IReadOnlyList<Type>)Array.Empty<Type>();
    internal IReadOnlyList<Type> ContraCandidatesView => contraCandidates ?? (IReadOnlyList<Type>)Array.Empty<Type>();
    internal Type[] SnapshotCandidates() => candidates is { Count: > 0 } list ? list.ToArray() : Array.Empty<Type>();
    internal Type[] SnapshotContraCandidates() => contraCandidates is { Count: > 0 } list ? list.ToArray() : Array.Empty<Type>();

    internal void RestoreOutcome(Type[] candidatesOutcome, Type[] contraOutcome, InferencePriority priority, bool topLevel)
    {
        candidates = candidatesOutcome.Length == 0 ? null : new List<Type>(candidatesOutcome);
        contraCandidates = contraOutcome.Length == 0 ? null : new List<Type>(contraOutcome);
        candidatesFrozen = contraCandidatesFrozen = false;
        Priority = priority;
        TopLevel = topLevel;
    }

    internal void CaptureSnapshot()
    {
        savedCandidates = candidates;
        savedContraCandidates = contraCandidates;
        savedInferredType = InferredType;
        savedPriority = Priority;
        savedTopLevel = TopLevel;
        savedIsFixed = IsFixed;
        savedImpliedArity = ImpliedArity;
        candidatesFrozen = candidates is not null;
        contraCandidatesFrozen = contraCandidates is not null;
    }

    internal void RestoreSnapshot()
    {
        candidates = savedCandidates;
        contraCandidates = savedContraCandidates;
        candidatesFrozen = contraCandidatesFrozen = false;
        InferredType = savedInferredType;
        Priority = savedPriority;
        TopLevel = savedTopLevel;
        IsFixed = savedIsFixed;
        ImpliedArity = savedImpliedArity;
        savedCandidates = savedContraCandidates = null;
        savedInferredType = null;
    }

    internal void EndSnapshot()
    {
        candidatesFrozen = contraCandidatesFrozen = false;
        savedCandidates = savedContraCandidates = null;
        savedInferredType = null;
    }

    internal void ClearCandidates()
    {
        if (candidates is not null)
        {
            if (candidatesFrozen) { candidates = null; candidatesFrozen = false; }
            else candidates.Clear();
        }
        if (contraCandidates is not null)
        {
            if (contraCandidatesFrozen) { contraCandidates = null; contraCandidatesFrozen = false; }
            else contraCandidates.Clear();
        }
    }

    internal bool TryAddCandidate(bool contravariant, Type candidate)
    {
        var list = contravariant ? contraCandidates : candidates;
        if (list is not null && list.Contains(candidate))
            return false;
        if (list is null)
        {
            list = [candidate];
            if (contravariant) contraCandidates = list;
            else candidates = list;
            return true;
        }
        if (contravariant ? contraCandidatesFrozen : candidatesFrozen)
        {
            var copy = new List<Type>(list.Count + 1);
            copy.AddRange(list);
            list = copy;
            if (contravariant) { contraCandidates = list; contraCandidatesFrozen = false; }
            else { candidates = list; candidatesFrozen = false; }
        }
        list.Add(candidate);
        return true;
    }
    internal Type? InferredType { get; set; }
    internal InferencePriority Priority { get; set; } = InferencePriority.MaxValue;
    internal bool TopLevel { get; set; } = true;
    internal bool IsFixed { get; set; }
    internal int ImpliedArity { get; set; } = -1;
    internal bool HasCandidates => (candidates?.Count ?? 0) != 0 || (contraCandidates?.Count ?? 0) != 0;

    internal InferenceInfo Clone() => new(Parameter)
    {
        candidates = candidates is null ? null : [.. candidates],
        contraCandidates = contraCandidates is null ? null : [.. contraCandidates],
        InferredType = InferredType,
        Priority = Priority,
        TopLevel = TopLevel,
        IsFixed = IsFixed,
        ImpliedArity = ImpliedArity
    };

    internal void CopyFrom(InferenceInfo source)
    {
        candidates = source.candidates;
        contraCandidates = source.contraCandidates;
        candidatesFrozen = contraCandidatesFrozen = false;
        InferredType = source.InferredType;
        Priority = source.Priority;
        TopLevel = source.TopLevel;
        IsFixed = source.IsFixed;
        ImpliedArity = source.ImpliedArity;
    }

    internal void Restore(InferenceInfo previous)
    {
        candidates = previous.candidates;
        contraCandidates = previous.contraCandidates;
        InferredType = previous.InferredType;
        Priority = previous.Priority;
        TopLevel = previous.TopLevel;
        IsFixed = previous.IsFixed;
        ImpliedArity = previous.ImpliedArity;
    }
}

internal sealed class InferenceContext(InferenceInfo[] inferences, Signature? signature, InferenceFlags flags,
    Func<Type, Type, CancellationToken, ValueTask<Ternary>> compareTypes)
{
    internal InferenceInfo[] Inferences { get; } = inferences;
    internal Signature? Signature { get; } = signature;
    internal InferenceFlags Flags { get; set; } = flags;
    internal Func<Type, Type, CancellationToken, ValueTask<Ternary>> CompareTypes { get; } = compareTypes;
    internal TypeMapper Mapper { get; set; } = null!;
    internal TypeMapper NonFixingMapper { get; set; } = null!;
    internal TypeMapper? ReturnMapper { get; set; }
    internal TypeMapper? OuterReturnMapper { get; set; }
    internal IReadOnlyList<TypeParameter>? InferredTypeParameters { get; set; }
    internal List<(SyntaxNode Node, Type Type)> IntraExpressionSites { get; set; } = [];
    internal int ClearVersion;
    private int active;
    private InferenceInfo? saved0, saved1, saved2, saved3;
    private InferenceInfo[]? savedInferences;

    internal void ClearCached()
    {
        ClearVersion++;
        foreach (var inference in Inferences)
            if (!inference.IsFixed)
                inference.InferredType = null;
    }

    internal async ValueTask<T> RunAsync<TState, T>(TState state, Func<TState, ValueTask<T>> action, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        bool outer = active++ == 0;
        if (outer)
        {
            int count = Inferences.Length;
            if (count <= 4)
            {
                if (count > 0) saved0 = Inferences[0];
                if (count > 1) saved1 = Inferences[1];
                if (count > 2) saved2 = Inferences[2];
                if (count > 3) saved3 = Inferences[3];
            }
            else
            {
                savedInferences ??= new InferenceInfo[count];
                Array.Copy(Inferences, savedInferences, count);
            }
            for (int i = 0; i < count; i++)
                Inferences[i].CaptureSnapshot();
        }
        var sites = outer && IntraExpressionSites.Count != 0 ? IntraExpressionSites.ToArray() : null;
        var oldFlags = Flags;
        var oldParameters = InferredTypeParameters;
        var oldReturnMapper = ReturnMapper;
        var oldOuterReturnMapper = OuterReturnMapper;
        try
        {
            var result = await action(state).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            return result;
        }
        catch
        {
            if (outer)
            {
                int count = Inferences.Length;
                if (count <= 4)
                {
                    if (count > 0) Inferences[0] = saved0!;
                    if (count > 1) Inferences[1] = saved1!;
                    if (count > 2) Inferences[2] = saved2!;
                    if (count > 3) Inferences[3] = saved3!;
                }
                else
                    Array.Copy(savedInferences!, Inferences, count);
                for (int i = 0; i < count; i++)
                    Inferences[i].RestoreSnapshot();
                IntraExpressionSites = sites is null ? [] : [.. sites];
                Flags = oldFlags;
                InferredTypeParameters = oldParameters;
                ReturnMapper = oldReturnMapper;
                OuterReturnMapper = oldOuterReturnMapper;
            }
            throw;
        }
        finally
        {
            if (outer)
            {
                for (int i = 0; i < Inferences.Length; i++)
                    Inferences[i].EndSnapshot();
                saved0 = saved1 = saved2 = saved3 = null;
            }
            active--;
        }
    }

    internal ValueTask<T> RunAsync<T>(Func<ValueTask<T>> action, CancellationToken cancellation)
        => RunAsync(action, static callback => callback(), cancellation);
}
