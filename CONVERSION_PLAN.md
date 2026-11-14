# PowerShell to C# conversion plan

Status: implemented by Sol 6.1 and approved by Astra 6 (medium) after remediation and final review.

## Final review acceptance

Astra 6 (medium), the same agent that reviewed the plan, approved the implementation within the documented scope after verifying the six original findings and the follow-on writable-property rollback finding were fixed. Its independent Release run passed all 73 tests with zero failures and reported no remaining actionable blocking findings. Root independently confirmed the 73-test result, clean diff checks, and the live PowerShell scalar/default probe. Sol completed clean Release build, pack, package-content inspection and isolated package-consumer smoke checks. No commit or publishing was performed.

## Objective and boundaries

Bring the existing .NET Standard 2.0 package to functional coverage of the repository's PowerShell SignalGraph module, without invoking PowerShell at runtime. Preserve existing C# consumers where feasible, keep the PowerShell implementation as reference, and explicitly document intentional differences and corrections to broken source behavior. Do not publish packages or commit changes.

## 1. Establish the behavior contract

- Inventory the embedded classes in `Src/PowerShell/SignalGraph/SignalGraph.psm1`, their standalone class sources, manifest exports, and all utility functions. Record a source-to-C# mapping and any divergence between embedded and standalone definitions.
- Inspect and build the current C# package; capture baseline failures before changing it. Add an automated C# test project using a supported installed runtime (net8.0) while retaining netstandard2.0 for the library.
- Characterize PowerShell behaviors with focused executable probes where possible. Existing manual mutation scripts reference unavailable helpers, so do not treat their console output as a sufficient test oracle.
- Establish explicit contracts for missing versus null values, case-insensitive names, ordered grids, scalar versus collection results, ownership/reference identity, errors returned as operation signals, and defaults supplied explicitly as null.

## 2. Port signal and entry behavior compatibly

- Preserve existing namespace, generic Start/Signal<T> behavior, interfaces, enum numeric values, logger integration, and existing JSON fields. Avoid a named Start(string) overload that would silently change current inferred Signal<string> calls; use an explicit named factory.
- Add names/IDs/timestamps, tags, metadata, result access for untyped signals, jacket, pointer, reverse pointer, control, and associated accessors/wrappers. Ensure generic Result and untyped access share one coherent value.
- Port entry metadata, tag predicates, logging shortcuts, severity escalation, recovery/mute/diagram semantics, merge filters and verification helpers. Document translations for the conflicting PowerShell and C# severity systems; preserve established C# entry points while providing explicit parity APIs where needed.
- Make logging usable without a configured external logger. Guard null/self merges and recursive unwrapping/lineage cycles. Do not transplant source defects such as an ignored include filter or uncontrolled recursion.

## 3. Implement Graph and serialization

- Add ordered, case-insensitive registration, replacement, unregistration, result registration, lookup, graph creation and completion operations, with operation-signal results.
- Implement deterministic Signal/Graph JSON conversion and reconstruction, including arrays, dictionaries, entries, tags, metadata and nested graph containers. Define how internal/back references are represented or omitted and reject malformed data safely. Preserve legacy typed JSON round trips and avoid unsafe runtime type activation.
- Missing PowerShell Graph JSON helper implementations are a source gap to repair with documented C# behavior rather than a reason to omit graph serialization.

## 4. Port path traversal and mutation

- Implement a shared parser/access layer for quoted dotted keys, symbol navigation (`%`, `*`, `@`, `$`, `#`, `~`), arrays/indexes, filters, fallback candidate paths/defaults, and supported XML XPath tails. Inventory source differences such as `!` meaning reverse pointer for writes and provisional polarity in reads, and choose/document consistent supported behavior.
- Support dictionary and ordinary object access, result unwrapping and path operation feedback. Keep provisional syntax explicit rather than silently accepting unsupported segments.
- Port Add/Remove/Move with their options, container creation, append/merge and missing-path behavior. Prevalidate operations to prevent destructive partial moves; exercise malformed paths, invalid indexes, read-only values and type mismatches.
- Port ConvertToDictionary, GetResolvedValueFromPathSignal and ResolvePathHydration on the common traversal model.

## 5. Port graph-building utilities and forks

- Cover ConvertJsonToSignalGraph, ResolveGraphPlanInjectionContext, ResolvePathGraphForJsonArray, ResolveGraphForJsonArray, and filter parsing. Read every option and template branch before implementation; capture missing external dependencies as explicit ports or documented source gaps.
- Port NewSignalPointerFork with new Signal/Graph containers and shared registered Signal references, optional jacket/result copies, exclusions, caller-supplied target graph, reverse pointers, and all three collision policies. Validate before writes for error collision handling.
- Map StartSignal and emoji helpers to appropriate C# factories/helpers; package-generation scripts remain build tooling, not runtime APIs.

