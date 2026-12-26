using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using System.Text.Json;

internal static class Relationships
{
    // Through is the type that establishes the link. It differs from the
    // member's own type when an interface is satisfied by a base class.
    internal sealed record Relationship(
        string Kind,
        string SourceId,
        string Source,
        string TargetId,
        string Target,
        string TargetAssembly,
        string Through,
        string File,
        int Line,
        int Column);

    // A dispatch destination that static types allow, not observed execution.
    internal sealed record PossibleTarget(
        string CallerId,
        string Caller,
        string DeclaredTargetId,
        string TargetId,
        string Target,
        string File,
        int Line,
        int Column);

    // Source types declared by one project, in a stable order.
    internal static async Task<INamedTypeSymbol[]> GetTypesAsync(Project project)
    {
        var types = new HashSet<INamedTypeSymbol>(
            SymbolEqualityComparer.Default);

        foreach (var document in project.Documents)
        {
            var root = await document.GetSyntaxRootAsync();
            var model = await document.GetSemanticModelAsync();

            if (root == null || model == null)
                continue;

            foreach (var node in root.DescendantNodes()
                .OfType<BaseTypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(node) is INamedTypeSymbol type)
                    types.Add(type);
            }
        }

        return types
            .OrderBy(Display, StringComparer.Ordinal)
            .ToArray();
    }

    internal static IEnumerable<Relationship> Collect(
        IEnumerable<INamedTypeSymbol> types,
        string sourceRoot, bool preserveThrough = false) =>
        GetRelationships(types, sourceRoot)
            .DistinctBy(x => (x.Kind, x.SourceId, x.TargetId, preserveThrough ? x.Through : ""));

    internal static async Task GenerateAsync(
        Project project,
        string sourceRoot,
        string output)
    {
        var compilation = await project.GetCompilationAsync()
            ?? throw new InvalidOperationException(
                "Compilation unavailable.");

        var orderedTypes = await GetTypesAsync(project);

        var relationships = Collect(orderedTypes, sourceRoot)
            .OrderBy(x => x.File, StringComparer.Ordinal)
            .ThenBy(x => x.Line)
            .ThenBy(x => x.Column)
            .ThenBy(x => x.Kind, StringComparer.Ordinal)
            .ThenBy(x => x.Source, StringComparer.Ordinal)
            .ThenBy(x => x.Target, StringComparer.Ordinal)
            .ToArray();

        var possible = (await GetPossibleTargetsAsync(
                project, compilation, orderedTypes, sourceRoot))
            .OrderBy(x => x.File, StringComparer.Ordinal)
            .ThenBy(x => x.Line)
            .ThenBy(x => x.Column)
            .ThenBy(x => x.Target, StringComparer.Ordinal)
            .ThenBy(x => x.TargetId, StringComparer.Ordinal)
            .ToArray();

        File.WriteAllText(
            Path.Combine(output, "relationships.json"),
            JsonSerializer.Serialize(new
            {
                RelationshipCount = relationships.Length,
                PossibleTargetCount = possible.Length,
                Relationships = relationships,
                PossibleTargets = possible
            }, new JsonSerializerOptions
            {
                WriteIndented = true
            }));

        using var writer = new StreamWriter(
            Path.Combine(output, "RELATIONSHIPS.md"));

        writer.WriteLine("# Semantic Relationships");
        writer.WriteLine();
        writer.WriteLine($"Implementations and overrides: {relationships.Length}");
        writer.WriteLine($"Possible dispatch targets: {possible.Length}");

        foreach (var group in relationships.GroupBy(x => x.Kind))
        {
            writer.WriteLine();
            writer.WriteLine($"## {group.Key}");
            writer.WriteLine();

            foreach (var item in group)
                writer.WriteLine(
                    $"- `{item.Source}` -> `{item.Target}` " +
                    $"({item.File}:{item.Line}, through `{item.Through}`)");
        }

        writer.WriteLine();
        writer.WriteLine("## PossibleTarget");
        writer.WriteLine();

        foreach (var item in possible)
            writer.WriteLine(
                $"- `{item.Caller}` -> `{item.Target}` " +
                $"({item.File}:{item.Line}:{item.Column})");

        Console.WriteLine(
            $"Implementations and overrides: {relationships.Length}");
        Console.WriteLine(
            $"Possible dispatch targets: {possible.Length}");
    }

    private static IEnumerable<Relationship> GetRelationships(
        IEnumerable<INamedTypeSymbol> types,
        string sourceRoot)
    {
        foreach (var type in types)
        {
            foreach (var member in type.GetMembers().Where(IsIndexable))
            {
                ISymbol? overridden = member switch
                {
                    IMethodSymbol x => x.OverriddenMethod,
                    IPropertySymbol x => x.OverriddenProperty,
                    IEventSymbol x => x.OverriddenEvent,
                    _ => null
                };

                if (overridden != null)
                    yield return Create(
                        "Overrides", member, overridden, type, sourceRoot);

                // An interface can reimplement a member of its base interface.
                if (type.TypeKind != TypeKind.Interface)
                    continue;

                foreach (var target in GetExplicitTargets(member))
                    yield return Create(
                        "Implements", member, target, type, sourceRoot);
            }

            if (type.TypeKind == TypeKind.Interface)
                continue;

            foreach (var member in type.AllInterfaces
                .SelectMany(x => x.GetMembers())
                .Where(IsIndexable))
            {
                var implementation =
                    type.FindImplementationForInterfaceMember(member);

                if (implementation == null ||
                    !IsIndexable(implementation) ||
                    Same(implementation, member) ||
                    implementation.ContainingType.TypeKind ==
                        TypeKind.Interface ||
                    // A derived type that merely inherits an established
                    // interface map supplies no new implementation evidence.
                    SymbolIdentity.Scope != null && type.BaseType is { } parent &&
                        SymbolEqualityComparer.Default.Equals(
                            parent.FindImplementationForInterfaceMember(member), implementation) ||
                    !IsInSource(implementation) && !IsInSource(member))
                    continue;

                yield return Create(
                    "Implements", implementation, member, type, sourceRoot);
            }
        }
    }

    private static async Task<List<PossibleTarget>> GetPossibleTargetsAsync(
        Project project,
        Compilation compilation,
        INamedTypeSymbol[] types,
        string sourceRoot)
    {
        var results = new List<PossibleTarget>();
        var cache = new Dictionary<
            (string Target, string Receiver), IMethodSymbol[]>();

        foreach (var document in project.Documents)
        {
            var root = await document.GetSyntaxRootAsync();
            var model = await document.GetSemanticModelAsync();

            if (root == null || model == null)
                continue;

            foreach (var syntax in root.DescendantNodes()
                .OfType<InvocationExpressionSyntax>())
            {
                if (model.GetOperation(syntax) is not IInvocationOperation
                    {
                        IsVirtual: true,
                        TargetMethod: { MethodKind: not MethodKind.DelegateInvoke }
                            target
                    } invocation)
                    continue;

                var receiver = invocation.Instance?.Type
                    ?? target.ContainingType;

                var key = (
                    SymbolIdentity.GetId(target) + Display(target),
                    SymbolIdentity.GetId(receiver) + Display(receiver));

                if (!cache.TryGetValue(key, out var destinations))
                {
                    destinations = FindDestinations(
                        compilation, types, target, receiver);

                    cache.Add(key, destinations);
                }

                var caller = model.GetEnclosingSymbol(syntax.SpanStart);
                var position = syntax.GetLocation()
                    .GetLineSpan().StartLinePosition;

                results.AddRange(destinations.Select(x => new PossibleTarget(
                    SymbolIdentity.GetId(caller),
                    caller == null ? "(Unknown)" : Display(caller),
                    SymbolIdentity.GetId(target),
                    SymbolIdentity.GetId(x),
                    Display(x.OriginalDefinition),
                    Path.GetRelativePath(
                        sourceRoot,
                        document.FilePath ?? document.Name),
                    position.Line + 1,
                    position.Character + 1)));
            }
        }

        return results;
    }

    // All symbols must belong to the given compilation. unknownArguments means
    // the call uses a type this compilation cannot see, so only open generic or
    // variant implementations can match it.
    internal static IMethodSymbol[] FindDestinations(
        Compilation compilation,
        INamedTypeSymbol[] types,
        IMethodSymbol target,
        ITypeSymbol receiver,
        bool unknownArguments = false) =>
        types
            .Select(x => FindDestination(
                compilation, x, target, receiver, unknownArguments))
            .OfType<IMethodSymbol>()
            .Where(x => !x.IsAbstract &&
                !x.IsImplicitlyDeclared &&
                !Same(x, target))
            .DistinctBy(x => SymbolIdentity.GetId(x))
            .ToArray();

    private static IMethodSymbol? FindDestination(
        Compilation compilation,
        INamedTypeSymbol type,
        IMethodSymbol target,
        ITypeSymbol receiver,
        bool unknownArguments)
    {
        if (type.TypeKind == TypeKind.Interface ||
            !IsCompatible(compilation, type, receiver))
            return null;

        if (target.ContainingType.TypeKind != TypeKind.Interface)
        {
            if (unknownArguments)
            {
                var ancestor = type;

                while (ancestor != null &&
                    !Same(ancestor, target.ContainingType))
                    ancestor = ancestor.BaseType;

                if (ancestor == null || !CanAcceptUnknown(ancestor))
                    return null;
            }

            return FindMostDerived(type, target);
        }

        foreach (var contract in type.AllInterfaces)
        {
            if (!Same(contract, target.ContainingType) ||
                !IsCompatible(compilation, contract, target.ContainingType) ||
                unknownArguments && !CanAcceptUnknown(contract))
                continue;

            var member = contract.GetMembers(target.Name)
                .FirstOrDefault(x => Same(x, target));

            if (member != null &&
                type.FindImplementationForInterfaceMember(member)
                    is IMethodSymbol implementation)
                return FindMostDerived(type, implementation)
                    ?? implementation;
        }

        return null;
    }

    private static IMethodSymbol? FindMostDerived(
        INamedTypeSymbol type,
        IMethodSymbol target)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            foreach (var method in current.GetMembers(target.Name)
                .OfType<IMethodSymbol>())
            {
                for (var candidate = method;
                    candidate != null;
                    candidate = candidate.OverriddenMethod)
                {
                    if (Same(candidate, target))
                        return method;
                }
            }
        }

        return null;
    }

    private static bool CanAcceptUnknown(INamedTypeSymbol type) =>
        HasTypeParameter(type) ||
        type.OriginalDefinition.TypeParameters.Any(
            x => x.Variance != VarianceKind.None);

    // Open generic types are kept, because their arguments are unknown here.
    private static bool IsCompatible(
        Compilation compilation,
        ITypeSymbol type,
        ITypeSymbol target)
    {
        if (HasTypeParameter(type) || HasTypeParameter(target))
            return true;

        var conversion = compilation.ClassifyCommonConversion(type, target);

        return conversion.Exists &&
            conversion.IsImplicit &&
            !conversion.IsUserDefined;
    }

    internal static bool HasTypeParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol x => HasTypeParameter(x.ElementType),
        IPointerTypeSymbol x => HasTypeParameter(x.PointedAtType),
        INamedTypeSymbol x =>
            x.TypeArguments.Any(HasTypeParameter) ||
            x.ContainingType != null && HasTypeParameter(x.ContainingType),
        _ => false
    };

    private static IEnumerable<ISymbol> GetExplicitTargets(ISymbol member) =>
        member switch
        {
            IMethodSymbol x => x.ExplicitInterfaceImplementations,
            IPropertySymbol x => x.ExplicitInterfaceImplementations,
            IEventSymbol x => x.ExplicitInterfaceImplementations,
            _ => []
        };

    // Accessors are represented by their property or event.
    private static bool IsIndexable(ISymbol symbol) =>
        !symbol.IsImplicitlyDeclared &&
        symbol is IPropertySymbol or IEventSymbol or
            IMethodSymbol { AssociatedSymbol: null };

    private static bool IsInSource(ISymbol symbol) =>
        symbol.Locations.Any(x => x.IsInSource);

    private static bool Same(ISymbol left, ISymbol right) =>
        SymbolEqualityComparer.Default.Equals(
            left.OriginalDefinition,
            right.OriginalDefinition);

    private static string Display(ISymbol symbol) =>
        symbol.ToDisplayString(
            SymbolDisplayFormat.CSharpErrorMessageFormat);

    private static Relationship Create(
        string kind,
        ISymbol source,
        ISymbol target,
        INamedTypeSymbol through,
        string sourceRoot)
    {
        // For inherited implementations the evidence is the type that
        // establishes the contract, possibly in a different project.
        var location = (SymbolIdentity.Scope != null && !Same(source.ContainingType!, through)
                ? through.Locations : source.Locations)
            .Concat(through.Locations)
            .First(x => x.IsInSource)
            .GetLineSpan();

        return new Relationship(
            kind,
            SymbolIdentity.GetId(source),
            Display(source.OriginalDefinition),
            SymbolIdentity.GetId(target),
            Display(target.OriginalDefinition),
            target.ContainingAssembly?.Name ?? "",
            Display(through),
            Path.GetRelativePath(sourceRoot, location.Path),
            location.StartLinePosition.Line + 1,
            location.StartLinePosition.Character + 1);
    }
}
