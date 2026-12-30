[CmdletBinding()]
param(
    [string[]]$Mods = @('WasteBurner','PotionKeys','WeaponSets','Bedroll',
        'BackpackRows','Accessories','Hermes','Talismans','CursedAccessories','CombinedAccessories',
        'Reforge','RavenForm','WeakSpots','EnemyBanners','WorldEvents'),
    [switch]$Install,
    [Alias('Profile')][string]$ProfileName = 'VM-RU',
    [string]$ProfileDirectory,
    [string]$GameDirectory,
    [string]$WorkDirectory,
    [string]$GaleExe = (Join-Path $env:ProgramFiles 'Gale\gale.exe')
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $env:APPDATA 'com.kesomannen.gale'
$profilePath = if ($ProfileDirectory) { $ProfileDirectory } else { Join-Path $root "valheim\profiles\$ProfileName" }
if (!(Test-Path -LiteralPath (Join-Path $profilePath 'BepInEx\core\BepInEx.dll'))) { throw "Профиль BepInEx не найден: $profilePath" }
if (!$GameDirectory) {
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath
    $apps = Join-Path $steam 'steamapps'
    $libraries = @($steam) + @(
        Select-String -LiteralPath (Join-Path $apps 'libraryfolders.vdf') -Pattern '"path"\s+"([^"]+)"' |
        ForEach-Object { $_.Matches[0].Groups[1].Value.Replace('\\','\') }
    )
    $GameDirectory = $libraries | ForEach-Object { Join-Path $_ 'steamapps\common\Valheim' } |
        Where-Object { Test-Path -LiteralPath (Join-Path $_ 'valheim.exe') } | Select-Object -First 1
}
if (!$GameDirectory) { throw 'Valheim не найден в библиотеках Steam.' }
$managed = Join-Path $GameDirectory 'valheim_Data\Managed'
if ($Install -and (Get-Process valheim,valheim_server,gale -ErrorAction SilentlyContinue)) {
    throw 'Закройте Valheim и Gale перед установкой в профиль.'
}

$outer = Split-Path $PSScriptRoot
$work = if ($WorkDirectory) { $WorkDirectory }
    elseif ((Split-Path $outer -Leaf) -eq 'outputs') { Join-Path (Split-Path $outer) 'work' }
    else { Join-Path $PSScriptRoot '.build' }
$build = Join-Path $work 'build'
$packages = Join-Path $work 'packages'
New-Item -ItemType Directory -Force $build,$packages | Out-Null
$bep = 'denikson-BepInExPack_Valheim-5.4.2360'
$jotunn = 'ValheimModding-Jotunn-2.30.3'
$backpack = 'Vapok-AdventureBackpacks-2.4.12'
$catalog = @{
    PotionKeys = @{ Display='Клавиши зелий'; Text='Три настраиваемые клавиши зелий с обычными ограничениями Valheim.' }
    WasteBurner = @{ Display='Мусоросжигатель'; Text='Недорогое строение для безвозвратного уничтожения предметов.'; Deps=@($jotunn) }
    Bedroll = @{ Display='Спальный мешок'; Text='Разборное место для ночлега у костра без изменения точки возрождения.'; Deps=@($jotunn) }
    WeaponSets = @{ Display='Комплекты оружия'; Text='Два комплекта оружия и щита. Отмена натяжения лука правой кнопкой мыши.' }
    BackpackRows = @{ Display='Рюкзак в инвентаре'; Text='Строки основного инвентаря от Adventure Backpacks.'; Deps=@($backpack) }
    Accessories = @{ Display='Аксессуары'; Text='Два аксессуара можно надеть прямо из инвентаря.'; Deps=@($jotunn) }
    Hermes = @{ Display='Наколенники Гермеса'; Text='Разгон во время бега, усиленный прыжок и защита от падения.'; Deps=@($jotunn); Local=@('Accessories') }
    Talismans = @{ Display='Талисманы богов'; Text='Спасение Одина и невидимость Локи.'; Deps=@($jotunn); Local=@('Accessories') }
    CursedAccessories = @{ Display='Проклятые аксессуары'; Text='Проклятое стекло, Кость берсерка и Напёрсток кровавой тетивы.'; Deps=@($jotunn); Local=@('Accessories') }
    CombinedAccessories = @{ Display='Объединение аксессуаров'; Text='Один слот для ускорения и высокого прыжка.'; Deps=@($jotunn); Local=@('Accessories','Hermes') }
    Reforge = @{ Display='Перековка'; Text='Случайные свойства снаряжения у торговца.'; Deps=@($jotunn) }
    WeakSpots = @{ Display='Слабые места'; Text='Повышенный урон при точных попаданиях.' }
    EnemyBanners = @{ Display='Знамёна противников'; Text='Трофейные знамёна и учёт побед.'; Deps=@($jotunn) }
    RavenForm = @{ Display='Облик ворона'; Text='Временная форма для полёта.'; Deps=@($jotunn) }
    WorldEvents = @{ Display='Глобальные события'; Text='Редкие события, меняющие погоду и противников.'; Deps=@($jotunn) }
    QuickTeleport = @{ Display='Быстрые порталы'; Text='QuickTeleport с полной загрузкой места назначения и коротким переходом.'; Url='https://thunderstore.io/package/download/OdinPlus/QuickTeleport/2.1.0/'; Version='2.1.0'; Author='OdinPlus' }
    Spyglass = @{ Display='Подзорная труба'; Text='Труба Advize с тремя уровнями приближения и русским описанием.'; Url='https://thunderstore.io/package/download/Advize/Spyglass/3.2.0/'; Version='3.2.0'; Author='Advize' }
}
$versionsFile = Join-Path $PSScriptRoot '../../pack/own-mods.json'
$versions = @{}
if (Test-Path -LiteralPath $versionsFile) {
    foreach ($item in (Get-Content -Raw -LiteralPath $versionsFile | ConvertFrom-Json)) {
        $versions[$item.id] = $item.version
    }
}
function Write-Default($path, $value) {
    if (!(Test-Path -LiteralPath $path)) {
        New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
        Set-Content -LiteralPath $path -Value $value -Encoding utf8
    }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($id in $Mods) {
    $entry = $catalog[$id]
    if (!$entry) { throw "Мод $id отсутствует в каталоге сборки." }
    $stage = Join-Path $packages ([guid]::NewGuid().ToString())
    New-Item -ItemType Directory $stage | Out-Null
    $version = if ($versions.ContainsKey($id)) { $versions[$id] } else { '1.0.0' }
    $author = 'ValheimRU'
    $website = ''
    if ($entry.Url) {
        $version = $entry.Version
        $author = $entry.Author
        $website = $entry.Url
        $download = Join-Path $packages "$id-$version-upstream.zip"
        if (!(Test-Path -LiteralPath $download)) { Invoke-WebRequest $entry.Url -OutFile $download }
        [System.IO.Compression.ZipFile]::ExtractToDirectory($download, $stage)
        $dll = Get-ChildItem -LiteralPath $stage -Recurse -Filter *.dll | Select-Object -First 1
    } else {
        $target = Join-Path $build $id
        $references = @()
        foreach ($dep in $entry.Local) {
            $reference = Join-Path $build "$dep\bin\ValheimRU\release\$dep.dll"
            if (!(Test-Path -LiteralPath $reference)) { throw "Сначала соберите $dep." }
            $references += $reference
        }
        $ref1 = if ($references.Count -ge 1) { $references[0] } else { '' }
        $ref2 = if ($references.Count -ge 2) { $references[1] } else { '' }
        & dotnet build (Join-Path $PSScriptRoot 'ValheimRU.csproj') --artifacts-path $target -c Release --nologo -v:q "-p:ModId=$id" "-p:GameManaged=$managed" "-p:GaleProfile=$profilePath" "-p:ModReference1=$ref1" "-p:ModReference2=$ref2" /warnAsMessage:MSB3277
        if ($LASTEXITCODE -ne 0) { throw "Ошибка сборки $id" }
        $dll = Get-Item -LiteralPath (Join-Path $target "bin\ValheimRU\release\$id.dll")
        Copy-Item -LiteralPath $dll.FullName -Destination $stage
        $icon = Join-Path $PSScriptRoot "icons\$id.png"
        if (!(Test-Path -LiteralPath $icon -PathType Leaf)) { throw "Не найдена иконка $id." }
        Copy-Item -LiteralPath $icon -Destination (Join-Path $stage 'icon.png')
    }
    if (!$dll) { throw "Пакет $id не содержит DLL." }
    $name = $entry.Display
    @{
        name=$name; author=$author; version_number=$version; description=$entry.Text
        website_url=$website; dependencies=@($bep)+@($entry.Deps | Where-Object { $_ })
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $stage 'manifest.json') -Encoding utf8
    Set-Content -LiteralPath (Join-Path $stage 'README.md') -Value "# $name`n`n$($entry.Text)" -Encoding utf8
    $zip = Join-Path $packages "$id.zip"
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
    Write-Host "Собран $name"
    if (!$Install) { continue }

    if ($id -eq 'QuickTeleport') {
        Write-Default (Join-Path $profilePath 'BepInEx\config\elg.QuickTeleport.cfg') @"
[General]
## Записывать время перехода и режим загрузки в журнал.
Enable Teleport Diagnostics = true
[Portals]
## Затемнение и проявление экрана, в секундах.
Portal Fade Time = 0.1
## Дополнительная задержка после полной загрузки места назначения.
Portal Load Safety Delay = 0
[Dungeons]
## Использовать обычные переходы в подземелья.
Enable Faster Dungeons = false
[Safety]
## Дождаться ландшафта и объектов.
Arrival Safety = FullWorld
"@
    }
    if ($id -eq 'Spyglass') {
        Write-Default (Join-Path $profilePath 'BepInEx\config\advize.Spyglass.cfg') @"
[General]
## Загружать русские название и описание.
EnableLocalization = true
"@
        Write-Default (Join-Path $profilePath 'BepInEx\config\Spyglass\Advize_Spyglass.json') @"
{"localizedStrings":["SpyglassName:Подзорная труба","SpyglassDescription:Позволяет рассмотреть далёкие объекты. Правая кнопка мыши приближает, Shift с правой кнопкой отдаляет."]}
"@
    }

    $process = Start-Process -FilePath $GaleExe -ArgumentList '--game','valheim','--profile',('"' + $ProfileName + '"'),'--install',('"' + $zip + '"'),'--no-gui' -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Gale завершился с кодом $($process.ExitCode) при установке $name." }
    $installed = Join-Path $profilePath "BepInEx\plugins\$name\$($dll.Name)"
    if (!(Test-Path -LiteralPath $installed) -or
        (Get-FileHash -LiteralPath $installed).Hash -ne (Get-FileHash -LiteralPath $dll.FullName).Hash) {
        throw "Gale не подтвердил установку $name. Журнал: $root\latest.log"
    }
    Write-Host "Установлен $name в $ProfileName"
}



