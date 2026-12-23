using TypeScript.Compiler.Text;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Numerics;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Diagnostics;

namespace TypeScript.Compiler.Checking;

/// <summary>Exclusive semantic ownership, canonical types and instantiation caches for one checker.</summary>
public sealed class TypeContext
{
    private uint typeCount, signatureCount;
    internal MappingScratch? MappingScratch;
    private readonly Dictionary<Utf8String, LiteralType> strings = new();
    private readonly Dictionary<double, LiteralType> numbers = [];
    private readonly Dictionary<BigInteger, LiteralType> bigints = [];
    private readonly Dictionary<(Symbol Enum, object Value), LiteralType> enumLiterals = [];
    private readonly TypeCacheMap<UnionType> unions = new();
    private readonly TypeCacheMap2<AccessFlags, IndexedAccessType> indexedAccesses = new();
    private readonly Dictionary<(Type, bool), IndexType> indexes = [];
    private readonly Dictionary<(Type, Type), SubstitutionType> substitutions = [];
    private readonly Dictionary<Symbol, UniqueSymbolType> uniqueSymbols = [];
    internal IEnumerable<UniqueSymbolType> UniqueSymbols => uniqueSymbols.Values;

    public bool StrictNullChecks { get; }
    public bool ExactOptionalPropertyTypes { get; }
    public uint TypeCount => typeCount;
    public uint SignatureCount => signatureCount;
    internal CompilationCapture? Capture { get; private set; }
    internal CompilationTrace.TypeRecorder? TraceRecorder { get; private set; }
    internal void DetachCapture() { Capture = null; TraceRecorder = null; }
    public IntrinsicType AnyType { get; }
    public IntrinsicType AutoType { get; }
    public IntrinsicType WildcardType { get; }
    public IntrinsicType BlockedStringType { get; }
    public IntrinsicType ErrorType { get; }
    public IntrinsicType UnresolvedType { get; }
    public IntrinsicType NonInferrableAnyType { get; }
    public IntrinsicType IntrinsicMarkerType { get; }
    public IntrinsicType UnknownType { get; }
    public IntrinsicType UndefinedType { get; }
    public IntrinsicType UndefinedWideningType { get; }
    public IntrinsicType MissingType { get; }
    public IntrinsicType UndefinedOrMissingType => ExactOptionalPropertyTypes ? MissingType : UndefinedType;
    public IntrinsicType OptionalType { get; }
    public IntrinsicType NullType { get; }
    public IntrinsicType NullWideningType { get; }
    public IntrinsicType StringType { get; }
    public IntrinsicType NumberType { get; }
    public IntrinsicType BigIntType { get; }
    public LiteralType RegularFalseType { get; }
    public LiteralType FalseType { get; }
    public LiteralType RegularTrueType { get; }
    public LiteralType TrueType { get; }
    public Type BooleanType { get; }
    public IntrinsicType ESSymbolType { get; }
    public IntrinsicType VoidType { get; }
    public IntrinsicType NeverType { get; }
    public IntrinsicType SilentNeverType { get; }
    public IntrinsicType ImplicitNeverType { get; }
    public IntrinsicType UnreachableNeverType { get; }
    public IntrinsicType NonPrimitiveType { get; }
    public IntrinsicType UniqueLiteralType { get; }
    public Type StringOrNumberType { get; }
    public Type StringNumberSymbolType { get; }
    public Type NumberOrBigIntType { get; }
    public TemplateLiteralType NumericStringType { get; }
    public Type TemplateConstraintType { get; }
    public ObjectType EmptyObjectType { get; }
    public ObjectType EmptyTypeLiteralType { get; }
    public ObjectType UnknownEmptyObjectType { get; }
    public ObjectType AnyFunctionType { get; }
    public Type UnknownUnionType { get; }
    public ObjectType NoConstraintType { get; }
    public ObjectType CircularConstraintType { get; }
    public ObjectType ResolvingDefaultType { get; }
    public ObjectType EmptyGenericType { get; }

