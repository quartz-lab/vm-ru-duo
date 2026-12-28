[CmdletBinding()]
param([string]$ProfileName = 'VM-RU Duo QA Release')

$ErrorActionPreference = 'Stop'
if (!$ProfileName.StartsWith('VM-RU Duo QA ')) { throw 'Укажите отдельный QA-профиль.' }
$root = Split-Path $PSScriptRoot
$release = Join-Path $root 'artifacts/release'
$exe = Join-Path $release 'VM-RU-Duo.exe'
$manifest = Get-Content -Raw -LiteralPath (Join-Path $release 'manifest.json') | ConvertFrom-Json

function Invoke-Install([string]$Directory, [int]$ExpectedCode = 0) {
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    foreach ($arg in @('--test',$ProfileName,$Directory,'install')) { $start.ArgumentList.Add($arg) }
    $proc = [Diagnostics.Process]::Start($start)
    try {
        if (!$proc.WaitForExit(180000) -or $proc.ExitCode -ne $ExpectedCode) {
            throw "QA-установка завершилась неожиданно. Журнал: $env:LOCALAPPDATA\VM-RU Duo\launcher.log"
        }
    } finally { $proc.Dispose() }
}

Invoke-Install $release
$profile = (& python -X utf8 (Join-Path $PSScriptRoot 'active_profile.py') $ProfileName | ConvertFrom-Json).path
if (!$profile) { throw 'Нет тестового профиля Gale.' }
$state = Join-Path $profile 'BepInEx/.vmru-state.json'
$firstWrite = (Get-Item -LiteralPath $state).LastWriteTimeUtc
Invoke-Install $release
if ($firstWrite -ne (Get-Item -LiteralPath $state).LastWriteTimeUtc) { throw 'Повторный запуск переписал профиль.' }
Write-Host 'Повторная проверка не изменила профиль.'

$dll = $manifest.files | Where-Object path -Like '*/WeaponSets.dll'
$binary = Join-Path $profile $dll.path
$personal = Join-Path $profile 'BepInEx/config/vm.encyclopedia.cfg'
Add-Content -LiteralPath $binary -Value 'QA: corruption'
Add-Content -LiteralPath $personal -Value '# QA: personal value'
$personalHash = (Get-FileHash -LiteralPath $personal).Hash
Invoke-Install $release
if ((Get-FileHash -LiteralPath $binary).Hash -ne $dll.sha256 -or
    (Get-FileHash -LiteralPath $personal).Hash -ne $personalHash) {
    throw 'Восстановление DLL или сохранение настроек не прошло.'
}
Write-Host 'Повреждённая DLL восстановлена. Личная настройка сохранена.'

$fixture = Join-Path $root 'work/qa-release'
New-Item -ItemType Directory -Force $fixture | Out-Null
$fixtureManifest = Join-Path $fixture 'manifest.json'
$fixtureZip = Join-Path $fixture 'pack.zip'
Copy-Item -LiteralPath (Join-Path $release 'pack.zip') -Destination $fixtureZip -Force
$fixtureState = $manifest | ConvertTo-Json -Depth 100 | ConvertFrom-Json
$fixtureState.version = ([Version]::new(([Version]$manifest.version).Major,
    ([Version]$manifest.version).Minor, ([Version]$manifest.version).Build + 1)).ToString()
$fixtureState.files = @($fixtureState.files | Where-Object path -NotLike ($dll.path -replace '/[^/]+$', '/*'))
$fixtureState.packages = @($fixtureState.packages | Where-Object id -ne 'WeaponSets')
$fixtureState | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $fixtureManifest -Encoding utf8
Invoke-Install $fixture
if (Test-Path -LiteralPath $binary) { throw 'Исключённый мод остался в профиле.' }
Write-Host 'Исключённый мод удалён.'

$data = Split-Path (Split-Path $profile)
$journal = Join-Path $data ".vmru-launcher/$ProfileName"
Move-Item -LiteralPath (Join-Path $journal 'previous.json') -Destination (Join-Path $journal 'pending.json')
Invoke-Install $release
if ((Get-FileHash -LiteralPath $binary).Hash -ne $dll.sha256 -or
    (Get-FileHash -LiteralPath $personal).Hash -ne $personalHash) {
    throw 'Восстановление прерванного обновления не прошло.'
}
Write-Host 'После имитации сбоя восстановлены прежние файлы и запись Gale.'
