using TypeScript.Compiler.Text;
using System.Runtime.CompilerServices;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Diagnostics;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Checking;

internal interface IObjectLiteralHost
{
    ValueTask<Type> CheckExpressionAsync(SyntaxNode node, CheckMode mode, CancellationToken cancellation);

    ValueTask<Type> LiteralNameTypeAsync(SyntaxNode name, CancellationToken cancellation);

    ValueTask<Type> TypeFromNodeAsync(SyntaxNode node, CancellationToken cancellation);

    ValueTask<Type> ObjectMethodAsync(MethodDeclarationNode node, CheckMode mode, CancellationToken cancellation);

    ValueTask<bool> CheckLiteralAssignableAsync(Type source, Type target, SyntaxNode node, SyntaxNode expression, CancellationToken cancellation);

    ValueTask<IReadOnlyList<IndexInfo>> IndexesAsync(Type type, CancellationToken cancellation);

    bool ContextSensitive(SyntaxNode node);

    void DeferExpression(SyntaxNode node);

    bool ContextualDeprecationsImpossible(Type type);

    void ExpressionError(SyntaxNode node, DiagnosticCode code);

    ValueTask TypeExpressionErrorAsync(SyntaxNode node, DiagnosticCode code, Type type, CancellationToken cancellation);

    void DuplicateObjectProperty(SyntaxNode node, Utf8String name);

    void SpreadOverride(SyntaxNode node, Symbol property, SyntaxNode spread);

    void LiteralGrammar(SyntaxNode node);
}