    public TypeContext(bool strictNullChecks = false, bool exactOptionalPropertyTypes = false)
    {
        Capture = CompilationCapture.Current;
        TraceRecorder = Capture?.Register(this);
        using var captured = Capture?.Begin("bind"u8, "createTypeContext"u8, checker: TraceRecorder?.Index);
        StrictNullChecks = strictNullChecks;
        ExactOptionalPropertyTypes = exactOptionalPropertyTypes;
        AnyType = new(this, TypeFlags.Any, Utf8Literals.Any);
        AutoType = new(this, TypeFlags.Any, Utf8Literals.Any, ObjectFlags.NonInferrableType);
        WildcardType = new(this, TypeFlags.Any, Utf8Literals.Any);
        BlockedStringType = new(this, TypeFlags.Any, Utf8Literals.Any);
        ErrorType = new(this, TypeFlags.Any, Utf8Literals.Error);
        UnresolvedType = new(this, TypeFlags.Any, Utf8Literals.UnresolvedKeyword);
        NonInferrableAnyType = new(this, TypeFlags.Any, Utf8Literals.Any, ObjectFlags.ContainsWideningType);
        IntrinsicMarkerType = new(this, TypeFlags.Any, Utf8Literals.Intrinsic);
        UnknownType = new(this, TypeFlags.Unknown, Utf8Literals.Unknown);
        UndefinedType = new(this, TypeFlags.Undefined, Utf8Literals.Undefined);
        UndefinedWideningType = Widening(UndefinedType);
        MissingType = new(this, TypeFlags.Undefined, Utf8Literals.Undefined);
        OptionalType = new(this, TypeFlags.Undefined, Utf8Literals.Undefined);
        NullType = new(this, TypeFlags.Null, Utf8Literals.Null);
        NullWideningType = Widening(NullType);
        StringType = new(this, TypeFlags.String, Utf8Literals.StringKeyword);
        NumberType = new(this, TypeFlags.Number, Utf8Literals.NumberKeyword);
        BigIntType = new(this, TypeFlags.BigInt, Utf8Literals.Bigint);
        RegularFalseType = new(this, TypeFlags.BooleanLiteral, false);
        FalseType = GetFreshLiteralType(RegularFalseType);
        RegularTrueType = new(this, TypeFlags.BooleanLiteral, true);
        TrueType = GetFreshLiteralType(RegularTrueType);
        BooleanType = GetUnionFromSortedTypes([RegularFalseType, RegularTrueType], ObjectFlags.PrimitiveUnion);
        ESSymbolType = new(this, TypeFlags.ESSymbol, Utf8Literals.SymbolKeyword);
        VoidType = new(this, TypeFlags.Void, Utf8Literals.VoidKeyword);
        NeverType = new(this, TypeFlags.Never, Utf8Literals.Never);
        SilentNeverType = new(this, TypeFlags.Never, Utf8Literals.Never, ObjectFlags.NonInferrableType);
        ImplicitNeverType = new(this, TypeFlags.Never, Utf8Literals.Never);
        UnreachableNeverType = new(this, TypeFlags.Never, Utf8Literals.Never);
        NonPrimitiveType = new(this, TypeFlags.NonPrimitive, Utf8Literals.Object);
        StringOrNumberType = GetUnionFromSortedTypes([StringType, NumberType], ObjectFlags.PrimitiveUnion);
        StringNumberSymbolType = GetUnionFromSortedTypes([StringType, NumberType, ESSymbolType], ObjectFlags.PrimitiveUnion);
        NumberOrBigIntType = GetUnionFromSortedTypes([NumberType, BigIntType], ObjectFlags.PrimitiveUnion);
        NumericStringType = NewTemplateLiteralType([Utf8String.Empty, Utf8String.Empty], [NumberType]);
        TemplateConstraintType = GetUnionFromSortedTypes(strictNullChecks
            ? [UndefinedType, NullType, StringType, NumberType, BigIntType, RegularFalseType, RegularTrueType]
            : [StringType, NumberType, BigIntType, RegularFalseType, RegularTrueType], ObjectFlags.PrimitiveUnion);
        UniqueLiteralType = new(this, TypeFlags.Never, Utf8Literals.Never);
        EmptyObjectType = NewObjectType(ObjectFlags.Anonymous | ObjectFlags.MembersResolved);
        EmptyTypeLiteralType = NewObjectType(ObjectFlags.Anonymous | ObjectFlags.MembersResolved,
            new Symbol(SymbolFlags.TypeLiteral | SymbolFlags.Transient, Symbol.InternalType));
        UnknownEmptyObjectType = NewObjectType(ObjectFlags.Anonymous | ObjectFlags.MembersResolved);
        UnknownUnionType = strictNullChecks ? GetUnionFromSortedTypes([UndefinedType, NullType, UnknownEmptyObjectType], 0) : UnknownType;
        EmptyGenericType = NewObjectType(ObjectFlags.Anonymous | ObjectFlags.MembersResolved);
        EmptyGenericType.Instantiations = new();
        AnyFunctionType = NewObjectType(ObjectFlags.Anonymous | ObjectFlags.MembersResolved | ObjectFlags.NonInferrableType);
        NoConstraintType = NewObjectType(ObjectFlags.Anonymous | ObjectFlags.MembersResolved);
        CircularConstraintType = NewObjectType(ObjectFlags.Anonymous | ObjectFlags.MembersResolved);
        ResolvingDefaultType = NewObjectType(ObjectFlags.Anonymous | ObjectFlags.MembersResolved);
        MarkerSuper = NewTypeParameter();
        MarkerSub = NewTypeParameter();
        MarkerSub.Constraint = MarkerSuper;
        VarianceCheckSuper = NewTypeParameter();
        VarianceCheckSub = NewTypeParameter();
        VarianceCheckSub.Constraint = VarianceCheckSuper;
        MarkerOther = NewTypeParameter();
    }

