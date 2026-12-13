# Optional source characterization; requires PowerShell 7. No runtime/package dependency.
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot/../../Src/PowerShell/SignalGraph/SignalGraph.psd1" -Force
$s = Start-Signal 'parity-probe'
$s.SetResult(@{ Zero = 0; False = $false; Empty = ''; PresentNull = $null })
foreach ($path in 'Name', '@.Zero', '@.False', '@.Empty', '@.PresentNull', '@.Missing') {
    $op = Resolve-PathFromDictionary -Dictionary $s -Path $path | Select-Object -Last 1
    [pscustomobject]@{ Path = $path; Level = $op.Level; HasResult = $op.HasResult(); Result = $op.GetResult() } | ConvertTo-Json -Compress
}
