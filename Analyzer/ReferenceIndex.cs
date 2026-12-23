using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Json;

internal static class ReferenceIndex
{
    internal sealed record Entry(
        string File,
        int Line,
        int Column,
        string Kind,
        string Symbol,
        string Assembly, string TargetSymbolId);

    internal static async Task GenerateAsync(
        Project project,
        string sourceRoot,
        string output)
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
                .OfType<IdentifierNameSyntax>())
            {
                var info = model.GetSymbolInfo(node);
                var symbol = info.Symbol;

                if (symbol == null)
                {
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
                    symbol.ContainingAssembly?.Name ?? "", SymbolIdentity.GetId(symbol)
                ));
            }
        }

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
