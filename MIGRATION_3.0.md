# SignalGraph 3.0.0 migration handoff

## Canonical Signal returns — 2026-12-12

Current local candidate: **SovereignTrust.SignalGraph 3.0.1-signalreturn.20261212.2**, from `artifacts/SG-SIGNALRETURN-20261212/producer-r2/final-packages`; exact immutable package/DLL/PDB identities and review state are in the owner Working handoff. This breaking API requires rebuilding every consumer even though AssemblyVersion remains 3.0.0.0. Older dated candidate/API examples below are historical and superseded by this section; accepted archive bytes remain unchanged. No publication or downstream acceptance is implied.

All five `SignalPath.Resolve/Set/Remove/Append/Move` methods return canonical `Signal` directly. Resolve.Result is the raw value; successful mutation Result retains source identity. Merge the returned Signal into the enclosing operation, check failure before dependent reads/writes/dispatch, then consume Result. Original entry/origin/exception/context references merge once without a second logger event; equal-text distinct entries remain distinct. Parent merge does not inherit child Result or PathOutcome. Only the actual execution edge applies terminal Critical policy.

```csharp
var owner = Signal.Start("ReadConfig");
var read = SignalPath.Resolve(source: config, path: "Enabled",
    defaultValue: false, missingSeverity: SignalLevel.Information);
owner.MergeSignal(read);
if (read.Failure()) return owner;
var enabled = ValueData.Truth(read.Result);
var write = SignalPath.Set(source: config, path: "Selected", value: enabled);
owner.MergeSignal(write);
if (write.Failure()) return owner;
owner.Result = enabled;
return owner;
```

`Resolve(object source, string path, object defaultValue = null, SignalLevel missingSeverity = SignalLevel.Unspecified, string[] signalTags = null)` treats omitted OR explicit-null default as no default. Absence is Missing/null; nonnull false/0/empty string/empty collection is Defaulted with the exact raw default. Present-null is Found-null and stops alternatives even when a default exists. Remove PathDefault.Supplied(x) in favor of named defaultValue:x; runtime x==null deliberately changes Defaulted-null to Missing. PathDefault, PathResolution/PathMutation wrappers, throwing accessors and PathOperationException transport are removed.

Concrete get-only `[JsonIgnore] Signal.PathOutcome` holds immutable `PathOutcomeData`: nullable ResolutionStatus or MutationStatus (exactly one), nullable Changed (mutation only), and ordered immutable MissingFilterArrays. Use typed status for presence, never HasResult/truthiness. Actual visited r5 facts, quoted numeric-bracket literals, rollback and source identity remain unchanged; residual writes on failed setters remain Changed=true. No ISignal or persistence expansion: DTO/graph/snapshot projections omit PathOutcome and reconstruct null attachment.

SignalLevel is exactly Unspecified=0, Information=1, Warning=2, Critical=3. All four are concrete state/log/wire levels and roundtrip through explicit textual mapping; undefined/numeric-wire inputs reject. Only Resolve/Remove missing-policy omitted/Unspecified becomes Critical after validation; explicit Information/Warning/Critical remains selected. There is no quiet missing sentinel. Successful mutations stay unlogged; the separately governed severity-free legacy removal retains its existing quiet terminal behavior. Pure conversion/predicate/framework helpers retain raw contracts; expected path failure propagates as canonical diagnostics with local stop.


Target: Foundation session `ahp-session:/26dc0988-da2a-4551-b2dc-04b7f006bb47`.

This is an intentional breaking migration to current PowerShell conventions, covering both Foundation's C# callers and PowerShell scripts. SignalGraph does not edit Foundation scripts as part of this task. Root delivers this exact handoff after Astra implementation approval; notification receipt is recorded in POWERSHELL_CONVENTIONS_PLAN.md. Delivery does not imply Foundation has migrated.

## Historical 3.0.0 artifact and assembly pin

Historical baseline only; enum consumers use the exact .1 delivery pins below. Package: **SovereignTrust.SignalGraph 3.0.0**, target **netstandard2.0**, namespace **SignalGraph**. Local rebuilt assembly: `C:/GitHub/SiliconDreamArtists/SignalGraph/Src/CSharp/bin/Release/netstandard2.0/SignalGraph.dll`. Local package: `C:/GitHub/SiliconDreamArtists/SignalGraph/Src/CSharp/bin/Release/SovereignTrust.SignalGraph.3.0.0.nupkg`. This task does not publish it.

Update package/version/assembly-path pins together. Start a **fresh PowerShell process** after replacing the assembly; a process already holding 2.x cannot reliably replace the loaded CLR identity. Do not mix old type-data registrations with the new assembly. Reflection/public-surface tests verify old names and numeric enums are absent.

## From → To

