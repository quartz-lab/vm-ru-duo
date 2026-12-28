param(
  [Parameter(Mandatory=$true)][string]$GameDirectory,
  [Parameter(Mandatory=$true)][string]$ProfileDirectory,
  [string]$Destination = (Join-Path $PSScriptRoot 'dist')
)
$ErrorActionPreference='Stop'
$managed=Join-Path $GameDirectory 'valheim_Data\Managed'
$bep=Join-Path $ProfileDirectory 'BepInEx'
$dotnet=(Get-Command dotnet -ErrorAction SilentlyContinue).Source
if(!$dotnet){$dotnet=Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'}
$sdkDir=Get-ChildItem (Join-Path (Split-Path $dotnet -Parent) 'sdk') -Directory | Where-Object {Test-Path (Join-Path $_.FullName 'Roslyn\bincore\csc.dll')} | Sort-Object Name -Descending | Select-Object -First 1
if(!$sdkDir){throw 'Install a .NET SDK with Roslyn csc.dll.'}
$csc=Join-Path $sdkDir.FullName 'Roslyn\bincore\csc.dll'
$refs=(Get-ChildItem -LiteralPath $managed -Filter '*.dll').FullName | ForEach-Object { '/r:'+ $_ }
$refs+=@('core\BepInEx.dll','core\0Harmony.dll') | ForEach-Object { '/r:'+(Join-Path $bep $_) }
$json=Get-ChildItem -LiteralPath (Join-Path $bep 'plugins') -Recurse -Filter Newtonsoft.Json.dll | Select-Object -First 1
if(!$json){throw 'Json.NET dependency not found in the profile.'}
$refs+='/r:'+$json.FullName
$files=(Get-ChildItem (Join-Path $PSScriptRoot 'src') -Filter '*.cs').FullName
New-Item -ItemType Directory -Force $Destination | Out-Null
$outDll=Join-Path $Destination 'VM-Encyclopedia.dll'
& $dotnet $csc /nologo /nostdlib /target:library /optimize+ ('/out:'+$outDll) @refs @files
if($LASTEXITCODE -ne 0){throw "C# compiler exit code $LASTEXITCODE"}
Copy-Item -LiteralPath (Get-ChildItem (Join-Path $PSScriptRoot 'data') -File).FullName -Destination $Destination -Force
Write-Output "Built $outDll"