## 6. Verify and document

- Build automated tests around each mapped function, core state transitions, generic/non-generic result coherence, legacy API usage, dictionary/POCO paths, quoted keys, null/default distinctions, filters, XML, graph ordering, collisions, mutations and fork identity.
- Add JSON fixtures and round-trip assertions, including malformed payloads, cycles and nested graph references. Compare representative supported cases with PowerShell probes; distinguish proven parity from deliberate repairs.
- Update package/root README with migration examples, the mapping, intentional differences, serialization format and exact test commands. Update CI to run the new suite and ensure test artifacts are ignored.
- Run Release build, tests and pack. Inspect package contents and changes for accidental generated files. Fix all actionable implementation-review findings and rerun affected checks.

## Review gates

1. Astra 6 medium reviews this plan against source and returns concrete omissions/risks.
2. Root agent remediates the plan and records dispositions here before implementation.
3. Sol 6.1 implements the remediated plan and reports mapping, changes, validation and any limitations.
4. The same Astra review agent reviews the implementation against the plan and source. Sol remediates findings; Astra verifies corrections until no actionable blocking findings remain.
5. Root reports delivered scope, tests, and remaining limitations accurately.

## Review dispositions

All eight Astra findings accepted. The following requirements refine and take precedence over general language above.

1. **Inventory gate:** Deliver a checked mapping of every module-level function and public class method/overload to C# API, defaults, return shape, test and correction. Include ResolveGraph, CreateGraphForSignal, GetLineage, jacket-result wrappers and muted verification overloads. Identify embedded-versus-standalone divergences. At least one behavioral assertion per mapped function is required; no utility may be silently deferred.
2. **Row indexing:** ConvertToDictionary consumes enumerable rows, defaults KeyProperty to Name, returns whole rows unless ValueProperty or a higher-precedence value delegate is supplied, and uses ordinal-ignore-case keys unless CaseSensitive is selected. Implement Overwrite/Skip/Error/Append, skip whitespace keys, fail for absent key properties, and normalize scalars/fixed-size arrays to mutable lists for Append. Test all policies and selector branches.
3. **Path contract:** Symbols are %=Jacket, *=Pointer, @=Result, #=Grid, ~=Control and !=ReversePointer for reads and writes. $ returns Graph.Signal, preserves Signal self, and accesses a literal Signal member on other containers. Quoted segments are always literal. Split dots, commas and caret tails only outside quotes/brackets; reject malformed or provisional syntax. Support numeric indexes, first-match Name selection and property=value selection. Implement the missing filtered-array dependency with conjunctive =/!= comparisons (ordinal-ignore-case string comparisons), ~= wildcard matching (ordinal case-sensitive), and ~=i wildcard matching (ordinal-ignore-case); filters return a list for zero/one/many matches. Preserve terminal Signal identity unless explicitly unwrapped. Internally distinguish missing and present-null, skip null fallback candidates, retain false/zero/empty results, and let explicitly supplied null defaults suppress failure. Propagate chosen failure severity/tags. Test quoted punctuation/symbols and dictionary/POCO selectors. Repair omitted-default forwarding in the PowerShell wrapper.
4. **Mutation contract:** Grid writes register supplied Signals directly and wrap raw values in Signals. Intermediate grid members become Signals, missing pointers become Graphs, and missing results become ordered dictionaries. Append shallow-merges properties with incoming values winning, rejecting invalid hosts. Reject immutable removals. Moves preserve identity, treat self-move as no-op, reject ancestor-to-descendant moves and account for list-index shifts. Validation failure leaves supported mutable dictionary/list/graph containers unchanged; implement rollback for writes to those containers. POCO moves must reject transactional mutations before writes when rollback cannot be guaranteed; ordinary POCO property writes may report setter exceptions without promising reversal of arbitrary setter side effects.
5. **Signal contract:** SetResult preserves nested Signals unless explicitly unwrapped; SetPointer unwraps; Jacket retains its reference. GetPointerSignal stores Pointer, GetReversePointerSignal stores ReversePointer, GetJacketSignal stores Result. Test missing values and cycles. Preserve enum values and existing logging return types and avoid null-overload ambiguity (including LogInformation("x", null)). New parity logging uses distinct names/signatures where required. Recovery/Mute reduce Critical to Warning; Diagram does not escalate. Muted merge verification returns false for a critical incoming operation even after downgrading state. Merges share entries without changing their original owner. Add compile-time legacy examples.
6. **Builder contract:** Test ResolveGraphForJsonArray defaults/explicit SourcePath and NamePath, original-item jacket, empty inputs, missing IDs and duplicate IDs (last registration wins with a warning). Test ResolvePathGraphForJsonArray's three plan discovery paths in source order, default and explicit templates requiring {0}, explicit identifier path and malformed formatting. Injection context defaults source to Dynamic, expands templates, composes parent paths, tries jacket fallback, and returns SourceItem/TargetSignal/FullTargetPath/GraphPointer; TargetSignal is the resolved node, GraphPointer its graph pointer if available. Quote identifiers containing punctuation. ConvertJsonToSignalGraph supports object/scalar/null/root arrays/nested arrays/mixed arrays/dictionaries, preserving original payload references; document stable names and source fixes for duplicate registrations/root arrays. Commented-out cross-reference linking is not active behavior and is not claimed as ported.
7. **Serialization contract:** Keep legacy Signal JSON fields and typed result compatibility. Graph-aware serialization uses an explicit versioned envelope with a fixed allowlist of node kinds and IDs, separate from ordinary payload dictionaries. Persist Signal identity/name/timestamps/level/tags/meta/result/jacket/pointer/control, entries and ordered graph registrations; omit reverse pointers and entry-owner references, documenting their loss. Preserve shared supported graph-node references with IDs; ordinary payload object identity need not survive JSON. Reject duplicate IDs, unknown kinds, invalid graph members/enums and excessive nesting (bounded to 64) without runtime type activation. Direct Signal.FromJson throws a JSON exception for malformed input; Graph.FromJson returns a failed operation Signal. Ensure nested typed POCO/collection results and generic/untyped Result coherence. XML tails return null for no match (subject to defaults/failure rules), one converted object for one match and a list of individually converted objects for multiple matches; prohibit external XML resolution.
8. **Evidence gate:** Label fixtures as probed parity or documented repairs. Run Release build/test/pack, legacy API compilation and an isolated package-consumer smoke test. Install net8 runtime/SDK in CI for net8 tests alongside existing SDK requirements. Baseline Release build passed with zero warnings/errors before edits. Do not modify publication behavior or publish packages.

