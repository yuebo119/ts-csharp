using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;

namespace TypeScript.Compiler.Checking;

internal interface ITypeInferenceHost
{
    bool HasSkippedInferenceNodes { get; }

    long DiagnosticVersion { get; }
    ValueTask<Type> CovariantInferenceAsync(InferenceInfo inference, Signature signature, CancellationToken cancellation);

    ValueTask<Type> WithThisAsync(Type type, Type argument, bool apparent, CancellationToken cancellation);

    ValueTask<Type?> IntraContextualTypeAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask<Type> NonUndefinedAsync(Type type, CancellationToken cancellation);

    bool StrictFunctionTypes { get; }

    bool IsArray(Type type);

    bool IsReadonlyArray(Type type);

    bool SkipDirectInference(SyntaxNode node);

    bool HasInferencePattern(Type type);

    Type ArrayTarget(bool isReadonly);

    ValueTask<IReadOnlyList<Type>> TypeArgumentsAsync(TypeReference type, CancellationToken cancellation);

    ValueTask<(IReadOnlyList<Type> Source, IReadOnlyList<Type> Target, IReadOnlyList<VarianceFlags> Variances)> AliasInferenceArgumentsAsync(
        TypeAlias source,
        TypeAlias target,
        CancellationToken cancellation);

