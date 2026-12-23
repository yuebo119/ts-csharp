using TypeScript.Compiler.Text;
using System.Globalization;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;

namespace TypeScript.Compiler.Checking;

internal sealed class GenericExpressions(TypeContext context, StructuredMembers members, Signatures signatures,
    SignatureInstantiation signatureInstantiation, ExpressionContexts contexts, TypeFactQueries facts, TypeInference inference)
{
    internal async ValueTask<Signature?> SingleAsync(Type type, bool construct = false, bool allowMembers = false,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if (type is not ObjectType obj)
            return null;
        var resolved = await members.ResolveAsync(obj, cancellation).ConfigureAwait(false);
        if (!allowMembers && ((resolved.Properties?.Count ?? 0) != 0 || resolved.IndexInfos.Count != 0))
            return null;
        var candidates = construct ? resolved.ConstructSignatures : resolved.CallSignatures;
        var opposite = construct ? resolved.CallSignatures : resolved.ConstructSignatures;
        return candidates.Count == 1 && opposite.Count == 0 ? candidates[0] : null;
    }

    internal ValueTask<Type> FinishAsync(SyntaxNode node, Type type, CheckMode mode, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if ((mode & (CheckMode.Inferential | CheckMode.SkipGenericFunctions)) == 0)
            return ValueTask.FromResult(type);
        return FinishInferentialAsync(node, type, mode, cancellation);
    }

    private async ValueTask<Type> FinishInferentialAsync(SyntaxNode node, Type type, CheckMode mode, CancellationToken cancellation)
    {
        var call = await SingleAsync(type, false, true, cancellation).ConfigureAwait(false);
        var construct = await SingleAsync(type, true, true, cancellation).ConfigureAwait(false);
        var signature = call ?? construct;
        if (signature is null || signature.TypeParameters.Count == 0)
            return type;
        var contextualType = await contexts.ApparentAsync(node, ContextFlags.NoConstraints, cancellation).ConfigureAwait(false);
        if (contextualType is null)
            return type;
        var contextual = await SingleAsync(
            await facts.NonNullableAsync(contextualType, cancellation).ConfigureAwait(false),
            call is null,
            false,
            cancellation).ConfigureAwait(false);
        if (contextual is null || contextual.TypeParameters.Count != 0)
            return type;
        var outer = contexts.InferenceFor(node);
        if ((mode & CheckMode.SkipGenericFunctions) != 0)
        {
            if ((mode & CheckMode.Inferential) != 0)
                outer!.Flags |= InferenceFlags.SkippedGenericFunction;
            return context.AnyFunctionType;
        }
        if (outer is null)
            throw new InvalidOperationException("Inferential generic expression has no inference context");
        return await outer.RunAsync(
            (Self: this, Outer: outer, Signature: signature, Contextual: contextual, Cancellation: cancellation),
            static state => state.Self.FinishInferentialCoreAsync(state.Outer, state.Signature, state.Contextual, state.Cancellation),
            cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> FinishInferentialCoreAsync(InferenceContext outer, Signature signature, Signature contextual,
        CancellationToken cancellation)
    {
            Signature? returned = null;
            if (outer.Signature is { } outerSignature)
            {
                var returnType = await signatures.ReturnAsync(outerSignature, cancellation).ConfigureAwait(false);
                returned = await SingleAsync(returnType, cancellation: cancellation).ConfigureAwait(false)
                    ?? await SingleAsync(returnType, true, cancellation: cancellation).ConfigureAwait(false);
            }
            bool allHaveCandidates = true;
            for (int i = 0; i < outer.Inferences.Length; i++)
                if (!outer.Inferences[i].HasCandidates)
                {
                    allHaveCandidates = false;
                    break;
                }
            if (returned is { TypeParameters.Count: 0 } && !allHaveCandidates)
            {
                var unique = Unique(outer, signature.TypeParameters);
                var instantiated = await signatureInstantiation.WithoutFillingAsync(signature, unique, cancellation).ConfigureAwait(false);
                var outerParameters = new Type[outer.Inferences.Length];
                for (int i = 0; i < outerParameters.Length; i++)
                    outerParameters[i] = outer.Inferences[i].Parameter;
                var collected = inference.Create(outerParameters);
                await inference.ApplyParametersAsync(instantiated, contextual,
                    (Inference: inference, Context: collected, Cancellation: cancellation),
                    static (state, source, target) => state.Inference.InferAsync(
                        state.Context, source, target, contravariant: true, cancellation: state.Cancellation),
                    cancellation).ConfigureAwait(false);
                bool anyCollected = false;
                for (int i = 0; i < collected.Inferences.Length; i++)
                    if (collected.Inferences[i].HasCandidates)
                    {
                        anyCollected = true;
                        break;
                    }
                if (anyCollected)
                {
                    await inference.ApplyReturnsAsync(instantiated, contextual,
                        (Inference: inference, Context: collected, Cancellation: cancellation),
                        static (state, source, target) => state.Inference.InferAsync(
                            state.Context, source, target, cancellation: state.Cancellation),
                        cancellation).ConfigureAwait(false);
                    bool bothHaveCandidates = false;
                    for (int i = 0; i < outer.Inferences.Length; i++)
                        if (outer.Inferences[i].HasCandidates && collected.Inferences[i].HasCandidates)
                        {
                            bothHaveCandidates = true;
                            break;
                        }
                    if (!bothHaveCandidates)
                    {
                        for (int i = 0; i < outer.Inferences.Length; i++)
                            if (!outer.Inferences[i].HasCandidates && collected.Inferences[i].HasCandidates)
                                outer.Inferences[i].CopyFrom(collected.Inferences[i]);
                        outer.InferredTypeParameters = [.. outer.InferredTypeParameters ?? [], .. unique];
                        return (Type)signatureInstantiation.FromSignature(instantiated);
                    }
                }
            }
            return signatureInstantiation.FromSignature(
                await inference.ContextualSignatureAsync(signature, contextual, outer, cancellation: cancellation).ConfigureAwait(false));

    }

    private List<TypeParameter> Unique(InferenceContext outer, IReadOnlyList<TypeParameter> parameters)
    {
        var used = new HashSet<Utf8String>((outer.InferredTypeParameters ?? []).Select(t => t.Symbol!.Name), Utf8StringComparer.Ordinal);
        var result = new List<TypeParameter>();
        var oldTypes = new List<Type>();
        var newTypes = new List<TypeParameter>();
        foreach (var parameter in parameters)
        {
            Utf8String name = parameter.Symbol!.Name;
            if (used.Add(name))
                result.Add(parameter);
            else
            {
                Utf8String stem = name;
                while (stem.Length > 1 && stem[^1] is >= (byte)'0' and <= (byte)'9')
                    stem = stem[..^1];
                int index = 1;
                while (!used.Add(name = Utf8String.Concat(stem, Utf8String.Format(index))))
                    index++;
                var replacement = context.NewTypeParameter(new Symbol(SymbolFlags.TypeParameter | SymbolFlags.Transient, name));
                replacement.Target = parameter;
                oldTypes.Add(parameter);
                newTypes.Add(replacement);
                result.Add(replacement);
            }
        }
        if (newTypes.Count != 0)
        {
            var mapper = TypeMapper.Create(oldTypes, newTypes);
            foreach (var parameter in newTypes)
                parameter.Mapper = mapper;
        }
        return result;
    }
}
