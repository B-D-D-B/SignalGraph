# SovereignTrust.SignalGraph

SignalGraph is a C# library for carrying execution results and structured feedback between application components. Use `Signal` for feedback alone or `Signal<T>` to include a typed result. It is part of the SovereignTrust protocol suite.

The NuGet package is named `SovereignTrust.SignalGraph`; its C# namespace is `SignalGraph`.

## Installation

```shell
dotnet add package SovereignTrust.SignalGraph
```

The library targets .NET Standard 2.0. Its direct package dependencies are:

- `Microsoft.Extensions.Logging.Abstractions` 9.0.4
- `Newtonsoft.Json` 13.0.3

NuGet restores these dependencies when you install the package.

## Quick start

```csharp
using System;
using Microsoft.Extensions.Logging.Abstractions;
using SignalGraph;

// Set once during application startup, before logging feedback.
Signal.Logger = NullLogger.Instance;

var signal = Signal.Start<string>("Hello, SignalGraph!");
signal.LogInformation("Operation completed.");

Console.WriteLine(signal.Result);
Console.WriteLine(signal.Success); // True
Console.WriteLine(signal.ToJson());
```

`Signal.Logger` is shared by all signals. Assign your application's `Microsoft.Extensions.Logging.ILogger` to forward feedback to its logging provider, or use `NullLogger.Instance` to keep feedback in the signal without emitting external logs. Feedback methods retain entries even when no external logger has been configured.

## Results and feedback

The following examples assume the logger has been configured as above.

```csharp
using SignalGraph;

// Feedback without a result.
var feedback = Signal.Start();
feedback.LogWarning("Some optional data was unavailable.");

// Feedback with a typed result.
Signal<int> result = Signal.Start<int>(42);
result.LogInformation("Answer calculated.");

// Entries can also be classified by nature.
var entry = result.LogWarning("Using a cached answer.");
entry.Nature = SignalFeedbackNature.Operations;
```

`Entries` contains the feedback records, including their message, level, nature, and creation time. `SignalFeedbackNature` provides `Unspecified`, `Code`, `Operations`, `Security`, and `Content` categories.

Feedback methods include `LogInformation`, `LogVerbose`, `LogWarning`, `LogRetry`, and `LogCritical`. Use `LogMessage` to specify a level directly. Logging feedback raises the signal's `Level` to the highest level recorded.

| Feedback level | Value |
| --- | ---: |
| `Unspecified` | 0 |
| `SensitiveInformation` | 1 |
| `VerboseInformation` | 2 |
| `Information` | 4 |
| `Warning` | 8 |
| `Retry` | 16 |
| `Critical` | 32 |

By default, `Success` is true when `Level` is at or below `Retry`, and `Failure` is true when it is above `Retry`. A warning or retry therefore still counts as success; critical feedback counts as failure. These properties describe the feedback threshold and do not validate the result value. Use `CheckForLevelSuccess` or `CheckForLevelFailure` with an explicit threshold when your application needs different rules.

## Merge feedback

```csharp
using SignalGraph;

var first = Signal.Start();
first.LogInformation("First step completed.");

var second = Signal.Start();
second.LogWarning("Second step used cached data.");

var combined = Signal.Start();
combined.MergeSignal(first, second);
// combined.Entries.Count is 2; combined.Level is Warning.
```

`MergeSignal` appends shared feedback entries and applies their severity and recovery tags in order. It does not merge typed result values or automatically remove duplicate entries.

## JSON serialization

```csharp
using Newtonsoft.Json;
using SignalGraph;

var original = Signal.Start<string>("Completed");
original.LogInformation("Saved successfully.");

string json = original.ToJson();

// Restore feedback as a non-generic Signal.
Signal feedback = Signal.FromJson(json);

// Preserve the typed result by deserializing to Signal<T>.
Signal<string> restored = JsonConvert.DeserializeObject<Signal<string>>(json);
```

Serialization uses Newtonsoft.Json. With the default settings, enum values are serialized as numbers; `LevelName` also provides the signal level as text. Feedback entry exceptions are not included in the serialized data contract.

## License and ownership

