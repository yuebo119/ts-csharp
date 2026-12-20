using System.Globalization;
using System.Text.Json;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.LanguageServices;
using TypeScript.Compiler.Projects;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Syntax;
using Type = TypeScript.Compiler.Checking.Type;

namespace TypeScript.Compiler.Api;

public sealed partial class ApiSession
{
    private static readonly HashSet<Utf8String> checkerMethods =
    [
        "getSymbolAtLocation"u8, "getSymbolsAtLocations"u8, "getSymbolOfSourceFile"u8, "getSymbolsOfSourceFiles"u8,
        "getTypeAtLocation"u8, "getTypeAtLocations"u8, "getTypeOfSymbol"u8, "getTypesOfSymbols"u8,
        "getDeclaredTypeOfSymbol"u8, "getNonMissingTypeOfSymbol"u8, "getSignaturesOfType"u8, "getResolvedSignature"u8,
        "getDocumentationComment"u8, "getJsDocTags"u8,
        "getReferencesToSymbolInFile"u8, "getReferencedSymbolsForNode"u8, "getSignatureUsages"u8, "getCompletionsAtPosition"u8,
        "getContextualType"u8, "getContextualTypeForArgument"u8, "getTypeFromTypeNode"u8, "getTypeOfSymbolAtLocation"u8,
        "getReturnTypeOfSignature"u8, "getExportsOfModule"u8, "getAliasedSymbol"u8, "getShorthandAssignmentValueSymbol"u8,
        "getExportSpecifierLocalTargetSymbol"u8,
        "getSymbolAtPosition"u8, "getSymbolsAtPositions"u8, "getTypeAtPosition"u8, "getTypesAtPositions"u8,
        "resolveName"u8, "getSymbolsInScope"u8, "getMembersOfSymbol"u8, "getExportsOfSymbol"u8,
        "getConstantValue"u8, "getSignatureFromDeclaration"u8, "isContextSensitive"u8,
        "typeToString"u8, "typeToTypeNode"u8, "signatureToSignatureDeclaration"u8,
        "getSymbolFlags"u8, "getMergedSymbol"u8, "getRootSymbols"u8, "getSymbolOfNode"u8, "getSymbolOfDeclarationForChecker"u8,
        "getParentOfSymbolForChecker"u8, "isImplementationOfOverload"u8, "getPropertySymbolOfDestructuringAssignment"u8,
        "getAmbientModules"u8, "getPrivateIdentifierPropertyOfType"u8, "getJsxIntrinsicTagNamesAt"u8,
        "isOptionalParameter"u8, "getTypeOfAssignmentPattern"u8, "isValidPropertyAccess"u8,
        "getSymbolsOfParameterPropertyDeclaration"u8, "getNullableType"u8, "getStringLiteralType"u8,
        "getNumberLiteralType"u8, "getBigIntLiteralType"u8, "getTrueType"u8, "getFalseType"u8,
        "symbolToString"u8, "symbolToEntityName"u8, "symbolToExpression"u8, "symbolToParameterDeclaration"u8,
        "symbolToTypeParameterDeclarations"u8, "typeParameterToDeclaration"u8, "indexInfoToIndexSignatureDeclaration"u8,
        "typePredicateToString"u8, "signatureToString"u8, "getProgramStatistics"u8,
    ];
    private static readonly HashSet<Utf8String> typePropertyMethods =
    [
        "getSymbolOfType"u8, "getTargetOfType"u8, "getFreshTypeOfType"u8, "getRegularTypeOfType"u8,
        "getTypesOfType"u8, "getTypeParametersOfType"u8, "getOuterTypeParametersOfType"u8, "getLocalTypeParametersOfType"u8,
        "getThisTypeOfType"u8, "getAliasTypeArgumentsOfType"u8, "getAliasSymbolOfType"u8, "getObjectTypeOfType"u8,
        "getIndexTypeOfType"u8, "getCheckTypeOfType"u8, "getExtendsTypeOfType"u8, "getBaseTypeOfType"u8, "getConstraintOfType"u8,
        "getOriginOfType"u8, "getTypeParameterOfMappedType"u8, "getConstraintTypeOfMappedType"u8, "getNameTypeOfMappedType"u8,
        "getTemplateTypeOfMappedType"u8, "getRootOfConditionalType"u8,
    ];
    private static readonly HashSet<Utf8String> signaturePropertyMethods =
    [
        "getTypeParametersOfSignature"u8, "getParametersOfSignature"u8, "getThisParameterOfSignature"u8, "getTargetOfSignature"u8,
        "getTypeArgumentsForResolvedSignature"u8,
    ];
    private static readonly HashSet<Utf8String> symbolPropertyMethods =
    [
        "getParentOfSymbol"u8, "getMembersOfSymbol"u8, "getExportsOfSymbol"u8, "getExportSymbolOfSymbol"u8,
    ];

