[CmdletBinding()]
param([Alias('Profile')][string]$ProfileName, [string]$GameDirectory, [string]$SeedDirectory)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = Get-Content -Raw (Join-Path $root 'pack/release.json') | ConvertFrom-Json
$out = Join-Path $root 'artifacts/release'
if ($SeedDirectory) {
    $seed = (Resolve-Path -LiteralPath $SeedDirectory).Path
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $seed 'manifest.json') | ConvertFrom-Json
    if ($manifest.version -ne $version.version -or $manifest.gameVersion -ne $version.gameVersion -or
        $manifest.steamBuild -ne $version.steamBuild -or
        (Get-FileHash -LiteralPath (Join-Path $seed 'pack.zip')).Hash -ne $manifest.payloadSha256) {
        throw 'Начальные файлы не соответствуют версии релиза, версии игры или контрольной сумме архива.'
    }
} else {
    $seed = Join-Path $root 'work/seed'
    & (Join-Path $PSScriptRoot 'Build-Mods.ps1') -ProfileName $ProfileName -GameDirectory $GameDirectory
    & python -X utf8 (Join-Path $PSScriptRoot 'pack_release.py') --compiled (Join-Path $root 'work/mod-build/packages') --out $seed
    if ($LASTEXITCODE -ne 0) { throw 'Проверка состава сборки не прошла.' }
}
$publish = @('publish', (Join-Path $root 'launcher/Duo.csproj'), '-c','Release','-r','win-x64','--self-contained',
    '-p:PublishSingleFile=true','-p:DebugType=none','-p:DebugSymbols=false',
    "-p:Version=$($version.launcherVersion)", "-p:SeedDirectory=$seed", '-o', $out)
& dotnet @publish
if ($LASTEXITCODE -ne 0) { throw 'Лаунчер не собрался.' }
foreach ($name in @('manifest.json','pack.zip')) {
    Copy-Item -LiteralPath (Join-Path $seed $name) -Destination $out -Force
}
Set-Content -NoNewline -LiteralPath (Join-Path $out 'launcher-version.txt') -Value $version.launcherVersion -Encoding ascii
Write-Host "Готов релиз v$($version.version) в $out"