    internal TypeParameter MarkerSuper { get; }
    internal TypeParameter MarkerSub { get; }
    internal TypeParameter VarianceCheckSuper { get; }
    internal TypeParameter VarianceCheckSub { get; }
    internal TypeParameter MarkerOther { get; }

    internal uint NextTypeId() => typeCount = checked(typeCount + 1);

    internal void RequireOwned(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (!ReferenceEquals(type.Context, this))
            throw new ArgumentException("Types from different checker contexts cannot be combined", nameof(type));
    }

    internal void RequireOwned(ReadOnlySpan<Type> types)
    {
        foreach (var type in types)
            RequireOwned(type);
    }

    private IntrinsicType Widening(IntrinsicType type) => StrictNullChecks ? type
        : new(this, type.Flags, type.IntrinsicName, ObjectFlags.ContainsWideningType);

    public LiteralType GetStringLiteralType(Utf8String value)
    {
        if (!strings.TryGetValue(value, out var type))
            strings.Add(value, type = new(this, TypeFlags.StringLiteral, value));
        return type;
    }

    public LiteralType? FindStringLiteralType(Utf8String value) => strings.GetValueOrDefault(value);

    public LiteralType GetNumberLiteralType(double value)
    {
        // Dictionary<double, ...> uses Double.Equals, which canonicalizes NaNs
        // and treats both signed zeros as equal, as required by these caches.
        if (!numbers.TryGetValue(value, out var type))
            numbers.Add(value, type = new(this, TypeFlags.NumberLiteral, value));
        return type;
    }

    public LiteralType? FindNumberLiteralType(double value) => numbers.GetValueOrDefault(value);

    public LiteralType GetBigIntLiteralType(BigInteger value)
    {
        if (!bigints.TryGetValue(value, out var type))
            bigints.Add(value, type = new(this, TypeFlags.BigIntLiteral, value));
        return type;
    }

    public LiteralType GetEnumLiteralType(Utf8String value, Symbol enumSymbol, Symbol member)
        => EnumLiteral(value, TypeFlags.StringLiteral, enumSymbol, member);

    public LiteralType GetEnumLiteralType(double value, Symbol enumSymbol, Symbol member)
        => EnumLiteral(value, TypeFlags.NumberLiteral, enumSymbol, member);

    private LiteralType EnumLiteral(object value, TypeFlags flags, Symbol enumSymbol, Symbol member)
    {
        ArgumentNullException.ThrowIfNull(enumSymbol);
        ArgumentNullException.ThrowIfNull(member);
        if (!enumLiterals.TryGetValue((enumSymbol, value), out var type))
            enumLiterals.Add((enumSymbol, value), type = new(this, flags | TypeFlags.EnumLiteral, value) { Symbol = member });
        return type;
    }

    public LiteralType GetFreshLiteralType(LiteralType type)
    {
        RequireOwned(type);
        if (type.FreshType is null)
        {
            var fresh = new LiteralType(this, type.Flags, type.Value, type) { Symbol = type.Symbol };
            fresh.FreshType = fresh;
            type.FreshType = fresh;
        }
        return type.FreshType;
    }

    internal LiteralType NewComputedEnumType(Symbol symbol) => new(this, TypeFlags.Enum, null) { Symbol = symbol };

