[CmdletBinding()]
param(
    [string[]]$Mods,
    [Alias('Profile')][string]$ProfileName,
    [string]$GameDirectory,
    [string]$GaleExe = (Join-Path $env:ProgramFiles 'Gale/gale.exe'),
    [switch]$Install
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'mods/ValheimRU'
$encyclopedia = Join-Path $root 'mods/Encyclopedia'
$work = Join-Path $root 'work/mod-build'
[string[]]$profileArgs = if ($ProfileName) { @($ProfileName) } else { @() }
$profileResult = & python -X utf8 (Join-Path $PSScriptRoot 'active_profile.py') @profileArgs
if ($LASTEXITCODE -ne 0) { throw 'Профиль разработки не найден.' }
$devProfile = $profileResult | ConvertFrom-Json

if (!$GameDirectory) {
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath
    $libraries = @($steam) + @(
        Select-String -LiteralPath (Join-Path $steam 'steamapps/libraryfolders.vdf') -Pattern '"path"\s+"([^"]+)"' |
        ForEach-Object { $_.Matches[0].Groups[1].Value.Replace('\\','\') }
    )
    $GameDirectory = $libraries | ForEach-Object {
        Join-Path $_ 'steamapps/common/Valheim'
    } | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'valheim.exe') } | Select-Object -First 1
}
if (!$GameDirectory) { throw 'Valheim не найден. Укажите -GameDirectory.' }
if ($Install -and (Get-Process gale,valheim,valheim_server -ErrorAction SilentlyContinue)) {
    throw 'Закройте Gale и Valheim перед установкой тестовых модов.'
}

$order = @(Get-Content -Raw -LiteralPath (Join-Path $root 'pack/own-mods.json') |
    ConvertFrom-Json | ForEach-Object id)
if (!$Mods) { $Mods = $order }
foreach ($mod in $Mods) {
    if ($mod -notin $order) { throw "Мод отсутствует в pack/own-mods.json: $mod" }
}
$localDeps = @{
    Hermes = @('Accessories'); Talismans = @('Accessories'); CursedAccessories = @('Accessories')
    CombinedAccessories = @('Accessories','Hermes')
}
$needed = @($Mods)
foreach ($mod in $Mods) { $needed += @($localDeps[$mod]) }
$standard = @($order | Where-Object { $_ -in $needed -and $_ -ne 'VM-Encyclopedia' })
if ($standard.Count) {
    $build = @{
        Mods = $standard; Profile = $devProfile.name; ProfileDirectory = $devProfile.path
        GameDirectory = $GameDirectory; WorkDirectory = $work; GaleExe = $GaleExe
    }
    & (Join-Path $project 'Build-Install.ps1') @build
}

$packages = Join-Path $work 'packages'
New-Item -ItemType Directory -Force $packages | Out-Null
if ('VM-Encyclopedia' -in $Mods) {
    $destination = Join-Path $work 'encyclopedia'
    & (Join-Path $encyclopedia 'Build.ps1') -GameDirectory $GameDirectory -ProfileDirectory $devProfile.path -Destination $destination
    $zip = Join-Path $packages 'VM-Encyclopedia.zip'
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
    [IO.Compression.ZipFile]::CreateFromDirectory($destination, $zip)
}

if ($Install) {
    foreach ($id in ($order | Where-Object { $_ -in $Mods })) {
        $zip = Join-Path $packages "$id.zip"
        $options = [Diagnostics.ProcessStartInfo]::new($GaleExe)
        $options.CreateNoWindow = $true
        foreach ($arg in @('--game','valheim','--profile',$devProfile.name,'--install',$zip,'--no-gui')) {
            $options.ArgumentList.Add($arg)
        }
        $process = [Diagnostics.Process]::Start($options)
        try {
            if (!$process.WaitForExit(90000) -or $process.ExitCode) { throw "Ошибка Gale при установке $id." }
        } finally { $process.Dispose() }
        $spec = Get-Content -Raw -LiteralPath (Join-Path $root 'pack/own-mods.json') |
            ConvertFrom-Json | Where-Object id -eq $id
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            $binary = $archive.GetEntry("$id.dll")
            $stream = $binary.Open()
            try { $expected = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            $installed = Join-Path $devProfile.path "BepInEx/plugins/$($spec.name)/$id.dll"
            if ((Get-FileHash -LiteralPath $installed).Hash -ne $expected) {
                throw "Gale не подтвердил установку $id. Проверьте latest.log."
            }
        } finally { $archive.Dispose() }
        Write-Host "Установлен $id в $($devProfile.name)"
    }
}
