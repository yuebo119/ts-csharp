using TypeScript.Compiler.Ast;

namespace TypeScript.Compiler.Checking;

internal struct InferenceSnapshot
{
    internal InferenceInfo? Info;
    internal List<Type>? Candidates;
    internal List<Type>? ContraCandidates;
    internal Type? InferredType;
    internal InferencePriority Priority;
    internal bool TopLevel;
    internal bool IsFixed;
    internal int ImpliedArity;
}

internal sealed class InferenceInfo(Type parameter)
{
    private List<Type>? candidates;
    private List<Type>? contraCandidates;
    internal Type Parameter { get; } = parameter;
    internal List<Type> Candidates { get => candidates ??= []; set => candidates = value; }
    internal List<Type> ContraCandidates { get => contraCandidates ??= []; set => contraCandidates = value; }
    internal int CandidateCount => candidates?.Count ?? 0;
    internal int ContraCandidateCount => contraCandidates?.Count ?? 0;

    internal InferenceSnapshot CaptureSnapshot() => new()
    {
        Info = this,
        Candidates = candidates is null ? null : [.. candidates],
        ContraCandidates = contraCandidates is null ? null : [.. contraCandidates],
        InferredType = InferredType,
        Priority = Priority,
        TopLevel = TopLevel,
        IsFixed = IsFixed,
        ImpliedArity = ImpliedArity
    };

    internal void RestoreSnapshot(in InferenceSnapshot snapshot)
    {
        candidates = snapshot.Candidates;
        contraCandidates = snapshot.ContraCandidates;
        InferredType = snapshot.InferredType;
        Priority = snapshot.Priority;
        TopLevel = snapshot.TopLevel;
        IsFixed = snapshot.IsFixed;
        ImpliedArity = snapshot.ImpliedArity;
    }

    internal void ClearCandidates()
    {
        candidates?.Clear();
        contraCandidates?.Clear();
    }

    internal bool TryAddCandidate(bool contravariant, Type candidate)
    {
        var list = contravariant ? contraCandidates : candidates;
        if (list is not null && list.Contains(candidate))
            return false;
        list ??= contravariant ? (contraCandidates = []) : (candidates = []);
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
    private int active;

    internal void ClearCached()
    {
        foreach (var inference in Inferences)
            if (!inference.IsFixed)
                inference.InferredType = null;
    }

    internal async ValueTask<T> RunAsync<T>(Func<ValueTask<T>> action, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        bool outer = active++ == 0;
        InferenceSnapshot[]? previous = null;
        if (outer)
        {
            previous = new InferenceSnapshot[Inferences.Length];
            for (int i = 0; i < previous.Length; i++)
                previous[i] = Inferences[i].CaptureSnapshot();
        }
        var sites = outer && IntraExpressionSites.Count != 0 ? IntraExpressionSites.ToArray() : null;
        var oldFlags = Flags;
        var oldParameters = InferredTypeParameters;
        var oldReturnMapper = ReturnMapper;
        var oldOuterReturnMapper = OuterReturnMapper;
        try
        {
            var result = await action().ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            return result;
        }
        catch
        {
            if (outer)
            {
                for (int i = 0; i < Inferences.Length; i++)
                {
                    Inferences[i] = previous![i].Info!;
                    Inferences[i].RestoreSnapshot(in previous[i]);
                }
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
            active--;
        }
    }
}