| From | To |
|---|---|
| `Signal.Named(name, reversePointer)`; `Signal.StartSignal(...)` | `Signal.Start(name)` or `Signal.Start(name, reversePointer)` |
| `Signal.Start(value)` inferred typed result | `var s = Signal.Start(name); s.SetResult(value);` or explicit `new Signal<T>()` / `new Signal<T>(value)` |
| `new Signal<T>(createDefaultResult:true)` | `new Signal<T>()`, then explicitly SetResult; no auto creation |
| `PSLogInformation(message,tags)` | `LogInformation(message)` / `LogInformation(message,string[] tags)`; returns same Signal |
| `PSLogWarning(message,tags)` | `LogWarning(message)` / `LogWarning(message,string[] tags)`; returns same Signal |
| `PSLogCritical(message,tags,error)` | `LogCritical(message,string[] tags,Exception exception)`; ErrorRecord caller passes error.Exception |
| `LogCritical(message,exception)` old C# | `LogCritical(message,null,exception)` |
| `LogInformation/Warning(message,exception)` old C# | `LogMessage(SignalLevel.Information/SignalLevel.Warning,message,null,exception)` |
| `PSLogVerbose/PSLogRetry` | `LogVerbose/LogRetry(message)`; Information plus Verbose/Retry tag; returns same Signal |
| `PSLogMessage` / `LogParity` | `LogMessage(level,message[,string[] tags[,Exception exception]])` |
| `entry = signal.LogInformation(...)` | `signal.LogInformation(...); entry = signal.Entries[signal.Entries.Count - 1];` |
| `.Failure` / `.Success` properties | `.Failure()` / `.Success()` methods |
| CheckForLevelFailure/Success | Failure()/Success(), exact Critical equality; no configurable numeric threshold |
| MergeSignalAndCheckForFail | MergeSignalAndVerifyFailure(Signal[]) |
| SignalFeedbackEntry | SignalEntry |
| ISignalFeedbackEntry | ISignalEntry |
| SignalFeedbackEntryComparer | SignalEntryComparer; equality CreatedDate/Message/Level |
| `List<SignalFeedbackEntry>` / old Entries contracts | `List<SignalEntry>` / canonical ISignal, ISignal<T>, ISignalEntry |
| SignalFeedbackLevel and numeric comparisons/wire levels | SignalLevel.Unspecified/Information/Warning/Critical; wire names parse case-insensitively |
| Retry/VerboseInformation/SensitiveInformation severity | Information with Retry/Verbose/SensitiveInformation **tags** |
| SignalFeedbackNature / Nature | suitable textual Tags; no Nature field |
| MessageFull/Version | removed; use Message/Meta for application-specific data |
| SetFeedbackLevel/max-history recalculation | UpdateLevel(SignalLevel newLevel[,string[] tags]); ordered Recovery/Mute semantics |
| old numeric ordinary JSON | current-field textual acyclic DTO described below |
| graph envelope version 1 | graph envelope version 2; v1 explicitly rejected, migrate through a 3.0.0 producer |
| Graph.Complete() | **unchanged**; never rename to Finalize |

## Exact canonical signatures

### Complete ancillary removal/change inventory against the 2.x baseline

The main table above is not sufficient for a downstream compile migration. The following additional public members are intentionally removed or changed; the matching ISignal members are removed/changed with them.

