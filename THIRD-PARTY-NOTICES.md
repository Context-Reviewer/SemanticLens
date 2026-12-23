# Third-party dependencies

SemanticLens source is licensed under MIT. NuGet dependencies retain their own licenses. This inventory records the direct package references; it is not a completed license audit or a substitute for upstream notices.

| Package | Version | Upstream package metadata |
|---|---|---|
| Microsoft.Build.Locator | 1.11.2 | https://www.nuget.org/packages/Microsoft.Build.Locator/1.11.2 |
| Microsoft.CodeAnalysis.CSharp.Workspaces | 5.13.0 | https://www.nuget.org/packages/Microsoft.CodeAnalysis.CSharp.Workspaces/5.13.0 |
| Microsoft.CodeAnalysis.Workspaces.MSBuild | 5.13.0 | https://www.nuget.org/packages/Microsoft.CodeAnalysis.Workspaces.MSBuild/5.13.0 |
| Microsoft.Build.Framework | 18.7.1 | https://www.nuget.org/packages/Microsoft.Build.Framework/18.7.1 |
| Microsoft.NET.StringTools | 18.7.1 | https://www.nuget.org/packages/Microsoft.NET.StringTools/18.7.1 |

The launcher uses the .NET Windows Desktop framework and has no direct NuGet package references. Restore resolves additional transitive dependencies. Run `dotnet list Analyzer/SemanticLens.Analyzer.csproj package --include-transitive` to inventory the resolved graph. Review each resolved package's license and preserve required notices before distributing compiled packages or bundled dependencies.