    internal UniqueSymbolType GetUniqueSymbolType(Symbol symbol)
    {
        if (!uniqueSymbols.TryGetValue(symbol, out var type))
            uniqueSymbols.Add(symbol, type = new(this, symbol, Utf8String.ConcatMany(Symbol.InternalUnique, symbol.Name, Utf8Literals.At, Utf8String.Format(symbol.Id))));
        return type;
    }

    internal ObjectType NewObjectType(ObjectFlags flags, Symbol? symbol = null) => flags switch
    {
        _ when (flags & ObjectFlags.ClassOrInterface) != 0 => new InterfaceType(this, flags, symbol),
        _ when (flags & ObjectFlags.Tuple) != 0 => new TupleType(this, flags) { Symbol = symbol },
        _ when (flags & ObjectFlags.Reference) != 0 => new TypeReference(this, flags, symbol),
        _ when (flags & ObjectFlags.Mapped) != 0 => new MappedType(this, flags, symbol),
        _ when (flags & ObjectFlags.ReverseMapped) != 0 => new ReverseMappedType(this, flags, symbol),
        _ when (flags & ObjectFlags.EvolvingArray) != 0 => new EvolvingArrayType(this, flags, symbol),
        _ when (flags & ObjectFlags.InstantiationExpressionType) != 0 => new InstantiationExpressionType(this, flags, symbol),
        _ when (flags & ObjectFlags.Anonymous) != 0 => new ObjectType(this, flags, symbol),
        _ => throw new ArgumentOutOfRangeException(nameof(flags), "Unknown object type kind")
    };

    internal TypeParameter NewTypeParameter(Symbol? symbol = null) => new(this, symbol);

    internal TypeReference CreateTypeReference(InterfaceType target, ReadOnlySpan<Type> arguments, ObjectFlags flags = 0)
    {
        RequireOwned(target);
        RequireOwned(arguments);
        var key = arguments.Length == 1 ? new TypeCacheKey(unchecked((int)arguments[0].Id)) : new TypeCacheKey(arguments);
        var cache = target.Instantiations ??= new();
        if (cache.TryGetValue(key, out var existing))
            return (TypeReference)existing;
        var objectFlags = arguments.Length == 1
            ? arguments[0].ObjectFlags & ObjectFlags.PropagatingFlags
            : PropagatingFlags(arguments);
        var result = new TypeReference(this, ObjectFlags.Reference | flags | objectFlags, target.Symbol)
        {
            Target = target,
            ResolvedTypeArguments = arguments.ToArray()
        };
        cache.Add(key, result);
        return result;
    }

    internal TypeReference CreateTypeReferenceOwned(InterfaceType target, Type[] arguments, ObjectFlags flags = 0)
    {
        RequireOwned(target);
        RequireOwned(arguments);
        var key = arguments.Length == 1 ? new TypeCacheKey(unchecked((int)arguments[0].Id)) : new TypeCacheKey(arguments);
        var cache = target.Instantiations ??= new();
        if (cache.TryGetValue(key, out var existing))
            return (TypeReference)existing;
        var objectFlags = arguments.Length == 1
            ? arguments[0].ObjectFlags & ObjectFlags.PropagatingFlags
            : PropagatingFlags(arguments);
        var result = new TypeReference(this, ObjectFlags.Reference | flags | objectFlags, target.Symbol)
        {
            Target = target,
            ResolvedTypeArguments = arguments
        };
        cache.Add(key, result);
        return result;
    }

    internal TypeReference CloneTypeReference(TypeReference source)
    {
        RequireOwned(source);
        return new(this, source.ObjectFlags & ~ObjectFlags.MembersResolved, source.Symbol)
        {
            Target = source.Target,
            ResolvedTypeArguments = source.ResolvedTypeArguments
        };
    }

    internal TypeAlias CreateAlias(Symbol symbol, ReadOnlySpan<Type> arguments)
    {
        RequireOwned(arguments);
        return new(symbol, arguments);
    }

    internal TypeAlias CreateAlias(Symbol symbol, IReadOnlyList<Type> arguments)
    {
        foreach (var argument in arguments)
            RequireOwned(argument);
        return new(symbol, arguments);
    }

    internal TypeAlias CreateAliasOwned(Symbol symbol, Type[] arguments)
    {
        RequireOwned(arguments);
        return new(symbol, arguments, owned: true);
    }

