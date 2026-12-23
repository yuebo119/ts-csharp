using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;

namespace TypeScript.Compiler.Checking;

internal interface IFunctionExpressionHost
{
    ValueTask<IReadOnlyList<Signature>> SignaturesAsync(Type type, bool construct, CancellationToken cancellation);

    ValueTask CheckFunctionDeclarationAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask FunctionGrammarAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask FunctionNameAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask<Signature?> FullSignatureAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask CheckFullSignatureAsync(SyntaxNode node, CancellationToken cancellation);

    void DeferExpression(SyntaxNode node);
}

internal sealed class FunctionExpressions(TypeContext context, CheckerLinks links, CheckerSymbols symbols, SymbolTypes values,
    Signatures signatures, FunctionContexts contexts, FunctionBodies bodies, ExpressionContexts expressions,
    SignatureParameters parameters, TypeInstantiation instantiation, TypeVariables variables, IFunctionExpressionHost host)
{
    private bool rollbackActive;
    private readonly List<byte> rollbackKinds = [];
    private readonly List<NodeLinks> rollbackFlagNodes = [];
    private readonly List<NodeCheckFlags> rollbackFlagPrevious = [];
    private readonly List<Signature> rollbackSignatures = [];
    private readonly List<IReadOnlyList<TypeParameter>> rollbackSignatureTypeParameters = [];
    private readonly List<Symbol?> rollbackSignatureThisParameters = [];
    private readonly List<Type?> rollbackSignatureReturnTypes = [];
    private readonly List<Symbol> rollbackSymbols = [];
    private readonly List<Type?> rollbackSymbolPrevious = [];
    private readonly List<SyntaxNode> rollbackCacheNodes = [];
    private readonly List<Type?> rollbackCacheExpected = [];
    private readonly List<Type?> rollbackCachePrevious = [];

    internal void RecordExpressionCache(SyntaxNode node, Type type)
    {
        if (!rollbackActive)
            return;
        var data = links.TypeNodes.Get(node);
        rollbackKinds.Add(3);
        rollbackCacheNodes.Add(node);
        rollbackCacheExpected.Add(type);
        rollbackCachePrevious.Add(data.ResolvedType);
    }

    private void CaptureSymbol(Symbol symbol)
    {
        var value = links.Values.Get(symbol);
        rollbackKinds.Add(2);
        rollbackSymbols.Add(symbol);
        rollbackSymbolPrevious.Add(value.ResolvedType);
    }

    private void RollbackAll()
    {
        int flagIndex = rollbackFlagNodes.Count;
        int signatureIndex = rollbackSignatures.Count;
        int symbolIndex = rollbackSymbols.Count;
        int cacheIndex = rollbackCacheNodes.Count;
        for (int i = rollbackKinds.Count - 1; i >= 0; i--)
        {
            switch (rollbackKinds[i])
            {
                case 0:
                    flagIndex--;
                    var flagsData = rollbackFlagNodes[flagIndex];
                    flagsData.Flags = flagsData.Flags & ~NodeCheckFlags.ContextChecked
                        | rollbackFlagPrevious[flagIndex] & NodeCheckFlags.ContextChecked;
                    break;
                case 1:
                    signatureIndex--;
                    var signature = rollbackSignatures[signatureIndex];
                    signature.TypeParameters = rollbackSignatureTypeParameters[signatureIndex]!;
                    signature.ThisParameter = rollbackSignatureThisParameters[signatureIndex];
                    signature.ResolvedReturnType = rollbackSignatureReturnTypes[signatureIndex];
                    break;
                case 2:
                    symbolIndex--;
                    links.Values.Get(rollbackSymbols[symbolIndex]).ResolvedType = rollbackSymbolPrevious[symbolIndex];
                    break;
                case 3:
                    cacheIndex--;
                    var cacheData = links.TypeNodes.Get(rollbackCacheNodes[cacheIndex]);
                    if (cacheData.ResolvedType == rollbackCacheExpected[cacheIndex])
                        cacheData.ResolvedType = rollbackCachePrevious[cacheIndex];
                    break;
            }
        }
    }

    private void ClearRollback()
    {
        rollbackKinds.Clear();
        rollbackFlagNodes.Clear();
        rollbackFlagPrevious.Clear();
        rollbackSignatures.Clear();
        rollbackSignatureTypeParameters.Clear();
        rollbackSignatureThisParameters.Clear();
        rollbackSignatureReturnTypes.Clear();
        rollbackSymbols.Clear();
        rollbackSymbolPrevious.Clear();
        rollbackCacheNodes.Clear();
        rollbackCacheExpected.Clear();
        rollbackCachePrevious.Clear();
    }

    internal async ValueTask<Type> CheckAsync(SyntaxNode node, CheckMode mode = 0, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        host.DeferExpression(node);
        if (node is FunctionExpressionNode)
            await host.FunctionNameAsync(node, cancellation).ConfigureAwait(false);
        if ((mode & CheckMode.SkipContextSensitive) != 0 && FunctionSyntax.Sensitive(node, symbols))
        {
            if (node is ITypedNode { Type: null } && !FunctionSyntax.SensitiveParameters(node, symbols)
                && await contexts.GetAsync(node, cancellation).ConfigureAwait(false) is { } contextual
                && await variables.CouldContainAsync(
                    await signatures.ReturnAsync(contextual, cancellation).ConfigureAwait(false),
                    cancellation).ConfigureAwait(false))
            {
                if (expressions.CachedContextFree(node) is { } cached)
                    return cached;
                var result = context.NewObjectType(
                    ObjectFlags.Anonymous | ObjectFlags.MembersResolved | ObjectFlags.NonInferrableType,
                    symbols.Declaration(node));
                result.Members = new Dictionary<Utf8String, Symbol>().AsReadOnly();
                result.Properties = [];
                var returnType = await bodies.ReturnAsync(node, mode, cancellation).ConfigureAwait(false);
                result.CallSignatures = [context.NewSignature(SignatureFlags.IsNonInferrable, null, [], null, [], returnType, null, 0)];
                result.ConstructSignatures = [];
                result.IndexInfos = [];
                cancellation.ThrowIfCancellationRequested();
                expressions.SetContextFree(node, result);
                return result;
            }
            return context.AnyFunctionType;
        }
        await host.FunctionGrammarAsync(node, cancellation).ConfigureAwait(false);
        if (node is IFullSignatureNode { FullSignature: not null })
            await host.CheckFullSignatureAsync(node, cancellation).ConfigureAwait(false);
        await ContextualAsync(node, mode, cancellation).ConfigureAwait(false);
        return await values.GetAsync(symbols.Declaration(node)!, cancellation).ConfigureAwait(false);
    }

    internal async ValueTask ContextualAsync(SyntaxNode node, CheckMode mode = 0, CancellationToken cancellation = default)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        cancellation.ThrowIfCancellationRequested();
        var data = links.Nodes.Get(node);
        if ((data.Flags & NodeCheckFlags.ContextChecked) != 0)
            return;
        var contextual = await contexts.GetAsync(node, cancellation).ConfigureAwait(false);
        if ((data.Flags & NodeCheckFlags.ContextChecked) != 0)
            return;
        bool owner = !rollbackActive;
        if (owner)
        {
            rollbackActive = true;
            ClearRollback();
        }
        var previousFlags = data.Flags;
        rollbackKinds.Add(0);
        rollbackFlagNodes.Add(data);
        rollbackFlagPrevious.Add(previousFlags);
        data.Flags |= NodeCheckFlags.ContextChecked;
        try
        {
            var signature = (await host.SignaturesAsync(
                await values.GetAsync(symbols.Declaration(node)!, cancellation).ConfigureAwait(false),
                false,
                cancellation).ConfigureAwait(false)).FirstOrDefault();
            if (signature is null)
                return;
            rollbackKinds.Add(1);
            rollbackSignatures.Add(signature);
            rollbackSignatureTypeParameters.Add(signature.TypeParameters);
            rollbackSignatureThisParameters.Add(signature.ThisParameter);
            rollbackSignatureReturnTypes.Add(signature.ResolvedReturnType);
            var functionParameters = signature.Parameters;
            for (int i = 0; i < functionParameters.Count; i++)
                CaptureParameter(functionParameters[i]);
            if (signature.ThisParameter is { } receiver)
                CaptureParameter(receiver);
            var inference = expressions.InferenceFor(node);
            if (FunctionSyntax.Sensitive(node, symbols))
            {
                Signature? instantiated = null;
                if (contextual is not null)
                {
                    if ((mode & CheckMode.Inferential) != 0)
                    {
                        await contexts.InferAnnotationsAsync(signature, contextual, inference!, cancellation).ConfigureAwait(false);
                        if (await parameters.EffectiveRestAsync(contextual, cancellation).ConfigureAwait(false) is TypeParameter)
                            instantiated = await instantiation.SignatureAsync(
                                contextual,
                                inference!.NonFixingMapper,
                                false,
                                cancellation).ConfigureAwait(false);
                    }
                    instantiated ??= inference is not null
                        ? await instantiation.SignatureAsync(
                            contextual,
                            inference.Mapper,
                            false,
                            cancellation).ConfigureAwait(false) : contextual;
                }
                await contexts.AssignAsync(signature, instantiated, cancellation).ConfigureAwait(false);
            }
            else if (contextual is not null && node is IFunctionSignature { TypeParameters: null } declaration
                && contextual.Parameters.Count > (declaration.Parameters?.Count ?? 0) && (mode & CheckMode.Inferential) != 0)
                await contexts.InferAnnotationsAsync(signature, contextual, inference!, cancellation).ConfigureAwait(false);
            if (contextual is not null
                && await signatures.AnnotationAsync(node, cancellation).ConfigureAwait(false) is null
                && signature.ResolvedReturnType is null)
            {
                var type = await bodies.ReturnAsync(node, mode & ~CheckMode.SkipContextSensitive, cancellation).ConfigureAwait(false);
                signature.ResolvedReturnType ??= type;
            }
            await host.CheckFunctionDeclarationAsync(node, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
        }
        catch
        {
            if (owner)
                RollbackAll();
            throw;
        }
        finally
        {
            if (owner)
            {
                ClearRollback();
                rollbackActive = false;
            }
        }
    }

    private void CaptureParameter(Symbol parameter)
    {
        CaptureSymbol(parameter);
        if (parameter.ValueDeclaration is not INamedNode { Name: BindingPatternNode pattern })
            return;
        var stack = new Stack<SyntaxNode>();
        stack.Push(pattern);
        while (stack.TryPop(out var node))
        {
            if (node is BindingElementNode element && symbols.Declaration(element) is { } symbol)
                CaptureSymbol(symbol);
            for (int i = node.ChildCount - 1; i >= 0; i--)
                stack.Push(node.GetChild(i));
        }
    }
}