internal sealed class ObjectLiterals(TypeContext context, CheckerLinks links, CheckerSymbols symbols, TypeAlgebra algebra,
    TypeViews views, TypeProperties properties, SymbolTypes values, TypeRelations relations, TypePredicates predicates,
    TypeWidening widening, StructuredMembers members, ExpressionContexts contexts, BindingTypes bindings,
    ObjectSpreads spreads, Dictionary<Type, SyntaxNode> patterns, IObjectLiteralHost host)
{
    private readonly Dictionary<Type, Type> regular = [];
    private readonly Dictionary<SyntaxNode, Utf8String?> effectiveNames = new(IdentityKeyComparer<SyntaxNode>.Instance);
    // Scratch for GrammarAsync's duplicate detection, rented LIFO: nested literal checks (computed-name
    // expressions re-enter the checker) each rent their own tracker, and a throw simply skips the
    // return, so the pool self-heals by allocating a fresh one on the next call. The inline slots
    // cover the small literals that dominate real code without hashing or dictionary traffic.
    private readonly Stack<DuplicateSeen> seenScratch = [];

    private sealed class DuplicateSeen
    {
        private Utf8String k0, k1, k2, k3;
        private int v0, v1, v2, v3, count;
        private Dictionary<Utf8String, int>? overflow;

        internal void Reset()
        {
            k0 = k1 = k2 = k3 = default;
            v0 = v1 = v2 = v3 = count = 0;
            if (overflow is { } map)
            {
                // 大对象字面量曾把字典容量撑大；复用时 Dictionary.Clear 会清零整个桶数组。
                if (map.Capacity > 64)
                    overflow = null;
                else if (map.Count != 0)
                    map.Clear();
            }
        }

        internal bool TryGetValue(Utf8String key, out int value)
        {
            if (overflow is not null)
                return overflow.TryGetValue(key, out value);
            if (count > 0 && k0 == key) { value = v0; return true; }
            if (count > 1 && k1 == key) { value = v1; return true; }
            if (count > 2 && k2 == key) { value = v2; return true; }
            if (count > 3 && k3 == key) { value = v3; return true; }
            value = 0;
            return false;
        }

        internal void Set(Utf8String key, int value)
        {
            if (overflow is not null) { overflow[key] = value; return; }
            if (count > 0 && k0 == key) { v0 = value; return; }
            if (count > 1 && k1 == key) { v1 = value; return; }
            if (count > 2 && k2 == key) { v2 = value; return; }
            if (count > 3 && k3 == key) { v3 = value; return; }
            switch (count)
            {
                case 0: k0 = key; v0 = value; count = 1; return;
                case 1: k1 = key; v1 = value; count = 2; return;
                case 2: k2 = key; v2 = value; count = 3; return;
                case 3: k3 = key; v3 = value; count = 4; return;
            }
            var map = overflow = new Dictionary<Utf8String, int>(8, Utf8StringComparer.Ordinal);
            map[k0] = v0; map[k1] = v1; map[k2] = v2; map[k3] = v3; map[key] = value;
            k0 = k1 = k2 = k3 = default;
            v0 = v1 = v2 = v3 = count = 0;
        }
    }


    internal async ValueTask<Type> CheckAsync(
        ObjectLiteralExpressionNode node,
        CheckMode mode = 0,
        CancellationToken cancellation = default)
    {
        Diagnostics.CompilationCapture.ProbeMark allocMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            return await CheckCoreAsync(node, mode, cancellation).ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.ObjectLiteral, allocMark);
        }
    }

    private async ValueTask<Type> CheckCoreAsync(
        ObjectLiteralExpressionNode node,
        CheckMode mode,
        CancellationToken cancellation)
    {
        Symbol? symbol = null;
        if (node.Properties is null or { Count: 0 })
        {
            symbol = symbols.Declaration(node);
            if (symbol?.Exports.Count > 0)
                return await spreads.ObjectAsync(symbol, new(symbol.Exports), [], JsLiteral(node) ? ObjectFlags.JSLiteral : 0,
                    cancellation).ConfigureAwait(false);
        }
        bool destructuring = ReferenceSyntax.AssignmentTarget(node) is not null;
        // A plain literal whose exact property set and primitive literal values match an already
        // resolved object annotation would go through grammar, transient property symbols, a
        // fresh literal type and a relation check only to be accepted. Resolve the contextual
        // type first and answer that case directly; anything else falls through to the full
        // checker with the contextual type already in hand.
        var contextual = await contexts.ApparentAsync(node, cancellation: cancellation).ConfigureAwait(false);
        if (contextual is not null && !destructuring && !patterns.ContainsKey(contextual) && context.TraceRecorder is null
            && (node.Flags & NodeFlags.JavaScriptFile) == 0
            && contextual.GetType() == typeof(ObjectType)
            && TrySimpleContextualLiteral(node, (ObjectType)contextual, cancellation) is { } simple)
        {
            // The only deferred work for an object literal is the contextual @deprecated walk; a
            // target that cannot carry deprecated members needs no deferred entry at all.
            if (!host.ContextualDeprecationsImpossible(simple))
                host.DeferExpression(node);
            return simple;
        }
        host.DeferExpression(node);
        await GrammarAsync(node, destructuring, cancellation).ConfigureAwait(false);
        // The frame is CachedAsync's non-delegate form: this method's own continuation plays the
        // action role, so no closure display class or delegate is created per literal.
        using var frame = await contexts.EnterCachedAsync(node, cancellation).ConfigureAwait(false);
        return await CreateLiteralAsync(node, symbol ?? symbols.Declaration(node), destructuring, mode, contextual, cancellation).ConfigureAwait(false);
    }

    private Type? TrySimpleContextualLiteral(
        ObjectLiteralExpressionNode node,
        ObjectType target,
        CancellationToken cancellation)
    {
        if ((target.ObjectFlags & ObjectFlags.MembersResolved) == 0
            || target.Members is not { } members || target.Properties is not { } targetProperties
            || targetProperties.Count == 0 || target.CallSignatures.Count != 0 || target.ConstructSignatures.Count != 0
            || target.IndexInfos.Count != 0
            || node.Properties is not { Count: > 0 } properties || properties.Count != targetProperties.Count)
            return null;
        // Same order and names as the target's resolved property list: this also proves the
        // literal has no duplicate or excess keys, so the grammar duplicate pass has nothing
        // to report.
        for (int i = 0; i < properties.Count; i++)
        {
            if (properties[i] is not PropertyAssignmentNode { Name: IdentifierNode name, PostfixToken: null } property
                || property is IModifiedNode { Modifiers.Count: > 0 }
                || name.Text != targetProperties[i].Name
                || (targetProperties[i].Flags & SymbolFlags.Property) == 0
                || (targetProperties[i].Flags & SymbolFlags.Optional) != 0)
                return null;
        }
        if (!contexts.TryConstNonGeneric(node, cancellation, out bool isConst))
            return null;
        if (isConst)
            return null;
        for (int i = 0; i < properties.Count; i++)
        {
            var expression = ((PropertyAssignmentNode)properties[i]).Initializer!;
            if (links.Values.TryGet(targetProperties[i]) is not { ResolvedType: { } propertyType })
                return null;
            bool matches = expression switch
            {
                NumericLiteralNode => propertyType == context.NumberType,
                StringLiteralNode or NoSubstitutionTemplateLiteralNode => propertyType == context.StringType,
                BigIntLiteralNode => propertyType == context.BigIntType,
                { Kind: SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword } => propertyType == context.BooleanType,
                _ => false
            };
            if (!matches)
                return null;
            if (expression is NumericLiteralNode or BigIntLiteralNode)
                host.LiteralGrammar(expression);
        }
        return target;
    }

    private async ValueTask<Type> CreateLiteralAsync(
        ObjectLiteralExpressionNode node,
        Symbol? symbol,
        bool destructuring,
        CheckMode mode,
        Type? contextual,
        CancellationToken cancellation)
    {
        // `all` answers spread-override questions and `ordered` feeds index signatures or the
        // spread path; a literal with neither spread nor computed name never reads either one, so
        // both stay unallocated for the common case.
        SymbolTable? all = null;
        // The property count is the table's exact final size unless a spread resets it.
        var table = new SymbolTable(node.Properties!.Count);
        bool needsOrdered = HasSpreadOrComputedName(node);
        List<Symbol>? ordered = needsOrdered ? [] : null;
        Type spreadType = context.EmptyObjectType;
        bool patternContext = contextual is not null && patterns.TryGetValue(contextual, out var pattern)
            && pattern.Kind is SyntaxKind.ObjectBindingPattern or SyntaxKind.ObjectLiteralExpression;
        bool isConst = await contexts.ConstAsync(node, cancellation).ConfigureAwait(false);
        var checkFlags = isConst ? CheckFlags.Readonly : 0;
        var flags = ObjectFlags.FreshLiteral;
        bool computedPattern = false, stringKey = false, numberKey = false, symbolKey = false;
        int offset = 0;
        foreach (var declaration in node.Properties!)
            if (declaration is INamedNode { Name: ComputedPropertyNameNode computed })
                await ComputedAsync(computed, cancellation).ConfigureAwait(false);
        Diagnostics.CompilationCapture.ProbeMark propertyMark = Diagnostics.CompilationCapture.Mark();
        foreach (var declaration in node.Properties)
        {
            cancellation.ThrowIfCancellationRequested();
            var member = symbols.Declaration(declaration);
            var computed = declaration is INamedNode { Name: ComputedPropertyNameNode computedName }
                ? await ComputedAsync(computedName, cancellation).ConfigureAwait(false) : null;
            if (declaration is PropertyAssignmentNode or ShorthandPropertyAssignmentNode or MethodDeclarationNode)
            {
                Diagnostics.CompilationCapture.ProbeMark initMark = Diagnostics.CompilationCapture.Mark();
                var type = declaration is MethodDeclarationNode method
                    ? await host.ObjectMethodAsync(method, mode, cancellation).ConfigureAwait(false)
                    : await PropertyAsync(declaration, destructuring, mode, cancellation).ConfigureAwait(false);
                Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.ObjectPropertyInit, initMark);
                Diagnostics.CompilationCapture.ProbeMark bookMark = Diagnostics.CompilationCapture.Mark();
                flags |= type.ObjectFlags & ObjectFlags.PropagatingFlags;
                var nameType = computed is not null && (computed.Flags & TypeFlags.StringOrNumberLiteralOrUnique) != 0
                    ? computed
                    : null;
                var property = new TransientPropertySymbol(SymbolFlags.Property | SymbolFlags.Transient | member!.Flags,
                    nameType is null ? member.Name : MappedMembers.PropertyName(nameType))
                { CheckFlags = checkFlags | (nameType is not null ? CheckFlags.Late : 0) };
                var data = links.Values.GetOwned(property);
                if (nameType is not null)
                    data.NameType = nameType;
                if (destructuring && DefaultValue(declaration))
                    property.Flags |= SymbolFlags.Optional;
                else if (patternContext && (contextual!.ObjectFlags & ObjectFlags.ObjectLiteralPatternWithComputedProperties) == 0)
                {
                    var implied = await properties.PropertyAsync(
                        contextual,
                        member.Name,
                        cancellation: cancellation).ConfigureAwait(false);
                    if (implied is not null)
                        property.Flags |= implied.Flags & SymbolFlags.Optional;
                    else if (!(await host.IndexesAsync(
                        contextual,
                        cancellation).ConfigureAwait(false)).Any(i => i.KeyType == context.StringType))
                        await host.TypeExpressionErrorAsync(
                            ((INamedNode)declaration).Name!,
                            DiagnosticCode.ObjectLiteralMayOnlySpecifyKnownPropertiesAnd0DoesNotExistInType1,
                            contextual,
                            cancellation).ConfigureAwait(false);
                }
                property.DeclarationList = property.DeclarationList.AddRange(member.Declarations);
                property.Parent = member.Parent;
                property.ValueDeclaration = member.ValueDeclaration;
                data.ResolvedType = type;
                data.Target = member;
                member = property;
                if (all is not null)
                    all[property.Name] = property;
                if (contextual is not null && (mode & CheckMode.Inferential) != 0 && (mode & CheckMode.SkipContextSensitive) == 0
                    && declaration is PropertyAssignmentNode or MethodDeclarationNode && host.ContextSensitive(declaration))
                    contexts.InferenceFor(node)!.IntraExpressionSites.Add(
                        (declaration is PropertyAssignmentNode p ? p.Initializer! : declaration, type));
                Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.ObjectPropertyBook, bookMark);
            }
            else if (declaration is SpreadAssignmentNode spread)
            {
                // The override check compares this spread with the properties collected before
                // it, so materialize the table before the ordered list is reset for the
                // post-spread bookkeeping below.
                if (all is null)
                {
                    all = new();
                    if (ordered is not null)
                        foreach (var property in ordered) all[property.Name] = property;
                }
                if (ordered is { Count: > 0 } orderedBeforeSpread)
                {
                    spreadType = await spreads.GetAsync(
                        spreadType,
                        await CreateLiteralTypeAsync(node, symbol, table, stringKey, numberKey, symbolKey, ordered, offset,
                            flags, contextual, destructuring, computedPattern, isConst, cancellation).ConfigureAwait(false),
                        symbol,
                        flags,
                        isConst,
                        cancellation).ConfigureAwait(false);
                    orderedBeforeSpread.Clear();
                    table = new();
                    stringKey = numberKey = symbolKey = false;
                }
                var type = await views.ReducedAsync(
                    await host.CheckExpressionAsync(
                        spread.Expression!,
                        mode & CheckMode.Inferential,
                        cancellation).ConfigureAwait(false),
                    cancellation).ConfigureAwait(false);
                bool validSpread = await bindings.ValidSpreadAsync(type, cancellation).ConfigureAwait(false);
                if (validSpread)
                {
                    type = await spreads.MergeEmptyAsync(type, isConst, cancellation).ConfigureAwait(false);
                    if (context.StrictNullChecks)
                    {
                        var spreadProperties = await properties.GetAsync(type, cancellation).ConfigureAwait(false);
                        foreach (var right in spreadProperties)
                            if ((right.Flags & SymbolFlags.Optional) == 0 && (right.CheckFlags & CheckFlags.Partial) == 0
                                && all.TryGetValue(right.Name, out var left))
                                host.SpreadOverride(left.ValueDeclaration!, left, spread);
                    }
                    offset = ordered?.Count ?? 0;
                    if (spreadType != context.ErrorType && !((spreadType.Flags & TypeFlags.Any) != 0 && spreadType.Alias is not null))
                        spreadType = await spreads.GetAsync(
                            spreadType,
                            type,
                            symbol,
                            flags,
                            isConst,
                            cancellation).ConfigureAwait(false);
                }
                else
                {
                    host.ExpressionError(spread, DiagnosticCode.SpreadTypesMayOnlyBeCreatedFromObjectTypes);
                    spreadType = context.ErrorType;
                }
                continue;
            }
            else if (declaration is GetAccessorDeclarationNode or SetAccessorDeclarationNode)
                host.DeferExpression(declaration);
            else
                throw new InvalidOperationException("Unexpected object literal member");
            if (computed is not null && (computed.Flags & TypeFlags.StringOrNumberLiteralOrUnique) == 0)
            {
                if (await relations.RelatedAsync(
                    computed,
                    context.StringNumberSymbolType,
                    RelationKind.Assignable,
                    cancellation).ConfigureAwait(false))
                {
                    if (await relations.RelatedAsync(
                        computed,
                        context.NumberType,
                        RelationKind.Assignable,
                        cancellation).ConfigureAwait(false))
                        numberKey = true;
                    else if (await relations.RelatedAsync(
                        computed,
                        context.ESSymbolType,
                        RelationKind.Assignable,
                        cancellation).ConfigureAwait(false))
                        symbolKey = true;
                    else
                        stringKey = true;
                    computedPattern |= destructuring;
                }
            }
            else
                table[member!.Name] = member;
            ordered?.Add(member!);
        }
        Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.ObjectProperty, propertyMark);
        // 形状路径的覆盖面影子统计（仅观察）。适用条件按 plan §16 期 A：无 spread/computed、
        // 全部为属性赋值、存在注解目标、非解构、非 as const。
        if (LiteralShapeProbe.Enabled)
        {
            bool allAssignments = true;
            for (int i = 0; i < node.Properties!.Count && allAssignments; i++)
                allAssignments = node.Properties[i] is PropertyAssignmentNode;
            LiteralShapeProbe.Observe(
                shapeApplicable: allAssignments && !needsOrdered && contextual is not null && !patternContext && !isConst,
                propertyCount: table.Count,
                fitsInline: table.Count <= 8);
        }
        if (spreadType == context.ErrorType || (spreadType.Flags & TypeFlags.Any) != 0 && spreadType.Alias is not null)
            return context.ErrorType;
        if (spreadType != context.EmptyObjectType)
        {
            if (ordered is { Count: > 0 } orderedBeforeSpread)
            {
                spreadType = await spreads.GetAsync(
                    spreadType,
                    await CreateLiteralTypeAsync(node, symbol, table, stringKey, numberKey, symbolKey, ordered, offset,
                        flags, contextual, destructuring, computedPattern, isConst, cancellation).ConfigureAwait(false),
                    symbol,
                    flags,
                    isConst,
                    cancellation).ConfigureAwait(false);
                orderedBeforeSpread.Clear();
                table = new();
                stringKey = numberKey = false;
            }
            return await CreateSpreadResultAsync(spreadType, node, symbol, table, stringKey, numberKey, symbolKey, ordered,
                offset, flags, contextual, destructuring, computedPattern, isConst, cancellation).ConfigureAwait(false);
        }
        return await CreateLiteralTypeAsync(node, symbol, table, stringKey, numberKey, symbolKey, ordered, offset,
            flags, contextual, destructuring, computedPattern, isConst, cancellation).ConfigureAwait(false);
    }

    private async ValueTask<Type> CreateLiteralTypeAsync(
        ObjectLiteralExpressionNode node,
        Symbol? symbol,
        SymbolTable table,
        bool stringKey,
        bool numberKey,
        bool symbolKey,
        List<Symbol>? ordered,
        int offset,
        ObjectFlags flags,
        Type? contextual,
        bool destructuring,
        bool computedPattern,
        bool readOnly,
        CancellationToken cancellation)
    {
        // Index signatures only exist for computed string/number/symbol keys; the common
        // literal has none, so the list is built only when a key kind demands it.
        List<IndexInfo>? indexes = null;
        IReadOnlyList<Symbol> orderedSymbols = ordered is not null ? ordered : Array.Empty<Symbol>();
        if (stringKey)
            (indexes ??= []).Add(await IndexAsync(context.StringType, orderedSymbols.Skip(offset), readOnly, cancellation).ConfigureAwait(false));
        if (numberKey)
            (indexes ??= []).Add(await IndexAsync(context.NumberType, orderedSymbols.Skip(offset), readOnly, cancellation).ConfigureAwait(false));
        if (symbolKey)
            (indexes ??= []).Add(await IndexAsync(context.ESSymbolType, orderedSymbols.Skip(offset), readOnly, cancellation).ConfigureAwait(false));
        Diagnostics.CompilationCapture.ProbeMark typeMark = Diagnostics.CompilationCapture.Mark();
        var result = await spreads.ObjectAsync(
            symbol,
            table,
            indexes ?? (IReadOnlyList<IndexInfo>)Array.Empty<IndexInfo>(),
            flags | ObjectFlags.ObjectLiteral | ObjectFlags.ContainsObjectOrArrayLiteral, cancellation).ConfigureAwait(false);
        Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.ObjectType, typeMark);
        if (contextual is null && JsLiteral(node))
            result.ObjectFlags |= ObjectFlags.JSLiteral;
        if (computedPattern)
            result.ObjectFlags |= ObjectFlags.ObjectLiteralPatternWithComputedProperties;
        if (destructuring)
            patterns[result] = node;
        return result;
    }

    private async ValueTask<Type> CreateSpreadResultAsync(
        Type spreadType,
        ObjectLiteralExpressionNode node,
        Symbol? symbol,
        SymbolTable table,
        bool stringKey,
        bool numberKey,
        bool symbolKey,
        List<Symbol>? ordered,
        int offset,
        ObjectFlags flags,
        Type? contextual,
        bool destructuring,
        bool computedPattern,
        bool readOnly,
        CancellationToken cancellation)
        => (await algebra.MapAsync(spreadType, async part => part == context.EmptyObjectType
            ? await CreateLiteralTypeAsync(node, symbol, table, stringKey, numberKey, symbolKey, ordered, offset,
                flags, contextual, destructuring, computedPattern, readOnly, cancellation).ConfigureAwait(false)
            : part, cancellation: cancellation).ConfigureAwait(false))!;

    internal async ValueTask<Type> PropertyAsync(SyntaxNode node, bool destructuring, CheckMode mode, CancellationToken cancellation)
    {
        SyntaxNode expression = node is PropertyAssignmentNode property ? property.Initializer!
            : !destructuring && ((ShorthandPropertyAssignmentNode)node).ObjectAssignmentInitializer is { } initializer
                ? initializer : ((INamedNode)node).Name!;
        if (node is INamedNode { Name: ComputedPropertyNameNode computed })
            await ComputedAsync(computed, cancellation).ConfigureAwait(false);
        var type = await contexts.MutableAsync(expression, mode, cancellation).ConfigureAwait(false);
        if (node is ITypedNode { Type: { } annotation })
        {
            var target = await host.TypeFromNodeAsync(annotation, cancellation).ConfigureAwait(false);
            await host.CheckLiteralAssignableAsync(type, target, node, expression, cancellation).ConfigureAwait(false);
            return target;
        }
        return type;
    }

    internal async ValueTask<Type> ComputedAsync(ComputedPropertyNameNode node, CancellationToken cancellation = default,
        bool bypassInProgress = false)
    {
        cancellation.ThrowIfCancellationRequested();
        var data = links.TypeNodes.Get(node);
        bool inProgress = data.ResolvedType is { } existing && ReferenceEquals(existing, context.CircularConstraintType);
        if (data.ResolvedType is { } cached && !(bypassInProgress && inProgress))
            return cached;
        bool owner = !(bypassInProgress && inProgress);
        if (owner)
            data.ResolvedType = context.CircularConstraintType;
        try
        {
            if (node.Parent?.Parent is TypeLiteralNode or ClassDeclarationNode or ClassExpressionNode or InterfaceDeclarationNode
                && node.Expression is BinaryExpressionNode { OperatorToken.Kind: SyntaxKind.InKeyword }
                && node.Parent is not GetAccessorDeclarationNode and not SetAccessorDeclarationNode)
                return owner ? data.ResolvedType = context.ErrorType : context.ErrorType;
            var type = await algebra.RegularTypeAsync(
                await host.CheckExpressionAsync(node.Expression!, 0, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
            if (owner)
            {
                data.ResolvedType = type;
                if ((type.Flags & TypeFlags.Nullable) != 0
                    || !await predicates.AssignableAsync(type, TypeFlags.StringLike | TypeFlags.NumberLike | TypeFlags.ESSymbolLike,
                        cancellation: cancellation).ConfigureAwait(false)
                        && !await relations.RelatedAsync(
                            type,
                            context.StringNumberSymbolType,
                            RelationKind.Assignable,
                            cancellation).ConfigureAwait(false))
                    host.ExpressionError(node, DiagnosticCode.AComputedPropertyNameMustBeOfTypeStringNumberSymbolOrAny);
            }
            cancellation.ThrowIfCancellationRequested();
            return type;
        }
        catch
        {
            if (owner)
                data.ResolvedType = null;
            throw;
        }
    }

    private async ValueTask<IndexInfo> IndexAsync(Type key, IEnumerable<Symbol> symbols, bool readOnly, CancellationToken cancellation)
    {
        var types = new List<Type>();
        var components = new List<SyntaxNode>();
        foreach (var symbol in symbols)
        {
            var name = (symbol.Declarations.FirstOrDefault() as INamedNode)?.Name;
            bool symbolName = symbol.Name.Span.StartsWith(Symbol.InternalUnique, StringComparison.Ordinal);
            if (!symbolName && name is ComputedPropertyNameNode computed)
                symbolName = await predicates.AssignableAsync(
                    await ComputedAsync(computed, cancellation).ConfigureAwait(false),
                    TypeFlags.ESSymbol,
                    cancellation: cancellation).ConfigureAwait(false);
            bool include = key == context.StringType ? !symbolName : key == context.ESSymbolType ? symbolName
                : IndexSignatures.NumericName(symbol.Name) || name is ComputedPropertyNameNode number
                    && await predicates.AssignableAsync(await ComputedAsync(number, cancellation).ConfigureAwait(false), TypeFlags.Number,
                        cancellation: cancellation).ConfigureAwait(false);
            if (!include)
                continue;
            types.Add(await values.GetAsync(symbol, cancellation).ConfigureAwait(false));
            if (name is ComputedPropertyNameNode)
                components.Add(symbol.Declarations[0]);
        }
        return context.NewIndexInfo(key, types.Count == 0 ? context.UndefinedType
            : await algebra.UnionAsync(types, UnionReduction.Subtype, cancellation: cancellation).ConfigureAwait(false),
            readOnly,
            components: components.ToArray());
    }

    internal async ValueTask<Type> RegularAsync(Type type, CancellationToken cancellation = default)
    {
        await Task.CompletedTask.ConfigureAwait(RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? ConfigureAwaitOptions.None : ConfigureAwaitOptions.ForceYielding);
        cancellation.ThrowIfCancellationRequested();
        context.RequireOwned(type);
        if ((type.ObjectFlags & (ObjectFlags.ObjectLiteral | ObjectFlags.FreshLiteral)) != (ObjectFlags.ObjectLiteral | ObjectFlags.FreshLiteral))
            return type;
        if (regular.TryGetValue(type, out var cached))
            return cached;
        Diagnostics.CompilationCapture.ProbeMark regularMark = Diagnostics.CompilationCapture.Mark();
        try
        {
            return await RegularCoreAsync(type, cancellation).ConfigureAwait(false);
        }
        finally
        {
            Diagnostics.CompilationCapture.Report(Diagnostics.AllocationProbes.ObjectRegular, regularMark);
        }
    }

    private async ValueTask<Type> RegularCoreAsync(Type type, CancellationToken cancellation)
    {
        var resolved = await members.ResolveAsync((StructuredType)type, cancellation).ConfigureAwait(false);
        var table = new SymbolTable(resolved.Properties!.Count);
        foreach (var property in resolved.Properties!)
        {
            var original = await values.GetAsync(property, cancellation).ConfigureAwait(false);
            var updated = await RegularAsync(original, cancellation).ConfigureAwait(false);
            table[property.Name] = original == updated ? property : widening.WithType(property, updated);
        }
        var result = await spreads.ObjectAsync(type.Symbol, table, resolved.IndexInfos,
            resolved.ObjectFlags & ~ObjectFlags.FreshLiteral, cancellation).ConfigureAwait(false);
        result.CallSignatures = resolved.CallSignatures;
        result.ConstructSignatures = resolved.ConstructSignatures;
        cancellation.ThrowIfCancellationRequested();
        return regular[type] = result;
    }

    private async ValueTask GrammarAsync(ObjectLiteralExpressionNode node, bool destructuring, CancellationToken cancellation)
    {
        var seen = seenScratch.Count > 0 ? seenScratch.Pop() : new DuplicateSeen();
        try
        {
            await GrammarCoreAsync(node, destructuring, seen, cancellation).ConfigureAwait(false);
        }
        finally
        {
            seen.Reset();
            seenScratch.Push(seen);
        }
    }

    private async ValueTask GrammarCoreAsync(ObjectLiteralExpressionNode node, bool destructuring, DuplicateSeen seen, CancellationToken cancellation)
    {
        // Resolving the owning file is only paid when a grammar error is actually reported; clean
        // literals (the common case) used to climb the parent chain on every call.
        bool? grammarErrors = null;
        void Error(SyntaxNode location, DiagnosticCode code)
        {
            grammarErrors ??= SemanticSyntax.Source(node)?.ParseDiagnostics.Count == 0;
            if (grammarErrors.Value)
                host.ExpressionError(location, code);
        }
        foreach (var property in node.Properties!)
        {
            if (property.Kind == SyntaxKind.SpreadAssignment)
            {
                var spread = (SpreadAssignmentNode)property;
                var expression = spread.Expression!;
                while (expression.Kind == SyntaxKind.ParenthesizedExpression)
                    expression = ((ParenthesizedExpressionNode)expression).Expression!;
                if (destructuring && expression.Kind is SyntaxKind.ArrayLiteralExpression or SyntaxKind.ObjectLiteralExpression)
                {
                    Error(spread.Expression!, DiagnosticCode.ARestElementCannotContainABindingPattern);
                    return;
                }
                continue;
            }
            var name = ((INamedNode)property).Name!;
            if (name.Kind == SyntaxKind.ComputedPropertyName
                && ((ComputedPropertyNameNode)name).Expression is BinaryExpressionNode { OperatorToken.Kind: SyntaxKind.CommaToken } comma)
                Error(comma, DiagnosticCode.ACommaExpressionIsNotAllowedInAComputedPropertyName);
            if (!destructuring && property.Kind == SyntaxKind.ShorthandPropertyAssignment
                && ((ShorthandPropertyAssignmentNode)property).ObjectAssignmentInitializer is not null)
            {
                var shorthand = (ShorthandPropertyAssignmentNode)property;
                Error(
                    shorthand.EqualsToken!,
                    DiagnosticCode.DidYouMeanToUseAColonAnCanOnlyFollowAPropertyNameWhenTheContainingObjectLiteralIsPartOfADestructuringPattern);
            }
            if (name.Kind == SyntaxKind.PrivateIdentifier)
                Error(name, DiagnosticCode.PrivateIdentifiersAreNotAllowedOutsideClassBodies);
            if (property is IModifiedNode { Modifiers: { } modifiers })
                foreach (var modifier in modifiers)
                    if (modifier.Kind != SyntaxKind.Decorator
                        && (modifier.Kind != SyntaxKind.AsyncKeyword || property.Kind != SyntaxKind.MethodDeclaration))
                        Error(modifier, DiagnosticCode.X0ModifierCannotBeUsedHere);
            int kind = property.Kind switch
            {
                SyntaxKind.PropertyAssignment or SyntaxKind.ShorthandPropertyAssignment => 1,
                SyntaxKind.MethodDeclaration => 2,
                SyntaxKind.GetAccessor => 4,
                SyntaxKind.SetAccessor => 8,
                _ => throw new InvalidOperationException("Unexpected object member")
            };
            if (kind == 1)
            {
                var postfix = property.Kind == SyntaxKind.PropertyAssignment
                    ? ((PropertyAssignmentNode)property).PostfixToken
                    : ((ShorthandPropertyAssignmentNode)property).PostfixToken;
                if (postfix?.Kind == SyntaxKind.ExclamationToken)
                    Error(postfix, DiagnosticCode.ADefiniteAssignmentAssertionIsNotPermittedInThisContext);
                if (postfix?.Kind == SyntaxKind.QuestionToken)
                    Error(postfix, DiagnosticCode.AnObjectMemberCannotBeDeclaredOptional);
                if (name.Kind == SyntaxKind.NumericLiteral)
                    host.LiteralGrammar(name);
                if (name.Kind == SyntaxKind.BigIntLiteral)
                    host.ExpressionError(name, DiagnosticCode.ABigintLiteralCannotBeUsedAsAPropertyName);
            }
            else if (property.Kind == SyntaxKind.MethodDeclaration && ((MethodDeclarationNode)property).PostfixToken is { } postfix)
                Error(
                    postfix,
                    postfix.Kind == SyntaxKind.QuestionToken
                        ? DiagnosticCode.AnObjectMemberCannotBeDeclaredOptional
                        : DiagnosticCode.ADefiniteAssignmentAssertionIsNotPermittedInThisContext);
            if (destructuring)
                continue;
            Utf8String? text;
            if (context.TraceRecorder is not null)
            {
                // Preserve the observable trace's type materialization for property names.
                if (!effectiveNames.TryGetValue(name, out text))
                {
                    var type = name.Kind == SyntaxKind.ComputedPropertyName
                        ? await host.CheckExpressionAsync(((ComputedPropertyNameNode)name).Expression!, CheckMode.TypeOnly, cancellation).ConfigureAwait(false)
                        : await host.LiteralNameTypeAsync(name, cancellation).ConfigureAwait(false);
                    text = (type.Flags & TypeFlags.StringOrNumberLiteralOrUnique) != 0 ? MappedMembers.PropertyName(type) : (Utf8String?)null;
                    effectiveNames[name] = text;
                }
            }
            else
            {
                switch (name.Kind)
                {
                    case SyntaxKind.Identifier:
                        text = ((IdentifierNode)name).Text;
                        break;
                    case SyntaxKind.StringLiteral:
                        text = ((StringLiteralNode)name).Text;
                        break;
                    case SyntaxKind.NoSubstitutionTemplateLiteral:
                        text = ((NoSubstitutionTemplateLiteralNode)name).Text;
                        break;
                    case SyntaxKind.NumericLiteral:
                        text = ((NumericLiteralNode)name).Text;
                        break;
                    case SyntaxKind.BigIntLiteral:
                        text = ((BigIntLiteralNode)name).Text;
                        break;
                    case SyntaxKind.PrivateIdentifier:
                        text = ((PrivateIdentifierNode)name).Text;
                        break;
                    case SyntaxKind.JsxNamespacedName:
                        text = Utf8String.Concat(((JsxNamespacedNameNode)name).Namespace!.Text, ":"u8,
                            ((JsxNamespacedNameNode)name).Name!.Text);
                        break;
                    default:
                        if (!effectiveNames.TryGetValue(name, out text))
                        {
                            var type = name.Kind == SyntaxKind.ComputedPropertyName
                                ? await host.CheckExpressionAsync(((ComputedPropertyNameNode)name).Expression!, CheckMode.TypeOnly, cancellation).ConfigureAwait(false)
                                : await host.LiteralNameTypeAsync(name, cancellation).ConfigureAwait(false);
                            text = (type.Flags & TypeFlags.StringOrNumberLiteralOrUnique) != 0 ? MappedMembers.PropertyName(type) : (Utf8String?)null;
                            effectiveNames[name] = text;
                        }
                        break;
                }
            }
            if (text is null)
                continue;
            if (!seen.TryGetValue(text.Value, out int old))
                seen.Set(text.Value, kind);
            else if ((kind & old & 2) != 0)
                Error(name, DiagnosticCode.DuplicateIdentifier0);
            else if ((kind & old & 1) != 0)
            {
                if (SemanticSyntax.Source(name)?.ParseDiagnostics.Count == 0)
                    host.DuplicateObjectProperty(name, text.Value);
            }
            else if ((kind & 12) != 0 && (old & 12) != 0)
            {
                if (old != 12 && kind != old)
                    seen.Set(text.Value, kind | old);
                else
                {
                    Error(name, DiagnosticCode.AnObjectLiteralCannotHaveMultipleGetSlashsetAccessorsWithTheSameName);
                    return;
                }
            }
            else
            {
                Error(name, DiagnosticCode.AnObjectLiteralCannotHavePropertyAndAccessorWithTheSameName);
                return;
            }
        }
    }

    /// <summary>True when the literal needs its members in source order (spread or computed name).</summary>
    private static bool HasSpreadOrComputedName(ObjectLiteralExpressionNode node)
    {
        if (node.Properties is not { } properties)
            return false;
        foreach (var property in properties)
            if (property is SpreadAssignmentNode || property is INamedNode { Name: ComputedPropertyNameNode })
                return true;
        return false;
    }

    private static bool JsLiteral(SyntaxNode node) =>
        (node.Flags & NodeFlags.JavaScriptFile) != 0 && SemanticSyntax.Source(node)?.ScriptKind != ScriptKind.JSON;

    internal static bool DefaultValue(SyntaxNode node) => node switch    {
        BindingElementNode element => element.Initializer is not null,
        PropertyAssignmentNode property => DefaultValue(property.Initializer!),
        ShorthandPropertyAssignmentNode property => property.ObjectAssignmentInitializer is not null,
        BinaryExpressionNode binary => binary.OperatorToken!.Kind == SyntaxKind.EqualsToken,
        _ => false
    };
}