| Removed/changed baseline member | Concrete replacement |
|---|---|
| Signal.LevelName | `Severity.ToWireName(signal.Level)` for the canonical textual name |
| Signal.EntryMessages | `signal.Entries.Select(e => e.Message)`; add explicit presentation formatting if required |
| Signal.CriticalEntries | `signal.Entries.Where(e => e.Level == SignalLevel.Critical)` |
| Signal.CriticalEntryMessages | `signal.Entries.Where(e => e.Level == SignalLevel.Critical).Select(e => e.Message)` |
| Signal.CriticalSummary | `string.Join(",", signal.Entries.Where(e => e.Level == SignalLevel.Critical).Select(e => e.Message))` |
| Signal.GetFeedbackEntries(minimumSeverityToGet) | Prefer explicit named selection, e.g. warnings+criticals: `signal.Entries.Where(e => e.Level == SignalLevel.Warning || e.Level == SignalLevel.Critical).Select(e => $"<{e.Level}>{e.Message}")`; if an application truly needs ordering, define its own helper for the four concrete levels |
| Signal.GetExceptionMessage(Exception) | `ex == null ? string.Empty : " - " + ex.Message`; serialized exceptions now use entry.Meta diagnostic fields |
| Signal.CreateFeedbackEntry(severity,message,exception) | `signal.LogMessage(level,message,null,exception)` to create/retain a canonical entry; forwarding-only callers should call their host ILogger directly |
| Signal.SetFeedbackLevel() | Removed; do not recompute max(history), because doing so undoes Recovery/Mute. Use ordered Log*/MergeSignal or UpdateLevel |
| Signal.SetFeedbackLevel(SignalFeedbackLevel) | `signal.UpdateLevel(SignalLevel.Warning)` etc. This method returns void; inspect signal.Level afterward |
| Signal.CheckForLevelFailure(bool,SignalFeedbackLevel), CheckForLevelSuccess(bool,SignalFeedbackLevel) | Failure()/Success() or explicit host policy over the four concrete levels; configurable legacy numeric thresholds have no core equivalent |
| Signal(params Signal[] priorSignals) | `var s = Signal.Start(name); s.MergeSignal(priorSignals);` |
| Signal.Start(Signal importExecutionResults=null), including Start() | `var s = Signal.Start(name); s.MergeSignal(importExecutionResults);` |
| Signal.Start(SignalFeedbackLevel,string,Exception,params Signal[]) | `var s = Signal.Start(name); s.MergeSignal(priorSignals); s.LogMessage(level,message,null,exception);` |
| Signal.Start<T>(T,params Signal[]) | `var s = new Signal<T>(value); s.Name = name; s.MergeSignal(priorSignals);` |
| Signal.Start<T>(T,SignalFeedbackLevel,string,params Signal[]) | explicit typed construction, merge, then `s.LogMessage(level,message)` |
| Signal.Start<T>(T,SignalFeedbackLevel,Exception,string,params Signal[]) | explicit typed construction, merge, then `s.LogMessage(level,message,null,exception)` |
| Signal<T>(bool createDefaultResult,params Signal[]) | `new Signal<T>()`, optionally explicit SetResult and MergeSignal |
| Signal<T>(T defaultResult,params Signal[]) | `new Signal<T>(value)` followed by MergeSignal; the single-value constructor remains |
| Signal<T>.HasValue / ISignal<T>.HasValue | `signal.HasResult()`; absent value types remain absent rather than boxing default(T) as present |
| Signal.BeginScope<TState>, IsEnabled(LogLevel), Log<TState> public methods | Explicit adapter surface: `((Microsoft.Extensions.Logging.ILogger)signal).BeginScope(...)`, `.IsEnabled(...)`, `.Log(...)`; these are no longer canonical ISignal members |
| LogVerbose(string,Exception), LogRetry(string,Exception) | `LogMessage(SignalLevel.Information,message,new[]{"Verbose"/"Retry"},exception)`; one-argument shortcut remains |
| LogMessage(SignalFeedbackLevel,string,Exception) | `LogMessage(SignalLevel level,string message,string[] tags,Exception exception)` |
| LogInformation/Warning/Critical(string,Exception) returning SignalFeedbackEntry | New signatures in the main table; exception moves to LogMessage fourth/Critical third; return now Signal |
| UpdateLevel(SignalFeedbackLevel,IEnumerable<string>) | `UpdateLevel(SignalLevel,string[])`; validates before mutation |
| Emoji.For(SignalFeedbackLevel) | `Emoji.For(SignalLevel level)` |
| SignalFeedbackEntry() | `SignalEntry()`; source default constructor, or preferably source owner/level/message constructors |
| SignalFeedbackEntry(SignalFeedbackLevel,string,Exception) | `new SignalEntry(owner,level,message,null,exception,null)` |
| SignalFeedbackEntry(SignalFeedbackLevel,string,SignalFeedbackNature,Exception) | `new SignalEntry(owner,level,message,tags,exception,null)` with host-chosen Nature→tag mapping |
| SignalFeedbackEntry.Level enum | SignalEntry.Level SignalLevel |
| SignalFeedbackEntry.MessageFull / Nature / Version | Removed; keep application-specific equivalents in Meta if needed |
| ISignalFeedbackEntry / SignalFeedbackEntryComparer | ISignalEntry / SignalEntryComparer; compare current fields instead of Nature |
| SignalFeedbackLevel.Unspecified/SensitiveInformation/VerboseInformation/Information/Warning/Retry/Critical | Four concrete SignalLevel members; SensitiveInformation/Verbose/Retry move to tags, no numeric ordinal comparison |
| SignalFeedbackNature enum (entire type) | Host-selected textual tags; do not retain numeric enum casts |
| SignalFeedbackEntry.CreatedDate as DateTime? | SignalEntry.CreatedDate is non-null DateTime, initialized at construction; adapt nullable assumptions |
| SignalFeedbackNature.Unspecified/Code/Operations/Security/Content | Corresponding optional textual tags; numeric values are not a wire contract |

SignalFeedbackEntry's remaining fields and helper methods are renamed onto SignalEntry: Message, Exception, timestamps, author fields, IsReadOnly, Tags, Meta, Signal, ContainsTag, AddTag, AddProperty, ProcessException, MetaContent, EmojiTag, LevelValue and RemoveLeadingEmoji. Their current entry shape/constructor semantics replace old feedback behavior. Other source Signal accessors remain, with explicit 0/1 argument overloads added where PowerShell binding needs them. Graph's methods/Complete, path utilities, row/fork collision enums and graph construction APIs remain, except path failure severity is now textual and its four-argument overload requires both severity and tags to avoid null-default ambiguity.

PowerShell summary replacement, including Foundation's current CriticalSummary reads:

```powershell
$criticalSummary = ($signal.Entries | Where-Object Level -eq 'Critical' | ForEach-Object Message) -join ','
$messages = @($signal.Entries | ForEach-Object Message)
```

An application helper can wrap those expressions if many call sites need them; they are not restored as a deprecated core facade.

