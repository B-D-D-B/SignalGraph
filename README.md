# SovereignTrust-SignalGraph

Shared documentary references: [BDDB source-reference index](https://github.com/B-D-D-B/BDDB.Documentation/blob/main/Reference/Source/SignalGraph/README.md), [PowerShell foundation review](https://github.com/B-D-D-B/BDDB.Documentation/blob/main/Architecture/SignalGraph/SovereignTrust_PowerShell_Foundation_Review.md), and [historical documentation catalog](https://github.com/B-D-D-B/BDDB.Documentation/blob/main/Catalogs/SignalGraph.json). The package-owned C# README remains local.

**SovereignTrust-SignalGraph** defines the universal result and feedback object used across the entire [SovereignTrust](https://sovereigntrust.foundation) protocol stack. The `Signal<T>` class provides a structured, verifiable format for propagating execution results, feedback entries, and command metadata between agents.

This library serves as the core language for decentralized execution coordination.

---

## 🧠 Purpose

`Signal<T>` enables:

- ✅ Structured execution feedback (including errors, warnings, retries)
- ✅ Typed result propagation (`Signal<T>`)
- ✅ Consistent format across languages, runtimes, and queue systems
- ✅ Decoupling of *execution logic* from *reporting and coordination*

It is the **canonical envelope** for verifiable interaction in SovereignTrust.

---

## 🧱 Architecture

```plaintext
[ Intent Source ]     [ Relay ]     [ Router ]     [ Result Sink ]
      ───────▶  [ Signal<T> ] ─────▶  [ Signal<T> ] ─────▶  [ Signal<T> ]
                    ↑ Includes: Level, FeedbackEntries, Result
```

---

## 📦 Core Features

- `Signal<T>` generic for typed result storage
- `Signal` base class for signal-only messages
- `SignalFeedbackEntry` for level-tagged logs
- Feedback levels: `Information`, `Warning`, `Retry`, `Critical`
- Feedback nature: `Code`, `Operations`, `Security`, `Content`
- Entry de-duplication via `SignalFeedbackEntryComparer`
- JSON roundtrip compatible (`ToJson()` / `FromJson()`)

---

## 📄 Sample

```csharp
var signal = Signal.Start();
signal.LogWarning("Partial data received");

var typed = Signal.Start(new MyResultObject());
typed.LogInformation("Success with result");
```

Serialized:

```json
{
  "Level": "Information",
  "Entries": [
    {
      "Level": "Warning",
      "Message": "Partial data received",
      "CreatedDate": "2025-04-26T18:24:53Z"
    }
  ],
  "Result": {
    "property1": "value1"
  }
}
```

---

## 🔁 Feedback Levels

| Level               | Value |
|---------------------|-------|
| Unspecified         | 0     |
| SensitiveInformation| 1     |
| VerboseInformation  | 2     |
| Information         | 4     |
| Warning             | 8     |
| Retry               | 16    |
| Critical            | 32    |

---

## 🚀 Usage

Install the PowerShell module from the PowerShell Gallery:

```powershell
Install-Module SignalGraph -Scope CurrentUser
```

Classes must be imported at parse time in scripts that use typed SignalGraph
references:

```powershell
using module SignalGraph

$signal = [Signal]::Start('example')
$entry = [SignalEntry]::new()
```

```csharp
Signal signal = Signal.Start();
signal.LogWarning("Disk space low");

var final = signal.ToJson();
```

---

## 🔄 Compatibility

| Language | Status     |
|----------|------------|
| C# (.NET Standard 2.0) | ✅ Complete |
| PowerShell             | ✅ Native psm1 |
| Python                 | 🔜 In planning |
| JSON Schema            | ✅ Roundtrip-compatible |

---

## 🧠 Design Philosophy

SignalGraph formalizes the **execution result layer** of decentralized intent coordination. It ensures every SovereignTrust action, regardless of platform, produces a **verifiable, readable, mergeable record** of what happened and why.

---

## Ownership and collaboration

BDDB LLC is the current copyright holder for the rights it owns in this project. Silicon Dream Artists SPC collaborates on the project. Licensed under MIT.

## 📄 License

MIT — see [`LICENSE`](./LICENSE)

---

## 🔗 Related Repos

- [`SovereignTrust.Router`](https://github.com/SiliconDreamArtists/SovereignTrust.Router) – Execution engine
- [`SovereignTrust.Emitter`](https://github.com/SiliconDreamArtists/SovereignTrust.Emitter) – Intent authoring
- [`SovereignTrust.Relay`](https://github.com/SiliconDreamArtists/SovereignTrust.Relay) – External-to-internal signal bridge

## C# graph conversion

The netstandard2.0 package now ports the PowerShell graph, path, mutation, builder and fork utilities without a PowerShell runtime dependency. Existing typed factories, interfaces, enum values and logging calls remain supported. Start a named untyped Signal with `Signal.Named("root")`; use `Paths`, `Mutations` and `GraphUtilities` for the utility APIs.

See the [package README](Src/CSharp/Readme.md#graphs-and-powershell-migration) for migration examples and serialization behavior, and the [checked conversion map](CONVERSION_MAPPING.md) for every source function/method, defaults, behavioral tests and documented repairs.

```powershell
dotnet build Src/CSharp/SignalGraph.csproj -c Release
dotnet test Tests/SignalGraph.Tests/SignalGraph.Tests.csproj -c Release
dotnet pack Src/CSharp/SignalGraph.csproj -c Release --no-build
pwsh -File Tests/tools/Test-Package.ps1
```
