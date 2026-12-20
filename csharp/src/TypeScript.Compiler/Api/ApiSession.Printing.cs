using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using TypeScript.Compiler.Emission;
using TypeScript.Compiler.Ast;
using TypeScript.Compiler.LanguageServices;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Syntax;

namespace TypeScript.Compiler.Api;

public sealed partial class ApiSession
{
    private async ValueTask<RpcResponse> PrintNodeAsync(JsonElement parameters, CancellationToken cancellation)
    {
        List<ApiSourceFileLease> leases = [];
        try
        {
            var originals = await ResolvePrintOriginalsAsync(parameters, leases, cancellation).ConfigureAwait(false);
            var emitContext = new EmitContext();
            var node = DecodeFactoryNode(parameters, cancellation, originals, emitContext);
            var printer = new SyntaxPrinter(new()
            {
                PreserveSourceNewlines = ApiJson.Boolean(parameters, "preserveSourceNewlines"u8),
                NeverAsciiEscape = ApiJson.Boolean(parameters, "neverAsciiEscape"u8),
                TerminateUnterminatedLiterals = ApiJson.Boolean(parameters, "terminateUnterminatedLiterals"u8),
                ParentlessSourceComments = true,
            }, emitContext);
            return RpcResponse.String(printer.Print(node, cancellation: cancellation));
        }
        finally
        {
            foreach (var lease in leases) await lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async ValueTask<Dictionary<int, SyntaxNode>> ResolvePrintOriginalsAsync(JsonElement parameters,
        List<ApiSourceFileLease> leases, CancellationToken cancellation)
    {
        Dictionary<int, SyntaxNode> originals = [];
        var nodesValue = ApiJson.Get(parameters, "originalNodes"u8);
        if (nodesValue.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return originals;
        if (nodesValue.ValueKind != JsonValueKind.Object) throw new ApiException("originalNodes must be an object", true);
        var filesValue = ApiJson.Get(parameters, "originalFiles"u8);
        ApiSourceFileDescriptor[] files = filesValue.ValueKind == JsonValueKind.Array
            ? ApiJson.Array(filesValue).Select(ReadSourceFileDescriptor).ToArray() : [];
        List<(int Index, uint File, uint NodeIndex)> entries = [];
        foreach (var property in nodesValue.EnumerateObject())
        {
            if (property.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;
            if (!int.TryParse(property.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
                throw new ApiException($"invalid original node index \"{property.Name}\"", true);
            uint file = ApiJson.UInt32(property.Value, "file"u8), nodeIndex = ApiJson.UInt32(property.Value, "index"u8);
            if (file >= files.Length)
                throw new ApiException($"original node {index} references file {file} outside of originalFiles");
            entries.Add((index, file, nodeIndex));
        }
        var acquired = new ApiSourceFileLease?[files.Length];
        var attempted = new bool[files.Length];
        foreach (var entry in entries)
        {
            if (!attempted[entry.File])
            {
                attempted[entry.File] = true;
                try { acquired[entry.File] = await AcquireCachedSourceFileAsync(files[entry.File]).ConfigureAwait(false); }
                catch (ApiException) { acquired[entry.File] = null; }
                if (acquired[entry.File] is { } lease) leases.Add(lease);
            }
            if (acquired[entry.File] is not { } sourceLease) continue;
            var table = await AstEncoder.GetNodeIndexTableAsync(sourceLease.Source, cancellation).ConfigureAwait(false);
            if (entry.NodeIndex != 0 && entry.NodeIndex < table.Nodes.Count && table.GetNode(entry.NodeIndex) is { } parsed)
                originals[entry.Index] = parsed;
        }
        return originals;
    }

    private async ValueTask<RpcResponse> FormatNodeForInsertionAsync(JsonElement parameters, CancellationToken cancellation)
    {
        await using var pin = Pin(ApiJson.UInt64(parameters, "snapshot"u8));
        var program = pin.Data.Program(ApiJson.UInt64(parameters, "project"u8));
        var document = ApiJson.Get(parameters, "file"u8);
        var file = program.GetFile(Document(document, program))?.Syntax
            ?? throw new ApiException($"source file not found: {(document.ValueKind == JsonValueKind.Object ? ApiJson.String(document, "uri"u8) : ApiJson.String(document))}");
        var node = DecodeFactoryNode(parameters, cancellation);
        int position = file.Source.PositionMap.Utf16ToUtf8(ApiJson.Int32(parameters, "position"u8));
        return RpcResponse.String(await SourceFormatter.FormatNodeForInsertionAsync(node, file, position,
            pin.Data.Snapshot.UserPreferences.FormatCodeSettings, cancellation).ConfigureAwait(false));
    }

    private static SyntaxNode DecodeFactoryNode(JsonElement parameters, CancellationToken cancellation,
        IReadOnlyDictionary<int, SyntaxNode>? originals = null, EmitContext? emitContext = null)
    {
        var bytes = DecodeBase64(ApiJson.String(parameters, "data"u8));
        if (bytes.Length < AstPacket.HeaderSize) throw new ApiException($"failed to decode AST: data too short for header: {bytes.Length} bytes");
        if (bytes[3] != AstPacket.FormatVersion) throw new ApiException($"failed to decode AST: unsupported protocol version {bytes[3]} (expected {AstPacket.FormatVersion})");
        DecodedAst ast;
        try { ast = AstDecoder.DecodeForPrinting(bytes, cancellation); }
        catch (InvalidDataException error) { throw new ApiException($"failed to decode AST: {error.Message}"); }
        // The API prints factory nodes. The wire decoder's parent links are useful to
        // consumers, but the reference API's factory does not attach them for printing.
        foreach (var node in ast.Index.Nodes) if (node is not null) node.Parent = null;
        if (emitContext is not null)
        {
            for (int index = 1; index < ast.Index.Nodes.Count; index++)
            {
                if (ast.Index.GetNode((uint)index) is not { } decoded) continue;
                if (originals is not null && originals.TryGetValue(index, out var original)
                    && original.Kind == decoded.Kind && decoded is not SourceFileNode && !ReferenceEquals(decoded, original))
                    emitContext.SetOriginal(decoded, original);
            }
            ApplyEmitNodes(parameters, ast, emitContext);
        }
        return ast.Root;
    }

    private static void ApplyEmitNodes(JsonElement parameters, DecodedAst ast, EmitContext emitContext)
    {
        var nodesValue = ApiJson.Get(parameters, "emitNodes"u8);
        if (nodesValue.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return;
        if (nodesValue.ValueKind != JsonValueKind.Object) throw new ApiException("emitNodes must be an object", true);
        int total = 0, used = 0;
        foreach (var property in nodesValue.EnumerateObject())
        {
            total++;
            if (property.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;
            if (!int.TryParse(property.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) || index < 1)
                continue;
            var node = index < ast.Index.Nodes.Count ? ast.Index.GetNode((uint)index) : null;
            if (node is null) continue;
            used++;
            var value = property.Value;
            emitContext.SetFlags(node, (EmitFlags)ApiJson.UInt32(value, "emitFlags"u8));
            var leading = ReadSyntheticComments(value, "leadingComments"u8, index);
            if (leading.Count != 0) emitContext.SetLeadingComments(node, leading);
            var trailing = ReadSyntheticComments(value, "trailingComments"u8, index);
            if (trailing.Count != 0) emitContext.SetTrailingComments(node, trailing);
        }
        if (used != total) throw new ApiException("emitNodes had indices outside of the actual parsed nodes");
    }

    private static List<SyntheticComment> ReadSyntheticComments(JsonElement value, ReadOnlySpan<byte> name, int nodeIndex)
    {
        List<SyntheticComment> comments = [];
        foreach (var item in ApiJson.Array(value, name))
        {
            if (item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;
            int kind = ApiJson.Int32(item, "kind"u8);
            var commentKind = (SyntaxKind)kind;
            if (commentKind is not (SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia))
                throw new ApiException($"invalid synthetic comment kind {kind} for node {nodeIndex}");
            comments.Add(new(commentKind, ApiJson.String(item, "text"u8),
                ApiJson.Boolean(item, "hasTrailingNewLine"u8), ApiJson.Boolean(item, "hasLeadingNewLine"u8)));
        }
        return comments;
    }

    private static byte[] DecodeBase64(Utf8String value)
    {
        byte[] output = new byte[Base64.GetMaxDecodedFromUtf8Length(value.Length)];
        if (Base64.DecodeFromUtf8(value.Span, output, out _, out int written) == OperationStatus.Done
            && !value.Span.ContainsAny(" \t\v\f"u8)) return output.AsSpan(0, written).ToArray();
        // Match the protocol's error byte offset, including CR/LF inside padded input.
        int offset = 0; written = 0;
        while (offset < value.Length)
        {
            uint bits = 0; int digits = 4;
            for (int digit = 0; digit < 4; digit++)
            {
                if (offset == value.Length)
                {
                    if (digit == 0) return output.AsSpan(0, written).ToArray();
                    throw Invalid(offset - digit);
                }
                byte ch = value[offset++];
                int decoded = ch is >= (byte)'A' and <= (byte)'Z' ? ch - 'A' : ch is >= (byte)'a' and <= (byte)'z' ? ch - 'a' + 26
                    : ch is >= (byte)'0' and <= (byte)'9' ? ch - '0' + 52 : ch == '+' ? 62 : ch == '/' ? 63 : -1;
                if (decoded >= 0) { bits |= (uint)decoded << (18 - digit * 6); continue; }
                if (ch is (byte)'\r' or (byte)'\n') { digit--; continue; }
                if (ch != '=' || digit < 2) throw Invalid(offset - 1);
                if (digit == 2)
                {
                    SkipLines();
                    if (offset == value.Length) throw Invalid(offset);
                    if (value[offset] != '=') throw Invalid(offset - 1);
                    offset++;
                }
                SkipLines();
                if (offset < value.Length) throw Invalid(offset);
                digits = digit;
                break;
            }
            output[written++] = (byte)(bits >> 16);
            if (digits >= 3) output[written++] = (byte)(bits >> 8);
            if (digits == 4) output[written++] = (byte)bits;
        }
        return output.AsSpan(0, written).ToArray();
        void SkipLines() { while (offset < value.Length && value[offset] is (byte)'\r' or (byte)'\n') offset++; }
        static ApiException Invalid(int index) => new($"invalid base64 data: illegal base64 data at input byte {index}");
    }
}
