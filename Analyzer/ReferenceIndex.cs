using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Json;
using System.Text.Json.Serialization;

internal static class ReferenceIndex
{
    internal sealed record Entry(
        string File,
        int Line,
        int Column,
        string Kind,
        string Symbol,
        string Assembly, string TargetSymbolId,
        [property: JsonIgnore] string ContextId = "");

    internal static async Task<(List<Entry> Entries, int Unresolved)> CollectAsync(
        Project project,
        string sourceRoot,
        bool includeContext = false,
        Action<SemanticModel, SyntaxNode>? onUnresolved = null)
    {
        var entries = new List<Entry>();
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

            foreach (var node in root.DescendantNodes()
                .OfType<SimpleNameSyntax>())
            {
                var info = model.GetSymbolInfo(node);
                var symbol = info.Symbol;

                // nameof can denote a method group without overload selection.
                // A single member is a reference, never an invocation.
                if (includeContext && symbol == null && info.CandidateReason == CandidateReason.MemberGroup &&
                    info.CandidateSymbols.Length == 1 &&
                    node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } parent &&
                    model.GetOperation(parent) is Microsoft.CodeAnalysis.Operations.INameOfOperation)
                    symbol = info.CandidateSymbols[0];

                if (symbol == null)
                {
                    if (onUnresolved != null)
                    {
                        // The contextual keyword is not a symbol reference.
                        if (node.Parent is InvocationExpressionSyntax call && call.Expression == node &&
                            model.GetOperation(call) is Microsoft.CodeAnalysis.Operations.INameOfOperation)
                            continue;
                        onUnresolved(model, node);
                    }
                    unresolved++;
                    continue;
                }

                var position = node.GetLocation()
                    .GetLineSpan().StartLinePosition;

                entries.Add(new Entry(
                    file,
                    position.Line + 1,
                    position.Character + 1,
                    symbol.Kind.ToString(),
                    symbol.ToDisplayString(
                        SymbolDisplayFormat.CSharpErrorMessageFormat),
                    symbol.ContainingAssembly?.Name ?? "", SymbolIdentity.GetId(symbol),
                    includeContext
                        ? SymbolIdentity.GetId(Context(model, node))
                        : ""
                ));
            }
        }

        return (entries, unresolved);
    }

    // Names in signatures and base lists can be outside the member body.
    internal static ISymbol? Context(SemanticModel model, SyntaxNode node)
    {
        var owner = model.GetEnclosingSymbol(node.SpanStart);
        if (owner is IMethodSymbol or IFieldSymbol or IPropertySymbol or IEventSymbol) return owner;
        var declaration = node.Ancestors().FirstOrDefault(n =>
            n is BaseTypeDeclarationSyntax or BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax
                or DelegateDeclarationSyntax or LocalFunctionStatementSyntax or BaseFieldDeclarationSyntax);
        if (declaration is BaseFieldDeclarationSyntax field)
            declaration = field.Declaration.Variables.FirstOrDefault();
        return declaration == null ? owner : model.GetDeclaredSymbol(declaration) ?? owner;
    }

    internal static async Task GenerateAsync(
        Project project,
        string sourceRoot,
        string output)
    {
        var (entries, unresolved) = await CollectAsync(project, sourceRoot);

        var ordered = entries
            .OrderBy(x => x.File)
            .ThenBy(x => x.Line)
            .ThenBy(x => x.Column)
            .ToArray();

        File.WriteAllText(
            Path.Combine(output, "references.json"),
            JsonSerializer.Serialize(new
            {
                ResolvedReferences = ordered.Length,
                UnresolvedIdentifiers = unresolved,
                References = ordered
            }, new JsonSerializerOptions
            {
                WriteIndented = true
            }));

        using var writer = new StreamWriter(
            Path.Combine(output, "REFERENCE_INDEX.md"));

        writer.WriteLine("# Semantic Reference Index");
        writer.WriteLine();
        writer.WriteLine($"Resolved references: {ordered.Length}");
        writer.WriteLine($"Unresolved identifiers: {unresolved}");
        writer.WriteLine();

        foreach (var group in ordered.GroupBy(x => x.File))
        {
            writer.WriteLine($"## {group.Key}");
            writer.WriteLine();

            foreach (var item in group)
            {
                writer.WriteLine(
                    $"- L{item.Line}:{item.Column} " +
                    $"**{item.Kind}** `{item.Symbol}`");
            }

            writer.WriteLine();
        }

        Console.WriteLine(
            $"Resolved references: {ordered.Length}");

        Console.WriteLine(
            $"Unresolved identifiers: {unresolved}");
    }
}
