using System.Globalization;
using System.Numerics;
using System.Text.Json;
using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using TypeScript.Compiler.Configuration;
using TypeScript.Compiler.Protocol;
using TypeScript.Compiler.Text;
using Type = TypeScript.Compiler.Checking.Type;

namespace TypeScript.Compiler.Api;

internal sealed partial class ApiSnapshotData
{
    internal static void WriteCompactSymbolReference(Utf8JsonWriter writer, Symbol? symbol)
    {
        if (symbol is null) return;
        writer.WriteStartObject();
        writer.WriteNumber("id"u8, symbol.Id);
        if (SymbolOwnerFile(symbol) is { } file)
            ApiJson.String(writer, "file"u8, Utf8String.Format(file.NodeId));
        writer.WriteEndObject();
    }

    private static Utf8String EscapeAllInternalSymbolNames(Utf8String name)
    {
        if (!name.Contains(0xFE)) return name;
        var builder = new Utf8StringBuilder(name.Length + 8);
        foreach (byte value in name.Span)
            if (value == 0xFE) builder.Append("__"u8);
            else builder.Append(value);
        return Utf8String.FromBuilder(builder);
    }

    internal async ValueTask<RpcResponse> SymbolResponseAsync(Symbol? symbol, ulong project, CancellationToken cancellation)
    {
        if (symbol is null) return RpcResponse.Null;
        var ownerFile = SymbolOwnerFile(symbol);
        ApiSourceFileDescriptor? descriptor = null;
        ulong id;
        ulong canonicalProject = project;
        if (ownerFile is not null)
        {
            descriptor = Owner.CreateDescriptor(ownerFile);
            Owner.RegisterSourceFile(ownerFile);
            id = (ulong)symbol.Id;
        }
        else
            (id, canonicalProject) = Register(symbol, project);
        var declarations = new List<Utf8String>(symbol.Declarations.Count);
        foreach (var declaration in symbol.Declarations)
            declarations.Add(await NodeHandleAsync(declaration, cancellation).ConfigureAwait(false));
        var value = symbol.ValueDeclaration is { } node ? await NodeHandleAsync(node, cancellation).ConfigureAwait(false) : default;
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("reference"u8);
            writer.WriteStartObject();
            if (ownerFile is not null)
            {
                writer.WriteNumber("kind"u8, 0);
                writer.WritePropertyName("file"u8);
                ApiSession.WriteSourceFileDescriptor(writer, descriptor!.Value);
            }
            else
            {
                writer.WriteNumber("kind"u8, 1);
                writer.WriteNumber("snapshot"u8, Snapshot.Id);
                writer.WriteNumber("project"u8, canonicalProject);
            }
            writer.WriteNumber("id"u8, id);
            writer.WriteEndObject();
            ApiJson.String(writer, "name"u8, Binding.Symbol.EscapeName(symbol.Name));
            writer.WriteNumber("flags"u8, (uint)symbol.Flags);
            if (symbol.CheckFlags != 0) writer.WriteNumber("checkFlags"u8, (uint)symbol.CheckFlags);
            if (declarations.Count > 0) ApiJson.Strings(writer, "declarations"u8, declarations);
            if (!value.IsEmpty) ApiJson.String(writer, "valueDeclaration"u8, value);
            if (symbol.Parent is { } parent)
            {
                writer.WritePropertyName("parent"u8);
                WriteCompactSymbolReference(writer, parent);
            }
            if (symbol.ExportSymbol is { } export)
            {
                writer.WritePropertyName("exportSymbol"u8);
                WriteCompactSymbolReference(writer, export);
            }
            writer.WriteEndObject();
        });
    }

    internal ValueTask<RpcResponse> TypeResponseAsync(Type? type, ulong project, CancellationToken cancellation) =>
        TypeResponseAsync(type, project, null, cancellation);

    internal async ValueTask<RpcResponse> TypeResponseAsync(Type? type, ulong project, Checker? checker, CancellationToken cancellation)
    {
        if (type is null) return RpcResponse.Null;
        uint id = Register(type, project);
        if (type is MappedType mapped && checker is not null)
        {
            await checker.Instantiation.Mapped.ParameterAsync(mapped, cancellation).ConfigureAwait(false);
            await checker.Instantiation.Mapped.ConstraintAsync(mapped, cancellation).ConfigureAwait(false);
            await checker.Instantiation.Mapped.NameAsync(mapped, cancellation).ConfigureAwait(false);
            await checker.Instantiation.Mapped.TemplateAsync(mapped, cancellation).ConfigureAwait(false);
        }
        Utf8String? conditionalRootNode = type is ConditionalType conditional
            ? await NodeHandleAsync(conditional.Root.Node, cancellation).ConfigureAwait(false) : null;
        uint mappedTypeParameter = 0, mappedConstraint = 0, mappedName = 0, mappedTemplate = 0;
        if (type is MappedType mappedType)
        {
            if (mappedType.TypeParameter is { } typeParameter) mappedTypeParameter = Register(typeParameter, project);
            if (mappedType.ConstraintType is { } constraintType) mappedConstraint = Register(constraintType, project);
            if (mappedType.NameType is { } nameType) mappedName = Register(nameType, project);
            if (mappedType.TemplateType is { } templateType) mappedTemplate = Register(templateType, project);
        }
        Utf8String[]? labels = null;
        if (type is TupleType tuple && ReferenceEquals(tuple.Target, tuple)
            && tuple.ElementInfos.Any(element => element.LabeledDeclaration is not null))
        {
            labels = new Utf8String[tuple.ElementInfos.Count];
            for (int i = 0; i < labels.Length; i++)
                if (tuple.ElementInfos[i].LabeledDeclaration is { } declaration)
                    labels[i] = await NodeHandleAsync(declaration, cancellation).ConfigureAwait(false);
        }
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("id"u8, id);
            writer.WriteNumber("flags"u8, (uint)type.Flags);
            var flags = type.Flags;
            if ((flags & TypeFlags.Freshable) != 0 && type is LiteralType literal)
            {
                if ((flags & TypeFlags.Literal) != 0 && literal.Value is not null)
                {
                    writer.WritePropertyName("value"u8);
                    WriteLiteral(writer, literal.Value);
                }
                if (literal.FreshType is { } fresh) writer.WriteNumber("freshType"u8, fresh.Id);
                if (literal.RegularType is { } regular) writer.WriteNumber("regularType"u8, regular.Id);
            }
            else if ((flags & TypeFlags.Object) != 0 && type is ObjectType obj)
            {
                uint objectFlags = (uint)(obj.ObjectFlags & ~ObjectFlags.UnresolvedMembers);
                if (objectFlags != 0) writer.WriteNumber("objectFlags"u8, objectFlags);
                bool isTupleType = type is TypeReference { Target: TupleType };
                if (isTupleType) writer.WriteBoolean("isTupleType"u8, true);
                if ((obj.ObjectFlags & ObjectFlags.Reference) != 0)
                {
                    if (type is TupleType target && ReferenceEquals(target.Target, target))
                    {
                        if (target.ElementInfos.Count > 0)
                        {
                            writer.WriteStartArray("elementFlags"u8);
                            foreach (var element in target.ElementInfos) writer.WriteNumberValue((uint)element.Flags);
                            writer.WriteEndArray();
                        }
                        writer.WriteNumber("fixedLength"u8, target.FixedLength);
                        writer.WriteBoolean("readonly"u8, target.IsReadonly);
                        if (labels is not null) ApiJson.Strings(writer, "labeledElementDeclarations"u8, labels);
                    }
                    if (obj.Target is { } targetType) writer.WriteNumber("target"u8, targetType.Id);
                }
                if ((obj.ObjectFlags & ObjectFlags.ClassOrInterface) != 0 && obj is InterfaceType iface)
                {
                    WriteTypes(writer, "typeParameters"u8, iface.AllTypeParameters.SkipLast(1));
                    WriteTypes(writer, "outerTypeParameters"u8, iface.AllTypeParameters.Take(iface.OuterTypeParameterCount));
                    WriteTypes(writer, "localTypeParameters"u8, iface.AllTypeParameters.SkipLast(1).Skip(iface.OuterTypeParameterCount));
                    if (iface.ThisType is { } thisType) writer.WriteNumber("thisType"u8, thisType.Id);
                }
                if ((obj.ObjectFlags & ObjectFlags.Mapped) != 0 && obj is MappedType)
                {
                    if (mappedTypeParameter != 0) writer.WriteNumber("typeParameter"u8, mappedTypeParameter);
                    if (mappedConstraint != 0) writer.WriteNumber("constraintType"u8, mappedConstraint);
                    if (mappedName != 0) writer.WriteNumber("nameType"u8, mappedName);
                    if (mappedTemplate != 0) writer.WriteNumber("templateType"u8, mappedTemplate);
                }
            }
            else if ((flags & TypeFlags.UniqueESSymbol) != 0 && type is UniqueSymbolType unique)
                ApiJson.String(writer, "escapedName"u8, EscapeAllInternalSymbolNames(unique.Name));
            else if ((flags & TypeFlags.UnionOrIntersection) != 0)
            {
                if ((flags & TypeFlags.Union) != 0 && type is UnionType { Origin: { } origin })
                    writer.WriteNumber("origin"u8, origin.Id);
            }
            else if ((flags & TypeFlags.Index) != 0 && type is IndexType index)
                writer.WriteNumber("target"u8, index.Target.Id);
            else if ((flags & TypeFlags.IndexedAccess) != 0 && type is IndexedAccessType indexed)
            {
                writer.WriteNumber("objectType"u8, indexed.ObjectType.Id);
                writer.WriteNumber("indexType"u8, indexed.IndexType.Id);
            }
            else if ((flags & TypeFlags.Conditional) != 0 && type is ConditionalType conditionalType)
            {
                writer.WriteNumber("checkType"u8, conditionalType.CheckType.Id);
                writer.WriteNumber("extendsType"u8, conditionalType.ExtendsType.Id);
            }
            else if ((flags & TypeFlags.Substitution) != 0 && type is SubstitutionType substitution)
            {
                writer.WriteNumber("baseType"u8, substitution.BaseType.Id);
                writer.WriteNumber("substConstraint"u8, substitution.Constraint.Id);
            }
            else if ((flags & TypeFlags.TemplateLiteral) != 0 && type is TemplateLiteralType template)
            {
                if (template.Texts.Count > 0) ApiJson.Strings(writer, "texts"u8, template.Texts);
            }
            else if ((flags & TypeFlags.StringMapping) != 0 && type is StringMappingType mapping)
                writer.WriteNumber("target"u8, mapping.Target.Id);
            else if ((flags & TypeFlags.TypeParameter) != 0 && type is TypeParameter parameter)
            {
                if (parameter.IsThisType) writer.WriteBoolean("isThisType"u8, true);
            }
            else if ((flags & TypeFlags.Intrinsic) != 0 && type is IntrinsicType intrinsic)
            {
                if (!intrinsic.IntrinsicName.IsEmpty) ApiJson.String(writer, "intrinsicName"u8, intrinsic.IntrinsicName);
            }
            if (conditionalRootNode is { IsEmpty: false } rootNodeHandle)
                ApiJson.String(writer, "conditionalRootNode"u8, rootNodeHandle);
            if (type.Alias is { } alias)
            {
                WriteTypes(writer, "aliasTypeArguments"u8, alias.TypeArguments);
                writer.WritePropertyName("aliasSymbol"u8);
                WriteCompactSymbolReference(writer, alias.Symbol);
            }
            if (type.Symbol is { } symbol)
            {
                writer.WritePropertyName("symbol"u8);
                WriteCompactSymbolReference(writer, symbol);
            }
            writer.WriteEndObject();
        });
    }

    internal async ValueTask<RpcResponse> SignatureResponseAsync(Signature? signature, ulong project, CancellationToken cancellation)
    {
        if (signature is null) return RpcResponse.Null;
        uint id = Register(signature, project);
        var declaration = signature.Declaration is { } node ? await NodeHandleAsync(node, cancellation).ConfigureAwait(false) : default;
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("id"u8, id);
            if (signature.Flags != 0) writer.WriteNumber("flags"u8, (uint)signature.Flags);
            if (!declaration.IsEmpty) ApiJson.String(writer, "declaration"u8, declaration);
            if (signature.TypeParameters.Count > 0) WriteTypes(writer, "typeParameters"u8, signature.TypeParameters);
            if (signature.Parameters.Count > 0)
            {
                writer.WriteStartArray("parameters"u8);
                foreach (var parameter in signature.Parameters)
                {
                    WriteCompactSymbolReference(writer, parameter);
                }
                writer.WriteEndArray();
            }
            if (signature.ThisParameter is { } thisParameter)
            {
                writer.WritePropertyName("thisParameter"u8);
                WriteCompactSymbolReference(writer, thisParameter);
            }
            if (signature.Target is { } target) writer.WriteNumber("target"u8, target.Id);
            writer.WriteEndObject();
        });
    }

    internal async ValueTask<RpcResponse> IndexResponseAsync(IndexInfo? info, ulong project, Checker? checker, CancellationToken cancellation)
    {
        if (info is null) return RpcResponse.Null;
        var key = await TypeResponseAsync(info.KeyType, project, checker, cancellation).ConfigureAwait(false);
        var value = await TypeResponseAsync(info.ValueType, project, checker, cancellation).ConfigureAwait(false);
        var declaration = info.Declaration is { } node ? await NodeHandleAsync(node, cancellation).ConfigureAwait(false) : default;
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("keyType"u8); writer.WriteRawValue(key.Data.Span, skipInputValidation: true);
            writer.WritePropertyName("valueType"u8); writer.WriteRawValue(value.Data.Span, skipInputValidation: true);
            if (info.IsReadonly) writer.WriteBoolean("isReadonly"u8, true);
            if (!declaration.IsEmpty) ApiJson.String(writer, "declaration"u8, declaration);
            writer.WriteEndObject();
        });
    }

    internal ValueTask<RpcResponse> IndexResponseAsync(IndexInfo? info, ulong project, CancellationToken cancellation) =>
        IndexResponseAsync(info, project, null, cancellation);

    internal ValueTask<RpcResponse> PredicateResponseAsync(TypePredicate? predicate, ulong project, CancellationToken cancellation) =>
        PredicateResponseAsync(predicate, project, null, cancellation);

    internal async ValueTask<RpcResponse> PredicateResponseAsync(TypePredicate? predicate, ulong project, Checker? checker, CancellationToken cancellation)
    {
        if (predicate is null) return RpcResponse.Null;
        var type = await TypeResponseAsync(predicate.Type, project, checker, cancellation).ConfigureAwait(false);
        return RpcResponse.Json(writer =>
        {
            writer.WriteStartObject(); writer.WriteNumber("kind"u8, (int)predicate.Kind);
            writer.WriteNumber("parameterIndex"u8, predicate.ParameterIndex);
            if (!predicate.ParameterName.IsEmpty) ApiJson.String(writer, "parameterName"u8, predicate.ParameterName);
            if (predicate.Type is not null)
            { writer.WritePropertyName("type"u8); writer.WriteRawValue(type.Data.Span, skipInputValidation: true); }
            writer.WriteEndObject();
        });
    }

    private static void WriteTypes(Utf8JsonWriter writer, ReadOnlySpan<byte> name, IEnumerable<Type> types)
    {
        using var enumerator = types.GetEnumerator();
        if (!enumerator.MoveNext()) return;
        writer.WriteStartArray(name);
        do { writer.WriteNumberValue(enumerator.Current.Id); } while (enumerator.MoveNext());
        writer.WriteEndArray();
    }

    internal static void WriteLiteral(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case Utf8String text: JsonStrings.WriteString(writer, text.Span); break;
            case bool boolean: writer.WriteBooleanValue(boolean); break;
            case double number when double.IsFinite(number): writer.WriteNumberValue(number); break;
            case double number: writer.WriteStringValue(double.IsNaN(number) ? "NaN" : number > 0 ? "+Infinity" : "-Infinity"); break;
            case BigInteger bigint: writer.WriteStringValue(bigint.ToString(CultureInfo.InvariantCulture)); break;
            default: writer.WriteNullValue(); break;
        }
    }
}
