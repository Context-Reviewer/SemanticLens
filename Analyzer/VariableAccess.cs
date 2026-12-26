using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using System.Text.Json;

internal static class VariableAccess
{
    internal sealed record AccessSite(
        string SymbolId,
        string Symbol,
        string SymbolKind,
        string Access,
        string ContextId,
        string Context,
        string File,
        int Line,
        int Column
    );

    private static string Classify(IOperation operation)
    {
        IOperation current = operation;

        while (current.Parent is IParenthesizedOperation)
            current = current.Parent;

        var parent = current.Parent;

        IOperation outer = current;

        while (outer.Parent is ITupleOperation tuple)
            outer = tuple;

        if (outer.Parent is IDeconstructionAssignmentOperation deconstruction &&
            ReferenceEquals(deconstruction.Target, outer))
            return "Write";

        if (parent is IArgumentOperation argument)
        {
            return argument.Parameter?.RefKind switch
            {
                RefKind.Ref => "RefArgument",
                RefKind.Out => "OutArgument",
                RefKind.In => "InArgument",
                _ => "Read"
            };
        }

        if (parent is ICompoundAssignmentOperation compound &&
            ReferenceEquals(compound.Target, current))
            return "ReadWrite";

        if (parent is IIncrementOrDecrementOperation increment &&
            ReferenceEquals(increment.Target, current))
            return "ReadWrite";

        if (parent is ICoalesceAssignmentOperation coalesce &&
            ReferenceEquals(coalesce.Target, current))
            return "ReadConditionalWrite";

        if (parent is ISimpleAssignmentOperation assignment &&
            ReferenceEquals(assignment.Target, current))
            return assignment.IsRef
                ? "RefAssignment"
                : "Write";

        if (parent is IEventAssignmentOperation eventAssignment &&
            ReferenceEquals(eventAssignment.EventReference, current))
            return eventAssignment.Adds
                ? "EventSubscribe"
                : "EventUnsubscribe";

        // The array reference is read; only its contents are mutated.
        if (parent is IArrayElementReferenceOperation element &&
            ReferenceEquals(element.ArrayReference, current))
        {
            return Classify(element) switch
            {
                "Write" or "OutArgument" or "ElementWrite" =>
                    "ElementWrite",
                "ReadWrite" or "ReadConditionalWrite" or
                    "ElementReadWrite" => "ElementReadWrite",
                "RefArgument" or "ElementRefArgument" =>
                    "ElementRefArgument",
                _ => "Read"
            };
        }

        if (parent is INameOfOperation)
            return "NameOnly";

        return "Read";
    }

    private static ISymbol? GetReferencedSymbol(
        IOperation operation)
    {
        return operation switch
        {
            ILocalReferenceOperation local =>
                local.Local,

            IFieldReferenceOperation field =>
                field.Field,

            IParameterReferenceOperation parameter =>
                parameter.Parameter,

            IPropertyReferenceOperation property =>
                property.Property,

            IEventReferenceOperation @event =>
                @event.Event,

            _ => null
        };
    }