    private async ValueTask<RpcResponse?> CheckerRequestAsync(Utf8String method, JsonElement parameters, CancellationToken cancellation)
    {
        if (symbolPropertyMethods.Contains(method))
            return await SymbolPropertyRequestAsync(method, parameters, cancellation).ConfigureAwait(false);
        bool typeProperty = typePropertyMethods.Contains(method), signatureProperty = signaturePropertyMethods.Contains(method);
        if (!typeProperty && !signatureProperty && !checkerMethods.Contains(method) && !typeOperationMethods.Contains(method)
            && !builderMethods.Contains(method)) return null;
        await using var pin = Pin(ApiJson.UInt64(parameters, "snapshot"u8));
        var data = pin.Data;
        ulong project = ApiJson.UInt64(parameters, "project"u8);
        var program = data.Program(project);
        using var request = new ProjectRequest(cancellation);
        using var lease = await data.Project(project).Resource!.Checkers.AcquireAsync(ProjectCheckerLifetime.Api, request);
        var checker = lease.Checker;
        ValueTask<RpcResponse> TypeResult(Type? type) => data.TypeResponseAsync(type, project, checker, cancellation);
        ValueTask<RpcResponse> SymbolResult(Symbol? symbol) => data.SymbolResponseAsync(symbol, project, cancellation);
        ValueTask<RpcResponse> SignatureResult(Signature? signature) => data.SignatureResponseAsync(signature, project, cancellation);
        Type ResolveTypeField(ReadOnlySpan<byte> name) => data.Type(project, ApiJson.UInt32(parameters, name));
        async ValueTask<Symbol> ResolveSymbolAsync() => await ResolveCheckerSymbolAsync(
            ApiSymbolReference.Read(ApiJson.Get(parameters, "symbol"u8)), data, pin.Data.Snapshot.Id, project, program, cancellation).ConfigureAwait(false);

        if (typeProperty)
        {
            var typeId = ApiJson.UInt32(parameters, "objectId"u8);
            var type = data.Type(project, typeId);
            if (method == "getRootOfConditionalType"u8)
                return await ConditionalTypeRootResponseAsync(data, project, checker, type, typeId, cancellation).ConfigureAwait(false);
            if (method == "getSymbolOfType"u8) return await SymbolResult(type.Symbol);
            if (method == "getAliasSymbolOfType"u8) return await SymbolResult(type.Alias?.Symbol);
            if (method == "getTargetOfType"u8) return await TypeResult(type switch
            {
                ObjectType obj => obj.Target, TypeParameter parameter => parameter.Target, IndexType index => index.Target,
                StringMappingType mapping => mapping.Target, _ => throw new InvalidOperationException("Unhandled case in Type.Target")
            });
            if (method == "getFreshTypeOfType"u8) return await TypeResult(type is LiteralType fresh ? fresh.FreshType : null);
            if (method == "getRegularTypeOfType"u8) return await TypeResult(type is LiteralType regular ? regular.RegularType : null);
            if (method == "getOriginOfType"u8) return await TypeResult(type is UnionType union ? union.Origin : null);
            if (method == "getThisTypeOfType"u8) return await TypeResult(((InterfaceType)type).ThisType);
            if (method == "getObjectTypeOfType"u8) return await TypeResult(((IndexedAccessType)type).ObjectType);
            if (method == "getIndexTypeOfType"u8) return await TypeResult(((IndexedAccessType)type).IndexType);
            if (method == "getCheckTypeOfType"u8) return await TypeResult(((ConditionalType)type).CheckType);
            if (method == "getExtendsTypeOfType"u8) return await TypeResult(((ConditionalType)type).ExtendsType);
            if (method == "getBaseTypeOfType"u8) return await TypeResult(((SubstitutionType)type).BaseType);
            if (method == "getConstraintOfType"u8) return await TypeResult(((SubstitutionType)type).Constraint);
            if (method == "getTypeParameterOfMappedType"u8) return await TypeResult(type is MappedType mapped ? mapped.TypeParameter : null);
            if (method == "getConstraintTypeOfMappedType"u8) return await TypeResult(type is MappedType mapped ? mapped.ConstraintType : null);
            if (method == "getNameTypeOfMappedType"u8) return await TypeResult(type is MappedType mapped ? mapped.NameType : null);
            if (method == "getTemplateTypeOfMappedType"u8) return await TypeResult(type is MappedType mapped ? mapped.TemplateType : null);
            if (method == "getTypesOfType"u8)
                return await TypeArrayResult(type switch
                {
                    UnionOrIntersectionType union => union.Types,
                    TemplateLiteralType template => template.Types,
                    _ => null
                }, TypeResult);
            if (method == "getAliasTypeArgumentsOfType"u8)
                return await TypeArrayResult(type.Alias?.TypeArguments, TypeResult);
            var interfaceType = (InterfaceType)type;
            IReadOnlyList<Type>? typeParameters = method == "getOuterTypeParametersOfType"u8
                ? interfaceType.AllTypeParameters.Take(interfaceType.OuterTypeParameterCount).ToArray()
                : method == "getLocalTypeParametersOfType"u8
                    ? interfaceType.AllTypeParameters.SkipLast(1).Skip(interfaceType.OuterTypeParameterCount).ToArray()
                    : interfaceType.AllTypeParameters.SkipLast(1).ToArray();
            return await TypeArrayResult(typeParameters, TypeResult);
        }
        if (signatureProperty)
        {
            var signature = data.Signature(project, ApiJson.UInt64(parameters, "objectId"u8));
            if (method == "getTargetOfSignature"u8) return await SignatureResult(signature.Target);
            if (method == "getThisParameterOfSignature"u8) return await SymbolResult(signature.ThisParameter);
            if (method == "getParametersOfSignature"u8)
                return signature.Parameters.Count == 0 ? new("[]"u8.ToArray()) : await ResponseArrayAsync(signature.Parameters, SymbolResult);
            if (method == "getTypeArgumentsForResolvedSignature"u8)
                return await ResponseArrayAsync(await checker.GetTypeArgumentsForResolvedSignatureQueryAsync(signature, cancellation).ConfigureAwait(false), TypeResult);
            return signature.TypeParameters.Count == 0 ? new("[]"u8.ToArray()) :
                await ResponseArrayAsync<Type>(signature.TypeParameters, TypeResult);
        }

        if (method == "getProgramStatistics"u8)
        {
            int nodeCount = 0, identifierCount = 0, symbolCount = 0;
            foreach (var file in program.SourceFiles)
            {
                nodeCount += file.Syntax.NodeCount;
                identifierCount += CountIdentifiers(file.Syntax);
                symbolCount += file.Binding.SymbolCount;
            }
            symbolCount += 5; // unknown, undefined, arguments, require, globalThis checker singletons
            uint typeCount = checker.Context.TypeCount;
            long instantiationCount = checker.Instantiation.Engine.TotalCount;
            int assignable = checker.Relations.Cache(RelationKind.Assignable).Count;
            int identity = checker.Relations.Cache(RelationKind.Identity).Count;
            int subtype = checker.Relations.Cache(RelationKind.Subtype).Count;
            int strictSubtype = checker.Relations.Cache(RelationKind.StrictSubtype).Count;
            return RpcResponse.Json(writer =>
            {
                writer.WriteStartObject();
                writer.WriteNumber("nodeCount"u8, nodeCount);
                writer.WriteNumber("identifierCount"u8, identifierCount);
                writer.WriteNumber("symbolCount"u8, symbolCount);
                writer.WriteNumber("typeCount"u8, typeCount);
                writer.WriteNumber("instantiationCount"u8, instantiationCount);
                writer.WritePropertyName("relationCacheSizes"u8); writer.WriteStartObject();
                writer.WriteNumber("assignable"u8, assignable);
                writer.WriteNumber("identity"u8, identity);
                writer.WriteNumber("subtype"u8, subtype);
                writer.WriteNumber("strictSubtype"u8, strictSubtype);
                writer.WriteEndObject();
                writer.WriteEndObject();
            });
        }
        if (method == "getDocumentationComment"u8)
            return RpcResponse.String(await new SymbolDocumentation(checker).CommentAsync(await ResolveSymbolAsync().ConfigureAwait(false), cancellation));
        if (method == "getJsDocTags"u8)
        {
            var tags = await SymbolDocumentation.TagsAsync(await ResolveSymbolAsync().ConfigureAwait(false), cancellation);
            return RpcResponse.Json(writer =>
            {
                writer.WriteStartArray();
                foreach (var tag in tags)
                {
                    writer.WriteStartObject(); ApiJson.String(writer, "name"u8, tag.Name);
                    if (!tag.Text.IsEmpty) ApiJson.String(writer, "text"u8, tag.Text); writer.WriteEndObject();
                }
                writer.WriteEndArray();
            });
        }
        if (builderMethods.Contains(method))
            return await BuilderRequestAsync(method, parameters, data, project, program, checker, cancellation).ConfigureAwait(false);
        if (typeOperationMethods.Contains(method))
            return await TypeOperationAsync(method, parameters, data, project, program, checker, cancellation).ConfigureAwait(false);

        ValueTask<SyntaxNode> ResolveNode(JsonElement value) => data.ResolveNodeAsync(program, ApiJson.String(value), cancellation);
        ValueTask<SyntaxNode> Location() => ResolveNode(ApiJson.Get(parameters, "location"u8));
        SourceFileNode Source(JsonElement value) => program.GetFile(Document(value, program))?.Syntax
            ?? throw new ApiException($"source file not found: {(value.ValueKind == JsonValueKind.Object ? ApiJson.String(value, "uri"u8) : ApiJson.String(value))}");
        ValueTask<SyntaxNode> AtPosition(SourceFileNode source, JsonElement position)
        {
            int utf16 = (int)Math.Min(ApiJson.UInt32(position), int.MaxValue);
            int offset = source.Source.PositionMap.Utf16ToUtf8(utf16);
            return SyntaxNavigation.GetTouchingPropertyNameAsync(source, offset, cancellation);
        }
        async ValueTask<SyntaxNode?> OptionalLocation()
        {
            if (!ApiJson.String(parameters, "location"u8).IsEmpty) return await Location().ConfigureAwait(false);
            var file = ApiJson.Get(parameters, "file"u8); var position = ApiJson.Get(parameters, "position"u8);
            return file.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                && position.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? await AtPosition(Source(file), position).ConfigureAwait(false) : null;
        }
        if (method == "getReferencesToSymbolInFile"u8)
        {
            var symbol = await ResolveSymbolAsync().ConfigureAwait(false);
            var nodes = await checker.GetReferencesToSymbolInFileAsync(Source(ApiJson.Get(parameters, "file"u8)), symbol, cancellation);
            List<Utf8String> handles = [];
            foreach (var node in nodes) handles.Add(await data.NodeHandleAsync(node, cancellation).ConfigureAwait(false));
            return RpcResponse.Json(writer => ApiJson.Strings(writer, handles));
        }
        if (method == "getSymbolFlags"u8)
        {
            var symbol = await ResolveSymbolAsync().ConfigureAwait(false);
            var flags = await checker.GetSymbolFlagsAsync(symbol, ApiJson.Boolean(parameters, "excludeTypeOnlyMeanings"u8), cancellation).ConfigureAwait(false);
            return RpcResponse.Json(writer => writer.WriteNumberValue((uint)flags));
        }
        if (method == "getMergedSymbol"u8)
            return await SymbolResult(checker.Symbols.Merger.GetMergedSymbol(await ResolveSymbolAsync().ConfigureAwait(false)));
        if (method == "getRootSymbols"u8)
        {
            var roots = await checker.GetRootSymbolsAsync(await ResolveSymbolAsync().ConfigureAwait(false), cancellation).ConfigureAwait(false);
            return await ResponseArrayAsync(roots, SymbolResult);
        }
        if (method == "getAliasedSymbol"u8)
            return await SymbolResult(await checker.GetAliasedSymbolAsync(await ResolveSymbolAsync().ConfigureAwait(false), cancellation).ConfigureAwait(false));
        if (method == "getSymbolOfNode"u8 || method == "getSymbolOfDeclarationForChecker"u8)
            return await SymbolResult(await checker.GetSymbolOfNodeQueryAsync(await Location().ConfigureAwait(false), cancellation).ConfigureAwait(false));
        if (method == "getParentOfSymbolForChecker"u8)
            return await SymbolResult(await checker.GetParentOfSymbolQueryAsync(await ResolveSymbolAsync().ConfigureAwait(false), cancellation).ConfigureAwait(false));
        if (method == "isImplementationOfOverload"u8)
        {
            var node = await Location().ConfigureAwait(false);
            return RpcResponse.Boolean(await checker.IsImplementationOfOverloadQueryAsync(node, cancellation).ConfigureAwait(false));
        }
        if (method == "getPropertySymbolOfDestructuringAssignment"u8)
            return await SymbolResult(await checker.GetPropertySymbolOfDestructuringAssignmentQueryAsync(await Location().ConfigureAwait(false), cancellation).ConfigureAwait(false));
        if (method == "getAmbientModules"u8)
        {
            var modules = checker.GetAmbientModulesQuery().ToArray();
            if (modules.Length == 0) return new("[]"u8.ToArray());
            Array.Sort(modules, checker.Algebra.Order.CompareSymbols);
            return await ResponseArrayAsync(modules, SymbolResult);
        }
        if (method == "isOptionalParameter"u8)
        {
            var node = await Location().ConfigureAwait(false);
            if (node is not ParameterDeclarationNode)
                throw new ApiException("expected a parameter declaration", true);
            return RpcResponse.Boolean(await checker.IsOptionalParameterQueryAsync(node, cancellation).ConfigureAwait(false));
        }
        if (method == "getTypeOfAssignmentPattern"u8)
        {
            var node = await Location().ConfigureAwait(false);
            if (!IsSupportedAssignmentPattern(node))
                throw new ApiException("expected an object or array assignment pattern in an assignment or for-of initializer", true);
            var type = await checker.GetTypeOfAssignmentPatternQueryAsync(node, cancellation).ConfigureAwait(false);
            return await TypeResult(type);
        }
        if (method == "isValidPropertyAccess"u8)
        {
            var node = await Location().ConfigureAwait(false);
            if (node is not (PropertyAccessExpressionNode or QualifiedNameNode or ImportTypeNode))
                throw new ApiException("expected a property access, qualified name, or import type", true);
            return RpcResponse.Boolean(await checker.IsValidPropertyAccessQueryAsync(node,
                ApiJson.String(parameters, "propertyName"u8), cancellation).ConfigureAwait(false));
        }
        if (method == "getSymbolsOfParameterPropertyDeclaration"u8)
        {
            var node = await Location().ConfigureAwait(false);
            if (node is not ParameterDeclarationNode parameterNode || parameterNode.Parent is not ConstructorDeclarationNode
                || parameterNode.Name is not IdentifierNode identifierName || !IsParameterPropertyDeclaration(parameterNode))
                throw new ApiException("expected a parameter property with an identifier name", true);
            var (parameter, property) = await checker.GetSymbolsOfParameterPropertyDeclarationAsync(
                parameterNode, identifierName.Text, cancellation).ConfigureAwait(false);
            var parameterResponse = await SymbolResult(parameter);
            var propertyResponse = await SymbolResult(property);
            return RpcResponse.Json(writer =>
            {
                writer.WriteStartObject(); writer.WritePropertyName("parameter"u8);
                writer.WriteRawValue(parameterResponse.Data.Span, skipInputValidation: true);
                writer.WritePropertyName("property"u8);
                writer.WriteRawValue(propertyResponse.Data.Span, skipInputValidation: true);
                writer.WriteEndObject();
            });
        }
        if (method == "getPrivateIdentifierPropertyOfType"u8)
        {
            var type = ResolveTypeField("type"u8);
            var name = ApiJson.String(parameters, "name"u8);
            var node = await Location().ConfigureAwait(false);
            return await SymbolResult(await checker.GetPrivateIdentifierPropertyOfTypeQueryAsync(type, name, node, cancellation).ConfigureAwait(false));
        }
        if (method == "getJsxIntrinsicTagNamesAt"u8)
        {
            var node = await Location().ConfigureAwait(false);
            var names = await checker.GetJsxIntrinsicTagNamesQueryAsync(node, cancellation).ConfigureAwait(false);
            return names.Count == 0 ? new("[]"u8.ToArray()) : await ResponseArrayAsync(names, SymbolResult);
        }
        if (method == "getNullableType"u8)
        {
            var type = ResolveTypeField("type"u8);
            var flags = (TypeFlags)ApiJson.Int32(parameters, "flags"u8);
            return await TypeResult(await checker.GetNullableTypeQueryAsync(type, flags, cancellation).ConfigureAwait(false));
        }
        if (method == "getStringLiteralType"u8)
            return await TypeResult(await checker.GetStringLiteralTypeQueryAsync(
                ApiJson.String(parameters, "value"u8), cancellation).ConfigureAwait(false));
        if (method == "getNumberLiteralType"u8)
        {
            double value;
            var raw = ApiJson.Get(parameters, "value"u8);
            if (raw.ValueKind == JsonValueKind.Number && raw.TryGetDouble(out var number)) value = number;
            else if (raw.ValueKind == JsonValueKind.String)
            {
                var text = ApiJson.String(raw);
                value = text == "NaN"u8 ? double.NaN : text == "+Infinity"u8 ? double.PositiveInfinity
                    : text == "-Infinity"u8 ? double.NegativeInfinity : throw new ApiException($"invalid number literal value \"{text}\"", true);
            }
            else throw new ApiException("invalid number literal value", true);
            return await TypeResult(await checker.GetNumberLiteralTypeQueryAsync(value, cancellation).ConfigureAwait(false));
        }
        if (method == "getBigIntLiteralType"u8)
        {
            bool negative = ApiJson.Boolean(parameters, "negative"u8);
            var base10 = ApiJson.String(parameters, "base10Value"u8);
            try { return await TypeResult(await checker.GetBigIntLiteralTypeQueryAsync(negative, base10, cancellation).ConfigureAwait(false)); }
            catch (FormatException) { throw new ApiException($"invalid bigint literal value \"{base10}\"", true); }
        }
        if (method == "getTrueType"u8) return await TypeResult(checker.Context.RegularTrueType);
        if (method == "getFalseType"u8) return await TypeResult(checker.Context.RegularFalseType);
        async ValueTask<RpcResponse> SymbolAt(JsonElement value) => await SymbolResult(await checker.GetSymbolAtLocationAsync(await ResolveNode(value).ConfigureAwait(false), cancellation).ConfigureAwait(false));
        async ValueTask<RpcResponse> TypeAt(JsonElement value) => await TypeResult(await checker.GetTypeAtLocationAsync(await ResolveNode(value).ConfigureAwait(false), cancellation).ConfigureAwait(false));
        async ValueTask<RpcResponse> SourceSymbol(JsonElement value) => await SymbolResult(await checker.GetSymbolAtLocationAsync(Source(value), cancellation).ConfigureAwait(false));
        if (method == "typeToString"u8 || method == "typeToTypeNode"u8 || method == "signatureToSignatureDeclaration"u8)
        {
            var location = ApiJson.String(parameters, "location"u8).IsEmpty ? null : await Location().ConfigureAwait(false);
            int flags = ApiJson.Int32(parameters, "flags"u8);
            if (method == "typeToString"u8) return RpcResponse.String(await checker.GetTypeDisplayAsync(ResolveTypeField("type"u8), location,
                flags == 0 ? TypeFormatFlags.AllowUniqueESSymbolType | TypeFormatFlags.UseAliasDefinedOutsideCurrentScope : (TypeFormatFlags)flags, cancellation));
            var node = method == "typeToTypeNode"u8 ? await checker.TypeToTypeNodeAsync(ResolveTypeField("type"u8), location, (NodeBuilderFlags)flags, cancellation)
                : await checker.SignatureToDeclarationAsync(data.Signature(project, ApiJson.UInt64(parameters, "signature"u8)),
                    (SyntaxKind)ApiJson.Int32(parameters, "kind"u8), location, (NodeBuilderFlags)flags, cancellation);
            return await EncodeAsync(node, new(), cancellation).ConfigureAwait(false);
        }
        if (method == "getSymbolAtPosition"u8 || method == "getSymbolsAtPositions"u8 || method == "getTypeAtPosition"u8 || method == "getTypesAtPositions"u8)
        {
            var source = Source(ApiJson.Get(parameters, "file"u8));
            bool symbols = method == "getSymbolAtPosition"u8 || method == "getSymbolsAtPositions"u8;
            async ValueTask<RpcResponse> QueryPosition(JsonElement position)
            {
                var node = await AtPosition(source, position).ConfigureAwait(false);
                return symbols ? await SymbolResult(await checker.GetSymbolAtLocationAsync(node, cancellation).ConfigureAwait(false))
                    : await TypeResult(await checker.GetTypeAtLocationAsync(node, cancellation).ConfigureAwait(false));
            }
            return method == "getSymbolsAtPositions"u8 || method == "getTypesAtPositions"u8
                ? await ResponseArrayAsync(ApiJson.Array(parameters, "positions"u8), QueryPosition) : await QueryPosition(ApiJson.Get(parameters, "position"u8));
        }
        if (method == "resolveName"u8)
            return await SymbolResult(checker.Symbols.NameResolver(cancellation).Resolve(
                await OptionalLocation().ConfigureAwait(false), ApiJson.String(parameters, "name"u8), (SymbolFlags)ApiJson.UInt32(parameters, "meaning"u8),
                excludeGlobals: ApiJson.Boolean(parameters, "excludeGlobals"u8)));
        if (method == "getSymbolsInScope"u8)
            return await ResponseArrayAsync(await checker.GetSymbolsInScopeAsync(
                await OptionalLocation().ConfigureAwait(false) ?? throw new ApiException("getSymbolsInScope requires a location"),
                (SymbolFlags)ApiJson.UInt32(parameters, "meaning"u8), cancellation), SymbolResult);
        if (method == "getSymbolAtLocation"u8) return await SymbolAt(ApiJson.Get(parameters, "location"u8));
        if (method == "getSymbolsAtLocations"u8) return await ResponseArrayAsync(ApiJson.Array(parameters, "locations"u8), SymbolAt);
        if (method == "getTypeAtLocation"u8) return await TypeAt(ApiJson.Get(parameters, "location"u8));
        if (method == "getTypeAtLocations"u8) return await ResponseArrayAsync(ApiJson.Array(parameters, "locations"u8), TypeAt);
        if (method == "getSymbolOfSourceFile"u8) return await SourceSymbol(ApiJson.Get(parameters, "file"u8));
        if (method == "getSymbolsOfSourceFiles"u8) return await ResponseArrayAsync(ApiJson.Array(parameters, "files"u8), SourceSymbol);
        if (method == "getTypeOfSymbol"u8) return await TypeResult(await checker.Values.GetAsync(await ResolveSymbolAsync().ConfigureAwait(false), cancellation));
        if (method == "getTypesOfSymbols"u8)
        {
            var symbols = ApiJson.Array(parameters, "symbols"u8);
            var results = new List<RpcResponse>(symbols.Length);
            foreach (var value in symbols)
            {
                var reference = ApiSymbolReference.Read(value);
                var symbol = await ResolveCheckerSymbolAsync(reference, data, pin.Data.Snapshot.Id, project, program, cancellation).ConfigureAwait(false);
                results.Add(await TypeResult(await checker.Values.GetAsync(symbol, cancellation).ConfigureAwait(false)));
            }
            return RawArray(results);
        }
        if (method == "getDeclaredTypeOfSymbol"u8) return await TypeResult(await checker.Declared.GetAsync(await ResolveSymbolAsync().ConfigureAwait(false), cancellation));
        if (method == "getNonMissingTypeOfSymbol"u8)
        {
            var symbol = await ResolveSymbolAsync().ConfigureAwait(false);
            return await TypeResult(checker.Values.NonMissing(await checker.Values.GetAsync(symbol, cancellation), (symbol.Flags & SymbolFlags.Optional) != 0));
        }
        if (method == "getSignaturesOfType"u8) return await ResponseArrayAsync(
            await checker.SignaturesAsync(ResolveTypeField("type"u8), ApiJson.Int32(parameters, "kind"u8) != 0, cancellation), SignatureResult);
        if (method == "getResolvedSignature"u8) return await SignatureResult(await checker.GetResolvedSignatureAsync(await Location().ConfigureAwait(false), cancellation));
        if (method == "getReturnTypeOfSignature"u8) return await TypeResult(await checker.GetReturnTypeOfSignatureAsync(
            data.Signature(project, ApiJson.UInt64(parameters, "objectId"u8)), cancellation));
        if (method == "getContextualType"u8) return await TypeResult(await checker.GetContextualTypeAsync(await Location().ConfigureAwait(false), cancellation: cancellation));
        if (method == "getContextualTypeForArgument"u8) return await TypeResult(await checker.GetContextualTypeForArgumentAtIndexAsync(
            await Location().ConfigureAwait(false), ApiJson.Int32(parameters, "index"u8), cancellation));
        if (method == "getTypeFromTypeNode"u8) return await TypeResult(await checker.GetTypeFromTypeNodeAsync(await Location().ConfigureAwait(false), cancellation));
        if (method == "getTypeOfSymbolAtLocation"u8) return await TypeResult(await checker.GetTypeOfSymbolAtLocationAsync(
            await ResolveSymbolAsync().ConfigureAwait(false), await Location().ConfigureAwait(false), cancellation));
        if (method == "isContextSensitive"u8) return RpcResponse.Boolean(checker.ContextSensitive(await Location().ConfigureAwait(false)));
        if (method == "getSignatureFromDeclaration"u8) return await SignatureResult(await checker.Signatures.FromDeclarationAsync(await Location().ConfigureAwait(false), cancellation));
        if (method == "getConstantValue"u8)
        {
            var value = await checker.GetConstantValueForEmitAsync(await Location().ConfigureAwait(false), cancellation);
            return RpcResponse.Json(writer =>
            {
                writer.WriteStartObject(); writer.WriteBoolean("isNumber"u8, value is double);
                writer.WritePropertyName("value"u8); ApiSnapshotData.WriteLiteral(writer, value); writer.WriteEndObject();
            });
        }
        if (method == "getExportsOfModule"u8)
        {
            var exports = (await checker.GetExportsOfModuleAsync(await ResolveSymbolAsync().ConfigureAwait(false), cancellation)).ToArray();
            if (exports.Length == 0) return new("[]"u8.ToArray());
            Array.Sort(exports, checker.Algebra.Order.CompareSymbols);
            return await ResponseArrayAsync(exports, SymbolResult);
        }
        if (method == "getShorthandAssignmentValueSymbol"u8) return await SymbolResult(await checker.GetShorthandAssignmentValueSymbolAsync(await Location().ConfigureAwait(false), cancellation));
        if (method == "getExportSpecifierLocalTargetSymbol"u8) return await SymbolResult(await checker.GetExportSpecifierLocalTargetSymbolAsync(await Location().ConfigureAwait(false), cancellation));
        throw new InvalidOperationException($"No checker handler for {method}");
    }