```csharp
// Factories are on the class, not ISignal.
static Signal Start(string name)
static Signal Start(string name, object reversePointer)

// Every logger returns the same Signal instance.
Signal LogMessage(SignalLevel level, string message)
Signal LogMessage(SignalLevel level, string message, string[] tags)
Signal LogMessage(SignalLevel level, string message, string[] tags, Exception exception)
Signal LogInformation(string message)
Signal LogInformation(string message, string[] tags)
Signal LogWarning(string message)
Signal LogWarning(string message, string[] tags)
Signal LogCritical(string message)
Signal LogCritical(string message, string[] tags)
Signal LogCritical(string message, string[] tags, Exception exception)
Signal LogVerbose(string message)
Signal LogRetry(string message)
Signal LogDiagram(string message)
Signal LogRecovery(string message)
Signal LogMute(string message)

bool Failure()
bool Success()
Signal MergeSignal(params Signal[] signals)
Signal MergeSignal(Signal[] signals, string includeFilter, string excludeFilter)
bool MergeSignalAndVerifyFailure(params Signal[] signals)
bool MergeSignalAndVerifySuccess(Signal[] signals)
bool MergeSignalAndVerifySuccess(Signal[] signals, bool muteCritical)
bool MergeSignalAndVerifySuccess(Signal[] signals, bool muteCritical, string muteMessage)
void UpdateLevel(SignalLevel newLevel)
void UpdateLevel(SignalLevel newLevel, string[] tags)
void SetResult(object value)
void SetResult(object value, bool unwrap)
object GetResult()
object GetResult(bool unwrap)
bool HasResult()
List<SignalEntry> GetEntries()

SignalEntry()
SignalEntry(Signal owner, SignalLevel level, string message)
SignalEntry(Signal owner, SignalLevel level, string message, string[] tags)
SignalEntry(Signal owner, SignalLevel level, string message, string[] tags, Exception exception)
SignalEntry(Signal owner, SignalLevel level, string message, string[] tags, Exception exception, object meta)

string Signal.ToJson()
static Signal Signal.FromJson(string json)
string Signal.ToGraphJson()
string Graph.ToJson(bool ignoreInternalObjects = false)
static Signal Graph.FromJson(string json, bool ignoreInternalObjects = false)
Signal Graph.Complete()
```

Signal.Level and SignalEntry.Level are `string`; supported names are validated in one place. Initial Level is Information; null/numeric/unknown names reject before mutation. Optional explicit Signal<T> has no automatic Result. Its getter may return default(T) while HasResult() is false. Explicit zero/false gives true; null gives false. Typed/base/interface views share the same converted instance.

Use GetResultSignal/GetPointerSignal/GetReversePointerSignal/GetJacketSignal as before; the pointer/reverse wrappers store Pointer/ReversePointer, jacket wrapper stores Result. SetResult preserves nested Signals by default; SetPointer unwraps. Null/self merges, filtered merges, entry ownership, cycles and transactional path repairs remain intentional supported behavior.

## Foundation shim audit (read-only observations)

Read-only inspected `C:/GitHub/SiliconDreamArtists/SovereignTrust.Foundation/Src/PowerShell.CSharp/Bootstrap/STNativeSignalCompatibility.ps1`:

- Its `Update-TypeData -TypeName SignalGraph.Signal` ScriptMethod registrations for **PSLogInformation/Warning/Critical/Verbose/Retry** and **PSLogMessage** currently forward to LogParity. Remove those registrations and migrate callers to native canonical overloads. Do not recreate a facade that hides incorrect argument ordering.
- Its Start-Signal wrapper calls `Signal.Named`; change to `Signal.Start(name,reversePointer)`.
- Its `$nativeLevel` and PSLogMessage branches translate Verbose to **VerboseInformation**. Remove that translation; use LogVerbose or Information with Verbose tag. Retry also becomes Information+Retry tag, not Level=Retry. Replace legacy enum casts/numeric severity translation with explicit SignalLevel values; only wire/config boundaries use the four textual names.
- Its diagnostics currently use `$operation.Failure`; change invocation to `$operation.Failure()` (and all Success uses). Search C# downstream for property use as well.
- Keep useful **PSCustomObject** traversal/mutation boundary adaptation if needed; this core library still intentionally has no PowerShell dependency. Preserve explicit Grid traversal (`*.#`) and supplied-default distinction when updating wrapper bindings.
- C# callers using Named/LogParity, old entry interfaces or numeric enums must migrate alongside scripts. Audit assembly loading/pins and type-data initialization order in the same change. Native methods are now directly callable; wrappers must not shadow them.
- Additional read-only source observation: `Src/PowerShell/SignalCoreCombinedIgnore.psm1` contains a numeric severity map and ValidateSet including VerboseInformation; `Src/PowerShell/Wrappers/Adapters/Condenser/Invoke-ConductionCondenser.ps1` assigns VerboseInformation telemetry level. Reconcile such native-boundary values to Information+Verbose tags rather than blindly replacing source-only text everywhere.

Do not blind-global-replace names. Update signature binding, return-value consumption, exception positions, severity/tag interpretation, assembly identity and wire schema together. Foundation remains responsible for its edits and validation.

## Runnable examples

C#:

```csharp
using SignalGraph;
var signal = Signal.Start("Import");
signal.SetResult(new[] { "one", "two" });
signal.LogInformation("Imported", new[] { "Content" });
try { throw new InvalidOperationException("example"); }
catch (Exception ex) { signal.LogCritical("Import failed", null, ex); }
if (signal.Failure()) signal.LogRecovery("Recovered");
var lastEntry = signal.Entries[signal.Entries.Count - 1];
```