    // This is the canonicalization step after union normalization. It deliberately
    // does not perform subtype, literal, template, or constrained-variable reduction.
    internal Type GetUnionFromSortedTypes(ReadOnlySpan<Type> types, ObjectFlags flags, TypeAlias? alias = null, Type? origin = null)
    {
        RequireOwned(types);
        if (origin is not null)
            RequireOwned(origin);
        if (alias is not null)
            foreach (var argument in alias.TypeArguments)
                RequireOwned(argument);
        if (types.Length == 0)
            return NeverType;
        if (types.Length == 1)
            return types[0];
        var key = TypeCacheKey.Union(types, origin, alias);
        if (unions.TryGetValue(key, out var existing))
            return existing;
        var result = new UnionType(this, flags | PropagatingFlags(types, TypeFlags.Nullable), types) { Alias = alias, Origin = origin };
        if (types.Length == 2 && (types[0].Flags & TypeFlags.BooleanLiteral) != 0 && (types[1].Flags & TypeFlags.BooleanLiteral) != 0)
            result.Flags |= TypeFlags.Boolean;
        unions.Add(key, result);
        return result;
    }

    internal Type GetUnionFromSortedTypesOwned(List<Type> types, ObjectFlags flags, TypeAlias? alias = null, Type? origin = null)
    {
        var span = CollectionsMarshal.AsSpan(types);
        RequireOwned(span);
        if (origin is not null)
            RequireOwned(origin);
        if (alias is not null)
            foreach (var argument in alias.TypeArguments)
                RequireOwned(argument);
        if (span.Length == 0)
            return NeverType;
        if (span.Length == 1)
            return span[0];
        var key = TypeCacheKey.Union(span, origin, alias);
        if (unions.TryGetValue(key, out var existing))
            return existing;
        var result = new UnionType(this, flags | PropagatingFlags(span, TypeFlags.Nullable), types) { Alias = alias, Origin = origin };
        if (span.Length == 2 && (span[0].Flags & TypeFlags.BooleanLiteral) != 0 && (span[1].Flags & TypeFlags.BooleanLiteral) != 0)
            result.Flags |= TypeFlags.Boolean;
        unions.Add(key, result);
        return result;
    }

    internal Type GetUnionFromSortedTypesOwned(Type[] types, ObjectFlags flags, TypeAlias? alias = null, Type? origin = null)
    {
        var span = types.AsSpan();
        RequireOwned(span);
        if (origin is not null)
            RequireOwned(origin);
        if (alias is not null)
            foreach (var argument in alias.TypeArguments)
                RequireOwned(argument);
        if (span.Length == 0)
            return NeverType;
        if (span.Length == 1)
            return span[0];
        var key = TypeCacheKey.Union(span, origin, alias);
        if (unions.TryGetValue(key, out var existing))
            return existing;
        var result = new UnionType(this, flags | PropagatingFlags(span, TypeFlags.Nullable), types, owned: true) { Alias = alias, Origin = origin };
        if (span.Length == 2 && (span[0].Flags & TypeFlags.BooleanLiteral) != 0 && (span[1].Flags & TypeFlags.BooleanLiteral) != 0)
            result.Flags |= TypeFlags.Boolean;
        unions.Add(key, result);
        return result;
    }

    internal UnionType NewUnionType(ReadOnlySpan<Type> types, ObjectFlags flags = 0)
    {
        RequireOwned(types);
        return new(this, flags, types);
    }

    internal UnionType NewUnionTypeOwned(List<Type> types, ObjectFlags flags = 0)
    {
        var span = CollectionsMarshal.AsSpan(types);
        RequireOwned(span);
        return new(this, flags, types);
    }

    internal UnionType NewUnionTypeOwned(Type[] types, ObjectFlags flags = 0)
    {
        var span = types.AsSpan();
        RequireOwned(span);
        return new(this, flags, types, owned: true);
    }

    internal IntersectionType NewIntersectionType(ReadOnlySpan<Type> types, ObjectFlags flags = 0)
    {
        RequireOwned(types);
        return new(this, flags, types);
    }

    internal IntersectionType NewIntersectionTypeOwned(List<Type> types, ObjectFlags flags = 0)
    {
        var span = CollectionsMarshal.AsSpan(types);
        RequireOwned(span);
        return new(this, flags, types);
    }

    internal IntersectionType NewIntersectionTypeOwned(Type[] types, ObjectFlags flags = 0)
    {
        var span = types.AsSpan();
        RequireOwned(span);
        return new(this, flags, types, owned: true);
    }

