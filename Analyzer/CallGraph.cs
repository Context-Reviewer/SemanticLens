using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using System.Text.Json;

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
        string Dispatch
    );

    internal static async Task GenerateAsync(
        Project project,
        string sourceRoot,
        string output)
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

                var position = syntax.GetLocation()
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
                    dispatch
                ));
            }
        }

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