    ValueTask<IReadOnlyList<VarianceFlags>> InferenceVariancesAsync(TypeReference target, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Symbol>> PropertiesAsync(Type type, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Symbol>> LayoutPropertiesAsync(Type type, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Symbol>> ObjectPropertiesAsync(Type type, CancellationToken cancellation);

    ValueTask<Symbol?> PropertyAsync(Type type, Utf8String name, CancellationToken cancellation);

    ValueTask<Type> SymbolTypeAsync(Symbol symbol, CancellationToken cancellation);

    ValueTask<IReadOnlyList<IndexInfo>> IndexesAsync(Type type, CancellationToken cancellation);

    ValueTask<IReadOnlyList<Signature>> SignaturesAsync(Type type, bool construct, CancellationToken cancellation);

    ValueTask<Type> SimplifyAsync(Type type, bool writing, CancellationToken cancellation);

    ValueTask<Type> EmptyInferenceObjectAsync(Type type, CancellationToken cancellation);

    ValueTask<bool> DefinitelyUnrelatedAsync(Type source, Type target, CancellationToken cancellation);

    ValueTask<bool> InferableIndexAsync(Type type, CancellationToken cancellation);

    ValueTask<Type?> ReverseMappedInferenceAsync(Type source, MappedType target, IndexType constraint, CancellationToken cancellation);

    ValueTask<bool> ConstTypeVariableAsync(Type type, CancellationToken cancellation);

    ValueTask<bool> MutableArrayLikeAsync(Type type, CancellationToken cancellation);

    IndexInfo EnumNumberIndex { get; }
}

internal sealed partial class TypeInference(TypeContext context, TypeAlgebra algebra, TypeConstraints constraints,
    TypeInstantiation instantiation, ConditionalTypes conditionals, TypeRelations relations, TypeVariables variables, TypeRecursion recursion,
    TypeViews views, MappedTypes mapped, IndexedTypes indexed, TypeKeys keys,
    TupleTypes tuples, IndexSignatures indexes, SymbolTypes symbols, SignatureParameters parameters,
    Signatures signatures, SignatureAssignability signatureRelations, SignatureInstantiation signatureInstantiation,
    TemplateMatching templates, TypeWidening widening, TypeOrder order,
    ITypeInferenceHost host)
{
    private Func<Type, Type, CancellationToken, ValueTask<Ternary>>? defaultCompare;

    internal InferenceContext Create(IReadOnlyList<Type> parameters, Signature? signature = null, InferenceFlags flags = 0,
        Func<Type, Type, CancellationToken, ValueTask<Ternary>>? compare = null)
    {
        foreach (var parameter in parameters)
            context.RequireOwned(parameter);
        if (signature is not null && signature.Context != context)
            throw new ArgumentException("Signature belongs to another checker", nameof(signature));
        var infos = new InferenceInfo[parameters.Count];
        for (int i = 0; i < infos.Length; i++)
            infos[i] = new InferenceInfo(parameters[i]);
        return Create(infos, signature, flags, compare ?? (defaultCompare ??= AssignableAsync));
    }

    private InferenceContext Create(InferenceInfo[] inferences, Signature? signature, InferenceFlags flags,
        Func<Type, Type, CancellationToken, ValueTask<Ternary>> compare)
    {
        var result = new InferenceContext(inferences, signature, flags, compare);
        result.Mapper = TypeMapper.Inference(this, result, true);
        result.NonFixingMapper = TypeMapper.Inference(this, result, false);
        return result;
    }

    internal InferenceContext Clone(InferenceContext inference, InferenceFlags extraFlags = 0)
    {
        return Create(
            inference.Inferences.Select(i => i.Clone()).ToArray(),
            inference.Signature,
            inference.Flags | extraFlags,
            inference.CompareTypes);
    }

    internal InferenceContext? CloneInferred(InferenceContext inference)
    {
        var infos = new List<InferenceInfo>();
        for (int i = 0; i < inference.Inferences.Length; i++)
            if (inference.Inferences[i].HasCandidates)
                infos.Add(inference.Inferences[i].Clone());
        return infos.Count == 0 ? null : Create(infos.ToArray(), inference.Signature, inference.Flags, inference.CompareTypes);
    }

    internal ValueTask<Type> MapForMapperAsync(InferenceContext inference, Type type, bool fixing, CancellationToken cancellation)
        => MapAsync(inference, type, fixing, cancellation);

    private ValueTask<Type> MapAsync(InferenceContext inference, Type type, bool fixing, CancellationToken cancellation)
        => inference.RunAsync(
            (Self: this, Inference: inference, Type: type, Fixing: fixing, Host: host, Cancellation: cancellation),
            static async state =>
            {
                var inference = state.Inference;
                var type = state.Type;
                for (int i = 0; i < inference.Inferences.Length; i++)
                {
                    var info = inference.Inferences[i];
                    if (info.Parameter != type)
                        continue;
                    if (state.Fixing && !info.IsFixed)
                    {
                        var sites = inference.IntraExpressionSites;
                        for (int siteIndex = 0; siteIndex < sites.Count; siteIndex++)
                        {
                            var site = sites[siteIndex];
                            if (await state.Host.IntraContextualTypeAsync(site.Node, state.Cancellation).ConfigureAwait(false) is { } target)
                                await state.Self.InferAsync(inference, site.Type, target, cancellation: state.Cancellation).ConfigureAwait(false);
                        }
                        inference.IntraExpressionSites = [];
                        inference.ClearCached();
                        info.IsFixed = true;
                    }
                    return await state.Self.GetAsync(inference, i, state.Cancellation).ConfigureAwait(false);
                }
                return type;
            }, cancellation);

    internal ValueTask<Type> GetAsync(InferenceContext inference, int index, CancellationToken cancellation = default)
        => inference.RunAsync(
            (Self: this, Inference: inference, Index: index, Cancellation: cancellation),
            static state => state.Self.GetWorkerAsync(state.Inference, state.Index, state.Cancellation),
            cancellation);

    private async ValueTask<Type> GetWorkerAsync(InferenceContext inference, int index, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        cancellation.ThrowIfCancellationRequested();
        var info = inference.Inferences[index];
        context.RequireOwned(info.Parameter);
        if (info.InferredType is { } cached)
            return cached;
        if (info.Parameter == context.ErrorType)
            return info.Parameter;
        Type? inferred = null, fallback = null;
        if (inference.Signature is { } signature)
        {
            var covariant = info.CandidateCount == 0
                ? null
                : await host.CovariantInferenceAsync(info, signature, cancellation).ConfigureAwait(false);
            var contravariant = info.ContraCandidateCount == 0 ? null
                : (info.Priority & InferencePriority.PriorityImpliesCombination) != 0
                    ? await algebra.IntersectionAsync(info.ContraCandidatesView, cancellation: cancellation).ConfigureAwait(false)
                    : await CommonSubtypeAsync(info.ContraCandidatesView, cancellation).ConfigureAwait(false);
            if (covariant is not null || contravariant is not null)
            {
                bool preferCovariant = covariant is not null && contravariant is null;
                if (!preferCovariant && covariant is not null && (covariant.Flags & (TypeFlags.Never | TypeFlags.Any)) == 0)
                {
                    var contraCandidates = info.ContraCandidatesView;
                    for (int i = 0; i < contraCandidates.Count; i++)
                        if (await relations.RelatedAsync(covariant, contraCandidates[i], RelationKind.Assignable, cancellation).ConfigureAwait(false))
                        {
                            preferCovariant = true;
                            break;
                        }
                    if (preferCovariant)
                        foreach (var other in inference.Inferences)
                        {
                            if (other != info && (other.Parameter is not TypeParameter otherParameter
                                || await constraints.ParameterConstraintAsync(
                                    otherParameter,
                                    cancellation).ConfigureAwait(false) != info.Parameter))
                                continue;
                            var otherCandidates = other.CandidatesView;
                            for (int i = 0; i < otherCandidates.Count; i++)
                                if (!await relations.RelatedAsync(
                                    otherCandidates[i],
                                    covariant,
                                    RelationKind.Assignable,
                                    cancellation).ConfigureAwait(false))
                                {
                                    preferCovariant = false;
                                    break;
                                }
                            if (!preferCovariant)
                                break;
                        }
                }
                inferred = preferCovariant ? covariant : contravariant;
                fallback = preferCovariant ? contravariant : covariant;
            }
            else if ((inference.Flags & InferenceFlags.NoDefault) != 0)
                inferred = context.SilentNeverType;
            else if (info.Parameter is TypeParameter defaultParameter
                && await constraints.DefaultAsync(defaultParameter, cancellation).ConfigureAwait(false) is { } defaultType)
            {
                var backreferences = TypeMapper.ToSingle(
                    inference.Inferences.Skip(index).Select(i => i.Parameter).ToArray(),
                    context.UnknownType);
                inferred = await instantiation.InstantiateAsync(
                    defaultType,
                    TypeMapper.Merge(backreferences, inference.NonFixingMapper),
                    cancellation: cancellation).ConfigureAwait(false);
            }
        }
        else
            inferred = await FromCandidatesAsync(info, cancellation).ConfigureAwait(false);
        // Publish the provisional result before resolving constraints. The mapper
        // may re-enter for this parameter through another parameter's constraint.
        info.InferredType = inferred ?? ((inference.Flags & InferenceFlags.AnyDefault) != 0 ? context.AnyType : context.UnknownType);
        if (info.Parameter is TypeParameter parameter
            && await constraints.ParameterConstraintAsync(parameter, cancellation).ConfigureAwait(false) is { } constraint)
        {
            var instantiated = await instantiation.InstantiateAsync(
                constraint,
                inference.NonFixingMapper,
                cancellation: cancellation).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Inference constraint instantiation returned no type");
            // A pure return type inference is still filtered in a recursive call resolution, whose result can become the type of the enclosing declaration.
            if (inferred is not null && ((inference.Flags & InferenceFlags.NoConstraintChecks) == 0 || info.Priority == InferencePriority.ReturnType))
            {
                var withThis = await host.WithThisAsync(instantiated, inferred, false, cancellation).ConfigureAwait(false);
                if (await inference.CompareTypes(inferred, withThis, cancellation).ConfigureAwait(false) == Ternary.False)
                {
                    Type? filtered = null;
                    if (info.Priority == InferencePriority.ReturnType)
                        filtered = await algebra.MapAsync(inferred,
                            (Compare: inference.CompareTypes, WithThis: withThis, Context: context),
                            static async (state, part, token) =>
                                await state.Compare(part, state.WithThis, token).ConfigureAwait(false) != Ternary.False
                                    ? part : state.Context.NeverType,
                            cancellation: cancellation).ConfigureAwait(false);
                    inferred = filtered is not null && (filtered.Flags & TypeFlags.Never) == 0 ? filtered : null;
                }
            }
            if (inferred is null)
                inferred = fallback is not null && await inference.CompareTypes(fallback,
                    await host.WithThisAsync(instantiated, fallback, false, cancellation).ConfigureAwait(false),
                    cancellation).ConfigureAwait(false) != Ternary.False
                    ? fallback : instantiated;
            info.InferredType = inferred;
        }
        cancellation.ThrowIfCancellationRequested();
        instantiation.ClearActiveCaches();
        return info.InferredType;
    }

    internal ValueTask<IReadOnlyList<Type>> GetAllAsync(InferenceContext inference, CancellationToken cancellation = default)
        => inference.RunAsync(
            (Self: this, Inference: inference, Cancellation: cancellation),
            static async state =>
            {
                var inference = state.Inference;
                var result = new Type[inference.Inferences.Length];
                for (int i = 0; i < result.Length; i++)
                    result[i] = await state.Self.GetWorkerAsync(inference, i, state.Cancellation).ConfigureAwait(false);
                return (IReadOnlyList<Type>)result;
            }, cancellation);

    internal async ValueTask<Type?> FromCandidatesAsync(InferenceInfo info, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(info.Parameter);
        return info.CandidateCount != 0 ? await algebra.UnionAsync(
            info.CandidatesView,
            UnionReduction.Subtype,
            cancellation: cancellation).ConfigureAwait(false)
            : info.ContraCandidateCount != 0
                ? await algebra.IntersectionAsync(info.ContraCandidatesView, cancellation: cancellation).ConfigureAwait(false)
                : null;
    }

    private async ValueTask<Type> CommonSubtypeAsync(IReadOnlyList<Type> types, CancellationToken cancellation)
    {
        var candidate = types[0];
        for (int i = 1; i < types.Count; i++)
            if (await relations.RelatedAsync(types[i], candidate, RelationKind.Subtype, cancellation).ConfigureAwait(false))
                candidate = types[i];
        return candidate;
    }

    private async ValueTask<Ternary> AssignableAsync(Type source, Type target, CancellationToken cancellation)
        =>
            await relations.RelatedAsync(source, target, RelationKind.Assignable, cancellation).ConfigureAwait(false)
                ? Ternary.True
                : Ternary.False;
}