    internal IndexType GetIndexTypeForGenericType(Type type, IndexFlags flags = 0)
    {
        RequireOwned(type);
        bool stringsOnly = (flags & IndexFlags.StringsOnly) != 0;
        if (!indexes.TryGetValue((type, stringsOnly), out var result))
            indexes.Add((type, stringsOnly), result = new(this, type, flags & IndexFlags.StringsOnly));
        return result;
    }

    internal IndexedAccessType NewIndexedAccessType(Type objectType, Type indexType, AccessFlags flags)
    {
        RequireOwned(objectType);
        RequireOwned(indexType);
        return new(this, objectType, indexType, flags);
    }

    internal IndexedAccessType GetGenericIndexedAccess(Type objectType, Type indexType, AccessFlags flags, TypeAlias? alias = null)
    {
        RequireOwned(objectType);
        RequireOwned(indexType);
        if (alias is not null)
            foreach (var argument in alias.TypeArguments)
                RequireOwned(argument);
        var persistent = flags & AccessFlags.Persistent;
        var key = TypeCacheKey.Instantiation([objectType, indexType], alias, false);
        if (!indexedAccesses.TryGetValue(key, persistent, out var result))
            indexedAccesses.Add(key, persistent, result = new(this, objectType, indexType, persistent) { Alias = alias });
        return result;
    }

    internal TemplateLiteralType NewTemplateLiteralType(ReadOnlySpan<Utf8String> texts, ReadOnlySpan<Type> types)
    {
        RequireOwned(types);
        if (types.Length == 0 || texts.Length != types.Length + 1)
            throw new ArgumentException("Template texts must surround at least one type");
        return new(this, texts, types);
    }

    internal StringMappingType NewStringMappingType(Symbol symbol, Type target)
    {
        RequireOwned(target);
        return new(this, symbol, target);
    }

    internal Type GetSubstitutionType(Type baseType, Type constraint)
    {
        RequireOwned(baseType);
        RequireOwned(constraint);
        if ((constraint.Flags & TypeFlags.AnyOrUnknown) != 0 || constraint == baseType || (baseType.Flags & TypeFlags.Any) != 0)
            return baseType;
        return GetOrCreateSubstitutionType(baseType, constraint);
    }

    internal SubstitutionType GetOrCreateSubstitutionType(Type baseType, Type constraint)
    {
        RequireOwned(baseType);
        RequireOwned(constraint);
        if (!substitutions.TryGetValue((baseType, constraint), out var result))
            substitutions.Add((baseType, constraint), result = new(this, baseType, constraint));
        return result;
    }

    // Signatures are created per declaration, and most carry no type parameters; a shared empty
    // array keeps those off the allocation path instead of one collection per signature.
    private static readonly IReadOnlyList<TypeParameter> EmptyTypeParameters = Array.Empty<TypeParameter>();
    private static readonly IReadOnlyList<Symbol> EmptySignatureParameters = Array.Empty<Symbol>();

    internal Signature NewSignature(SignatureFlags flags, SyntaxNode? declaration, ReadOnlySpan<TypeParameter> typeParameters,
        Symbol? thisParameter, ReadOnlySpan<Symbol> parameters, Type? returnType, TypePredicate? predicate, int minimumArgumentCount)
    {
        foreach (var parameter in typeParameters)
            RequireOwned(parameter);
        if (returnType is not null)
            RequireOwned(returnType);
        if (predicate?.Type is { } predicateType)
            RequireOwned(predicateType);
        return new(this, signatureCount = checked(signatureCount + 1))
        {
            Flags = flags,
            Declaration = declaration,
            TypeParameters = typeParameters.Length == 0 ? EmptyTypeParameters : typeParameters.ToArray(),
            ThisParameter = thisParameter,
            Parameters = parameters.Length == 0 ? EmptySignatureParameters : parameters.ToArray(),
            ResolvedReturnType = returnType,
            ResolvedTypePredicate = predicate,
            MinArgumentCount = minimumArgumentCount
        };
    }

