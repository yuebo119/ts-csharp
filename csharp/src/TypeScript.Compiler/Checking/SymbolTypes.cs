using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Syntax;
using S = TypeScript.Compiler.Binding.SymbolFlags;

namespace TypeScript.Compiler.Checking;

internal interface ISymbolTypeHost
{
    ValueTask<Type> VariableAsync(Symbol symbol, bool reportErrors, CancellationToken cancellation);

    bool ContextSensitiveParameter(Symbol symbol);

    ValueTask<Type> ReverseMappedAsync(Symbol symbol, CancellationToken cancellation);

    ValueTask<Type> TypeFromNodeAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask<Type> ReturnFromBodyAsync(SyntaxNode declaration, CancellationToken cancellation);

    ValueTask<Type> BaseConstructorAsync(InterfaceType type, CancellationToken cancellation);

    Type CircularSymbol(Symbol symbol);

    void ImplicitAccessor(Symbol symbol, SyntaxNode declaration);

    void CircularAccessor(Symbol symbol, SyntaxNode? annotation, SyntaxNode? getter);
}

// Read and write types share checker-owned symbol links, but setter annotations
// and deferred composite properties can retain distinct write types.
internal sealed class SymbolTypes(TypeContext context, CheckerLinks links, CheckerSymbols symbols,
    DeclaredTypes declared, AliasResolver aliases, AliasTargets targets, TypeAlgebra algebra,
    TypeInstantiation instantiation, MappedMembers mapped, TypeResolutionStack resolutions, ISymbolTypeHost host)
{
    internal ValueTask<Type> GetAsync(Symbol symbol, CancellationToken cancellation = default)
    {
        // Cached variable/property types dominate contextual lookups (every object-literal
        // property reads its contextual property type): answer them before the stack guard,
        // probe frame and async dispatch. Gated off while probes are active so diagnostic
        // attribution stays identical.
        // Every symbol kind's resolver (variable/property, accessor, function/class/module,
        // enum member, alias) returns the cached ResolvedType before doing any other work.
        // Answer that cache hit before the stack guard and async dispatch for all of them;
        // the check-flag kinds below are resolved through separate paths that may ignore the
        // cached slot.
        // 每个符号解析器（变量/属性、访问器、函数/类/模块、枚举成员、别名、实例化/映射/
        // 延迟符号）都会先检查 ResolvedType 缓存；这里统一提前返回，避免落入慢路径与异步状态机。
        if (links.Values.TryGet(symbol) is { ResolvedType: { } cached })
        {
            cancellation.ThrowIfCancellationRequested();
            return ValueTask.FromResult(cached);
        }
        // A variable typed by a simple keyword type literal cannot be recursive and resolves its
        // annotation through the canonical literal type cache; answer the first query without
        // the recursion-stack push and async slow path.
        if (symbol.ValueDeclaration is VariableDeclarationNode { Type: TypeLiteralNode annotation }
            && SemanticSyntax.IsSimpleKeywordTypeLiteral(annotation)
            && (symbol.Flags & (S.Prototype | S.Accessor | S.Alias)) == 0 && symbol != symbols.RequireSymbol)
        {
            var data = links.Values.Get(symbol);
            if (data.ResolvedType is { } resolved)
                return ValueTask.FromResult(resolved);
            cancellation.ThrowIfCancellationRequested();
            bool sensitive = host.ContextSensitiveParameter(symbol);
            var pendingVariable = host.VariableAsync(symbol, !sensitive, cancellation);
            if (pendingVariable.IsCompletedSuccessfully)
            {
                var result = pendingVariable.Result;
                cancellation.ThrowIfCancellationRequested();
                context.RequireOwned(result);
                if (!sensitive)
                    data.ResolvedType = result;
                return ValueTask.FromResult(result);
            }
            return AwaitVariableFastAsync(pendingVariable, data, sensitive, cancellation);
        }
        if (Diagnostics.CompilationCapture.StackGuard() != ConfigureAwaitOptions.None)
            return GetYieldedAsync(symbol, cancellation);
        cancellation.ThrowIfCancellationRequested();
        Diagnostics.CompilationCapture.ProbeMark symbolMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            var pending = GetCoreAsync(symbol, cancellation);
            if (pending.IsCompletedSuccessfully)
            {
                var result = pending.Result;
                Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.SymbolTypesGet, symbolMark);
                return ValueTask.FromResult(result);
            }
            return AwaitGetAsync(pending, symbolMark);
        }
        catch
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.SymbolTypesGet, symbolMark);
            throw;
        }
    }

    private async ValueTask<Type> GetYieldedAsync(Symbol symbol, CancellationToken cancellation)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        return await GetAsync(symbol, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> AwaitVariableFastAsync(ValueTask<Type> pending, ValueSymbolLinks data,
        bool sensitive, CancellationToken cancellation)
    {
        var result = await pending.ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(result);
        if (!sensitive)
            data.ResolvedType = result;
        return result;
    }

    private static async ValueTask<Type> AwaitGetAsync(ValueTask<Type> pending, Diagnostics.CompilationCapture.ProbeMark mark)
    {
        try
        {
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.SymbolTypesGet, mark);
        }
    }

    private ValueTask<Type> GetCoreAsync(Symbol symbol, CancellationToken cancellation)
    {
        if ((symbol.CheckFlags & CheckFlags.DeferredType) != 0)
            return DeferredAsync(symbol, false, cancellation);
        if ((symbol.CheckFlags & CheckFlags.Instantiated) != 0)
            return InstantiatedAsync(symbol, false, cancellation);
        if ((symbol.CheckFlags & CheckFlags.Mapped) != 0)
            return mapped.SymbolTypeAsync(symbol, cancellation);
        if ((symbol.CheckFlags & CheckFlags.ReverseMapped) != 0)
            return host.ReverseMappedAsync(symbol, cancellation);
        if ((symbol.Flags & S.Accessor) != 0)
            return AccessorAsync(symbol, false, cancellation);
        if ((symbol.Flags & (S.Variable | S.Property)) != 0)
            return VariableAsync(symbol, cancellation);
        var data = ValueLinks(symbol);
        if ((symbol.Flags & (S.Function | S.Method | S.Class | S.Enum | S.ValueModule)) != 0)
        {
            if (data.ResolvedType is { } cached)
                return ValueTask.FromResult(cached);
            return ResolveFunctionClassModuleAsync(symbol, data, cancellation);
        }
        if ((symbol.Flags & S.EnumMember) != 0)
        {
            if (data.ResolvedType is { } cached)
                return ValueTask.FromResult(cached);
            return ResolveEnumMemberAsync(symbol, data, cancellation);
        }
        return (symbol.Flags & S.Alias) != 0 ? AliasAsync(symbol, cancellation) : ValueTask.FromResult<Type>(context.ErrorType);
    }

    private async ValueTask<Type> ResolveFunctionClassModuleAsync(Symbol symbol, ValueSymbolLinks data, CancellationToken cancellation)
    {
        var result = await FunctionClassModuleAsync(symbol, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return data.ResolvedType = result;
    }

    private async ValueTask<Type> ResolveEnumMemberAsync(Symbol symbol, ValueSymbolLinks data, CancellationToken cancellation)
    {
        var result = await declared.GetAsync(symbol, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return data.ResolvedType = result;
    }

    // Probe frame for the symbol's value-link record: first access allocates it, and this frame
    // exists to attribute that allocation inside the enclosing symbolTypesGet frame.
    private ValueSymbolLinks ValueLinks(Symbol symbol)
    {
        var mark = Diagnostics.CompilationCapture.Mark();
        try { return links.Values.Get(symbol); }
        finally { Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.LinkGet, mark); }
    }

    internal async ValueTask<Type> WriteAsync(Symbol symbol, CancellationToken cancellation = default)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        cancellation.ThrowIfCancellationRequested();
        if ((symbol.CheckFlags & CheckFlags.SyntheticProperty) != 0)
        {
            if ((symbol.CheckFlags & CheckFlags.DeferredType) != 0)
                return await DeferredAsync(symbol, true, cancellation).ConfigureAwait(false);
            var data = links.Values.Get(symbol);
            return data.WriteType ?? data.ResolvedType ?? throw new InvalidOperationException("Synthetic property has no type");
        }
        if ((symbol.Flags & S.Property) != 0)
            return NonMissing(await GetAsync(symbol, cancellation).ConfigureAwait(false), (symbol.Flags & S.Optional) != 0);
        if ((symbol.Flags & S.Accessor) != 0)
            return (symbol.CheckFlags & CheckFlags.Instantiated) != 0
                ? await InstantiatedAsync(symbol, true, cancellation).ConfigureAwait(false)
                : await AccessorAsync(symbol, true, cancellation).ConfigureAwait(false);
        return await GetAsync(symbol, cancellation).ConfigureAwait(false);
    }

    internal Type NonMissing(Type type, bool optional)
        => context.ExactOptionalPropertyTypes && optional ? algebra.Filter(type, t => t != context.MissingType) : type;

    private async ValueTask<Type> DeferredAsync(Symbol symbol, bool write, CancellationToken cancellation)
    {
        var data = links.Values.Get(symbol);
        if ((write ? data.WriteType : data.ResolvedType) is { } cached)
            return cached;
        var deferred = links.DeferredSymbols.Get(symbol);
        var constituents = write ? deferred.WriteConstituents : deferred.Constituents;
        var result = write && constituents.Count == 0 ? await DeferredAsync(symbol, false, cancellation).ConfigureAwait(false)
            : deferred.Parent is UnionType ? await algebra.UnionAsync(constituents, cancellation: cancellation).ConfigureAwait(false)
            : deferred.Parent is IntersectionType ? await algebra.IntersectionAsync(
                constituents,
                cancellation: cancellation).ConfigureAwait(false)
            : throw new InvalidOperationException("Deferred property has no composite parent");
        cancellation.ThrowIfCancellationRequested();
        if (write)
            data.WriteType = result;
        else
            data.ResolvedType = result;
        return result;
    }

    private async ValueTask<Type> InstantiatedAsync(Symbol symbol, bool write, CancellationToken cancellation)
    {
        var data = links.Values.Get(symbol);
        if ((write ? data.WriteType : data.ResolvedType) is { } cached)
            return cached;
        var target = data.Target ?? throw new InvalidOperationException("Instantiated symbol has no target");
        var source = write
            ? await WriteAsync(target, cancellation).ConfigureAwait(false)
            : await GetAsync(target, cancellation).ConfigureAwait(false);
        var result = await instantiation.InstantiateAsync(source, data.Mapper, cancellation: cancellation).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Symbol instantiation returned no type");
        cancellation.ThrowIfCancellationRequested();
        if (write)
            data.WriteType = result;
        else
            data.ResolvedType = result;
        return result;
    }

    private ValueTask<Type> VariableAsync(Symbol symbol, CancellationToken cancellation)
    {
        var data = links.Values.Get(symbol);
        if (data.ResolvedType is { } cached)
            return ValueTask.FromResult(cached);
        return VariableSlowAsync(symbol, data, cancellation);
    }

    private async ValueTask<Type> VariableSlowAsync(Symbol symbol, ValueSymbolLinks data, CancellationToken cancellation)
    {
        Type result;
        if ((symbol.Flags & S.Prototype) != 0)
        {
            var classType = (InterfaceType)await declared.GetAsync(symbols.Parent(symbol)!, cancellation).ConfigureAwait(false);
            int count = classType.AllTypeParameters.Count - (classType.ThisType is null ? 0 : 1);
            result = count == 0
                ? classType
                : context.CreateTypeReference(classType, Enumerable.Repeat<Type>(context.AnyType, count).ToArray());
        }
        else if (symbol == symbols.RequireSymbol)
            result = context.AnyType;
        else
        {
            if (!resolutions.Push(symbol, TypeSystemPropertyName.Type))
                return host.CircularSymbol(symbol);
            bool active = true;
            try
            {
                result = await host.VariableAsync(symbol, !host.ContextSensitiveParameter(symbol), cancellation).ConfigureAwait(false);
                bool resolved = resolutions.Pop();
                active = false;
                if (!resolved)
                    result = host.CircularSymbol(symbol);
            }
            finally
            {
                if (active)
                    resolutions.Pop();
            }
        }
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(result);
        if (data.ResolvedType is null && !host.ContextSensitiveParameter(symbol))
            data.ResolvedType = result;
        return result;
    }

    private async ValueTask<Type> FunctionClassModuleAsync(Symbol symbol, CancellationToken cancellation)
    {
        if ((symbol.Flags & S.Module) != 0 && symbol.ValueDeclaration is ModuleDeclarationNode { Body: null })
            return context.AnyType;
        if ((symbol.Flags & S.ValueModule) != 0 && symbol.ValueDeclaration is SourceFileNode file
            && symbols.Binding(file)?.CommonJSModuleIndicator is not null)
        {
            var target = await targets.ExternalModuleAsync(symbol, false, cancellation).ConfigureAwait(false);
            if (target != symbol)
                return await GetAsync(target!, cancellation).ConfigureAwait(false);
        }
        var type = context.NewObjectType(ObjectFlags.Anonymous, symbol);
        if ((symbol.Flags & S.Class) != 0)
        {
            var baseConstructor = await host.BaseConstructorAsync(
                (InterfaceType)await declared.GetAsync(symbol, cancellation).ConfigureAwait(false),
                cancellation).ConfigureAwait(false);
            var baseVariable = (baseConstructor.Flags & TypeFlags.TypeVariable) != 0 ? baseConstructor
                : (baseConstructor as IntersectionType)?.Types.FirstOrDefault(t => (t.Flags & TypeFlags.TypeVariable) != 0);
            return baseVariable is null
                ? type
                : await algebra.IntersectionAsync([type, baseVariable], cancellation: cancellation).ConfigureAwait(false);
        }
        return context.StrictNullChecks && (symbol.Flags & S.Optional) != 0
            ? await algebra.UnionAsync([type, context.UndefinedOrMissingType], cancellation: cancellation).ConfigureAwait(false) : type;
    }

    private async ValueTask<Type> AliasAsync(Symbol symbol, CancellationToken cancellation)
    {
        var data = links.Values.Get(symbol);
        if (data.ResolvedType is { } cached)
            return cached;
        if (!resolutions.Push(symbol, TypeSystemPropertyName.Type))
            return context.ErrorType;
        bool active = true;
        Type? assigned = null;
        try
        {
            var target = await aliases.ResolveAsync(symbol, cancellation).ConfigureAwait(false);
            var export = await targets.TargetAsync(AliasResolver.Declaration(symbol), false, cancellation).ConfigureAwait(false);
            if (data.ResolvedType is null)
            {
                var result = (await aliases.FlagsAsync(target, cancellation: cancellation).ConfigureAwait(false) & S.Value) != 0
                    ? await GetAsync(target, cancellation).ConfigureAwait(false) : context.ErrorType;
                cancellation.ThrowIfCancellationRequested();
                data.ResolvedType = assigned = result;
            }
            bool resolved = resolutions.Pop();
            active = false;
            if (!resolved)
                host.CircularSymbol(export ?? symbol);
            return data.ResolvedType;
        }
        catch
        {
            if (assigned is not null && data.ResolvedType == assigned)
                data.ResolvedType = null;
            throw;
        }
        finally
        {
            if (active)
                resolutions.Pop();
        }
    }

    private async ValueTask<Type> AccessorAsync(Symbol symbol, bool write, CancellationToken cancellation)
    {
        var data = links.Values.Get(symbol);
        if ((write ? data.WriteType : data.ResolvedType) is { } cached)
            return cached;
        if (!resolutions.Push(symbol, write ? TypeSystemPropertyName.WriteType : TypeSystemPropertyName.Type))
            return context.ErrorType;
        bool active = true;
        try
        {
            var getter = symbol.Declarations.FirstOfType<GetAccessorDeclarationNode>();
            SyntaxNode? setter = symbol.Declarations.FirstOfType<SetAccessorDeclarationNode>();
            var accessor = symbol.Declarations.FirstOfType<PropertyDeclarationNode>(
                n => SemanticSyntax.HasModifier(n, SyntaxKind.AccessorKeyword));
            Type? result;
            if (write)
            {
                setter ??= accessor;
                result = await AnnotationAsync(setter, cancellation).ConfigureAwait(false);
            }
            else
            {
                result = await AnnotationAsync(getter, cancellation).ConfigureAwait(false)
                    ?? await AnnotationAsync(setter, cancellation).ConfigureAwait(false)
                    ?? await AnnotationAsync(accessor, cancellation).ConfigureAwait(false);
                if (result is null && getter?.Body is not null)
                    result = await host.ReturnFromBodyAsync(getter, cancellation).ConfigureAwait(false);
                if (result is null && accessor is not null)
                    result = await host.VariableAsync(symbol, true, cancellation).ConfigureAwait(false);
                if (result is null)
                {
                    if ((setter ?? getter ?? (SyntaxNode?)accessor) is { } missing)
                        host.ImplicitAccessor(symbol, missing);
                    result = context.AnyType;
                }
            }
            bool resolved = resolutions.Pop();
            active = false;
            if (!resolved)
            {
                var annotated = write ? Annotation(setter) is null ? null : setter
                    : new SyntaxNode?[] { getter, setter, accessor }.FirstOrDefault(d => Annotation(d) is not null);
                host.CircularAccessor(symbol, annotated, write ? null : getter);
                result = context.AnyType;
            }
            result ??= await AccessorAsync(symbol, false, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (write)
                return data.WriteType ??= result;
            return data.ResolvedType ??= result;
        }
        finally
        {
            if (active)
                resolutions.Pop();
        }
    }

    private ValueTask<Type?> AnnotationAsync(SyntaxNode? declaration, CancellationToken cancellation)
        => Annotation(declaration) is { } node ? FromNodeAsync(node, cancellation) : ValueTask.FromResult<Type?>(null);

    private async ValueTask<Type?> FromNodeAsync(SyntaxNode node, CancellationToken cancellation)
        => await host.TypeFromNodeAsync(node, cancellation).ConfigureAwait(false);

    internal static SyntaxNode? Annotation(SyntaxNode? declaration) => declaration switch
    {
        GetAccessorDeclarationNode getter => getter.Type,
        PropertyDeclarationNode property => property.Type,
        SetAccessorDeclarationNode { Parameters: { Count: > 0 } parameters } => ((ParameterDeclarationNode)parameters[
            parameters.Count == 2 && parameters[0] is ParameterDeclarationNode { Name: IdentifierNode { Text.Span: var matchedText } } && matchedText.SequenceEqual("this"u8) ? 1 : 0]).Type,
        _ => null
    };
}
