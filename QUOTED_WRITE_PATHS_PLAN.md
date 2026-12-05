# Quoted write-path segments: PowerShell first, then C#

Status: implemented and validated, PowerShell first and C# second. No package published.

## Execution evidence

- Reproduced the writer's incorrect split; resolver probes confirmed ordinary quoted dots work, doubled escapes/quoted symbols/commas fail, and an unmatched quote can be accepted. Reader grammar was left unchanged.
- PowerShell writer acceptance gate passed 289 assertions before C# runtime edits. Adverse invocation with `-VerifyFailureExit` exited 1 as required.
- Shared cases exposed two C# mutation defects: trailing text after a closing quote and collapsing opposite doubled quote characters. Fixed those mutation parsing issues, including empty quoted key rejection; retained existing quoted dotted support.
- Full isolated Release suite: 116 passed, zero failed. Fresh native PowerShell smoke passed against that assembly. CI runs source assertions before C# checks and includes PowerShell source triggers.
- See [behavior and commands](QUOTED_WRITE_PATHS.md). No Foundation edits, package build/publication, or commit. Historical artifact verification is recorded below.

Before and after validation, these historical SHA256 values matched exactly:

| Artifact | SHA256 |
|---|---|
| Release/netstandard2.0/SignalGraph.dll | 85339B76A68132E56EB2649FACA825EB10F623938CF618E19507D5C5AFDFF713 |
| Release/netstandard2.0/SignalGraph.pdb | BBD2E2075830C103AE612DF9F9607BCB2D96FF3735997B226F81F5783F582DDB |
| Release/SovereignTrust.SignalGraph.3.0.0.nupkg | E7D9ACDC5D19E6B04C820EAEBC120B5760AE36C5E2F8134616C40016AA33B22C |

Executed C# validation with `--artifacts-path C:/Users/sfost/AppData/Local/Temp/vscode-agent-codex-sandbox-I2BrhH/signalgraph-quoted-writes-20261118 -p:GeneratePackageOnBuild=false`. Fresh native smoke used its `bin/SignalGraph/release/SignalGraph.dll`. The initial focused run reproduced two failures; the final complete run passed 116 tests. Source PowerShell assertions also passed again after CI/docs changes. `git diff --check` passed.

## Goal and boundaries

Support `PathPart1.PathPart2."Path.Part3"` in PowerShell `Add-PathToDictionary`, so `Path.Part3` is one literal key. Complete and verify the PowerShell implementation before changing C# runtime code. Then apply the same focused cases to C#, which already has quote-aware mutation parsing, and repair only demonstrated differences.

Keep existing signatures, operation-Signal return behavior, unquoted navigation, graph registration, automatic container creation and Append behavior. Do not change severity, serialization, package APIs, or Foundation scripts. Do not expand this into a general path-language or mutation rewrite. No commit or publication is part of this plan.

## Findings establishing scope