    private static int CountIdentifiers(SourceFileNode source)
    {
        int count = 0;
        foreach (var node in source.DescendantsAndSelf())
            if (node is IdentifierNode) count++;
        return count;
    }

    private static bool IsParameterPropertyDeclaration(SyntaxNode node) => node is ParameterDeclarationNode { Parent: ConstructorDeclarationNode } parameter
        && parameter.Modifiers?.Any(modifier => modifier.Kind is SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword
            or SyntaxKind.ProtectedKeyword or SyntaxKind.ReadonlyKeyword or SyntaxKind.OverrideKeyword) == true;

    private static bool IsSupportedAssignmentPattern(SyntaxNode node)
    {
        if (node is not (ArrayLiteralExpressionNode or ObjectLiteralExpressionNode)) return false;
        return node.Parent switch
        {
            BinaryExpressionNode { OperatorToken.Kind: SyntaxKind.EqualsToken } binary => binary.Left == node,
            ForInOrOfStatementNode loop when loop.Kind == SyntaxKind.ForOfStatement => loop.Initializer == node,
            PropertyAssignmentNode property => property.Initializer == node && IsSupportedAssignmentPattern(property.Parent!),
            ArrayLiteralExpressionNode array => IsSupportedAssignmentPattern(array),
            _ => false
        };
    }

