using System.Text.Json;

int count = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine($"PASS {++count} · {label}");
}
void Reject(Action action, string label)
{
    try { action(); }
    catch (InvalidDataException) { Check(true, label); return; }
    throw new Exception(label);
}

string folder = args.Length == 0 ? Directory.CreateTempSubdirectory("SemanticLens-contract-").FullName : args[0];
Directory.CreateDirectory(folder);
var request = new AnalysisRequest("Fixture.catalog", "fixture");
var progress = new Capture();
IAnalysisProvider fixture = new FixtureProvider("catalog-reader");
var one = await fixture.AnalyzeAsync(request, progress, default);
Check(progress.Stage == "Reading fixture", "Progress contract");
using var cts = new CancellationTokenSource();
cts.Cancel();
try { await fixture.AnalyzeAsync(request, null, cts.Token); throw new Exception("Expected cancellation"); }
catch (OperationCanceledException) { Check(true, "Provider cancellation"); }

var unsupported = await fixture.AnalyzeAsync(request with { Kind = "other" }, null, default);
var unknown = WorkspaceBuilder.Build(request, [unsupported]);
Check(unknown.Status == "unsupported" && !unknown.Entities.Any() &&
    new WorkspaceQuery(unknown).Diagnostics().Single().Code == "format", "Unsupported capability with diagnostic");

var first = WorkspaceBuilder.Build(request, [one]);
var key = first.Relations[0].Key!;
var two = await new FixtureProvider("independent-reader", key).AnalyzeAsync(request, null, default);
var model = WorkspaceBuilder.Build(request, [one, two]);
var reversed = WorkspaceBuilder.Build(request, [two, one]);
string report = Path.Combine(folder, "semantics.json");
WorkspaceStore.Save(report, model);
var loaded = WorkspaceStore.Load(report);
string second = Path.Combine(folder, "repeat.json");
WorkspaceStore.Save(second, reversed);
Check(File.ReadAllBytes(report).SequenceEqual(File.ReadAllBytes(second)), "Provider order independent serialization");
Check(JsonSerializer.Serialize(loaded) == JsonSerializer.Serialize(model), "Lossless schema 2 round trip");
Check(loaded.Contributions!.Length == 2 && loaded.Contributions.All(c=>c.Limitations.Length > 0), "Provider provenance and limitations");
Check(loaded.Entities.Length == 6 && loaded.Entities.Select(e=>e.Key).Distinct().Count()==6 &&
    loaded.Entities.Count(e=>e.Id=="start")==2, "No merge by ID, name, signature or correlation hint");
Check(loaded.Projects.Select(p=>p.Id).Distinct().Count()==4 && loaded.Variants[0].Id!=loaded.Variants[1].Id,
    "Unit and variant isolation");
Check(loaded.Projects.Any(p=>p.Kind=="package") && loaded.Projects.Any(p=>p.Kind=="module"), "Non-project units");
Check(new[] { one, one with { Artifact = one.Artifact with { Version="v2" } },
    one with { Provider=one.Provider with { Version="2" } },
    one with { Artifact=one.Artifact with { Runtime="other" } },
    one with { Artifact=one.Artifact with { Language="other" } } }
    .Select(p=>WorkspaceBuilder.Build(request,[p]).Entities[0].Key).Distinct().Count()==5,
    "Artifact version, provider version, runtime and language isolation");
Check(Identity.Key("a|b","c")!=Identity.Key("a","b|c"), "Unambiguous identity components");
Reject(()=>WorkspaceBuilder.Build(request,[one, one]), "Reject duplicate contribution");
Reject(()=>WorkspaceBuilder.Build(request,[two]), "Reject orphan supporting evidence");
Reject(()=>WorkspaceBuilder.Build(request,[one with { Data=one.Data with {
    Relations=[one.Data.Relations[0] with { Target=5 }] } },two]), "Reject out-of-scope entity position");
Reject(()=>WorkspaceBuilder.Build(request,[one with { Data=one.Data with {
    Relations=[one.Data.Relations[0] with { Evidence=[new(0,null,"event","observed")] }] } }]),
    "Reject observations without recording");

