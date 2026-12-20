using System.Text.Json;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Programs;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Text;
using Type = TypeScript.Compiler.Checking.Type;

namespace TypeScript.Compiler.Api;

public sealed partial class ApiSession
{
    private static readonly HashSet<Utf8String> builderMethods =
    [
        "symbolToString"u8, "symbolToEntityName"u8, "symbolToExpression"u8, "symbolToParameterDeclaration"u8,
        "symbolToTypeParameterDeclarations"u8, "typeParameterToDeclaration"u8, "indexInfoToIndexSignatureDeclaration"u8,
        "typePredicateToString"u8, "signatureToString"u8,
    ];

    private async ValueTask<RpcResponse> BuilderRequestAsync(Utf8String method, JsonElement parameters,
        ApiSnapshotData data, ulong project, CompilerProgram program, Checker checker, CancellationToken cancellation)
    {
        async ValueTask<SyntaxNode?> OptionalLocation()
        {
            var location = ApiJson.String(parameters, "location"u8);
            return location.IsEmpty ? null : await data.ResolveNodeAsync(program, location, cancellation).ConfigureAwait(false);
        }
        async ValueTask<Symbol> ResolveSymbolAsync() => await ResolveCheckerSymbolAsync(
            ApiSymbolReference.Read(ApiJson.Get(parameters, "symbol"u8)), data, data.Snapshot.Id, project, program, cancellation).ConfigureAwait(false);
        if (method == "symbolToString"u8)
        {
            var symbol = await ResolveSymbolAsync().ConfigureAwait(false);
            var location = await OptionalLocation().ConfigureAwait(false);
            var meaningValue = ApiJson.Get(parameters, "meaning"u8);
            var meaning = meaningValue.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? SymbolFlags.All : (SymbolFlags)ApiJson.UInt32(meaningValue);
            var flagsValue = ApiJson.Get(parameters, "flags"u8);
            var flags = flagsValue.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? SymbolFormatFlags.AllowAnyNodeKind : (SymbolFormatFlags)ApiJson.UInt32(flagsValue);
            return RpcResponse.String(await checker.GetSymbolDisplayNameAsync(symbol, location, meaning, flags, cancellation).ConfigureAwait(false));
        }
        if (method == "symbolToEntityName"u8 || method == "symbolToExpression"u8)
        {
            var symbol = await ResolveSymbolAsync().ConfigureAwait(false);
            var meaning = (SymbolFlags)ApiJson.UInt32(parameters, "meaning"u8);
            var location = await OptionalLocation().ConfigureAwait(false);
            var flags = (NodeBuilderFlags)ApiJson.UInt32(parameters, "flags"u8);
            var node = method == "symbolToEntityName"u8
                ? await checker.SymbolToEntityNameQueryAsync(symbol, meaning, location, flags, cancellation).ConfigureAwait(false)
                : await checker.SymbolToExpressionQueryAsync(symbol, meaning, location, flags, cancellation).ConfigureAwait(false);
            return await EncodeAsync(node, new(), cancellation).ConfigureAwait(false);
        }
        if (method == "symbolToParameterDeclaration"u8)
        {
            var symbol = await ResolveSymbolAsync().ConfigureAwait(false);
            var location = await OptionalLocation().ConfigureAwait(false);
            var flags = (NodeBuilderFlags)ApiJson.UInt32(parameters, "flags"u8);
            var node = await checker.SymbolToParameterDeclarationQueryAsync(symbol, location, flags, cancellation).ConfigureAwait(false);
            return await EncodeAsync(node, new(), cancellation).ConfigureAwait(false);
        }
        if (method == "symbolToTypeParameterDeclarations"u8)
        {
            var symbol = await ResolveSymbolAsync().ConfigureAwait(false);
            var location = await OptionalLocation().ConfigureAwait(false);
            var flags = (NodeBuilderFlags)ApiJson.UInt32(parameters, "flags"u8);
            var nodes = await checker.SymbolToTypeParameterDeclarationsQueryAsync(symbol, location, flags, cancellation).ConfigureAwait(false);
            if (nodes is null || nodes.Count == 0) return new("[]"u8.ToArray());
            var encoded = new List<byte[]>(nodes.Count);
            foreach (var node in nodes)
            {
                var ast = await AstEncoder.EncodeAsync(node, options: new(), cancellation: cancellation).ConfigureAwait(false);
                encoded.Add(ast.Bytes);
            }
            return RpcResponse.Json(writer =>
            {
                writer.WriteStartArray();
                foreach (var bytes in encoded)
                {
                    writer.WriteStartObject(); writer.WriteBase64String("data"u8, bytes); writer.WriteEndObject();
                }
                writer.WriteEndArray();
            });
        }
        if (method == "typeParameterToDeclaration"u8)
        {
            var parameter = data.Type(project, ApiJson.UInt32(parameters, "type"u8));
            if (parameter is not TypeParameter)
                throw new ApiException("expected a type parameter");
            var location = await OptionalLocation().ConfigureAwait(false);
            var flags = (NodeBuilderFlags)ApiJson.UInt32(parameters, "flags"u8);
            var node = await checker.TypeParameterToDeclarationQueryAsync(parameter, location, flags, cancellation).ConfigureAwait(false);
            return await EncodeAsync(node, new(), cancellation).ConfigureAwait(false);
        }
        if (method == "indexInfoToIndexSignatureDeclaration"u8)
        {
            var keyType = data.Type(project, ApiJson.UInt32(parameters, "keyType"u8));
            var valueType = data.Type(project, ApiJson.UInt32(parameters, "valueType"u8));
            bool isReadonly = ApiJson.Boolean(parameters, "isReadonly"u8);
            var declarationHandle = ApiJson.String(parameters, "declaration"u8);
            var declaration = declarationHandle.IsEmpty ? null : await data.ResolveNodeAsync(program, declarationHandle, cancellation).ConfigureAwait(false);
            if (declaration is not null && (declaration is not IndexSignatureDeclarationNode { Parameters.Count: 1 }))
                throw new ApiException("expected an index signature declaration with one parameter");
            var location = await OptionalLocation().ConfigureAwait(false);
            var flags = (NodeBuilderFlags)ApiJson.UInt32(parameters, "flags"u8);
            var info = new IndexInfo(keyType, valueType, isReadonly, declaration, ReadOnlySpan<SyntaxNode>.Empty);
            var node = await checker.IndexInfoToIndexSignatureDeclarationQueryAsync(info, location, flags, cancellation).ConfigureAwait(false);
            return await EncodeAsync(node, new(), cancellation).ConfigureAwait(false);
        }
        if (method == "typePredicateToString"u8)
        {
            var kind = (TypePredicateKind)ApiJson.Int32(parameters, "kind"u8);
            if (kind is < TypePredicateKind.This or > TypePredicateKind.AssertsIdentifier)
                throw new ApiException("invalid type predicate kind");
            var parameterName = ApiJson.String(parameters, "parameterName"u8);
            if (kind is TypePredicateKind.Identifier or TypePredicateKind.AssertsIdentifier && parameterName.IsEmpty)
                throw new ApiException("identifier type predicate requires a parameter name");
            Type? type = null;
            uint typeId = ApiJson.UInt32(parameters, "type"u8);
            if (typeId != 0) type = data.Type(project, typeId);
            else if (kind is TypePredicateKind.This or TypePredicateKind.Identifier)
                throw new ApiException("non-assertion type predicate requires a type");
            var location = await OptionalLocation().ConfigureAwait(false);
            var flagsValue = ApiJson.Get(parameters, "flags"u8);
            var flags = flagsValue.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? TypeFormatFlags.UseAliasDefinedOutsideCurrentScope : (TypeFormatFlags)ApiJson.UInt32(flagsValue);
            var predicate = new TypePredicate(kind, ApiJson.Int32(parameters, "parameterIndex"u8), parameterName, type);
            return RpcResponse.String(await checker.GetPredicateDisplayAsync(predicate, location, flags, cancellation).ConfigureAwait(false));
        }
        if (method == "signatureToString"u8)
        {
            var signature = data.Signature(project, ApiJson.UInt64(parameters, "signature"u8));
            var location = await OptionalLocation().ConfigureAwait(false);
            var flags = (TypeFormatFlags)ApiJson.UInt32(parameters, "flags"u8);
            return RpcResponse.String(await checker.GetSignatureDisplayAsync(signature, location, flags, cancellation).ConfigureAwait(false));
        }
        throw new InvalidOperationException($"No builder handler for {method}");
    }
}