    internal Signature NewSignatureOwned(SignatureFlags flags, SyntaxNode? declaration, TypeParameter[] typeParameters,
        Symbol? thisParameter, Symbol[] parameters, Type? returnType, TypePredicate? predicate, int minimumArgumentCount)
    {
        foreach (var parameter in typeParameters)
            RequireOwned(parameter);
        if (returnType is not null)
            RequireOwned(returnType);
        if (predicate?.Type is { } predicateType)
            RequireOwned(predicateType);
        return new(this, signatureCount = checked(signatureCount + 1))
        {
            Flags = flags,
            Declaration = declaration,
            TypeParameters = typeParameters.Length == 0 ? EmptyTypeParameters : typeParameters,
            ThisParameter = thisParameter,
            Parameters = parameters.Length == 0 ? EmptySignatureParameters : parameters,
            ResolvedReturnType = returnType,
            ResolvedTypePredicate = predicate,
            MinArgumentCount = minimumArgumentCount
        };
    }

    internal IndexInfo NewIndexInfo(Type keyType, Type valueType, bool isReadonly = false, SyntaxNode? declaration = null,
        ReadOnlySpan<SyntaxNode> components = default)
    {
        RequireOwned(keyType);
        RequireOwned(valueType);
        return new(keyType, valueType, isReadonly, declaration, components);
    }

    internal Signature CloneSignature(Signature source)
    {
        if (source.Context != this)
            throw new ArgumentException("Signature belongs to a different checker context", nameof(source));
        var result = NewSignatureOwned(source.Flags & SignatureFlags.PropagatingFlags, source.Declaration,
            source.TypeParameters as TypeParameter[] ?? source.TypeParameters.ToArray(), source.ThisParameter,
            source.Parameters as Symbol[] ?? source.Parameters.ToArray(), null, null, source.MinArgumentCount);
        result.Target = source.Target;
        result.Mapper = source.Mapper;
        result.Composite = source.Composite;
        return result;
    }

    internal static ObjectFlags PropagatingFlags(ReadOnlySpan<Type> types, TypeFlags excludeKinds = 0)
    {
        var flags = ObjectFlags.None;
        foreach (var type in types)
            if ((type.Flags & excludeKinds) == 0)
                flags |= type.ObjectFlags;
        return flags & ObjectFlags.PropagatingFlags;
    }
}