PowerShell (fresh process; load logging abstraction dependency and rebuilt assembly as demonstrated in Test-NativePowerShell.ps1):

```powershell
$s = [SignalGraph.Signal]::Start('Import')
$s.SetResult(@('one','two'))
$null = $s.LogInformation('Imported', [string[]]@('Content'))
try { throw 'example' }
catch { $null = $s.LogCritical('Import failed', $null, $_.Exception) }
if ($s.Failure()) { $null = $s.LogRecovery('Recovered') }
$lastEntry = $s.Entries[$s.Entries.Count - 1]
```

## Breaking wire behavior and deliberate extensions

Ordinary DTO fields: Signal Name/Id/CreatedDate/ModifiedDate/Level/Tags/Meta/Result/Jacket/Pointer/Control/Entries; entry Level/Tags/Message/CreatedDate/ModifiedDate/LastModifiedDate/CreatedBy/LastModifiedBy/IsReadOnly/Meta. ReversePointer and entry owner omitted. Exceptions retain message/stack diagnostics in Meta without unsafe CLR activation. Source redundant LevelId is ignored and omitted on write. Actual source-produced plain Result/Meta field shapes are tested.

Nested native Signals use explicit `$signalGraphDto=signal,value=DTO` wrappers, and dictionaries containing that reserved key are escaped. This is a deliberate disambiguation extension: unmarked user dictionaries with Name/Level/Entries remain dictionaries. Graph-valued slots, cycles and excessive DTO nesting reject with ToGraphJson guidance.

Graph JSON is an explicit **version 2 native extension**, with textual levels/new entries and shared node IDs, ordered registrations and cycles. Version 1 rejects clearly; ordinary payload CLR types/identity are not preserved, reverse pointers/entry owners omitted. Keep native graph-roundtrip tests separate from the broken/missing PowerShell Graph helper baseline; do not report native graph serialization as source parity.

## Verification and handoff status

Required executed checks: Release build, complete canonical/repair suite, Release pack, isolated package-consumer restore/build/run, fresh-process native PowerShell calls with exact CLR arities/null and empty tags/exceptions/same-Signal results, diff checks and Astra implementation review. Exact final counts and review/notification receipt are recorded in POWERSHELL_CONVENTIONS_PLAN.md. No package publishing or Foundation modification is part of this handoff.

## Historical explicit paths — breaking candidate, 2026-12-09

The current missing-policy consumer candidate is SovereignTrust.SignalGraph 3.0.1-missingpolicy.20261209.1. Rebuild consumers against its new isolated package/extracted assembly paths in the missing-policy delivery below. The historical enum candidate 3.0.1-signallevel.20261209.1 used the old pins in the delivery correction below; those pins remain historical. This is preparation, not publication or adoption. The earlier 3.0.1-signalpath.20261209.3 is historical path-policy evidence, with the prior string-level ABI. The old C# Paths class is removed without compatibility shims. SignalPath is the public path facade, with one optional-parameter signature per operation. Name arguments at every call.

```csharp
var owner = Signal.Start("Operation");
var lookup = SignalPath.Resolve(source: next, path: "Config.PreventReclone",
    defaultValue: PathDefault.Supplied(false), missingSeverity: SignalLevel.Information);
var preventReclone = ValueData.Truth(lookup.GetValue(owner: owner));
// GetValue merges original entry references without another logger event,
// and throws PathOperationException after merge on Critical/error.
var warning = SignalPath.Resolve(source: next, path: "Count",
    defaultValue: PathDefault.Supplied(0), missingSeverity: SignalLevel.Warning,
    signalTags: new[] { "Config" });
var count = warning.GetValue(owner: owner);
var informational = SignalPath.Resolve(source: next, path: "OptionalInfo", missingSeverity: SignalLevel.Information);
var infoValue = informational.GetValue(owner: owner);
var required = SignalPath.Resolve(source: next, path: "Plan", missingSeverity: SignalLevel.Critical);
var plan = required.GetValue(owner: owner);
var explicitNull = SignalPath.Resolve(source: next, path: "Optional",
    defaultValue: PathDefault.Supplied(null));
SignalPath.Set(source: next, path: "Identity", value: identity,
    noReplace: true).EnsureSuccess(owner: owner);
SignalPath.Set(source: next, path: "Count", value: count,
    noReplace: false, createParents: true).EnsureSuccess(owner: owner);
SignalPath.Remove(source: next, path: "Obsolete",
    missingSeverity: SignalLevel.NotSpecified).EnsureSuccess(owner: owner);
SignalPath.Append(source: next, path: "Config", value: overlay).EnsureSuccess(owner: owner);
SignalPath.Move(source: next, sourcePath: "Old", destinationPath: "New").EnsureSuccess(owner: owner);
```

Resolve returns PathResolution with Status, Value and Signal. Status is Found, Missing, Defaulted, InvalidPath or AccessFailure. Omitted default returns Missing; PathDefault.Supplied(null) returns Defaulted on absence. A present terminal null, false, zero, empty string or empty collection is Found and stops ordered comma alternatives. Empty path selects source identity, including null. A null intermediate is Missing. Unmatched filters and XML selections are Missing; nonempty filters return lists. Literal keys require quotes, including literal brackets; doubled quotes escape quotes. Symbols retain %=Jacket, *=Pointer, @=Result, #=Grid, ~=Control, !=ReversePointer and $=Graph.Signal/Signal self. XML tails support slash XPath and dotted selection; DTD/external resolution remains prohibited.

