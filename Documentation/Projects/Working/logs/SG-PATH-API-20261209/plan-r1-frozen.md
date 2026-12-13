# SignalGraph explicit path API plan

## SG-PATH-01 prospective registration

User scope: prepare a plan to replace the ambiguous Paths API with explicit ResolvePath/AddPath/RemovePath operations, use optional parameters with named consumer arguments, restore uniform resolution and explicit missing-path diagnostic expectations. Planning only; no product implementation, build, package adoption, process action or publication is authorized by this request.

Objective: a concrete minimal API and migration plan grounded in current C# and historical PowerShell behavior, including diagnostic propagation, required/optional/default/null distinctions, mutation behavior, compatibility, downstream tests and maintained documentation.

Worker: /root/path_api_plan_worker, requested gpt-6.1-sol/medium. Independent reviewer: /root/path_api_plan_reviewer, requested gpt-6-astra/medium. Explicit dispatch guarantees are separate from unavailable host-observed telemetry. Normal track: established API/diagnostic semantics can be specified with bounded effects and discriminating checks. Lifecycle: registered, W0 proposed. No gate granted.

Authorities: root AGENTS, SP-01/SP-02, worker/reviewer cycle and D1–D8. No root project supplement/nested AGENTS found. Product/source/test/docs outside this record remain read-only. Initial SignalGraph HEAD 4fca16e46980981a85879d0e1e4ad0b151e6758f; existing dirty Paths.cs, Readme.md and Signal.cs are user/session input, not a clean baseline and must remain untouched. Preserve prior logging and path work. Worker owns plan drafting, reviewer writes attributed review phases after freeze and finishes before returning exact verdict.

Acceptance: proposed public signatures and representative named calls; a single canonical resolution engine; explicit expected miss versus malformed path/access error and severity/default propagation; no hidden Critical optional lookup; exact migration scope and temporary compatibility strategy with deletion boundary; finite test and doc delivery; independent exact D1–D8 READY before plan completion. READY does not authorize execution. Use this single record and necessary frozen review evidence under Working/logs/SG-PATH-API-20261209/.

## Worker W0 — proposed execution revision 1

Owner: /root/path_api_plan_worker, explicitly launched gpt-6.1-sol/medium; host-observed model telemetry unavailable. SP-01/SP-02 and D1–D8 govern this plan-only function. No software checks have run and no software acceptance is claimed.

Latest user direction supersedes the registration's provisional compatibility wording: backward compatibility is unnecessary; callers may fail until clearly updated. Adopt a breaking replacement with no compatibility shims. A temporary side-by-side implementation is permitted only if execution demonstrates it simplifies migration, with the exact remaining caller list and deletion in the same aggregate change. No permanent duplicate engine or legacy facade survives completion.

### Evidence and bounded scope

Current evidence is source inspection, not observed runtime proof. In `Src/CSharp/Paths.cs`, Read/TryRead/StepCore(raw) traverse separately from ResolveOne/ResolvePathFromDictionary. An absent unquoted member invokes the latter with its default Critical policy; the returned Signal is discarded by the convenience path, while its logger can already have emitted Critical. Canonical Resolve also treats present null as a miss and catches malformed/access errors into a supplied default. These are explicit correction targets, not a promise to preserve every existing quirk.

Historical `Src/PowerShell/SignalGraph/Utilities/Resolve-PathFromDictionary.ps1` exposes Default, SignalLevel and SignalTags, and wider historical callers choose Information/Warning/Critical. It is read-only historical intent, not a parity oracle. Historical PreventReclone itself was a direct property read; current `MemoryCondenser.cs` uses `Paths.Read(next, "Config.PreventReclone")`.

Targeted C# source inspection (2026-12-09, word-boundary `Paths.` references, excluding bin/obj) found the following migration footprint. Counts include helper uses and are a planning index, not a future accepted baseline or exhaustive compiler analysis:

