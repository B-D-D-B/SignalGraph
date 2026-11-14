param([string]$PackageDirectory = "$PSScriptRoot/../../Src/CSharp/bin/Release")
$ErrorActionPreference = 'Stop'
$packageDirectory = (Resolve-Path $PackageDirectory).Path
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('signalgraph-smoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $temporary | Out-Null
@'
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="SovereignTrust.SignalGraph" Version="2.1.0" /></ItemGroup></Project>
'@ | Set-Content (Join-Path $temporary 'Smoke.csproj')
@'
using SignalGraph;
Signal<string> legacy = Signal.Start("legacy");
legacy.LogInformation("works", null);
var root = Signal.Named("root");
if (Mutations.AddPathToDictionary(root, "*.#.child.@.value", 42).Failure) throw new System.Exception("write");
if (!object.Equals(Paths.ResolvePathFromDictionary(root, "*.#.child.@.value").Result, 42)) throw new System.Exception("read");
var round = Signal.FromJson(root.ToGraphJson());
if (round.Pointer is not Graph) throw new System.Exception("round trip");
System.Console.WriteLine("Package consumer smoke passed.");
'@ | Set-Content (Join-Path $temporary 'Program.cs')
$escapedSource = [System.Security.SecurityElement]::Escape($packageDirectory)
"<configuration><packageSources><clear /><add key='local' value='$escapedSource' /><add key='nuget.org' value='https://api.nuget.org/v3/index.json' /></packageSources></configuration>" | Set-Content (Join-Path $temporary 'NuGet.Config')
& dotnet restore (Join-Path $temporary 'Smoke.csproj') --configfile (Join-Path $temporary 'NuGet.Config') --packages (Join-Path $temporary 'packages')
if ($LASTEXITCODE -ne 0) { throw 'Smoke restore failed.' }
& dotnet run --project (Join-Path $temporary 'Smoke.csproj') --configuration Release --no-restore
if ($LASTEXITCODE -ne 0) { throw 'Smoke run failed.' }
Write-Output "Isolated consumer retained at $temporary"