    internal static async Task<List<AccessSite>> CollectAsync(
        Project project,
        string sourceRoot)
    {
        var accesses = new List<AccessSite>();

        foreach (var document in project.Documents)
        {
            var root = await document.GetSyntaxRootAsync();
            var model = await document.GetSemanticModelAsync();

            if (root == null || model == null)
                continue;

            string file = Path.GetRelativePath(
                sourceRoot,
                document.FilePath ?? document.Name);

            var seen = new HashSet<string>();

            void Add(
                ISymbol symbol,
                SyntaxNode syntax,
                string access)
            {
                string id = SymbolIdentity.GetId(symbol);

                string key =
                    $"{id}:{syntax.SpanStart}:{syntax.Span.Length}:{access}";

                if (!seen.Add(key))
                    return;

                var context = model.GetEnclosingSymbol(
                    syntax.SpanStart);

                var position = syntax.GetLocation()
                    .GetLineSpan().StartLinePosition;

                accesses.Add(new AccessSite(
                    id,
                    symbol.ToDisplayString(
                        SymbolDisplayFormat.CSharpErrorMessageFormat),
                    symbol.Kind.ToString(),
                    access,
                    SymbolIdentity.GetId(context),
                    context?.ToDisplayString(
                        SymbolDisplayFormat.CSharpErrorMessageFormat)
                        ?? "",
                    file,
                    position.Line + 1,
                    position.Character + 1
                ));
            }

            foreach (var syntax in root.DescendantNodes())
            {
                if (syntax is VariableDeclaratorSyntax declaration)
                {
                    var declared = model.GetDeclaredSymbol(
                        declaration);

                    if (declared != null &&
                        declaration.Initializer != null)
                    {
                        Add(
                            declared,
                            declaration,
                            "Initialization");
                    }
                }

                // These declarations receive a value on each iteration or catch entry.
                if (syntax is ForEachStatementSyntax or CatchDeclarationSyntax)
                {
                    if (model.GetDeclaredSymbol(syntax) is ILocalSymbol entryLocal)
                        Add(entryLocal, syntax, "Initialization");
                }

                if (syntax is SingleVariableDesignationSyntax iterationDesignation &&
                    iterationDesignation.Ancestors().OfType<ForEachVariableStatementSyntax>()
                        .FirstOrDefault() is { } loop &&
                    loop.Variable.Span.Contains(iterationDesignation.Span) &&
                    model.GetDeclaredSymbol(iterationDesignation) is ILocalSymbol iterationLocal)
                {
                    Add(iterationLocal, iterationDesignation, "Initialization");
                }

                if (syntax is SingleVariableDesignationSyntax designation &&
                    designation.Ancestors().OfType<DeclarationExpressionSyntax>()
                        .FirstOrDefault() is { } declarationExpression &&
                    declarationExpression.Ancestors().OfType<AssignmentExpressionSyntax>()
                        .FirstOrDefault() is { } assignment &&
                    assignment.Left.Span.Contains(declarationExpression.Span) &&
                    model.GetOperation(assignment) is IDeconstructionAssignmentOperation &&
                    model.GetDeclaredSymbol(designation) is ILocalSymbol local)
                {
                    Add(local, designation, "Initialization");
                }

                if (syntax is not ExpressionSyntax)
                    continue;

                var operation = model.GetOperation(syntax);

                if (operation == null ||
                    operation.IsImplicit)
                    continue;

                var symbol = GetReferencedSymbol(operation);

                if (symbol == null)
                    continue;

                Add(
                    symbol,
                    operation.Syntax,
                    Classify(operation));
            }
        }

        return accesses;
    }

    internal static async Task GenerateAsync(
        Project project,
        string sourceRoot,
        string output)
    {
        var accesses = await CollectAsync(project, sourceRoot);

        var ordered = accesses
            .OrderBy(x => x.File)
            .ThenBy(x => x.Line)
            .ThenBy(x => x.Column)
            .ToArray();

        var counts = ordered
            .GroupBy(x => x.Access)
            .ToDictionary(
                g => g.Key,
                g => g.Count());

        File.WriteAllText(
            Path.Combine(output, "accesses.json"),
            JsonSerializer.Serialize(
                new
                {
                    AccessCount = ordered.Length,
                    Counts = counts,
                    Accesses = ordered
                },
                new JsonSerializerOptions
                {
                    WriteIndented = true
                }));

        using var writer = new StreamWriter(
            Path.Combine(output, "VARIABLE_ACCESS.md"));

        writer.WriteLine("# Variable Access Analysis");
        writer.WriteLine();
        writer.WriteLine(
            $"Access sites: {ordered.Length}");

        foreach (var count in counts)
            writer.WriteLine(
                $"- {count.Key}: {count.Value}");

        foreach (var group in ordered.GroupBy(x => x.SymbolId))
        {
            writer.WriteLine();
            writer.WriteLine(
                $"## {group.First().Symbol}");
            writer.WriteLine();

            foreach (var access in group)
            {
                writer.WriteLine(
                    $"- **{access.Access}** " +
                    $"{access.File}:{access.Line}:{access.Column} " +
                    $"in `{access.Context}`");
            }
        }

        Console.WriteLine(
            $"Variable access sites: {ordered.Length}");

        foreach (var count in counts)
            Console.WriteLine(
                $"  {count.Key}: {count.Value}");
    }
}