Omitted or explicit missingSeverity: SignalLevel.NotSpecified means Critical. Explicit SignalLevel.Unspecified, SignalLevel.Information, SignalLevel.Warning and SignalLevel.Critical retain their selected meanings; all candidates missing produces one entry/event, even with a supplied default. Earlier misses followed by Found produce none. Invalid severity rejects before access. The entire syntax is validated before traversal: defaults and earlier matches cannot mask malformed alternatives. Actual access/getter/XML failures terminate alternatives immediately with AccessFailure, null Value and one Critical diagnostic. Defaults never hide these errors. Signal.Result mirrors Value; Signal.HasResult, truthiness and Signal.Failure do not distinguish presence from null.

Set upserts by default (noReplace omitted/false): Added or Replaced. noReplace: true inserts only and returns Conflict/Critical without overwrite when a terminal exists, including null/false/zero/empty. createParents creates absent dictionary/typed parents; it never overwrites a present null/scalar parent or grows a list. Initialize a null Signal.Pointer explicitly with CreateGraph before descending through it. Remove returns Removed or UnchangedMissing (Changed=false, Critical by default), deletes present-null members and shifts mutable list indexes. Missing/null intermediate parents are missing removals. Facade mutation targets are single members/dot indexes: alternatives, filters, list name selection and XML tails reject before writing.

PathMutation exposes Status, Changed and Signal. Append shallow-merges a supported existing nonnull object/dictionary; incoming properties win. Move preserves live identity, rejects ancestor/aliased-descendant moves, uses destination indexes after removal, and returns UnchangedSamePath for identical paths. Both reuse the existing mutation core/journal. Supported dictionaries/lists/Signal/SignalEntry/Graph hosts roll back on failure; failed rollback reports AccessFailure/Critical and Changed when writes remain. Ordinary POCO setters cannot promise rollback; visible residual changes are reported. Unsupported/custom hidden setter side effects remain outside transaction guarantees. Merge/return each operation Signal and stop on Conflict/InvalidPath/AccessFailure or residual failure before dependent work.

GetValue(owner: owner) and EnsureSuccess(owner: owner) merge diagnostics once and throw on Critical/errors. Information/Warning absence can return a value when its owner receives the diagnostics. Existing object/void callbacks without an owner explicitly use GetValueOrThrow()/EnsureSuccessOrThrow(); these throw whenever diagnostics would otherwise be lost, including Information/Warning. Quiet optional absence remains usable. PathOperationException carries the exact operation Signal/status/original exception. At an owning catch, call PathOperationException.TryMerge(error: error, owner: owner) and follow the failure return path without generic re-logging; rethrow intact when no owner exists. Ordinary unrelated exceptions retain their usual handling. Do not add a hidden owner or discard diagnostic Signals.

Replacement helpers: PathMembers.TryGet(source: host, key: "a.b", value: out value) and PathMembers.Set(source: host, key: "a.b", value: value) access an exact member, without parsing paths. ValueData.NewDictionary() creates a case-insensitive ordered dictionary; scalar ValueData.Text replaces the removed path-reading ValueData.String helper after an explicit Resolve. PathSyntax.Split/Quote/Symbol/ParseFilterSegment expose grammar services, and HydrationPath.Expand(compactPath: "A.B", signalFirst: true) retains compact expansion. Existing Mutations.AddPathToDictionary/RemovePathFromDictionary/MovePathInDictionary retain their signatures and legacy policies (including null-parent creation, list-at-count growth and AddStyle.Append); the stricter facade Set policy does not replace them. Adapt former Paths.Write delegates with an explicit named SignalPath.Set lambda and EnsureSuccess(owner: ...) or EnsureSuccessOrThrow().

Old-to-new mapping: Read/TryRead/Required/ResolvePathFromDictionary/ResolveInnerPathFromDictionary/GetResolvedValueFromPathSignal → SignalPath.Resolve with explicit Status/Signal handling; Write → SignalPath.Set; TryMember/WriteMember → PathMembers.TryGet/Set; NewDictionary → ValueData.NewDictionary; Split/Quote/Symbol/InvokeParseFilterSegment → PathSyntax; ResolvePathHydration → HydrationPath.Expand. Rebuild all affected dependency consumers against the candidate; no old ABI compatibility is promised. Historical 3.0 conversion evidence above remains historical.

### Visited missing filter arrays

PathResolution.MissingFilterArrays is a nonnull immutable ordered list of MissingFilterArrayContext strings: CandidatePath, the original parsed Segment, and decoded ArrayKey. It records only an actually visited filter whose array member is absent. Ordinary missing members, present-null/empty/unmatched arrays, numeric indices, quoted literal keys and unvisited segments produce no occurrence. Earlier occurrences survive a later Found or AccessFailure; repeated candidate occurrences remain separate. The context itself emits no entry/event and does not change Resolve status/default/accessor policy. First Found, including null, still stops later candidates. The complete expression is parsed before traversal and each context comes from the same array-member read.