    private async ValueTask<RpcResponse> ConditionalTypeRootResponseAsync(ApiSnapshotData data, ulong project, Checker checker,
        Type type, uint typeId, CancellationToken cancellation)
    {
        if (type is not ConditionalType conditional)
            throw new ApiException($"type {typeId} is not conditional");
        var root = conditional.Root;
        var checkType = await data.TypeResponseAsync(root.CheckType, project, checker, cancellation).ConfigureAwait(false);
        var extendsType = await data.TypeResponseAsync(root.ExtendsType, project, checker, cancellation).ConfigureAwait(false);
        var infer = await TypeResponsesAsync(root.InferTypeParameters, data, project, checker, cancellation).ConfigureAwait(false);
        var outer = await TypeResponsesAsync(root.OuterTypeParameters, data, project, checker, cancellation).ConfigureAwait(false);
        RpcResponse? aliasSymbol = null;
        var aliasTypes = Array.Empty<RpcResponse>();
        if (root.Alias is { } alias)
        {
            aliasSymbol = await data.SymbolResponseAsync(alias.Symbol, project, cancellation).ConfigureAwait(false);
            aliasTypes = await TypeResponsesAsync(alias.TypeArguments, data, project, checker, cancellation).ConfigureAwait(false);
        }
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("checkType"u8); writer.WriteRawValue(checkType.Data.Span, skipInputValidation: true);
            writer.WritePropertyName("extendsType"u8); writer.WriteRawValue(extendsType.Data.Span, skipInputValidation: true);
            writer.WriteBoolean("isDistributive"u8, root.IsDistributive);
            if (infer.Length > 0) WriteRawArray(writer, "inferTypeParameters"u8, infer);
            if (outer.Length > 0) WriteRawArray(writer, "outerTypeParameters"u8, outer);
            if (aliasSymbol is { } resolvedAliasSymbol)
            {
                writer.WritePropertyName("alias"u8); writer.WriteStartObject();
                writer.WritePropertyName("symbol"u8); writer.WriteRawValue(resolvedAliasSymbol.Data.Span, skipInputValidation: true);
                if (aliasTypes.Length > 0) WriteRawArray(writer, "typeArguments"u8, aliasTypes);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        });
    }

    private static async ValueTask<RpcResponse[]> TypeResponsesAsync(IReadOnlyList<Type>? types, ApiSnapshotData data, ulong project,
        Checker checker, CancellationToken cancellation)
    {
        if (types is null || types.Count == 0) return [];
        var result = new RpcResponse[types.Count];
        for (int i = 0; i < result.Length; i++)
            result[i] = await data.TypeResponseAsync(types[i], project, checker, cancellation).ConfigureAwait(false);
        return result;
    }

    private static void WriteRawArray(Utf8JsonWriter writer, ReadOnlySpan<byte> name, RpcResponse[] responses)
    {
        writer.WriteStartArray(name);
        foreach (var response in responses)
            writer.WriteRawValue(response.Data.Span, skipInputValidation: true);
        writer.WriteEndArray();
    }

    private static RpcResponse RawArray(IReadOnlyList<RpcResponse> responses)
    {
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartArray();
            foreach (var response in responses)
                writer.WriteRawValue(response.Data.Span, skipInputValidation: true);
            writer.WriteEndArray();
        });
    }

    private static async ValueTask<RpcResponse> TypeArrayResult(IReadOnlyList<Type>? types, Func<Type, ValueTask<RpcResponse>> convert)
    {
        if (types is null || types.Count == 0) return new("[]"u8.ToArray());
        return await ResponseArrayAsync(types, convert).ConfigureAwait(false);
    }

    private async ValueTask<RpcResponse?> SymbolPropertyRequestAsync(Utf8String method, JsonElement parameters, CancellationToken cancellation)
    {
        var reference = ApiSymbolReference.Read(ApiJson.Get(parameters, "symbol"u8));
        await using var resolved = await ResolveStoredSymbolReferenceAsync(reference, cancellation).ConfigureAwait(false);
        var symbol = resolved.Symbol;
        ValueTask<RpcResponse> FileResult(Symbol? value) => value is null
            ? ValueTask.FromResult(RpcResponse.Null) : FileSymbolResponseAsync(value, cancellation);
        if (method == "getParentOfSymbol"u8)
            return resolved.Data is null ? await FileResult(symbol.Parent) : await resolved.Data.SymbolResponseAsync(symbol.Parent, resolved.Project, cancellation);
        if (method == "getExportSymbolOfSymbol"u8)
            return resolved.Data is null ? await FileResult(symbol.ExportSymbol) : await resolved.Data.SymbolResponseAsync(symbol.ExportSymbol, resolved.Project, cancellation);
        IReadOnlyDictionary<Utf8String, Symbol> table = method == "getMembersOfSymbol"u8 ? symbol.Members : symbol.Exports;
        if (table.Count == 0) return new("[]"u8.ToArray());
        var symbols = table.Values.ToArray();
        if (resolved.Data is null)
        {
            Array.Sort(symbols, CompareFileSymbols);
            var results = new List<RpcResponse>(symbols.Length);
            foreach (var child in symbols) results.Add(await FileSymbolResponseAsync(child, cancellation).ConfigureAwait(false));
            return RawArray(results);
        }
        using var request = new ProjectRequest(cancellation);
        var program = resolved.Data.Program(resolved.Project);
        using var lease = await resolved.Data.Project(resolved.Project).Resource!.Checkers.AcquireAsync(ProjectCheckerLifetime.Api, request);
        Array.Sort(symbols, lease.Checker.Algebra.Order.CompareSymbols);
        var responses = new List<RpcResponse>(symbols.Length);
        foreach (var child in symbols)
            responses.Add(await resolved.Data.SymbolResponseAsync(child, resolved.Project, cancellation).ConfigureAwait(false));
        return RawArray(responses);
    }

    private static int CompareFileSymbols(Symbol left, Symbol right)
    {
        bool leftHas = left.Declarations.Count != 0, rightHas = right.Declarations.Count != 0;
        if (leftHas != rightHas) return leftHas ? -1 : 1;
        if (leftHas)
        {
            int order = left.Declarations[0].Pos.CompareTo(right.Declarations[0].Pos);
            if (order != 0) return order;
        }
        int nameOrder = left.Name.Span.SequenceCompareTo(right.Name.Span);
        return nameOrder != 0 ? nameOrder : left.Id.CompareTo(right.Id);
    }

    private static async ValueTask<RpcResponse> ResponseArrayAsync<T>(IEnumerable<T> values, Func<T, ValueTask<RpcResponse>> convert)
    {
        var responses = new List<RpcResponse>();
        foreach (var value in values) responses.Add(await convert(value).ConfigureAwait(false));
        return RawArray(responses);
    }
}
