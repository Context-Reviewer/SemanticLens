using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using System.Text.Json;
using System.Text.Json.Serialization;

internal static class CallGraph
{
    internal sealed record CallSite(
        string CallerId,
        string Caller,
        string TargetId,
        string Target,
        string TargetAssembly,
        string File,
        int Line,
        int Column,
        string Dispatch,
        [property: JsonIgnore] int? DispatchSet = null
    );

    // Implicit conversions have no syntax of their own, so they are only
    // reachable by walking whole operation trees.
    private static IEnumerable<IOperation> GetOperationRoots(
        SyntaxNode root,
        SemanticModel model)
    {
        var seen = new HashSet<(SyntaxNode, OperationKind)>();

        foreach (var node in root.DescendantNodes())
        {
            var operation = model.GetOperation(node);

            if (operation == null)
                continue;

            while (operation.Parent != null)
                operation = operation.Parent;

            if (seen.Add((operation.Syntax, operation.Kind)))
                yield return operation;
        }
    }

    private static IEnumerable<IMethodSymbol> GetOperatorMethods(
        IOperation operation)
    {
        IMethodSymbol?[] methods = operation switch
        {
            IBinaryOperation x => [x.OperatorMethod],
            IUnaryOperation x => [x.OperatorMethod],
            IIncrementOrDecrementOperation x => [x.OperatorMethod],
            IConversionOperation x => [x.OperatorMethod],
            ICompoundAssignmentOperation x =>
            [
                x.InConversion.MethodSymbol,
                x.OperatorMethod,
                x.OutConversion.MethodSymbol
            ],
            _ => []
        };

        return methods
            .OfType<IMethodSymbol>()
            .Where(x => x.MethodKind is
                MethodKind.UserDefinedOperator or
                MethodKind.Conversion);
    }

    private static Location GetOperatorLocation(
        IOperation operation,
        IMethodSymbol target)
    {
        if (target.MethodKind == MethodKind.Conversion)
            return operation.Syntax.GetLocation();

        // Chained operators share a start position; their tokens do not.
        return operation.Syntax switch
        {
            BinaryExpressionSyntax x => x.OperatorToken.GetLocation(),
            AssignmentExpressionSyntax x => x.OperatorToken.GetLocation(),
            PrefixUnaryExpressionSyntax x => x.OperatorToken.GetLocation(),
            PostfixUnaryExpressionSyntax x => x.OperatorToken.GetLocation(),
            _ => operation.Syntax.GetLocation()
        };
    }

