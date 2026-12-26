using Microsoft.CodeAnalysis;
using System.Text;
using System.Security.Cryptography;

// Lets workspace analysis give projects their own identity. Without a scope,
// identities use assembly names and absolute paths, as single-project reports do.
internal interface IIdentityScope
{
    string GetAssemblyKey(IAssemblySymbol? assembly);
    string GetPath(string path);
    void Observe(string id, ISymbol symbol);
}

internal static class SymbolIdentity
{
    private static readonly AsyncLocal<IIdentityScope?> current = new();
    internal static IIdentityScope? Scope { get => current.Value; set => current.Value = value; }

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

        string assembly = Scope != null
            ? symbol is INamespaceSymbol ? "" : Scope.GetAssemblyKey(
                symbol as IAssemblySymbol ?? symbol.ContainingAssembly)
            : symbol.ContainingAssembly?.Identity.ToString()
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

        // Documentation IDs omit the file scope of C# file-local types.
        // Use the workspace-relative file for the type and all nested members.
        if (Scope != null && documentationId != null)
        {
            for (var type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
                 type != null; type = type.ContainingType)
            {
                if (!type.IsFileLocal) continue;
                documentationId += "|" + GetPath(type.Locations.FirstOrDefault()?.SourceTree?.FilePath);
                break;
            }
        }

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
                    $"{GetPath(x.SourceTree?.FilePath)}:" +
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

        string id = Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(identity)));

        Scope?.Observe(id, symbol);
        return id;
    }

    private static string? GetPath(string? path) =>
        path != null && Scope != null ? Scope.GetPath(path) : path;
}
