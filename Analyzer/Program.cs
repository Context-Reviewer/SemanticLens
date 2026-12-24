using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using System.Text.Json;

MSBuildLocator.RegisterDefaults();
if (args.Length > 0 && args[0] == "discover")
{
    Environment.ExitCode = WorkspaceDiscovery.Run(args.Skip(1).ToArray());
    return;
}
await AnalyzeAsync(args);

static async Task AnalyzeAsync(string[] args)
{
    if (args.Length != 1)
    {
        Console.Error.WriteLine("Usage: analyzer <project.csproj>");
        Environment.ExitCode = 1;
        return;
    }

    string projectPath = Path.GetFullPath(args[0]);
    string sourceRoot = Path.GetDirectoryName(projectPath)!;
    string output = Path.GetFullPath("Reports");

    Directory.CreateDirectory(output);

    var workspaceMessages = new List<string>();
    var declarations = new List<Declaration>();

    using var workspace = MSBuildWorkspace.Create();

    workspace.RegisterWorkspaceFailedHandler(e =>
    {
        workspaceMessages.Add(e.Diagnostic.ToString());
        Console.WriteLine(e.Diagnostic);
    });

    Console.WriteLine($"Loading: {projectPath}");

    var project = await workspace.OpenProjectAsync(projectPath);
    var compilation = await project.GetCompilationAsync()
        ?? throw new InvalidOperationException(
            "Compilation unavailable.");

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

    await ReferenceIndex.GenerateAsync(project, sourceRoot, output);
    await CallGraph.GenerateAsync(project, sourceRoot, output);
    await VariableAccess.GenerateAsync(project, sourceRoot, output);
    await Relationships.GenerateAsync(project, sourceRoot, output);

    var ordered = declarations
        .OrderBy(x => x.File)
        .ThenBy(x => x.StartLine)
        .ToArray();

    var diagnostics = compilation.GetDiagnostics()
        .Select(x => new
        {
            Id = x.Id,
            Severity = x.Severity.ToString(),
            Message = x.GetMessage(),
            Location = x.Location.ToString()
        })
        .OrderBy(x => x.Severity, StringComparer.Ordinal)
        .ThenBy(x => x.Id, StringComparer.Ordinal)
        .ThenBy(x => x.Location, StringComparer.Ordinal)
        .ThenBy(x => x.Message, StringComparer.Ordinal)
        .ToArray();

    workspaceMessages.Sort(StringComparer.Ordinal);

    var options = new JsonSerializerOptions
    {
        WriteIndented = true
    };

    File.WriteAllText(
        Path.Combine(output, "analysis.json"),
        JsonSerializer.Serialize(new
        {
            Project = projectPath,
            Documents = project.Documents.Count(),
            Declarations = ordered,
            Diagnostics = diagnostics,
            WorkspaceMessages = workspaceMessages
        }, options));

    using (var writer = new StreamWriter(
        Path.Combine(output, "SOURCE_INDEX.md")))
    {
        writer.WriteLine("# Semantic Source Index");
        writer.WriteLine();

        foreach (var group in ordered.GroupBy(x => x.File))
        {
            writer.WriteLine($"## {group.Key}");
            writer.WriteLine();

            foreach (var item in group)
            {
                writer.WriteLine(
                    $"- **{item.Kind}** `{item.Signature}` " +
                    $"(lines {item.StartLine}-{item.EndLine})");
            }

            writer.WriteLine();
        }
    }

    File.WriteAllLines(
        Path.Combine(output, "DIAGNOSTICS.md"),
        new[] { "# Compiler and Workspace Diagnostics", "" }
        .Concat(workspaceMessages)
        .Concat(diagnostics.Select(x =>
            $"- {x.Severity} {x.Id}: {x.Message} " +
            $"({x.Location})")));

    Console.WriteLine();
    Console.WriteLine("=== ANALYSIS SUMMARY ===");
    Console.WriteLine($"Documents: {project.Documents.Count()}");
    Console.WriteLine($"Declarations: {ordered.Length}");

    foreach (var group in ordered.GroupBy(x => x.Kind))
        Console.WriteLine($"{group.Key}: {group.Count()}");

    int errors = diagnostics.Count(x => x.Severity == "Error");

    Console.WriteLine($"Compiler errors: {errors}");
    Console.WriteLine($"Workspace messages: {workspaceMessages.Count}");
    Console.WriteLine($"Reports: {output}");

    if (errors > 0 || workspaceMessages.Count > 0)
        Console.WriteLine("Review diagnostics before trusting completeness.");

    Environment.ExitCode = errors > 0 ? 2 : 0;
}

static IEnumerable<ISymbol> GetDeclaredSymbols(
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
static ISymbol? GetDeclaredContainer(ISymbol symbol) =>
    symbol.ContainingSymbol switch
    {
        IMethodSymbol { AssociatedSymbol: { } owner } => owner,
        IFieldSymbol { AssociatedSymbol: { } owner } => owner,
        var container => container
    };

static bool IsDeclaredBy(ISymbol symbol, SyntaxNode node) =>
    symbol.DeclaringSyntaxReferences.Any(x =>
        x.SyntaxTree == node.SyntaxTree &&
        x.Span == node.Span);

record Declaration(
    string Kind,
    string Name,
    string Signature,
    string ContainingType,
    string File,
    int StartLine,
    int EndLine, string SymbolId, string ContainingSymbolId, string? MethodKind);
