using TypeScript.Compiler.Ast;
using TypeScript.Compiler.Syntax;
using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Emission;

public sealed partial class SyntaxPrinter
{
    // Same answer as the helper ordering chain's Any(text or factory): the BlockBody single-line
    // test only needs to know whether any emitted helper text exists.
    private bool HasHelperText(SyntaxNode node)
    {
        bool skip = options.NoEmitHelpers || sourceFile is not null && context.HasRecordedExternalHelpers(sourceFile);
        foreach (var helper in context.GetHelpers(node))
            if ((helper.Scoped || !skip) && (helper.Text.Length != 0 || helper.TextFactory is not null))
                return true;
        return false;
    }

    private void WriteHelpers(SyntaxNode node)
    {
        var helpers = context.GetHelpers(node);
        if (helpers.Count == 0)
            return;
        bool skip = options.NoEmitHelpers || sourceFile is not null && context.HasRecordedExternalHelpers(sourceFile);
        if (helpers.Count == 1)
        {
            var only = helpers[0];
            if (only.Scoped || !skip)
            {
                cancellation.ThrowIfCancellationRequested();
                WriteLines(only.TextFactory?.Invoke(nameGenerator.MakeFileLevelOptimisticUniqueName) ?? only.Text);
            }
            return;
        }
        var ordered = new List<EmitHelper>(helpers.Count);
        for (int i = 0; i < helpers.Count; i++)
        {
            var helper = helpers[i];
            if (helper.Scoped || !skip)
                ordered.Add(helper);
        }
        if (ordered.Count == 0)
            return;
        // Stable insertion sort on (has priority, priority): far smaller than the LINQ
        // OrderBy/ThenBy chain for the handful of helpers a block or file emits.
        for (int i = 1; i < ordered.Count; i++)
        {
            var current = ordered[i];
            int j = i - 1;
            while (j >= 0 && CompareHelperPriority(ordered[j], current) > 0)
            {
                ordered[j + 1] = ordered[j];
                j--;
            }
            ordered[j + 1] = current;
        }
        for (int i = 0; i < ordered.Count; i++)
        {
            var helper = ordered[i];
            cancellation.ThrowIfCancellationRequested();
            WriteLines(helper.TextFactory?.Invoke(nameGenerator.MakeFileLevelOptimisticUniqueName) ?? helper.Text);
        }
    }

    private static int CompareHelperPriority(EmitHelper left, EmitHelper right)
    {
        if (ReferenceEquals(left, right))
            return 0;
        if (left.Priority == right.Priority)
            return 0;
        if (left.Priority is null)
            return 1;
        if (right.Priority is null)
            return -1;
        return left.Priority.Value.CompareTo(right.Priority.Value);
    }

    private void WriteLines(Utf8String text)
    {
        var lines = new List<Utf8String>();
        int start = 0, indentation = int.MaxValue;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i != text.Length && text[i] is not ((byte)'\r' or (byte)'\n'))
                continue;
            var line = text[start..i];
            if (line.Length != 0)
            {
                int spaces = 0;
                while (spaces < line.Length)
                {
                    int point = Wtf8.Decode(line.Span[spaces..], out int width);
                    if (!TokenFacts.IsWhiteSpace(point) && !TokenFacts.IsLineBreak(point))
                        break;
                    spaces += width;
                }
                indentation = Math.Min(indentation, spaces);
            }
            lines.Add(line);
            if (i + 1 < text.Length && text[i] == '\r' && text[i + 1] == '\n')
                i++;
            start = i + 1;
        }
        if (indentation == int.MaxValue)
            return;
        foreach (var line in lines)
            if (line.Length > indentation)
            {
                writer.WriteLine();
                writer.Write(line[indentation..]);
            }
    }

    private static int AddPrologues(List<Part> parts, NodeList? statements)
    {
        int offset = 0;
        if (statements is not null)
            while (offset < statements.Count && statements[offset] is ExpressionStatementNode { Expression: StringLiteralNode })
            {
                parts.Add(new(NewLine: true));
                parts.Add(N(statements[offset++]));
            }
        return offset;
    }

    private static int AddPrologues(PartBlock parts, NodeList? statements)
    {
        int offset = 0;
        if (statements is not null)
            while (offset < statements.Count && statements[offset] is ExpressionStatementNode { Expression: StringLiteralNode })
            {
                parts.AddSimple(Part.NewLineFlag);
                parts.AddNode(statements[offset++]);
            }
        return offset;
    }

    private void WriteDirectives(SourceFileNode file)
    {
        WriteReferences("path"u8, file.ReferencedFiles);
        WriteReferences("types"u8, file.TypeReferenceDirectives);
        WriteReferences("lib"u8, file.LibReferenceDirectives);
    }

    private void WriteReferences(Utf8String kind, IReadOnlyList<FileReference> references)
    {
        foreach (var reference in references)
        {
            var text = new Utf8StringBuilder();
            text.Append("/// <reference "u8);
            text.Append(kind);
            text.Append("=\""u8);
            text.Append(reference.FileName);
            text.Append("\" "u8);
            if (reference.ResolutionMode != ReferenceResolutionMode.Unspecified)
                text.Append(reference.ResolutionMode == ReferenceResolutionMode.Import ? "resolution-mode=\"import\" "u8 : "resolution-mode=\"require\" "u8);
            if (reference.Preserve)
                text.Append("preserve=\"true\" "u8);
            text.Append("/>"u8);
            writer.WriteComment(text.ToUtf8String());
            writer.WriteLine();
        }
    }
}
