using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal sealed class CallInference(TypeInference inference, TypeConstraints constraints,
    TypeInstantiation instantiation, Signatures signatures, SignatureInstantiation signatureInstantiation,
    SignatureParameters parameters, TypeVariables variables, ExpressionContexts expressions, GenericExpressions generic,
    CallSignatures rules, CallArguments arguments)
{
    internal ValueTask<IReadOnlyList<Type>> InferAsync(SyntaxNode node, Signature signature, IReadOnlyList<SyntaxNode> args,
        CheckMode mode, InferenceContext target, CancellationToken cancellation = default)
        => target.RunAsync(
            (Self: this, Node: node, Signature: signature, Args: args, Mode: mode, Target: target, Cancellation: cancellation),
            static state => state.Self.InferCoreAsync(
                state.Node, state.Signature, state.Args, state.Mode, state.Target, state.Cancellation),
            cancellation);

    private async ValueTask<IReadOnlyList<Type>> InferCoreAsync(SyntaxNode node, Signature signature,
        IReadOnlyList<SyntaxNode> args, CheckMode mode, InferenceContext target, CancellationToken cancellation)
    {
        if (node is JsxOpeningElementNode or JsxSelfClosingElementNode or JsxOpeningFragmentNode)
            return await arguments.InferJsxAsync(node, signature, mode, target, cancellation).ConfigureAwait(false);
        if (node is not DecoratorNode and not BinaryExpressionNode)
        {
            bool skipPatterns = true;
            var typeParameters = signature.TypeParameters;
            for (int parameterIndex = 0; parameterIndex < typeParameters.Count; parameterIndex++)
                if (await constraints.DefaultAsync(typeParameters[parameterIndex], cancellation).ConfigureAwait(false) is null)
                {
                    skipPatterns = false;
                    break;
                }
            var contextual = await expressions.GetAsync(
                node,
                skipPatterns ? ContextFlags.SkipBindingPatterns : 0,
                cancellation).ConfigureAwait(false);
            if (contextual is not null)
            {
                var returnType = await signatures.ReturnAsync(signature, cancellation).ConfigureAwait(false);
                if (await variables.CouldContainAsync(returnType, cancellation).ConfigureAwait(false))
                {
                    var outer = expressions.InferenceFor(node);
                    bool fromPattern = !skipPatterns
                        && await expressions.GetAsync(
                            node,
                            ContextFlags.SkipBindingPatterns,
                            cancellation).ConfigureAwait(false) != contextual;
                    if (!fromPattern)
                    {
                        var mapper = outer is null ? null : inference.Clone(outer, InferenceFlags.NoDefault).Mapper;
                        var instantiated = (await instantiation.InstantiateAsync(
                            contextual,
                            mapper,
                            cancellation: cancellation).ConfigureAwait(false))!;
                        var contextualSignature = await generic.SingleAsync(instantiated, cancellation: cancellation).ConfigureAwait(false);
                        var source = contextualSignature is { TypeParameters.Count: > 0 }
                            ? signatureInstantiation.FromSignature(await signatureInstantiation.WithoutFillingAsync(contextualSignature,
                                contextualSignature.TypeParameters, cancellation).ConfigureAwait(false)) : instantiated;
                        await inference.InferAsync(
                            target,
                            source,
                            returnType,
                            InferencePriority.ReturnType,
                            cancellation: cancellation).ConfigureAwait(false);
                    }
                    var returnContext = inference.Create(signature.TypeParameters, signature, target.Flags);
                    TypeMapper? returnMapper = null;
                    if (outer is not null)
                    {
                        if (outer.OuterReturnMapper is null)
                        {
                            var mapper = inference.Clone(outer).Mapper;
                            outer.OuterReturnMapper = outer.ReturnMapper is { } first ? TypeMapper.Merge(first, mapper) : mapper;
                        }
                        returnMapper = outer.OuterReturnMapper;
                    }
                    await inference.InferAsync(
                        returnContext,
                        (await instantiation.InstantiateAsync(contextual, returnMapper, cancellation: cancellation).ConfigureAwait(false))!,
                        returnType, InferencePriority.ReturnType, cancellation: cancellation).ConfigureAwait(false);
                    target.ReturnMapper = inference.CloneInferred(returnContext)?.Mapper;
                }
            }
        }
        var rest = await rules.NonArrayRestAsync(signature, cancellation).ConfigureAwait(false);
        int count = rest is null
            ? args.Count
            : Math.Min(await parameters.CountAsync(signature, cancellation).ConfigureAwait(false) - 1, args.Count);
        if (rest is TypeParameter)
        {
            InferenceInfo? info = null;
            for (int i = 0; i < target.Inferences.Length; i++)
                if (target.Inferences[i].Parameter == rest)
                {
                    info = target.Inferences[i];
                    break;
                }
            if (info is not null)
            {
                bool hasSpread = false;
                for (int i = count; i < args.Count; i++)
                    if (CallArguments.Spread(args[i]))
                    {
                        hasSpread = true;
                        break;
                    }
                if (!hasSpread)
                    info.ImpliedArity = args.Count - count;
            }
        }
        var receiver = await parameters.ThisAsync(signature, cancellation).ConfigureAwait(false);
        if (receiver is not null && await variables.CouldContainAsync(receiver, cancellation).ConfigureAwait(false))
            await inference.InferAsync(
                target,
                await arguments.ThisTypeAsync(arguments.ThisNode(node), cancellation).ConfigureAwait(false),
                receiver,
                cancellation: cancellation).ConfigureAwait(false);
        for (int i = 0; i < count; i++)
        {
            if (args[i].Kind == SyntaxKind.OmittedExpression)
                continue;
            var parameter = await parameters.AtAsync(signature, i, cancellation).ConfigureAwait(false);
            if (await variables.CouldContainAsync(parameter, cancellation).ConfigureAwait(false))
            {
                var type = await expressions.CheckWithAsync(args[i], parameter, target, mode, cancellation).ConfigureAwait(false);
                await inference.InferAsync(target, type, parameter, cancellation: cancellation).ConfigureAwait(false);
            }
        }
        if (rest is not null && await variables.CouldContainAsync(rest, cancellation).ConfigureAwait(false))
            await inference.InferAsync(
                target,
                await arguments.SpreadAsync(args, count, rest, target, mode, cancellation).ConfigureAwait(false),
                rest,
                cancellation: cancellation).ConfigureAwait(false);
        return await inference.GetAllAsync(target, cancellation).ConfigureAwait(false);
    }
}
