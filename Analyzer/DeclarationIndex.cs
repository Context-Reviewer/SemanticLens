using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

internal sealed record Declaration(
    string Kind,
    string Name,
    string Signature,
    string ContainingType,
    string File,
    int StartLine,
    int EndLine, string SymbolId, string ContainingSymbolId, string? MethodKind);

internal static class DeclarationIndex
{
    internal static async Task<List<Declaration>> CollectAsync(
        Project project,
        string sourceRoot)
    {
        var declarations = new List<Declaration>();

        foreach (var document in project.Documents)
        {
            var root = await document.GetSyntaxRootAsync();
            var model = await document.GetSemanticModelAsync();

            if (root == null || model == null)
                continue;

            foreach (var node in root.DescendantNodes())
            {
                if (node is not (
                    AnonymousFunctionExpressionSyntax or
                    ParameterSyntax or
                    TypeParameterSyntax or
                    BaseTypeDeclarationSyntax or
                    DelegateDeclarationSyntax or
                    BaseMethodDeclarationSyntax or
                    PropertyDeclarationSyntax or
                    IndexerDeclarationSyntax or
                    EnumMemberDeclarationSyntax or
                    EventDeclarationSyntax or
                    VariableDeclaratorSyntax or
                    SingleVariableDesignationSyntax or
                    ForEachStatementSyntax or
                    CatchDeclarationSyntax or
                    LocalFunctionStatementSyntax))
                    continue;

                var location = node.GetLocation().GetLineSpan();

                foreach (var symbol in GetDeclaredSymbols(model, node))
                {
                    declarations.Add(new Declaration(
                        symbol.Kind.ToString(),
                        symbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction }
                            ? $"Lambda at {location.StartLinePosition.Line + 1}:{location.StartLinePosition.Character + 1}"
                            : symbol.Name,
                        symbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction }
                            ? $"Anonymous function at {location.StartLinePosition.Line + 1}:{location.StartLinePosition.Character + 1}"
                            : symbol.ToDisplayString(
                                SymbolDisplayFormat.CSharpErrorMessageFormat),
                        symbol.ContainingType?.ToDisplayString() ?? "",
                        Path.GetRelativePath(
                            sourceRoot,
                            document.FilePath ?? document.Name),
                        location.StartLinePosition.Line + 1,
                        location.EndLinePosition.Line + 1,
                        SymbolIdentity.GetId(symbol),
                        SymbolIdentity.GetId(GetDeclaredContainer(symbol)),
                        (symbol as IMethodSymbol)?.MethodKind.ToString()
                    ));
                }
            }
        }

        return declarations;
    }

    private static IEnumerable<ISymbol> GetDeclaredSymbols(
        SemanticModel model,
        SyntaxNode node)
    {
        if (node is AnonymousFunctionExpressionSyntax)
        {
            if (model.GetOperation(node) is IAnonymousFunctionOperation anonymous)
                yield return anonymous.Symbol;
            yield break;
        }

        var symbol = model.GetDeclaredSymbol(node);

        if (symbol != null)
            yield return symbol;

        // A primary constructor shares its syntax with the type.
        if (node is TypeDeclarationSyntax { ParameterList: not null } &&
            symbol is INamedTypeSymbol type)
        {
            foreach (var constructor in type.InstanceConstructors)
            {
                if (IsDeclaredBy(constructor, node))
                    yield return constructor;
            }
        }

        // A positional record parameter can also declare a property.
        if (node is ParameterSyntax &&
            symbol is IParameterSymbol { ContainingType.IsRecord: true } parameter)
        {
            foreach (var property in parameter.ContainingType
                .GetMembers(parameter.Name)
                .OfType<IPropertySymbol>())
            {
                if (IsDeclaredBy(property, node))
                    yield return property;
            }
        }
    }

    // Accessors and backing fields are not declarations; their property is.
    private static ISymbol? GetDeclaredContainer(ISymbol symbol) =>
        symbol.ContainingSymbol switch
        {
            IMethodSymbol { AssociatedSymbol: { } owner } => owner,
            IFieldSymbol { AssociatedSymbol: { } owner } => owner,
            var container => container
        };

    private static bool IsDeclaredBy(ISymbol symbol, SyntaxNode node) =>
        symbol.DeclaringSyntaxReferences.Any(x =>
            x.SyntaxTree == node.SyntaxTree &&
            x.Span == node.Span);
}
