param([Parameter(Mandatory)][string]$AssemblyPath,[Parameter(Mandatory)][string]$ExpectedHash,[Parameter(Mandatory)][string]$OutputRoot)
$ErrorActionPreference='Stop';[void][IO.Directory]::CreateDirectory($OutputRoot)
if((Get-FileHash -LiteralPath $AssemblyPath).Hash-cne$ExpectedHash){throw 'Exact replacement DLL hash required'}
$checks=[Collections.Generic.List[object]]::new()
function Need([bool]$value,[string]$message){if(-not$value){throw $message}}
function Check([string]$id,[scriptblock]$body){try{&$body|Out-Null;$row=@{Id=$id;Pass=$true}}catch{$row=@{Id=$id;Pass=$false;Error=$_.Exception.ToString();Stack=$_.ScriptStackTrace};Write-Host "FAIL $id $($_.Exception.Message)"};$checks.Add($row);$row|ConvertTo-Json -Depth 8|Set-Content -LiteralPath "$OutputRoot/$id.json"}
function Generic {return ,([Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase))}
function Good($s){Need (-not$s.Failure()) (@($s.Entries|ForEach-Object Message)-join' | ')}
Check 'ExistingNativeCallingSmoke' {& "$PSScriptRoot/Test-NativePowerShell.ps1" -AssemblyPath $AssemblyPath}
Check 'GenericRootValue' {$d=Generic;$d.Add('Keep',[object]::new());Good ([SignalGraph.Mutations]::AddPathToDictionary($d,'false',$false));Need ($d.ContainsKey('FALSE')-and$d['FALSE']-is[bool]-and-not$d['FALSE']) 'False and comparer retained'}
Check 'GenericJacketAndSessionReferences' {
 $filter=Generic;$filter.Add('Name','Owned');$session=[SignalGraph.Signal]::Start('owned-session');$session.CreateGraph()|Out-Null;$id=Generic;$id.Add('Id','owned-channel');$session.SetResult($id)|Out-Null
 $sent=[SignalGraph.Signal]::Start('owned-sent');$sent.SetJacketResult($filter)|Out-Null
 Good ([SignalGraph.Mutations]::AddPathToDictionary($sent,'*.#.Data',$filter));Good ([SignalGraph.Mutations]::AddPathToDictionary($session,'*.#.Data',$filter));Good ([SignalGraph.Mutations]::AddPathToDictionary($sent,'*.#.Session',$session))
 Need ($sent.GetPointer()-is[SignalGraph.Graph]-and$session.GetPointer()-is[SignalGraph.Graph]) 'Actual typed graphs'
 Need ([object]::ReferenceEquals($sent.GetPointer().Grid['Session'],$session)-and[object]::ReferenceEquals($sent.GetPointer().Grid['Data'].GetResult(),$filter)-and[object]::ReferenceEquals($session.GetPointer().Grid['Data'].GetResult(),$filter)) 'Original live filter/session references'
}
Check 'GenericAppend' {$target=Generic;$marker=[object]::new();$incoming=Generic;$incoming.Add('value',$marker);$root=Generic;$root.Add('target',$target);Good ([SignalGraph.Mutations]::AddPathToDictionary($root,'target',$incoming,'Append'));Need ([object]::ReferenceEquals($target['value'],$marker)-and[object]::ReferenceEquals($root['target'],$target)) 'Append identity'}
Check 'ActualFailureRollback' {$d=Generic;$marker=[object]::new();$d.Add('Keep',$marker);$bad=[SignalGraph.Mutations]::AddPathToDictionary($d,'new.parent',1,'Unsupported');Need ($bad.Failure()-and@($bad.Entries|Where-Object{$_.Exception-is[ArgumentException]-and$_.Message.Contains('AddStyle')}).Count-gt0) 'Expected style failure reached';Need ($d.get_Count()-eq1-and[object]::ReferenceEquals($d['Keep'],$marker)-and-not$d.ContainsKey('new')) 'Rollback retains original root/ref'}
Check 'ExplicitSignalPathFacade' {
 $d=Generic
 $required=[SignalGraph.SignalPath]::Resolve($d,'Config.PreventReclone',$false,[SignalGraph.SignalLevel]::Unspecified,$null)
 Need ($required.PathOutcome.ResolutionStatus.ToString()-ceq'Defaulted'-and$required.Result-is[bool]-and-not$required.Result-and$required.Entries.Count-eq1-and$required.Entries[0].Level-eq[SignalGraph.SignalLevel]::Critical) 'Critical explicit sentinel default'
 $owner=[SignalGraph.Signal]::Start('optional-control')
 $optional=[SignalGraph.SignalPath]::Resolve($d,'Config.PreventReclone',$false,[SignalGraph.SignalLevel]::Information,$null)
 $owner.MergeSignal($optional)|Out-Null
 Need (-not$optional.Result-and-not$owner.Failure()-and$owner.Entries.Count-eq1-and[object]::ReferenceEquals($optional.Entries[0],$owner.Entries[0])) 'Established optional-false owner continuation'
 $set=[SignalGraph.SignalPath]::Set($d,'Config.Flag',$false,$false,$true,$null)
 Need ($set.PathOutcome.MutationStatus.ToString()-ceq'Added'-and$set.PathOutcome.Changed) 'Set creates parents'
 $conflict=[SignalGraph.SignalPath]::Set($d,'Config.Flag',1,$true,$true,$null)
 Need ($conflict.PathOutcome.MutationStatus.ToString()-ceq'Conflict'-and-not$conflict.PathOutcome.Changed) 'Insert only conflict'
 $overlay=Generic;$overlay.Add('Other',7)
 Need ([SignalGraph.SignalPath]::Append($d,'Config',$overlay,$null).PathOutcome.MutationStatus.ToString()-ceq'Appended') 'Append binding'
 Need ([SignalGraph.SignalPath]::Move($d,'Config.Other','Moved',$null).PathOutcome.MutationStatus.ToString()-ceq'Moved') 'Move binding'
 Need ([SignalGraph.SignalPath]::Remove($d,'Moved',[SignalGraph.SignalLevel]::Unspecified,$null).PathOutcome.MutationStatus.ToString()-ceq'Removed') 'Remove binding'
 $missing=[SignalGraph.SignalPath]::Remove($d,'Absent.Child',[SignalGraph.SignalLevel]::Unspecified,$null)
 Need ($missing.PathOutcome.MutationStatus.ToString()-ceq'UnchangedMissing'-and-not$missing.PathOutcome.Changed-and$missing.Entries.Count-eq1-and$missing.Entries[0].Level-eq[SignalGraph.SignalLevel]::Critical) 'Missing remove binding and policy'
}
Check 'ReplacementFamilyIdentity' {$a=[SignalGraph.Signal].Assembly;Need ((Get-FileHash -LiteralPath $a.Location).Hash-ceq$ExpectedHash-and$a.GetName().Version.ToString()-ceq'3.0.0.0') 'Actual replacement/family';Need (@([AppDomain]::CurrentDomain.GetAssemblies()|Where-Object{$_.GetName().Name-ceq'SignalGraph'}).Count-eq1) 'Single SignalGraph family'}
$assemblies=@([AppDomain]::CurrentDomain.GetAssemblies()|Where-Object{$_.GetName().Name-in@('SignalGraph','Newtonsoft.Json','Microsoft.Extensions.Logging.Abstractions')}|ForEach-Object{@{Identity=$_.FullName;Path=$_.Location;Sha256=$(if($_.Location){(Get-FileHash -LiteralPath $_.Location).Hash}else{$null});ALC=[Runtime.Loader.AssemblyLoadContext]::GetLoadContext($_).Name}})
$bad=@($checks|Where-Object{-not$_.Pass}).Count
@{Pass=$checks.Count-$bad;Fail=$bad;Total=$checks.Count;Checks=@($checks);Assemblies=$assemblies;DependencyRoute='PowerShell host Json13.0.4 versus explicit Logging9.0.4; separate from packageJson13.0.3 route';SourcePowerShellModuleImported=$false;ProviderCalls=0}|ConvertTo-Json -Depth 14|Set-Content -LiteralPath "$OutputRoot/result.json"
Write-Host "NativePS $($checks.Count-$bad)/$bad/$($checks.Count)";if($bad){exit 1}