A domain that requires filter arrays can consume this context without splitting paths or resolving prefixes again:

```csharp
var lookup = SignalPath.Resolve(source: next, path: "Rows[Id='x'].Flag,'Flag'",
    defaultValue: PathDefault.Supplied(false), missingSeverity: SignalLevel.NotSpecified);
owner.MergeSignal(lookup.Signal);
foreach (var missing in lookup.MissingFilterArrays)
    owner.LogCritical("Iteration filter array key was not found: " + missing.ArrayKey);
// Consume contexts before the existing status/error return, including AccessFailure.
if (lookup.Status == PathResolutionStatus.InvalidPath ||
    lookup.Status == PathResolutionStatus.AccessFailure) return owner;
owner.Result = lookup.Value; // A later Found value can coexist with domain Critical.
```

For {Flag:true} with Rows absent, the example returns Found/true plus the earlier Rows context. Missing,'Flag' returns Found/true without context. Domain Critical is the explicit owning operation's decision; Resolve defaults ordinary missing/defaulted results to Critical; explicit lower selections retain diagnostics through an owner. Resolve Found/null never applies PathDefault; a domain preserving null-as-default behavior applies its fallback to that returned value explicitly, without trying later alternatives. Existing callers may ignore this additive context.

### Quoted numeric-bracket literals — required configuration migration (2026-12-09)

The old raw Paths.Read/TryRead behavior was an established contract: if Rows was absent, an unquoted Rows[1] or Rows[-1] could select an exact literal member, including a saved Signal reference or present null. That historical oracle and the failed integration receipts remain valid history. The explicit quoted-literal migration now retires that fallback. The earlier proposal to restore a numeric fallback engine is superseded. The accepted .3 library/grammar/package stays unchanged; this current documentation amendment has its own review identity and does not rewrite or repackage the historical .3 snapshot.

The following outcomes assume the literal member exists, and no default is supplied. A real Rows array in the table has one element.

| Path and source state | Old raw lookup | Current .3 Resolve / required migration |
|---|---|---|
| Rows[1]; Rows absent, literal member holds a saved Signal | Exact literal value/reference | Missing; configure 'Rows[1]' to request that literal |
| Rows[-1]; Rows absent, literal member holds null | Literal present/null | InvalidPath; configure 'Rows[-1]' to request literal null |
| 'Rows[1]'; Rows absent or a Rows array coexists | Exact quoted literal | Found with the exact literal value/reference in either case |
| 'Rows[-1]'; Rows absent or a Rows array coexists | Exact quoted literal/null | Found/null in either case; presence is retained |
| Rows[0]; actual Rows array exists | Actual array element | Found with the exact array element; keep this index path unchanged |
| Rows[1]; actual one-element Rows array coexists with the literal key | Missing index, no literal fallback | Missing; quote the literal key if that is the intended meaning |
| Rows[-1]; actual Rows array coexists with the literal-null key | Missing negative index, no literal fallback | InvalidPath under current grammar; quote the literal key |

Session configurations that mean literal members must migrate %.@.Rows[1] to %.@.'Rows[1]' and %.@.Rows[-1] to %.@.'Rows[-1]'. Actual array access remains %.@.Rows[0]. Quoting makes literal meaning independent of whether a Rows array later appears. A quoted terminal null is Found/null, so use Status to establish presence; do not infer it from Signal.HasResult or replace it with a supplied default. Existing default, first-Found-null, diagnostic ownership, MissingFilterArrays and F03/r5 behavior remain unchanged. A default does not mask the InvalidPath of an unquoted negative bracket.

The known Discord Form member files[0] is also a literal key. Read it through an exact member operation with an explicit missing branch:

```csharp
if (!PathMembers.TryGet(source: form, key: "files[0]", value: out var attachment))
    throw new InvalidOperationException("Missing literal attachment member.");
```

Or use an explicitly quoted named path and preserve the owning diagnostic Signal:

```csharp
var attachmentLookup = SignalPath.Resolve(source: form, path: "'files[0]'", missingSeverity: SignalLevel.Critical);
var attachment = attachmentLookup.GetValue(owner: operationSignal);
```

Both select the original member without reparsing its value or substituting an array lookup. Existing configured paths that relied on absent-prefix literal fallback require explicit migration before they are supported with .3. Owners must identify intended literal names and quote their segments, including bracket/dot characters; doubled quotes still escape a matching quote. Unknown external configurations are not automatically detected or rewritten, and there is no compatibility shim or dynamic fallback. Historical PowerShell source/oracles are unchanged. Signed-token/overflow design choices from the superseded engine proposal do not apply: the producer grammar has not changed, and this amendment promises only the explicit forms/outcomes above. No .4 candidate, binary rebuild or new package is introduced for these documentation changes.

## Historical typed signal levels