Implementation review must check these requirements individually, remediate omissions and verify fixes before completion.

## Implementation review remediation log

The first Astra implementation review identified six actionable findings. All six are fixed and retained in maintained regression suites, [ReviewerRepros](Tests/SignalGraph.Tests/ReviewerRepros.cs) and [ReviewerDepthRepro](Tests/SignalGraph.Tests/ReviewerDepthRepro.cs).

1. **P1 nested POCO JSON:** Graph serialization normalizes JObject/JArray/JValue by token kind before collection enumeration. Nested POCO properties, scalar tokens, arrays and null tokens round-trip through the allowlisted payload representation.
2. **P1 typed result coherence:** Result assignments now normalize once into the shared base storage, through the generic Signal's conversion hook. Repeated typed reads preserve object identity and mutations; base, typed and interface views share that same instance.
3. **P1 transactional traversal coverage:** The journal now snapshots ReversePointer contents and Graph.Signal, with identity guards. Signal metadata/tags/entries and feedback-entry metadata/tags/owner edges are included as supported containers. Failed mutations through reverse pointers, graph central signals and metadata restore contents and references.
4. **P1 lineage collection cycles:** GetLineage now uses an explicit stack and identity guards for Signals and enumerable containers. Regression tests include self-referential collections, mutual collection cycles and a 10,000-level collection chain, preserving depth-first order.
5. **P2 serialization depth:** Writer/reader share a 64 semantic-edge limit; payload wrappers do not consume extra semantic levels. The bounded wire parser permits 208 structural levels to accommodate dictionary object/items/tuple wrappers. Tests verify the original 24-dictionary case, 63 nested dictionaries/arrays under a root Signal, and rejection of the next semantic edge by both writer and reader.
6. **P2 escaped filter literals:** Filter values decode doubled matching quote characters, for single-quoted, double-quoted and wildcard comparisons.

The quoted-ancestor move repro also remains as a regression and passes. Validation after remediation: Release test suite passes 49 tests; build/pack and isolated consumer smoke are rerun before re-review handoff. No commits or package publishing.

### Follow-on rollback review

Astra verified the original six fixes and identified a further P1 rollback gap: failed moves could clear writable Signal scalar properties such as Name because the journal snapshotted only selected slots. The journal now snapshots the complete built-in public writable instance contracts for Signal, SignalFeedbackEntry and Graph, preserving scalar values and every property/collection reference in addition to recursively captured supported containers. Path reflection excludes static members; transactional moves reject custom subclass members before writes. Entry and Graph built-in property moves use the same rollback contract. [FollowupReviewTests](Tests/SignalGraph.Tests/FollowupReviewTests.cs) retains the original Name repro and tests actual failed writes after source deletion across Signal scalar/collection properties, entry scalar/enum/Guid/reference fields and Graph property references. Null entry metadata references are restored after failed intermediate creation. The suite passes 73 tests; final Release build/pack/package smoke are rerun for verification.