Licensed under the [MIT License](https://github.com/B-D-D-B/SignalGraph/blob/main/LICENSE).

BDDB LLC is the current copyright holder for the rights it owns in this project. Silicon Dream Artists SPC collaborates on the project.

## Project links

- [Source repository](https://github.com/B-D-D-B/SignalGraph)
- [Report an issue](https://github.com/B-D-D-B/SignalGraph/issues)

## Graphs and PowerShell migration

The C# package now includes ordered `Graph` registrations, Signal jackets/pointers/control, metadata/tags, quoted paths, filters, XML tails, transactional dictionary/list/graph mutations, row indexing, array graph builders, injection context and shallow pointer forks. It does not invoke PowerShell.

```csharp
using SignalGraph;

// Keep Signal.Start("text") for the existing inferred Signal<string> API.
var root = Signal.Named("root");
var write = Mutations.AddPathToDictionary(root, "*.#.item.@.Title", "Hello");
if (write.Failure) throw new InvalidOperationException(write.CriticalSummary);
var read = Paths.ResolvePathFromDictionary(root, "*.#.item.@.Title");
var graph = (Graph)root.Pointer;
var restored = Graph.FromJson(graph.ToJson());
```

Use `LogParity("Critical", message, tags, exception)` for PowerShell-style logging that returns the Signal. Existing `LogInformation/Warning/Critical(message, exception)` still return feedback entries, including calls with a null exception. Recovery/Mute downgrade Critical to Warning; Diagram does not escalate. Numeric C# severities remain unchanged.

Paths use %=Jacket, *=Pointer, @=Result, #=Grid, ~=Control, !=ReversePointer and $=Graph.Signal/Signal self. Quote literal dotted or symbolic keys with single/double quotes. Fallback paths are comma-separated outside quotes/brackets. A missing/null path without a default fails; an explicit null default succeeds; false/zero/empty-string results are retained. Terminal Signals retain identity. Use @ to read their result.

`Signal.ToJson()` retains the legacy JSON contract and typed Newtonsoft round trips. `Signal.ToGraphJson()` and `Graph.ToJson()` use a version-1 `SignalGraph` envelope containing allowlisted Signal/Graph nodes and reference IDs. Graph serialization preserves shared Signal/Graph references, ordered registrations, metadata, entries, jackets, pointers and controls. Reverse pointers and entry-owner references are omitted. Payloads reconstruct as dictionaries/lists/scalars, without CLR type activation. Unknown kinds/IDs, malformed enums/members and nesting over 64 are rejected. `Signal.FromJson` throws a JSON exception on malformed input; `Graph.FromJson` returns a failed operation Signal.

Graph conversion gives every payload a `Root` Signal, including null/scalar/root arrays. Object children use property names and array children use local `[0]`, `[1]`, … names; their Result values retain the original payload references. Array builders use original-item jacket Signals. Forks create independent containers while sharing registered Signal instances. Error collision handling validates before changes.

Mutation failures roll back supported dictionaries, lists, Signals and Graphs. Move destinations use indexes after source removal; ancestor-to-descendant moves fail and self moves do nothing. POCO moves are rejected before writes; ordinary POCO writes/setters do not promise reversal of arbitrary setter side effects. Append shallow-merges incoming properties. Use dot numeric indexes for mutation targets.

The repository's `CONVERSION_MAPPING.md` lists every PowerShell function/method mapping, defaults, tests and deliberate source repairs. `Tests/fixtures/powershell-scalars.json` contains probed scalar parity; filter/JSON helper gaps, null-default forwarding and transactional mutations are explicitly documented repairs. The PowerShell source remains as reference, with omitted-default forwarding corrected.

From the repository root:

```powershell
dotnet build Src/CSharp/SignalGraph.csproj -c Release
dotnet test Tests/SignalGraph.Tests/SignalGraph.Tests.csproj -c Release
dotnet pack Src/CSharp/SignalGraph.csproj -c Release --no-build
pwsh -File Tests/tools/Test-Package.ps1
```

Graph-aware JSON applies its 64-level limit to semantic graph/payload edges, excluding envelope/items/tuple wrappers; the wire reader is separately bounded at 208 levels. Generic Result assignments normalize once into shared base storage, so typed/base/interface reads preserve object identity. Lineage traversal also guards enumerable cycles. The maintained reviewer regression suites exercise these boundaries and escaped filter quotes.
