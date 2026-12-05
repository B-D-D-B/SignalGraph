# Quoted write-path segments

PowerShell `Add-PathToDictionary` accepts whole segments enclosed in single or double quotes. Periods inside them belong to the key:

```powershell
$data = @{}
$write = Add-PathToDictionary -Dictionary $data `
    -Path 'PathPart1.PathPart2."Path.Part3"' -Value 42 | Select-Object -Last 1
if ($write.Failure()) { throw 'Write failed' }
$read = Resolve-PathFromDictionary -Dictionary $data `
    -Path 'PathPart1.PathPart2."Path.Part3"' | Select-Object -Last 1
$read.GetResult() # 42
```

The outer single quotes are PowerShell string syntax; the inner double quotes are part of the path. Quote intermediate keys too: `"Parent.Key"."Child.Key"`. Quoting the whole path as `"Parent.Child"` means one key, not two.

Quoted `"@"`, `"Result"`, `"Pointer"`, `"Grid"` and other keys are literal. Unquoted navigation retains its meaning; `*.#."Node.Name".@."Value.Name"` navigates a graph and writes a dotted result key. Quoting does not make an unsupported host writable.

Double matching delimiters to include a quote: `'O''Brien'` means `O'Brien`, and `"a""b"` means `a"b`. Opposite quotes, backslashes and spaces inside quotes remain literal. The PowerShell writer preserves existing unquoted apostrophe-containing keys such as `O'Brien`; use fully quoted/doubled forms for cross-language portability.

Unclosed quotes, empty segments/quoted keys, and text following a closed quoted segment fail before any writes. Syntax prevalidation does not introduce a transaction guarantee for arbitrary PowerShell setter or Append failures. Existing replacement/Append behavior is unchanged. Null writes no longer encounter a post-write type-name diagnostic exception.

## Resolver boundaries

PowerShell readback supports ordinary quoted dotted keys. Its existing reader does not fully support the writer's literal rules: doubled quote escapes and quoted navigation symbols may fail, fallback commas split regardless of quotes, and XPath delimiter handling has similar limitations. It also accepts some unmatched quotes. These limitations were characterized and left unchanged; inspect dictionary/property keys directly for those cases. Complete read/write grammar parity is not claimed.

C# already supported quoted dotted writes. This change rejects malformed quoted mutation segments and decodes only doubled matching quotes, preserving opposite quote sequences. Existing C# quoted comma/caret and resolver support remain intact.

```csharp
var data = Paths.NewDictionary();
var operation = Mutations.AddPathToDictionary(data,
    "PathPart1.PathPart2.\"Path.Part3\"", 42);
```

## Validation and artifacts

[Shared cases](Tests/fixtures/quoted-write-paths.json) run in [source PowerShell tests](Tests/PowerShell/Test-QuotedWritePaths.ps1) and [C# tests](Tests/SignalGraph.Tests/QuotedWritePathTests.cs). CI runs source assertions before C# checks and triggers on PowerShell source changes.

```powershell
pwsh -NoProfile -File Tests/PowerShell/Test-QuotedWritePaths.ps1
dotnet test Tests/SignalGraph.Tests/SignalGraph.Tests.csproj -c Release `
    --artifacts-path "$env:TEMP/signalgraph-quoted-writes" -p:GeneratePackageOnBuild=false
pwsh -NoProfile -File Tests/tools/Test-NativePowerShell.ps1 `
    -AssemblyPath "$env:TEMP/signalgraph-quoted-writes/bin/SignalGraph/release/SignalGraph.dll"
```

No replacement 3.0.0 package was built or published. Historical Foundation-pinned Release DLL/PDB/package files remain unchanged; isolated test outputs are not replacement pins. A future distributable must use a separate version/artifact identity and fresh hashes.
