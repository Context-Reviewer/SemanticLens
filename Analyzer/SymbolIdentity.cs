using Microsoft.CodeAnalysis;
using System.Text;
using System.Security.Cryptography;

internal static class SymbolIdentity
{
    internal static string GetId(ISymbol? symbol)
    {
        if (symbol == null)
            return "";

        if (symbol is IMethodSymbol method)
            symbol = method.ReducedFrom ?? method;

        // An indexer accessor has its own copies of the indexer's parameters.
        if (symbol is IParameterSymbol
            {
                ContainingSymbol: IMethodSymbol
                {
                    AssociatedSymbol: IPropertySymbol indexer
                }
            } parameter &&
            parameter.Ordinal < indexer.Parameters.Length)
            symbol = indexer.Parameters[parameter.Ordinal];

        symbol = symbol.OriginalDefinition;

        string assembly =
            symbol.ContainingAssembly?.Identity.ToString()
            ?? "";

        // Documentation IDs are not unique for functions declared in a body
        // or for type parameters.
        string? documentationId =
            symbol is ITypeParameterSymbol or IMethodSymbol
            {
                MethodKind: MethodKind.AnonymousFunction or
                    MethodKind.LocalFunction
            }
                ? null
                : symbol.GetDocumentationCommentId();

        string identity;

        if (!string.IsNullOrEmpty(documentationId))
        {
            identity = string.Join("|",
                "documentation",
                assembly,
                symbol.Kind,
                documentationId);
        }
        else
        {
            var locations = symbol.Locations
                .Where(x => x.IsInSource)
                .Select(x =>
                    $"{x.SourceTree?.FilePath}:" +
                    $"{x.SourceSpan.Start}:" +
                    $"{x.SourceSpan.Length}")
                .OrderBy(x => x, StringComparer.Ordinal);

            identity = string.Join("|",
                "source",
                assembly,
                symbol.Kind,
                GetId(symbol.ContainingSymbol),
                symbol.Name,
                string.Join(";", locations),
                symbol.ToDisplayString(
                    SymbolDisplayFormat.CSharpErrorMessageFormat));
        }

        return Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(identity)));
    }
}