IWorkspaceQuery q = new WorkspaceQuery(loaded);
var start=first.Entities[0].Key!;
var end=first.Entities[1].Key!;
var variant=loaded.Variants.Single(v=>v.ContributionId==one.Scope).Id;
Check(q.Find(start)?.Name=="Entry" && q.Find("unknown")==null, "Scoped entity lookup");
Check(q.Declarations(start,variant).Select(l=>l.Kind).SequenceEqual(["metadata","binary-relative","reconstructed"]),
    "Multiple location kinds retain order and origin");
Check(!q.Declarations(end).Any() && q.Find(end)!=null, "Declaration-free entity navigable");
Check(q.Entities(externalOnly:true).Count()==2, "External identity filter");
Check(q.Entities(new(ProjectId:q.Find(start)!.ProjectId)).Count()==2, "Module filter");
Check(q.Entities(new(VariantId:variant)).Count()==3, "Variant filter");
Check(q.Incoming(end).Single().Key==key && q.Outgoing(start).Count()==2, "Incoming and outgoing lookup");
Check(q.Outgoing(start,new(RelationshipKind:"Registers",EvidenceStatus:"framework")).Single().Detail=="Convention",
    "Provider-specific meaning and evidence filters");
var proofs=q.Evidence(key).ToArray();
Check(proofs.Length==3 && proofs.Select(p=>p.Id).Distinct().Count()==3 &&
    proofs.Select(p=>p.ContributionId).Distinct().Count()==2, "Independent supporting evidence aggregated");
Check(q.Evidence(key,variant).Count()==2 && !q.Outgoing(start,new(VariantId:variant,EvidenceStatus:"observed")).Any(),
    "Filter evidence in the requested context");
Check(proofs.Single(p=>p.Status=="observed").RecordingId=="sample-42" && proofs.All(p=>p.Status!="confirmed"),
    "Recording does not imply universal reachability");
Check(q.Findings(variant).Single(b=>b.Status=="ambiguous").Candidates.Length==2 &&
    q.Findings(variant).Any(b=>b.Status=="unresolved"), "Ambiguous and unresolved findings preserved");
Check(loaded.DispatchSets.All(s=>s.Candidates.Single().Status=="inferred"), "Inferred candidates remain separate");
Check(q.Find(q.Candidates(key).Single().TargetKey)?.Name=="Candidate", "Candidate query resolves to scoped entity");
Check(q.Units.Any(u=>u.Key==first.Projects[0].Key) && q.Variants.Any(v=>v.Key==first.Variants[0].Key),
    "Scoped unit and variant keys survive composition");
Check(q.Status=="incomplete" && q.Diagnostics().Count()==2, "Partial status and diagnostics");
Check(File.Exists(WorkspacePage.Write(folder,folder)) && !File.Exists(Path.Combine(folder,"workspace.json")),
    "Manifest-free report using shared presentation");

var old = Path.Combine(AppContext.BaseDirectory, "Legacy");
var legacy = WorkspaceStore.Load(Path.Combine(old,"semantics.json"));
var oldQuery = new WorkspaceQuery(legacy);
var classic = oldQuery.Outgoing(legacy.Entities[1].Id,new(RelationshipKind:"Calls")).Single();
Check(legacy.SchemaVersion==1 && oldQuery.Find(classic.TargetKey)?.Name=="Stop" &&
    oldQuery.Declarations(classic.TargetKey).Single().File=="Classic.cs", "Phase 4C entity, declaration and call lookup");
Check(oldQuery.Evidence(classic.Key).Single().Basis=="operation" && legacy.Contributions==null,
    "Preserve legacy evidence without inventing provider versions");
var prior = Directory.CreateDirectory(Path.Combine(folder,"legacy")).FullName;
Check(File.Exists(WorkspacePage.Write(old,prior)), "Legacy HTML regeneration");
Reject(()=>WorkspaceStore.Read(JsonSerializer.SerializeToElement(new { SchemaVersion=999 })), "Reject future schema");
Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name!.StartsWith("Microsoft.CodeAnalysis") ||
    a.GetName().Name!.StartsWith("Microsoft.Build")), "No Roslyn or MSBuild assembly loaded");
Console.WriteLine($"Contract checks: {count}; OVERALL: PASS");

internal sealed class Capture : IProgress<AnalysisProgress>
{
    public string? Stage;
    public void Report(AnalysisProgress value) => Stage = value.Stage;
}