    // dispatchSet supplies the possible targets of a virtual call, when wanted.
    internal static async Task<(List<CallSite> Calls, int Unresolved)> CollectAsync(
        Project project,
        string sourceRoot,
        Func<IInvocationOperation, int?>? dispatchSet = null,
        Action<SemanticModel, SyntaxNode>? onUnresolved = null)
    {
        var calls = new List<CallSite>();
        int unresolved = 0;

        foreach (var document in project.Documents)
        {
            var root = await document.GetSyntaxRootAsync();
            var model = await document.GetSemanticModelAsync();

            if (root == null || model == null)
                continue;

            string file = Path.GetRelativePath(
                sourceRoot,
                document.FilePath ?? document.Name);

            foreach (var syntax in root.DescendantNodes()
                .Where(x => x is InvocationExpressionSyntax
                    or BaseObjectCreationExpressionSyntax
                    or ConstructorInitializerSyntax))
            {
                var operation = model.GetOperation(syntax);

                var invocation = operation as IInvocationOperation;
                var target = invocation?.TargetMethod
                    ?? (operation as IObjectCreationOperation)?.Constructor;

                if (target == null)
                {
                    if (onUnresolved != null)
                    {
                        if (operation is INameOfOperation) continue;
                        onUnresolved(model, syntax);
                    }
                    unresolved++;
                    continue;
                }

                var caller = model.GetEnclosingSymbol(
                    syntax.SpanStart);

                string dispatch =
                    target.MethodKind == MethodKind.Constructor
                        ? "Constructor"
                        : target.MethodKind == MethodKind.DelegateInvoke
                        ? "Delegate"
                        : invocation?.IsVirtual == true
                            ? "Virtual"
                            : target.IsStatic
                                ? "Static"
                                : "Instance";

                // Chained calls can start at the same character.
                var site = dispatchSet != null && syntax is InvocationExpressionSyntax
                    { Expression: MemberAccessExpressionSyntax access } ? access.Name : syntax;
                var position = site.GetLocation()
                    .GetLineSpan().StartLinePosition;

                calls.Add(new CallSite(
                    SymbolIdentity.GetId(caller),
                    caller?.ToDisplayString(
                        SymbolDisplayFormat.CSharpErrorMessageFormat)
                        ?? "(Unknown)",
                    SymbolIdentity.GetId(target),
                    target.ToDisplayString(
                        SymbolDisplayFormat.CSharpErrorMessageFormat),
                    target.ContainingAssembly?.Name ?? "",
                    file,
                    position.Line + 1,
                    position.Character + 1,
                    dispatch,
                    dispatch == "Virtual"
                        ? dispatchSet?.Invoke(invocation!)
                        : null
                ));
            }

            foreach (var operation in GetOperationRoots(root, model)
                .SelectMany(x => x.DescendantsAndSelf()))
            {
                foreach (var target in GetOperatorMethods(operation))
                {
                    var position = GetOperatorLocation(operation, target);
                    var caller = model.GetEnclosingSymbol(
                        position.SourceSpan.Start);
                    var line = position.GetLineSpan().StartLinePosition;

                    calls.Add(new CallSite(
                        SymbolIdentity.GetId(caller),
                        caller?.ToDisplayString(
                            SymbolDisplayFormat.CSharpErrorMessageFormat)
                            ?? "(Unknown)",
                        SymbolIdentity.GetId(target),
                        target.ToDisplayString(
                            SymbolDisplayFormat.CSharpErrorMessageFormat),
                        target.ContainingAssembly?.Name ?? "",
                        file,
                        line.Line + 1,
                        line.Character + 1,
                        target.MethodKind != MethodKind.Conversion
                            ? "Operator"
                            : operation is IConversionOperation
                                { IsImplicit: false }
                                ? "ExplicitConversion"
                                : "ImplicitConversion"
                    ));
                }
            }
        }

        return (calls, unresolved);
    }

    internal static async Task GenerateAsync(
        Project project,
        string sourceRoot,
        string output)
    {
        var (calls, unresolved) = await CollectAsync(project, sourceRoot);

        var ordered = calls
            .OrderBy(x => x.File)
            .ThenBy(x => x.Line)
            .ThenBy(x => x.Column)
            .ToArray();

        var relationships = ordered
            .GroupBy(x => new { x.CallerId, x.TargetId })
            .Select(g => new
            {
                g.Key.CallerId,
                g.Key.TargetId,
                Caller = g.First().Caller,
                Target = g.First().Target,
                CallCount = g.Count()
            })
            .ToArray();

        var report = new
        {
            InvocationCount = ordered.Length,
            RelationshipCount = relationships.Length,
            UnresolvedInvocations = unresolved,
            DirectSelfReferences = ordered.Count(
                x => x.CallerId == x.TargetId),
            Calls = ordered,
            Relationships = relationships
        };

        File.WriteAllText(
            Path.Combine(output, "calls.json"),
            JsonSerializer.Serialize(report,
                new JsonSerializerOptions
                {
                    WriteIndented = true
                }));

        using var writer = new StreamWriter(
            Path.Combine(output, "CALL_GRAPH.md"));

        writer.WriteLine("# Static Call Graph");
        writer.WriteLine();
        writer.WriteLine(
            $"Invocation sites: {ordered.Length}");
        writer.WriteLine(
            $"Unique relationships: {relationships.Length}");
        writer.WriteLine(
            $"Unresolved invocations: {unresolved}");
        writer.WriteLine();

        foreach (var group in ordered.GroupBy(x => x.CallerId))
        {
            writer.WriteLine(
                $"## {group.First().Caller}");

            writer.WriteLine();

            foreach (var call in group)
            {
                writer.WriteLine(
                    $"- `{call.Target}` " +
                    $"[{call.Dispatch}] " +
                    $"({call.File}:{call.Line}:{call.Column})");
            }

            writer.WriteLine();
        }

        Console.WriteLine(
            $"Invocation sites: {ordered.Length}");

        Console.WriteLine(
            $"Unique call relationships: {relationships.Length}");

        Console.WriteLine(
            $"Unresolved invocations: {unresolved}");
    }
}
