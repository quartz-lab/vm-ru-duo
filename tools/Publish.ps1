[CmdletBinding()]
param([Parameter(Mandatory)][string]$NotesFile, [switch]$Approved)

$ErrorActionPreference = 'Stop'
if (!$Approved) { throw 'Публикация требует подтверждения владельца. После подтверждения используйте -Approved.' }
$root = Split-Path $PSScriptRoot
$repo = 'quartz-lab/vm-ru-duo'
$release = Get-Content -Raw -LiteralPath (Join-Path $root 'pack/release.json') | ConvertFrom-Json
$out = Join-Path $root 'artifacts/release'
$tag = "v$($release.version)"
$manifest = Get-Content -Raw -LiteralPath (Join-Path $out 'manifest.json') | ConvertFrom-Json
if ($manifest.version -ne $release.version -or $manifest.steamBuild -ne $release.steamBuild) {
    throw 'Артефакты не соответствуют текущему составу сборки.'
}
if ((Get-FileHash -LiteralPath (Join-Path $out 'pack.zip')).Hash -ne $manifest.payloadSha256) {
    throw 'Контрольная сумма pack.zip не совпала.'
}
$assets = @('manifest.json','pack.zip','launcher-version.txt','VM-RU-Duo.exe') | ForEach-Object {
    (Get-Item -LiteralPath (Join-Path $out $_)).FullName
}
$exeVersion = (Get-Item -LiteralPath (Join-Path $out 'VM-RU-Duo.exe')).VersionInfo.FileVersion
if (([Version]$exeVersion).ToString(3) -ne $release.launcherVersion -or
    (Get-Content -Raw -LiteralPath (Join-Path $out 'launcher-version.txt')).Trim() -ne $release.launcherVersion) {
    throw 'Версия EXE не соответствует метаданным релиза.'
}
$head = (& git -C $root rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Не удалось определить коммит релиза.' }
$dirty = & git -C $root status --porcelain
if ($dirty) { throw 'Зафиксируйте исходники релиза перед публикацией.' }
$remoteHead = & gh api "repos/$repo/commits/main" --jq .sha
if ($LASTEXITCODE -ne 0 -or $remoteHead -ne $head) { throw 'Текущий коммит должен быть загружен в main.' }
$notes = (Resolve-Path -LiteralPath $NotesFile).Path

$existing = & gh release view $tag --repo $repo --json isDraft --jq .isDraft 2>$null
if ($LASTEXITCODE -eq 0) {
    if ($existing -ne 'true') { throw "Релиз $tag уже опубликован." }
    & gh release upload $tag @assets --clobber --repo $repo
} else {
    & gh release create $tag @assets --title "VM-RU Duo $($release.version)" --notes-file $notes --draft --target $head --repo $repo
}
if ($LASTEXITCODE -ne 0) { throw 'Не удалось загрузить готовые файлы в черновик релиза.' }

$remote = & gh release view $tag --repo $repo --json assets | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'Не удалось проверить черновик релиза.' }
foreach ($file in $assets) {
    $item = $remote.assets | Where-Object name -eq (Split-Path $file -Leaf)
    if ($null -eq $item -or $item.digest -ne ('sha256:' + (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant())) {
        throw "GitHub не подтвердил контрольную сумму файла $file."
    }
}
& gh release edit $tag --draft=false --latest --notes-file $notes --repo $repo
if ($LASTEXITCODE -ne 0) { throw 'Черновик готов, но GitHub не подтвердил публикацию.' }