- [PowerShell writer](Src/PowerShell/SignalGraph/Utilities/Add-PathToDictionary.ps1) currently splits every period, retains quote characters and expands symbols before traversal. A live probe confirmed the requested path reports success while creating two incorrect keys, `"Path` and `Part3"`.
- [PowerShell resolver](Src/PowerShell/SignalGraph/Utilities/Resolve-InnerPathFromDictionary.ps1) protects periods in quotes, but strips quote provenance. Its escape and malformed-input behavior must be characterized rather than copied blindly. The outer resolver also splits fallback commas without regard to quotes and separates XPath carets elsewhere; comprehensive comma/caret fixes are not prerequisites for this dotted-key task.
- [Module loader](Src/PowerShell/SignalGraph/SignalGraph.psm1) dot-sources the writer; no embedded duplicate writer needs regeneration.
- [C# mutation parser](Src/CSharp/Mutations.cs) uses [Paths.Split](Src/CSharp/Paths.cs), already supports quoted segments, and has quoted-key regression tests in [EdgeTests](Tests/SignalGraph.Tests/EdgeTests.cs). It is not a missing-feature rewrite.

## Quoting contract

1. A full segment may be enclosed in matching single or double quotes. Unquoted periods delimit segments; periods inside the quoted segment are literal. Strip only the enclosing quotes. Preserve case and characters inside them, including spaces.
2. Quoted segments retain literal status throughout traversal, not just during splitting. Quoted `@`, `*`, `%`, `$`, `#`, `!`, and names such as `Result` must address literal dictionary/property/grid keys, not trigger writer navigation. Unquoted navigation keeps its existing meaning. Literal access does not make an otherwise unwritable object writable.
3. Use doubled matching delimiters to represent an embedded quote (`'O''Brien'`, `"a""b"`). An opposite quote character is ordinary text. Backslashes remain literal; do not silently reinterpret file-path backslashes as escapes. Document any mismatch with the existing resolver instead of claiming full grammar parity.
4. Parse and validate the entire write path before creating or modifying containers. Reject unmatched quotes, empty segments, and text appended to a closed quoted segment as Critical operation failures with no writes. Empty quoted keys are rejected for this contract. Characterize existing unquoted apostrophe-containing names before changing their treatment; preserve working legacy cases when unambiguous, otherwise require explicit quoting and document the difference.
5. This change guarantees no mutation for syntactically malformed paths. It does not introduce a new transaction guarantee for arbitrary runtime setter or Append failures in PowerShell.

## Phase 1 — Characterize and add PowerShell regressions

- Read current workspace state and preserve unrelated pending migration edits. Record the existing dotted-key failure using the actual imported module in a fresh PowerShell process.
- Add an automated assertion script (for example [planned test](Tests/PowerShell/Test-QuotedWritePaths.ps1)) which exits nonzero on failure. Avoid the existing manual mutation script's unavailable visualization dependencies.
- Use a small language-neutral case fixture for paths, expected literal keys and scalar payloads so C# can consume the same cases later. Object/Graph setup and reference assertions stay language-specific.
- Characterize the resolver's behavior for both quote styles, escaped matching quotes, literal symbols, unmatched quotes and fallback punctuation. Use exact dictionary/property inspection as the primary write oracle; use write-then-resolve assertions only where the resolver actually supports that grammar. Report any resolver gap explicitly.

## Phase 2 — Implement PowerShell writer support

- Replace unconditional period splitting with a focused quote-aware tokenizer producing segment text plus literal/quoted metadata. Tokenize completely before mutation.
- Preserve unquoted segment behavior. Expand symbols only for unquoted segments. Ensure the writer's special `switch` navigation and array/name selector handling cannot re-interpret quoted literal segments after parsing.
- Apply literal keys consistently in final writes, intermediate lookup/container creation, graph registrations, dictionaries, ordered dictionaries and PSCustomObject properties. Test a pre-existing dotted parent and creation of a missing dotted parent.
- Keep the helper private to the writer/module unless sharing it is demonstrably necessary. If a helper file is introduced, load it before its callers and verify installed-module import; do not add an unnecessary public export.
- Do not modify the read resolver solely to broaden scope. If the basic dotted-segment roundtrip reveals a required resolver defect, fix that narrowly and add an explicit regression. Comma/XPath/filter grammar remains separately documented unless required by the agreed cases.

### PowerShell acceptance gate

All these cases must pass before C# implementation edits begin:

| Case | Required assertion |
|---|---|
| Exact user example, both quote styles | One `Path.Part3` key gets the value; no split keys or retained enclosing quotes |
| Quoted first, intermediate and final segments | Existing lookup and missing-parent creation preserve dotted keys |
| Mixed navigation, e.g. `@."A.B"` and graph paths | Existing Signal/Graph traversal works with literal dotted member names |
| Quoted symbol and reserved-name keys | Literal dictionary/property/grid access; no navigation side effects |
| Embedded matching and opposite quotes | Correct literal key, no accidental delimiter interpretation |
| Values 0, false, empty string, null and object reference | No truthiness loss; object identity retained |
| Replace and existing supported Append cases | Same mutation behavior under quoted keys |
| Malformed quotes/segments after a valid prefix | Critical operation; no prefix containers or changed keys |
| Existing unquoted dictionary/PSCustomObject/graph paths | No regression in established traversal/registration |
| Ordinary dotted-key write then read | Resolve-PathFromDictionary returns the written value with either quote style |

Record source test command/results and known resolver limitations before proceeding.

## Phase 3 — C# parity verification and minimal fixes

- Add the same language-neutral cases to the C# tests and cover dictionary, POCO, Signal and Graph hosts. C# already supports basic quoted dots: do not replace its parser without evidence.
- Compare matching-quote decoding specifically. Mutation member decoding currently replaces both single and double doubled quotes; resolver decoding is delimiter-specific. Preserve opposite quote sequences literally and fix any demonstrated disagreement.
- Check malformed/mixed quotes, whitespace preservation, literal reserved names and selector-like text. Ensure mutation validation/rollback prevents changes on rejection, and preserve existing filter/array/path tests.
- Align the writer and resolver for the supported C# cases without regressing existing quoted comma/caret support, even though the PowerShell resolver's broader limitations remain outside this task.
- Run focused tests, then the full canonical/repair suite and fresh native PowerShell calling smoke against the new isolated build.

## Phase 4 — CI, documentation and stable artifacts

- Add the actual source PowerShell assertion script to CI; ensure relevant PowerShell changes trigger it. Run it before the C# checks. Verify a deliberately incorrect expected value causes a nonzero result during test development, without leaving a failing test committed.
- Document single/double quoting, embedded quotes, reserved literal names and malformed-path behavior with runnable write/read examples. Distinguish writer support from unresolved resolver punctuation limitations.
- Previously handed-off 3.0.0 Release artifacts have explicit Foundation SHA pins. Do not overwrite their DLL/package/PDB paths during this work. Use isolated build/output/intermediate directories and disable automatic package generation for validation. Verify the previously pinned hashes before and after tests. Make test scripts accept the isolated assembly path when necessary.
- Any distributable runtime change needs a separately identified artifact/version and fresh hashes; do not silently replace the pinned 3.0.0 package. No publishing is authorized by this plan. If downstream coordination is requested, report exactly which source/build changed and which prior pins remain unchanged.

## Completion criteria

PowerShell implementation and its acceptance gate finish first; C# parity work follows. Tests demonstrate the user example and edge cases, relevant CI checks are wired, documentation is accurate, and final reporting distinguishes actual C# fixes from already-supported behavior. Preserve pinned historical artifacts and unrelated work. Report exact commands/results and any intentionally out-of-scope resolver limitations.