SignalGraph now uses `SignalLevel` for levels, entry constructors, `UpdateLevel`, `LogMessage`, and optional path diagnostics. Values are `NotSpecified = 0`, `Unspecified = 1`, `Information = 2`, `Warning = 3`, `Critical = 4`. Omitted or explicit `missingSeverity: SignalLevel.NotSpecified` selects Critical for ordinary missing/defaulted resolution and missing removal. A supplied default preserves value/status but never lowers the diagnostic. Select an explicit concrete lower level only for an established policy, and retain its diagnostic with `GetValue(owner)` or `EnsureSuccess(owner)`; no-owner accessors still throw for every diagnostic. `Unspecified` is a concrete retained diagnostic and emits at Microsoft Information level. Signals and entries still default to Information; `LevelValue` retains ranks 0–3 for the four concrete levels.

This is a breaking source and binary API change: rebuild all consumers against the new assembly even though AssemblyVersion remains 3.0.0.0. There are no string compatibility overloads. At wire/config boundaries use `Severity.ParseWireName(text)` and `Severity.ToWireName(level)`; only the four old textual names are supported, case-insensitively on read, without trimming or numeric coercion. DTO and graph JSON continue to write those names. `NotSpecified` is never a retained or wire level; concrete APIs reject it. Undefined enum values reject before access, mutation or logging. The quoted numeric-literal path policy above remains unchanged.

## Historical enum delivery correction — immutable package Readme erratum, 2026-12-09

This delivered amendment supersedes the instruction in the immutable **3.0.1-signallevel.20261209.1** archive Readme.md that calls **3.0.1-signalpath.20261209.3** the local candidate and directs consumers to rebuild against .3. The archive Readme bytes remain unchanged; corrected current repository documentation and this external erratum travel with the .1 handoff. No repack or fresh candidate was created.

The historical typed enum consumer artifact was **SovereignTrust.SignalGraph 3.0.1-signallevel.20261209.1**. Its old delivery required rebuilding affected consumers against the closure below, even though AssemblyVersion stayed 3.0.0.0. Current consumers use the missing-policy delivery that follows.

| Artifact | Exact local path | SHA256 |
|---|---|---|
| Package | [SovereignTrust.SignalGraph.3.0.1-signallevel.20261209.1.nupkg](artifacts/SG-LEVEL-20261209/producer/final-packages/SovereignTrust.SignalGraph.3.0.1-signallevel.20261209.1.nupkg) | 422860F0BF5666548D70FD47AE22B0D1EAEC7A4F2156CF765A8415D835A23D07 |
| Extracted embedded DLL | [SignalGraph.dll](artifacts/SG-LEVEL-20261209/producer/extracted/lib/netstandard2.0/SignalGraph.dll) | C2920D1AE0CBD134A458102516289EC69B6DF5EA228316DC0A463CB648324740 |

Package root: [final-packages/](artifacts/SG-LEVEL-20261209/producer/final-packages/). Exact assembly dependency root: [extracted/lib/netstandard2.0/](artifacts/SG-LEVEL-20261209/producer/extracted/lib/netstandard2.0/). Both are under this repository, D:/GitHub/SiliconDreamArtists/SignalGraph. Do not substitute mutable build output or the historical .3 DLL.

The .3 archive and its accepted path-policy evidence remain historical and byte-identical. References in the quoted-literal amendment to current .3 grammar/forms mean the path behavior preserved by this enum candidate; they do not override the .1 artifact selection here. Quoted bracket-literal configuration migration, historical NotSpecified quiet selection (superseded below), concrete Unspecified diagnostics and the four old textual wire names remain unchanged. This correction establishes delivery guidance only; local independent and parent aggregate acceptance remain separately gated.

## Historical missing-policy delivery — 2026-12-09

Current candidate: **SovereignTrust.SignalGraph 3.0.1-missingpolicy.20261209.1**. Its package is `artifacts/ST-MISSING-20261209/producer/final-packages/SovereignTrust.SignalGraph.3.0.1-missingpolicy.20261209.1.nupkg`; its immutable extracted assembly is `artifacts/ST-MISSING-20261209/producer/extracted/lib/netstandard2.0/SignalGraph.dll` (paths relative to the repository root). The owner handoff in Documentation/Projects/Working/SG-PATH-API-20261209-Working.md binds exact package/DLL/PDB identities and local/aggregate gate state. Install from the consuming project directory using the absolute local package source in the detailed Readme.

This candidate supersedes the historical signallevel .1 quiet missing policy, while preserving its typed API, enum values, ranks and four textual wire names. It supersedes the old artifact-selection guidance and external erratum for current delivery; historical signalpath .3 and signallevel .1 packages and their embedded documentation remain immutable. This new package embeds corrected current documentation.

Resolve Missing/Defaulted and Remove UnchangedMissing each retain one Critical entry/event by default, including supplied defaults. Explicit Information/Warning/Unspecified remain selected diagnostics, with owner accessors retaining them exactly once before continuation; Critical throws after merging. GetValueOrThrow/EnsureSuccessOrThrow throw for any diagnostic. Found null/false/zero/empty, full preparse, visited access failures, r5 context, quoted literals and rollback remain unchanged. Successful Set/Append/Move produce no new logs. Legacy severity-free Mutations.RemovePathFromDictionary retains its terminal quiet/no-op behavior.

GraphUtilities NamePath supplied-Name default explicitly selects Information and retains it through the existing operation, following the original PowerShell default branch. Required graph reads and ambiguous all-plan-absent discovery remain Critical. No blanket optionality is inferred from a value default.
