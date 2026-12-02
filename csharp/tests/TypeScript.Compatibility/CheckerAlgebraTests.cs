using TypeScript.Compiler.Binding;
using TypeScript.Compiler.Checking;
using Type = TypeScript.Compiler.Checking.Type;

namespace TypeScript.Compatibility;

internal static class CheckerAlgebraTests
{
    internal static void Safety()
    {
        int assertions = 0;
        void Check(bool value)
        {
            if (!value)
                throw new InvalidOperationException($"Algebra assertion {assertions + 1}");
            assertions++;
        }
        var context = new TypeContext(true, true);
        var host = new AlgebraFixtureHost(context);
        var algebra = new TypeAlgebra(context, new([]), host);
        var other = new TypeContext(true);
        try
        {
            algebra.UnionAsync([context.StringType, other.NumberType]).GetAwaiter().GetResult();
            throw new InvalidOperationException("Foreign union input accepted");
        }
        catch (ArgumentException)
        {
            assertions++;
        }
        try
        {
            algebra.IntersectionAsync([context.StringType, other.NumberType]).GetAwaiter().GetResult();
            throw new InvalidOperationException("Foreign intersection input accepted");
        }
        catch (ArgumentException)
        {
            assertions++;
        }
        Type template = context.StringType;
        const int depth = 20_000;
        for (int i = 0; i < depth; i++)
            template = context.NewTemplateLiteralType([""u8, ""u8], [template]);
        Check(TypeAlgebra.IsPatternLiteral(template));
        Check(algebra.TemplateAsync([""u8, ""u8], [template]).GetAwaiter().GetResult() == context.StringType);
        var uppercase = new Symbol(SymbolFlags.TypeAlias, "Uppercase"u8);
        var mapped = algebra.StringMappingAsync(uppercase, template).GetAwaiter().GetResult();
        Check(mapped is StringMappingType { Target: { } target } && target == context.StringType);

        var parameter = context.NewTypeParameter(new(SymbolFlags.TypeParameter, "T"u8));
        Type intersection = parameter;
        for (int i = 0; i < depth; i++)
            intersection = context.NewIntersectionType([intersection, context.StringType]);
        var flattened = algebra.IntersectionAsync([intersection], IntersectionFlags.NoConstraintReduction).GetAwaiter().GetResult();
        Check(
            flattened is IntersectionType { Types.Count: 2 } result
                && result.Types[0] == parameter
                && result.Types[1] == context.StringType);

        var aliasSymbol = new Symbol(SymbolFlags.TypeAlias, "Alias"u8);
        Type union = algebra.UnionAsync(
            [context.StringType, context.NumberType],
            alias: context.CreateAlias(aliasSymbol, [])).GetAwaiter().GetResult();
        for (int i = 0; i < depth; i++)
        {
            var origin = context.NewUnionType([union]);
            union = context.GetUnionFromSortedTypes([context.StringType, context.NumberType], ObjectFlags.PrimitiveUnion, origin: origin);
        }
        Check(algebra.UnionAsync([union, context.NeverType]).GetAwaiter().GetResult().Alias?.Symbol == aliasSymbol);

        Check(TypeAlgebra.CrossProductSize(Enumerable.Repeat(context.BooleanType, 63).ToArray()) == long.MaxValue);
        Check(TypeAlgebra.CrossProductSize([context.NeverType, .. Enumerable.Repeat(context.BooleanType, 64)]) == 0);
        Check(TypeAlgebra.CrossProductSize([.. Enumerable.Repeat(context.BooleanType, 64), context.NeverType]) == long.MaxValue);
        var letters = Enumerable.Range(0, 2_000).Select(i => context.GetStringLiteralType(Utf8String.Copy("v"u8) + i)).ToArray();
        var duplicates = letters.SelectMany(t => new Type[] { t, t, t }).ToArray();
        Check(algebra.UnionAsync(duplicates).GetAwaiter().GetResult() is UnionType { Types.Count: 2_000 });

        using var cancellation = new CancellationTokenSource();
        host.BeforeGenericIndex = cancellation.Cancel;
        try
        {
            algebra.TemplateAsync(["x"u8, "y"u8], [parameter], cancellation.Token).GetAwaiter().GetResult();
            throw new InvalidOperationException("Cancellation ignored");
        }
        catch (OperationCanceledException)
        {
            assertions++;
        }
        host.BeforeGenericIndex = null;
        var recovered = algebra.TemplateAsync(["x"u8, "y"u8], [parameter]).GetAwaiter().GetResult();
        Check(recovered is TemplateLiteralType { Texts: var matchedText } && matchedText is [{ Span: var matchedText2 }, { Span: var matchedText3 }] && matchedText2.SequenceEqual("x"u8) && matchedText3.SequenceEqual("y"u8));
        Check(recovered == algebra.TemplateAsync(["x"u8, "y"u8], [parameter]).GetAwaiter().GetResult());
        Check(
            context.StringType == algebra.UnionAsync([context.StringType, context.GetStringLiteralType("text"u8)]).GetAwaiter().GetResult());
        // A single descending pair among otherwise ascending inputs takes the two-run merge
        // path. The merged order must equal a full sort's, so compare the constituent sequence
        // against the same inputs handed over already sorted.
        var runMembers = Enumerable.Range(0, 64).Select(i => (Type)context.GetStringLiteralType(Utf8String.Copy("m"u8) + i)).ToArray();
        var ascending = algebra.UnionAsync(runMembers).GetAwaiter().GetResult();
        for (int swapAt = 1; swapAt < runMembers.Length; swapAt++)
        {
            var misordered = runMembers.ToArray();
            (misordered[swapAt - 1], misordered[swapAt]) = (misordered[swapAt], misordered[swapAt - 1]);
            var merged = algebra.UnionAsync(misordered).GetAwaiter().GetResult();
            Check(merged == ascending);
            Check(merged is UnionType { Types.Count: 64 } run && run.Types.SequenceEqual(((UnionType)ascending).Types));
        }
        // Two or more descents fall back to the full sort; the result must still match.
        var scrambled = runMembers.ToArray();
        (scrambled[0], scrambled[^1]) = (scrambled[^1], scrambled[0]);
        (scrambled[10], scrambled[40]) = (scrambled[40], scrambled[10]);
        var resorted = algebra.UnionAsync(scrambled).GetAwaiter().GetResult();
        Check(resorted == ascending);
        Check(resorted is UnionType { Types.Count: 64 } sortedRun && sortedRun.Types.SequenceEqual(((UnionType)ascending).Types));
        // Many scattered descents exercise several bottom-up merge passes. Rotating by k makes
        // the flattened list k ascending runs regardless of k.
        foreach (int k in new[] { 3, 5, 8, 13, 21 })
        {
            var rotated = runMembers.Skip(k).Concat(runMembers.Take(k)).ToArray();
            var merged = algebra.UnionAsync(rotated).GetAwaiter().GetResult();
            Check(merged == ascending);
            Check(merged is UnionType { Types.Count: 64 } rotatedRun && rotatedRun.Types.SequenceEqual(((UnionType)ascending).Types));
        }
        Type PrimitiveUnion(params Type[] members)
        {
            Array.Sort(members, algebra.Order);
            return context.GetUnionFromSortedTypes(members, ObjectFlags.PrimitiveUnion);
        }
        var common = context.GetStringLiteralType("common"u8);
        foreach (int unionCount in new[] { 2, 3, 63, 64, 65 })
        {
            var unions = Enumerable.Range(0, unionCount)
                .Select(i => (Type)PrimitiveUnion(common, context.GetStringLiteralType(Utf8String.Copy("u"u8) + i))).ToArray();
            Check(ReferenceEquals(algebra.IntersectionAsync(unions).GetAwaiter().GetResult(), common));
        }
        var aLiteral = context.GetStringLiteralType("a"u8);
        var left = PrimitiveUnion(context.UndefinedType, aLiteral);
        var right = PrimitiveUnion(context.MissingType, aLiteral);
        var missingIntersection = algebra.IntersectionAsync([left, right]).GetAwaiter().GetResult();
        Check(missingIntersection is UnionType { Types.Count: 2 } missingUnion
            && missingUnion.Types.Contains(context.MissingType) && missingUnion.Types.Contains(aLiteral));
        var literal = context.GetStringLiteralType("literal"u8);
        var otherLiteral = context.GetStringLiteralType("other"u8);
        var literalUnion = PrimitiveUnion(literal, otherLiteral);
        var primitiveUnion = PrimitiveUnion(context.StringType, context.NumberType);
        Check(algebra.IntersectionAsync([literalUnion, primitiveUnion]).GetAwaiter().GetResult() is UnionType { Types.Count: 2 } literalIntersection
            && literalIntersection.Types.SequenceEqual(((UnionType)literalUnion).Types));
        var disjoint = PrimitiveUnion(context.GetNumberLiteralType(1), context.GetNumberLiteralType(2));
        var stringPrimitive = PrimitiveUnion(context.StringType, context.UndefinedType);
        Check(ReferenceEquals(algebra.IntersectionAsync([disjoint, stringPrimitive]).GetAwaiter().GetResult(), context.NeverType));
        Console.WriteLine($"{assertions} algebra ownership/limit/cancellation assertions; template, intersection and origin depth {depth}");
    }
}
