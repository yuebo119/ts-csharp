using TypeScript.Compiler.Text;

namespace TypeScript.Compiler.Ast;

// Hot member nodes carry five schema fields, but simple interface members and object literal
// properties leave three of them null (modifiers, optional/postfix token, annotation or
// initializer depending on the node kind). Keep the common two fields inline and allocate the
// optional trio only when one of them is actually present.
public sealed partial class PropertySignatureDeclarationNode
{
    private sealed class OptionalFields
    {
        internal NodeList? Modifiers;
        internal SyntaxNode? PostfixToken;
        internal SyntaxNode? Initializer;
    }

    private OptionalFields? optional;

    public NodeList? Modifiers
    {
        get => optional?.Modifiers;
        set
        {
            if (value is null)
            {
                if (optional is { } fields) fields.Modifiers = null;
                return;
            }
            (optional ??= new OptionalFields()).Modifiers = value;
        }
    }

    public SyntaxNode? PostfixToken
    {
        get => optional?.PostfixToken;
        set
        {
            if (value is null)
            {
                if (optional is { } fields) fields.PostfixToken = null;
                return;
            }
            (optional ??= new OptionalFields()).PostfixToken = value;
        }
    }

    public SyntaxNode? Initializer
    {
        get => optional?.Initializer;
        set
        {
            if (value is null)
            {
                if (optional is { } fields) fields.Initializer = null;
                return;
            }
            (optional ??= new OptionalFields()).Initializer = value;
        }
    }
}

public sealed partial class PropertyAssignmentNode
{
    private sealed class OptionalFields
    {
        internal NodeList? Modifiers;
        internal SyntaxNode? PostfixToken;
        internal SyntaxNode? Type;
    }

    private OptionalFields? optional;

    public NodeList? Modifiers
    {
        get => optional?.Modifiers;
        set
        {
            if (value is null)
            {
                if (optional is { } fields) fields.Modifiers = null;
                return;
            }
            (optional ??= new OptionalFields()).Modifiers = value;
        }
    }

    public SyntaxNode? PostfixToken
    {
        get => optional?.PostfixToken;
        set
        {
            if (value is null)
            {
                if (optional is { } fields) fields.PostfixToken = null;
                return;
            }
            (optional ??= new OptionalFields()).PostfixToken = value;
        }
    }

    public SyntaxNode? Type
    {
        get => optional?.Type;
        set
        {
            if (value is null)
            {
                if (optional is { } fields) fields.Type = null;
                return;
            }
            (optional ??= new OptionalFields()).Type = value;
        }
    }
}
