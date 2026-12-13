$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot/../../Src/PowerShell/SignalGraph/SignalGraph.psd1" -Force
$s = Start-Signal 'source-dto'
$s.SetResult([ordered]@{ Zero = 0; False = $false; Empty = ''; Child = [ordered]@{ Value = 'source' }; Items = @(1,2) })
$s.AddTag('Source')
$s.LogInformation("✅ hello`nworld", @('Trace')) | Out-Null
$s.AddProperty('Purpose', 'fixture') | Out-Null
# Normalize documented back references before producing an acyclic source fixture.
foreach ($entry in $s.Entries) { $entry.Signal = $null }
$s | ConvertTo-Json -Depth 30 | Set-Content "$PSScriptRoot/../fixtures/powershell-acyclic.json"