| Repository/source scope | Occurrences | Files | Migration owner |
|---|---:|---:|---|
| SignalGraph/Src/CSharp | 42 | 8 | SignalGraph worker |
| SovereignTrust.Foundation/Src | 344 | 27 | affected caller worker |
| SovereignTrust.Adapters/Src | 33 | 9 | affected caller worker |
| SDAFusion.Adapters/Src | 9 | 5 | affected caller worker |
| SovereignTrust.Conductor/Src | 14 | 1 | affected caller worker |
| SDA.BDDB.SovereignTrust.Conductor (C# search) | 0 | 0 | no current C# migration |

Foundation's condensers/interpreter/utilities, adapter configuration readers and `SovereignTrust.Conductor/Src/CSharp/Native/NativeConsumer.cs` are concrete caller groups. NativeConsumer also passes Paths.Write as a delegate; replace that delegate with an explicit named-argument adapter and propagate its result through the owning operation. Source tests/docs/PowerShell bindings that actually reference the removed C# surface are affected too; the old pure PowerShell implementation remains historical. Do not scan unrelated repositories or introduce a provider inventory.

### Proposed public contract

Use action-specific public classes, with a single public method each. Signatures below are the proposed contract, not implemented code. Parameter names are versioned public API; all new consumer calls name source/path/value/defaultValue/missingSeverity/signalTags and any nondefault mutation policy. Use a single signature per operation, avoiding string-default versus severity overload ambiguity.

```csharp
PathResolution ResolvePath.From(object source, string path,
    PathDefault defaultValue = default(PathDefault),
    string missingSeverity = null, string[] signalTags = null);
PathMutation AddPath.To(object source, string path, object value,
    string[] signalTags = null);
PathMutation ReplacePath.At(object source, string path, object value,
    string missingSeverity = "Critical", string[] signalTags = null);
PathMutation SetPath.To(object source, string path, object value,
    bool createParents = true, string[] signalTags = null);
PathMutation RemovePath.From(object source, string path,
    string missingSeverity = null, string[] signalTags = null);
```

`PathDefault` is a small value type: zero/default means unspecified; `PathDefault.Supplied(object value)` means supplied, including null. It carries presence plus value internally, with no public hasDefault flag and no overload set. This preserves optional parameters while distinguishing omitted/default-null. `missingSeverity: null` means quiet expected absence; any supplied string is validated by existing severity rules. Invalid severity is an argument error before traversal/mutation. Actual malformed syntax/access failures are always Critical and never downgraded by missingSeverity or hidden by defaultValue.

`PathResolution` exposes `Status` (Found, Missing, Defaulted, InvalidPath, AccessFailure), `Value`, and `Signal`; `PathMutation` exposes `Status` (Added, Replaced, Removed, UnchangedMissing, Conflict, InvalidPath, AccessFailure), `Changed`, and `Signal`. Defaulted means the path was absent, not found. Status is the presence/error oracle even when Value is null; do not infer existence from Signal.HasResult, truthiness or Signal.Failure. Signal.Result mirrors Value for consumers needing the existing Signal format, but does not encode the missing-versus-null distinction. These two bounded result types make ownership/error handling explicit without adding another resolver engine.

Resolve: empty path selects source identity (including null); null path, empty alternatives/segments, unbalanced quotes/brackets and invalid index/filter syntax are InvalidPath. Parse the entire expression first, so malformed alternatives cannot be masked by an earlier match/default. Traverse comma alternatives in order; first Found wins, including explicit null/false/zero/empty string/empty collection. A missing/null intermediate with further segments is Missing; a terminal member present with null is Found. Out-of-range valid indices and unmatched filters/XML selection are Missing; filter result shape and XML scalar/list conversion otherwise retain the affected existing contract. AccessFailure means a supported host getter/setter/enumeration/XML parse failed, or a traversal host cannot support the requested operation; it must not become an expected miss. On all-alternatives-missing, apply a supplied default (Defaulted) or return Missing; emit exactly one final absence diagnostic if missingSeverity is supplied, even with a default. Found emits no absence diagnostics. Candidate misses never emit their own entries/logger messages. Diagnostic entries include path and outcome, validated level/tags, and captured exception for actual errors, using the existing Signal logging seam. No direct/global logger call bypasses that seam.

Mutations: Add is insert-only, existing terminal (including null) is Conflict/Critical, missing parent is AccessFailure/Critical. Replace requires an existing terminal; absent path returns UnchangedMissing with selected missingSeverity and no write. Set is the explicit upsert replacing current Write usage: existing terminal is replaced, missing terminal is added; createParents creates only absent dictionary member parents, never overwrites a present null/scalar/unsupported parent and never grows a list implicitly. With createParents false, missing parent is AccessFailure. Remove deletes an existing dictionary member or list index (list shifts); missing target is UnchangedMissing with selected missingSeverity and no write. Present null counts as existing for every mutation. Mutation targets must be a single concrete member/index path: alternatives, filters, list name-selection, XML tails and Signal symbolic selectors are InvalidPath rather than ambiguous multi-target writes. Quoted literal members retain quoting rules. Prevalidate syntax, reachable host operations and required parent creations before writing; on failed access, report AccessFailure, do not claim Changed=false if any earlier write succeeded. No transaction/rollback guarantee is added; return Changed reflecting observed mutation and stop dependent processing on partial failure. Preserve live object identity; no JSON roundtrip or implicit reparse.

All operation classes delegate to one internal parsed-path/traversal implementation, with a structured internal presence/failure result and no logging during traversal. Resolve and mutation parent traversal share it; diagnostic policy runs only at the operation boundary. Remove Read/TryRead raw traversal and recursive fallback to old public resolver. Mutation-specific terminal handling does not become an independent read engine.

### Consumer behavior and complete old-surface disposition

Representative migrated PreventReclone lookup:

```csharp
var lookup = ResolvePath.From(source: next, path: "Config.PreventReclone",
    defaultValue: PathDefault.Supplied(false), missingSeverity: null);
operationSignal.MergeSignal(lookup.Signal);
if (lookup.Status == PathResolutionStatus.InvalidPath ||
    lookup.Status == PathResolutionStatus.AccessFailure) return operationSignal;
if (ValueData.Truth(lookup.Value)) { /* existing reclone branch */ }
```

Required lookup uses `ResolvePath.From(source: request, path: "Plan", missingSeverity: "Critical")`; merge the returned Signal into the owning operation before branching and fail on Missing/error. A warning default uses `defaultValue: PathDefault.Supplied(0), missingSeverity: "Warning"`. Explicit null uses `defaultValue: PathDefault.Supplied(null)`. A mutation uses `SetPath.To(source: next, path: "Config.Iteration", value: iteration, createParents: true)`; merge its Signal and stop on error/partial mutation before dependent work. Every wrapper must propagate or return the operation Signal; value-only helpers cannot silently discard errors, including Information/Warning entries. Where no owner Signal exists, return the PathResolution/PathMutation to the caller rather than manufacturing a hidden sink. Required convenience behavior must be explicit at each caller; do not mechanically convert errors into false/zero/empty values.

| Existing public surface | Final disposition |
|---|---|
| Read, TryRead, Required, ResolvePathFromDictionary, ResolveInnerPathFromDictionary, GetResolvedValueFromPathSignal | ResolvePath.From plus explicit status/Signal handling; remove old members |
| Write | SetPath.To; choose AddPath/ReplacePath when caller intent requires strict existence semantics |
| TryMember, WriteMember | `PathMembers.TryGet(source: ..., key: ..., out value)` / `PathMembers.Set(source: ..., key: ..., value: ...)`, exact single-member host access, never path parsing; retained host behavior tested |
| NewDictionary | `ValueData.NewDictionary()`; preserve case-insensitive ordered representation |
| Split, Quote, Symbol, InvokeParseFilterSegment | `PathSyntax.Split`, `.Quote`, `.Symbol`, `.ParseFilterSegment` only where external tests/callers need grammar services; otherwise internalize after targeted call search |
| ResolvePathHydration | `HydrationPath.Expand(compactPath: ..., signalFirst: ...)`, same Signal result and existing compact expansion contract |
| PathFilter, FilterSegment | internal parser models unless an actual external use requires public PathSyntax models; no second grammar authority |
| internal Step and parser/traversal helpers | single internal engine; migrate Graph/other internal callers to its structured result, never back through public policy/logging |

PathMembers is an exact-member utility with explicit methods, not another mixed path bag. Preserve or correct its failure behavior through the operation boundary; consumers must not use it to build competing dot-path traversal. ValueData.String currently hides Paths.Read; either rewrite affected consumers to explicit lookup plus ValueData.Text or change the helper to return a PathResolution-compatible result and migrate its consumers in the same change. Prefer removing the path-reading overload, retaining scalar conversion; no value-only path accessor remains to discard diagnostic Signals.

### Ordered future execution and finite acceptance

1. Upon explicit implementation authorization, coordinator revalidates SG-PATH-01 scope/Normal track, actual authorities and worktree state. Capture current affected dirty diff/preimages, then preserve user-owned Paths/Readme/Signal logging changes. The recorded HEAD/counts are discovery context only. A competing writer/context mismatch stops affected edits under SP-01. Read applicable project supplements/nested instructions in each consumer repository before mutation. Register the aggregate implementation outcome in this same campaign and dispatch configured worker/reviewer under SP-02; this plan's READY is its proposed-action gate, not implementation authority.
2. Implement result/default types and one engine/action API in SignalGraph, migrate internal helpers/callers and affected contract tests. Use current grammar/host semantics as the baseline except the explicit fixes above. Prefer breaking removal immediately; if a temporary parallel facade is necessary, record its finite remaining call sites and remove it in step 3. Intermediate compile failures while migrating callers are acceptable. Preserve the existing Signal logger integration; do not redesign logging, serialization, package layout or unrelated APIs.
3. Migrate the bounded source groups above and their directly affected tests/PowerShell C# bindings. Classify each lookup optional/defaulted/required and each write add/replace/upsert/remove. Name arguments at every new call, including lambdas replacing delegates; merge/return Signals and branch on statuses at the actual owning operation. Update active helper callers and compile failures; no compatibility ABI promise. Update `SignalGraph/Src/CSharp/Readme.md`, root README's relevant examples, `MIGRATION_3.0.md` and `CONVERSION_MAPPING.md` with replacement table, named examples, null/default/error rules, mutation limits and diagnostic ownership. Preserve historical migration facts as historical; add a clearly dated breaking-API section rather than silently changing old adoption claims. Update directly affected fixture/corpus expectations only for the specified behavior changes.
4. Required behavior evidence addresses the observed hidden-Critical defect and the new contract, not optional instrumentation. Extend existing SignalGraph xUnit suites with a capturing ILogger on the current logger seam: quiet missing PreventReclone returns Defaulted(false), with zero Critical entries/emissions; Information/Warning/Critical all-missing with/without default each create one matching Signal entry and one expected logger event, including tags and merge into the parent; required Critical missing fails owning operation. Earlier alternative misses followed by Found emit zero miss diagnostics. Check omitted versus supplied-null default, present terminal null/false/zero/empty string/empty collection, null intermediate, invalid syntax even with default/earlier match, throwing getter/access/XML errors, and invalid severity. Cover mutation insert collision, replace missing, remove missing/no-op, present-null mutation, createParents policy, partial write error truthfulness, quoted keys and supported list index deletion; rejected complex targets never write.
5. Reuse unaffected existing test oracles. Run the affected named suites for symbols (`$`, `*`, `#`, `%`, `@`), quoted dots/commas/escapes, filters, list indices/name matching, XML dotted/slash XPath, native scalar shapes, identity, dictionary host access, mutation and explicit reparse. Do not claim historical PowerShell parity. Future execution commands from SignalGraph root: `dotnet test Tests/SignalGraph.Tests/SignalGraph.Tests.csproj -c Release -p:GeneratePackageOnBuild=false` and `dotnet build Src/CSharp/SignalGraph.csproj -c Release -p:GeneratePackageOnBuild=false`. Run existing PowerShell package/native/quoted-write checks only where their C# bindings/inputs changed, in a fresh process against the candidate assembly; retain meaningful failures, rerun affected checks after correction.
6. Final migration closure: targeted `rg -n '\bPaths\.'` across the six stated repositories' active C#/C# binding/doc scopes must show no active old calls/delegates (historical records explicitly excluded). Focused review/search of action calls checks named parameters and Signal ownership; no custom analyzer. Build each changed consumer project and run its directly affected existing test project using `dotnet build <changed-project.csproj> -c Release` / `dotnet test <affected-test.csproj> -c Release`, resolving references to the same candidate artifact. Foundation's existing Tests/CSharp suites, SovereignTrust.Adapters Tests/CSharp data/intelligence/storage/transport suites, SDAFusion.Adapters Tests/CSharp domain/media suites and Conductor Tests/Conductor.Tests.csproj are the bounded selection menu: run the suites whose compiled sources/lookup contracts changed, with explicit selection recorded, not every provider campaign. Run Conductor NativeCorpusTests and NativeSignalLoggingTests against candidate dependencies to establish end-to-end optional configuration/diagnostic closure. Record candidate artifact identity and dependency pins; package/harness preparation occurs only if necessary to exercise those existing harnesses. No publication/deployment/adoption is implied.
7. Freeze aggregate implementation/diff and check receipts; independent configured reviewer applies R1–R8 once to the complete API/caller/doc change and affected regressions. No remaining old facade, active old calls, silent diagnostic drops, failing affected builds/tests, or unsupported skip can be accepted. Ordinary fixes remain in this function; changed scope/authority/oracle/risk requires affected READY before dependent work. Stop dependent work on uncertain/partial mutation, missing required access/authority or unavailable acceptance evidence. The result review closes the software function; no commit/push/publish/deployment is authorized by this plan request.

Only this Working record and necessary exact frozen review evidence are plan outputs. Their reader is the implementation worker/coordinator and independent reviewer; retain them as the single SG-PATH-01 handoff/history. Product/test/doc changes above are future deliverables, owned by the future implementation worker. No additional framework, campaign or report is proposed.