// Keys retain the complete identity sequence: hash collisions cannot alias types.
// Owning context is checked before constructing a key, so local IDs are sufficient.
internal readonly struct TypeCacheKey : IEquatable<TypeCacheKey>
{
    // Keys of up to six ids stay inline: every union, reference and instantiation cache probe
    // constructs one, so a heap array per probe (on cache hits included) was pure garbage.
    // Ids fit in 31 bits (tens of millions max), so inline slots are ints: 40 bytes total
    // instead of 64, which also shrinks every cache table entry by a quarter.
    private const int InlineCapacity = 6;
    private const int StackBuffer = 32;

    private readonly int v0, v1, v2, v3, v4, v5;
    private readonly int[]? overflow;
    private readonly int count;
    private readonly int hash;

    internal TypeCacheKey(ReadOnlySpan<Type> types)
    {
        // The key owns its values below, so the bounded path copies anyway. The stack size must
        // never come from source text: a tuple or union sized by the input overflowed the thread
        // stack at about 200k elements, and STATUS_STACK_OVERFLOW cannot be caught.
        if (types.Length <= StackBuffer)
        {
            Span<int> values = stackalloc int[StackBuffer];
            for (int i = 0; i < types.Length; i++)
                values[i] = unchecked((int)types[i].Id);
            this = new TypeCacheKey(values[..types.Length]);
            return;
        }
        int[] rented = ArrayPool<int>.Shared.Rent(types.Length);
        try
        {
            for (int i = 0; i < types.Length; i++)
                rented[i] = unchecked((int)types[i].Id);
            this = new TypeCacheKey(rented.AsSpan(0, types.Length));
        }
        finally
        {
            ArrayPool<int>.Shared.Return(rented);
        }
    }

    internal TypeCacheKey(int single)
    {
        count = 1;
        uint hash = 2166136261u;
        hash = (hash ^ (uint)single) * 16777619u;
        hash ^= hash >> 16;
        this.hash = (int)hash;
        overflow = null;
        v0 = single;
        v1 = v2 = v3 = v4 = v5 = 0;
    }

    private TypeCacheKey(ReadOnlySpan<int> values)
    {
        count = values.Length;
        hash = Hash(values);
        overflow = values.Length > InlineCapacity ? values.ToArray() : null;
        v0 = values.Length > 0 ? values[0] : 0;
        v1 = values.Length > 1 ? values[1] : 0;
        v2 = values.Length > 2 ? values[2] : 0;
        v3 = values.Length > 3 ? values[3] : 0;
        v4 = values.Length > 4 ? values[4] : 0;
        v5 = values.Length > 5 ? values[5] : 0;
    }

    internal static TypeCacheKey FromList(IReadOnlyList<Type> types)
    {
        int count = types.Count;
        if (count <= StackBuffer)
        {
            Span<int> values = stackalloc int[StackBuffer];
            for (int i = 0; i < count; i++)
                values[i] = unchecked((int)types[i].Id);
            return new TypeCacheKey(values[..count]);
        }
        var rented = new int[count];
        for (int i = 0; i < count; i++)
            rented[i] = unchecked((int)types[i].Id);
        return new TypeCacheKey(rented);
    }

    internal static TypeCacheKey Sequence(ReadOnlySpan<int> values) => new(values);

    internal static TypeCacheKey Union(ReadOnlySpan<Type> types, Type? origin, TypeAlias? alias)
    {
        int length = UnionValueLength(types, origin, alias, suffixLength: 0);
        Span<int> buffer = length <= StackBuffer ? stackalloc int[StackBuffer] : new int[length];
        int count = WriteUnionValues(types, origin, alias, suffixLength: 0, buffer);
        return new(buffer[..count]);
    }

    private static int UnionValueLength(ReadOnlySpan<Type> types, Type? origin, TypeAlias? alias, int suffixLength)
    {
        int typeCount = origin is UnionOrIntersectionType compositeOrigin ? compositeOrigin.Types.Count : types.Length;
        int prefixLength = origin is IndexType ? 2 : 1;
        return prefixLength + typeCount + 1 + (alias is null ? 0 : alias.TypeArguments.Count + 1) + suffixLength;
    }

    // Writes the key values and returns the total length including the caller-filled suffix slots.
    private static int WriteUnionValues(ReadOnlySpan<Type> types, Type? origin, TypeAlias? alias, int suffixLength, Span<int> values)
    {
        int offset = 0;
        switch (origin)
        {
            case null:
                values[offset++] = 0;
                foreach (var type in types)
                    values[offset++] = unchecked((int)type.Id);
                break;
            case UnionOrIntersectionType composite:
                values[offset++] = composite is UnionType ? 1 : 2;
                foreach (var type in composite.TypesSpan)
                    values[offset++] = unchecked((int)type.Id);
                break;
            case IndexType index:
                values[offset++] = 3;
                values[offset++] = unchecked((int)index.Id);
                foreach (var type in types)
                    values[offset++] = unchecked((int)type.Id);
                break;
            default:
                throw new ArgumentException("Invalid union origin", nameof(origin));
        }
        values[offset++] = -1;
        if (alias is not null)
        {
            values[offset++] = unchecked((int)alias.Symbol.Id);
            foreach (var type in alias.TypeArguments)
                values[offset++] = unchecked((int)type.Id);
        }
        return offset + suffixLength;
    }

    internal static TypeCacheKey Instantiation(ReadOnlySpan<Type> types, TypeAlias? alias, bool singleSignature)
    {
        int length = UnionValueLength(types, null, alias, suffixLength: 2);
        Span<int> buffer = length <= StackBuffer ? stackalloc int[StackBuffer] : new int[length];
        int count = WriteUnionValues(types, null, alias, suffixLength: 2, buffer);
        buffer[count - 2] = -2;
        buffer[count - 1] = singleSignature ? 1 : 0;
        return new(buffer[..count]);
    }

    private static int Hash(ReadOnlySpan<int> values)
    {
        uint hash = 2166136261u;
        for (int i = 0; i < values.Length; i++)
        {
            hash ^= (uint)values[i];
            hash *= 16777619u;
        }
        hash ^= hash >> 16;
        return (int)hash;
    }

    internal bool EqualsRef(in TypeCacheKey other) => hash == other.hash && count == other.count
        && (overflow is null
            ? other.overflow is null && v0 == other.v0 && v1 == other.v1 && v2 == other.v2 && v3 == other.v3 && v4 == other.v4 && v5 == other.v5
            : other.overflow is not null && overflow.AsSpan().SequenceEqual(other.overflow));

    public bool Equals(TypeCacheKey other) => EqualsRef(in other);

    public override bool Equals(object? obj) => obj is TypeCacheKey other && Equals(other);

    public override int GetHashCode() => hash;
}
