param([string]$AssemblyPath = "$PSScriptRoot/../../Src/CSharp/bin/Release/netstandard2.0/SignalGraph.dll")
$ErrorActionPreference = 'Stop'
$packageCache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget/packages' }
Add-Type -Path (Join-Path $packageCache 'microsoft.extensions.logging.abstractions/9.0.4/lib/netstandard2.0/Microsoft.Extensions.Logging.Abstractions.dll')
Add-Type -Path (Resolve-Path $AssemblyPath)
function Assert($condition, $message) { if (-not $condition) { throw $message } }
$s = [SignalGraph.Signal]::Start('native')
Assert ($s.Name -eq 'native' -and $s.Level -eq 'Information' -and -not $s.HasResult()) 'Start convention'
$parent = [SignalGraph.Signal]::Start('parent', $null)
Assert ([object]::ReferenceEquals($s, $s.LogInformation('one'))) 'Information 1'
Assert ([object]::ReferenceEquals($s, $s.LogInformation('null', $null))) 'Information null tags'
Assert ([object]::ReferenceEquals($s, $s.LogInformation('empty', [string[]]@()))) 'Information empty tags'
Assert ([object]::ReferenceEquals($s, $s.LogWarning('warning'))) 'Warning 1'
Assert ([object]::ReferenceEquals($s, $s.LogWarning('warning', [string[]]@('Trace')))) 'Warning 2'
Assert ([object]::ReferenceEquals($s, $s.LogCritical('critical'))) 'Critical 1'
Assert ([object]::ReferenceEquals($s, $s.LogCritical('critical', $null))) 'Critical 2'
$exception = [InvalidOperationException]::new('native-error')
Assert ([object]::ReferenceEquals($s, $s.LogCritical('critical', [string[]]@('Test'), $exception))) 'Critical 3'
Assert ([object]::ReferenceEquals($s, $s.LogMessage([SignalGraph.SignalLevel]::Information, 'two'))) 'Message 2'
Assert ([object]::ReferenceEquals($s, $s.LogMessage([SignalGraph.SignalLevel]::Information, 'three', $null))) 'Message 3'
Assert ([object]::ReferenceEquals($s, $s.LogMessage([SignalGraph.SignalLevel]::Critical, 'four', [string[]]@('Test'), $exception))) 'Message 4'
foreach ($method in 'LogVerbose','LogRetry','LogDiagram','LogRecovery','LogMute') { Assert ([object]::ReferenceEquals($s, $s.$method($method))) $method }
Assert ($s.Success() -and -not $s.Failure()) 'Recovery state'
Assert ($s.Entries[0] -is [SignalGraph.SignalEntry]) 'Entry type'
Assert ($s.Entries[7].Meta.ExceptionMessage -eq 'native-error') 'Exception diagnostics'
try { throw 'record-error' } catch { Assert ([object]::ReferenceEquals($s, $s.LogCritical('record', $null, $_.Exception))) 'ErrorRecord.Exception boundary' }
$null = $s.LogRecovery('continue')
$s.SetResult(0)
Assert ($s.HasResult() -and $s.GetResult() -eq 0) 'Result zero'
$entry = [SignalGraph.SignalEntry]::new($s, [SignalGraph.SignalLevel]::Warning, 'entry', [string[]]@('Test'), $exception, $null)
Assert ($entry.Level -eq 'Warning' -and $entry.LevelValue -eq 2 -and $entry.Meta.Type -eq 'SignalEntry') 'Entry constructor'
Assert ([object]::ReferenceEquals($s, $entry.Signal)) 'Entry owner'
Assert ([SignalGraph.SignalEntry]::new($s, [SignalGraph.SignalLevel]::Information, 'three').Meta.Type -eq 'SignalEntry') 'Entry constructor 3'
Assert ([SignalGraph.SignalEntry]::new($s, [SignalGraph.SignalLevel]::Information, 'four', $null).Meta.Type -eq 'SignalEntry') 'Entry constructor 4'
Assert ([SignalGraph.SignalEntry]::new($s, [SignalGraph.SignalLevel]::Information, 'five', $null, $exception).Meta.ExceptionMessage -eq 'native-error') 'Entry constructor 5'
$failed = [SignalGraph.Signal]::Start('failed').LogCritical('bad')
Assert (-not $parent.MergeSignalAndVerifySuccess([SignalGraph.Signal[]]@($failed), $true, 'muted')) 'Muted merge 3'
Assert ($parent.Level -eq 'Warning') 'Muted downgrade'
$op = [SignalGraph.Signal]::Start('merge')
Assert (-not $op.MergeSignalAndVerifySuccess([SignalGraph.Signal[]]@($failed))) 'Merge 1'
Assert (-not $op.MergeSignalAndVerifySuccess([SignalGraph.Signal[]]@($failed), $true)) 'Merge 2'
$round = [SignalGraph.Signal]::FromJson($s.ToJson())
Assert ($round.Level -eq $s.Level -and $round.Result -eq 0) 'DTO roundtrip'
Write-Output 'Fresh native PowerShell calling smoke passed.'


