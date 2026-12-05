param([switch]$VerifyFailureExit)
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot/../../Src/PowerShell/SignalGraph/SignalGraph.psd1" -Force 6>$null
$fixture = Get-Content "$PSScriptRoot/../fixtures/quoted-write-paths.json" -Raw | ConvertFrom-Json
$script:assertions = 0
function Assert($Condition, [string]$Message) {
    $script:assertions++
    if (-not $Condition) { throw $Message }
}
function Write-Checked($Root, $Path, $Value, $Style) {
    $operation = Add-PathToDictionary -Dictionary $Root -Path $Path -Value $Value -AddStyle $Style | Select-Object -Last 1
    Assert (-not $operation.Failure()) "Write failed: $Path"
}
foreach ($case in $fixture.cases) {
    foreach ($kind in 'Hashtable', 'Ordered', 'Object') {
        $root = switch ($kind) { Hashtable { @{} } Ordered { [ordered]@{} } Object { [pscustomobject]@{} } }
        Write-Checked $root $case.path $case.value
        $current = $root
        foreach ($key in $case.keys) {
            if ($current -is [System.Collections.IDictionary]) {
                Assert ($current.Contains($key) -and $current.Count -eq 1) "Wrong key/extra keys: $($case.id)/$kind/$key"
                $current = $current[$key]
            } else {
                Assert ($null -ne $current.PSObject.Properties[$key]) "Missing property: $key"
                $current = $current.$key
            }
        }
        Assert ($current -ceq $case.value) "Wrong value: $($case.id)/$kind"
        if ($case.psResolve) {
            $read = Resolve-PathFromDictionary -Dictionary $root -Path $case.path | Select-Object -Last 1
            Assert (-not $read.Failure() -and $read.Result -ceq $case.value) "Readback failed: $($case.id)"
        }
    }
}
foreach ($path in $fixture.invalid) {
    $root = @{}
    $operation = Add-PathToDictionary -Dictionary $root -Path $path -Value 1 | Select-Object -Last 1
    Assert ($operation.Failure() -and $root.Count -eq 0) "Malformed path mutated root: $path"
    $signal = Start-Signal 'invalid'
    $operation = Add-PathToDictionary -Dictionary $signal -Path ('*.#.' + $path) -Value 1 | Select-Object -Last 1
    Assert ($operation.Failure() -and -not $signal.HasPointer()) "Malformed graph path created a pointer: $path"
}
$root = @{ 'existing.parent' = @{ 'leaf.key' = 1 } }
$payload = [pscustomobject]@{ Value = 9 }
Write-Checked $root '"existing.parent"."leaf.key"' $payload
Assert ([object]::ReferenceEquals($root['existing.parent']['leaf.key'], $payload)) 'Replacement lost identity'
$root = @{}
Write-Checked $root "O'Brien.leaf" 7
Assert ($root["O'Brien"]['leaf'] -eq 7) 'Legacy unquoted apostrophe changed'
Write-Checked $root 'ordinary.path' 8
Assert ($root.ordinary.path -eq 8) 'Unquoted path changed'
$signal = Start-Signal 'result'
Write-Checked $signal '@."A.B"' 2
Assert ($signal.Result['A.B'] -eq 2) 'Result navigation failed'
$signal = Start-Signal 'graph'
Write-Checked $signal '*.#."A.B".@."C.D"' $payload
Assert ([object]::ReferenceEquals($signal.Pointer.Grid['A.B'].Result['C.D'], $payload)) 'Graph intermediate registration failed'
foreach ($key in 'Result', '@', 'plain') {
    Write-Checked $signal ('*.#."' + $key + '"') $payload
    Assert ([object]::ReferenceEquals($signal.Pointer.Grid[$key].Result, $payload)) 'Literal final registration failed'
}
$root = [pscustomobject]@{ 'a.b' = [pscustomobject]@{ Old = 1; Replace = 2 } }
Write-Checked $root '"a.b"' ([pscustomobject]@{ Replace = 3; New = 4 }) 'Append'
Assert ($root.'a.b'.Old -eq 1 -and $root.'a.b'.Replace -eq 3 -and $root.'a.b'.New -eq 4) 'Append changed'
$root = @{ items = @([pscustomobject]@{ Name = 'Name=other'; Value = 1 }) }
Write-Checked $root 'items."Name=other".Value' 2
Assert ($root.items[0].Value -eq 2) 'Quoted Name interpreted as selector'
if ($VerifyFailureExit) { Assert ($false) 'Intentional adverse assertion (must exit nonzero)' }
Write-Output "PowerShell quoted write paths passed: $script:assertions assertions."
