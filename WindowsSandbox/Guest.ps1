param([switch]$TestPanelChange)
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount' -or $PSScriptRoot -ne 'C:\ToolkitInput') {
    throw 'Open Toolkit.wsb. This script runs only in the Windows Sandbox guest.'
}
$root = 'C:\ToolkitTest'
$started = Get-Date
$runName = $started.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8)
$transcribing = $false
$script:failures = 0
$script:results = New-Object 'System.Collections.Generic.List[string]'
function Enable-GuestEnglishKeyboard {
    $tip = '0409:00000409'
    $languages = Get-WinUserLanguageList
    if ($languages.InputMethodTips -notcontains $tip) {
        $english = $languages | Where-Object { $_.LanguageTag -eq 'en-US' } | Select-Object -First 1
        if ($null -eq $english) {
            $english = (New-WinUserLanguageList -Language 'en-US')[0]
            [void]$languages.Add($english)
        }
        if ($english.InputMethodTips -notcontains $tip) {
            [void]$english.InputMethodTips.Add($tip)
        }
        Set-WinUserLanguageList -LanguageList $languages -Force
    }
    return ((Get-WinUserLanguageList).InputMethodTips -contains $tip)
}
function Test-Result([string]$Label, [bool]$Passed) {
    if ($Passed) { $script:results.Add("[OK]   $Label") }
    else { $script:failures++; $script:results.Add("[FAIL] $Label") }
}
function Show-ToolkitResults {
    $passed = $script:results.Count - $script:failures
    Write-Host '=== Toolkit | Итоги проверки в Windows Sandbox ===' -ForegroundColor Cyan
    foreach ($line in $script:results) {
        $color = if ($line.StartsWith('[OK]')) { 'Green' } else { 'Red' }
        Write-Host $line -ForegroundColor $color
    }
    Write-Host 'Не проверялись NVIDIA, физическое аудио и установка Guard.' -ForegroundColor Yellow
    Write-Host "Пройдено $passed из $($script:results.Count). Ошибок $script:failures."
    Write-Host "Полный отчёт в этом окне можно прочитать командой  Get-Content C:\ToolkitTest\report.txt"
}
function Invoke-ToolkitTest([string[]]$CommandArgs) {
    & "$root\Toolkit.exe" @CommandArgs
    $code = $LASTEXITCODE
    Test-Result "Toolkit $CommandArgs (exit $code)" ($code -eq 0)
}
function Test-DirectoryLink([string]$Label, [string]$Path) {
    $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    Test-Result "$Label | $Path" ($null -ne $item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        (Get-Content -LiteralPath "$Path\check.txt" -ErrorAction SilentlyContinue) -eq 'ToolkitTest')
}

function Import-ToolkitProfiles([string]$Source, [string]$Target) {
    if (!(Test-Path -LiteralPath $Source -PathType Container)) { return }
    $files = @()
    if (Test-Path -LiteralPath "$Source\taskbar.json" -PathType Leaf) { $files += 'taskbar.json' }
    if (Test-Path -LiteralPath "$Source\shortcuts" -PathType Container) {
        foreach ($item in Get-ChildItem -LiteralPath "$Source\shortcuts" -File -Filter '*.json') {
            $files += "shortcuts\$($item.Name)"
        }
    }
    foreach ($relative in $files) {
        $from = Join-Path $Source $relative
        $to = Join-Path $Target $relative
        New-Item -ItemType Directory -Force -Path (Split-Path $to) | Out-Null
        Copy-Item -LiteralPath $from -Destination $to
        if ((Get-FileHash -LiteralPath $from).Hash -ne (Get-FileHash -LiteralPath $to).Hash) {
            throw "Ошибка копирования профиля $relative"
        }
        Test-Result "Скопирован профиль $relative" $true
    }
}

function Export-ToolkitReport([string]$Destination) {
    if (!(Test-Path -LiteralPath $Destination -PathType Container)) {
        throw 'Папка отчётов не подключена. Откройте обновлённый Toolkit.wsb.'
    }
    $folder = Join-Path $Destination $runName
    New-Item -ItemType Directory -Path $folder -ErrorAction Stop | Out-Null
    if (Test-Path -LiteralPath "$root\report.txt") {
        Copy-Item -LiteralPath "$root\report.txt" -Destination $folder
    }
    $moduleErrors = @()
    if (Test-Path -LiteralPath "$root\logs") {
        foreach ($log in Get-ChildItem -LiteralPath "$root\logs" -File -Filter '*.log' | Sort-Object Name) {
            Copy-Item -LiteralPath $log.FullName -Destination $folder
            foreach ($line in [IO.File]::ReadAllLines($log.FullName)) {
                if ($line -match '\bEND code=[1-9]\d*\b|\bFATAL\b') {
                    $moduleErrors += "$($log.Name) | $line"
                }
            }
        }
    }
    foreach ($line in $moduleErrors) { Write-Host $line -ForegroundColor Red }
    $summary = [ordered]@{
        started = $started.ToString('o')
        finished = (Get-Date).ToString('o')
        passed = $script:results.Count - $script:failures
        failed = $script:failures
        moduleErrors = $moduleErrors
        results = $script:results.ToArray()
    }
    $summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$folder\summary.tmp" -Encoding UTF8
    Rename-Item -LiteralPath "$folder\summary.tmp" -NewName 'summary.json'
    Write-Host "Отчёт на основном ПК сохранён в toolkit\SandboxReports\$runName" -ForegroundColor Cyan
}

try {
    New-Item -Path $root -ItemType Directory | Out-Null
    Start-Transcript -Path "$root\report.txt" | Out-Null
    $transcribing = $true
    Set-Location -LiteralPath $root
    Copy-Item -LiteralPath "$PSScriptRoot\Toolkit.exe" -Destination $root
    Import-ToolkitProfiles "$PSScriptRoot\profiles" "$root\profiles"
    try {
        Test-Result 'Английская раскладка US (Win + Space)' (Enable-GuestEnglishKeyboard)
    } catch {
        Test-Result "English (US) keyboard - $($_.Exception.Message)" $false
    }
    foreach ($dir in 'reg\boot','Steam','GameFix\ProgramData\ToolkitMachine','GameFix\AppData\Local\ToolkitPlayer','GameFix\Steam\appcache') {
        New-Item -Path "$root\$dir" -ItemType Directory -Force | Out-Null
        if ($dir.StartsWith('GameFix')) { Set-Content "$root\$dir\check.txt" 'ToolkitTest' }
    }
    $header = "Windows Registry Editor Version 5.00" + [Environment]::NewLine + [Environment]::NewLine
    Set-Content 'reg\boot\test.reg' -Encoding Unicode -Value ($header + "[HKEY_LOCAL_MACHINE\SOFTWARE\ToolkitTest]" + [Environment]::NewLine + '"Phase"="boot"')
    Set-Content 'reg\test.reg' -Encoding Unicode -Value ($header + "[HKEY_CURRENT_USER\Software\ToolkitTest]" + [Environment]::NewLine + '"Phase"="user"')
    @{
        guard = @{ enabled = $false }
        explorer = @{ restartPolicy = 'auto' }
        reg = @{ enabled = $true }
        symlink = @{ enabled = $true; root = "$root\GameFix"; includeProgramData = $true; recreate = $false }
        steam = @{ enabled = $true; installPath = "$root\Steam"; source = "$root\GameFix\Steam"
                   downloadIcons = $false; links = @(@{path='appcache';source='appcache'}) }
        taskbar = @{ enabled = $true }
        shortcuts = @{ enabled = $true }
    } | ConvertTo-Json -Depth 6 | Set-Content 'config.json' -Encoding ASCII

    Invoke-ToolkitTest @('boot')
    Test-Result 'Реестр ПК | HKLM\SOFTWARE\ToolkitTest, Phase = boot' ((Get-ItemProperty 'HKLM:\SOFTWARE\ToolkitTest' -ErrorAction SilentlyContinue).Phase -eq 'boot')
    Test-DirectoryLink 'Системная ссылка GameFix' "$env:ProgramData\ToolkitMachine"
    Test-DirectoryLink 'Ссылка тестового Steam' "$root\Steam\appcache"
    $desktop = [Environment]::GetFolderPath('DesktopDirectory')
    $shortcut = Join-Path $desktop 'ToolkitTest.url'
    $lnk = Join-Path $desktop 'ToolkitMissing.lnk'
    $missingExe = "$root\MissingGame.exe"
    $synthetic = !(Test-Path 'profiles\shortcuts\*.json')
    $shell = New-Object -ComObject WScript.Shell
    $pinned = Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar'
    if (!(Test-Path 'profiles\taskbar.json')) { Invoke-ToolkitTest @('taskbar','save') }
    if ($synthetic) {
        $original = '[InternetShortcut]' + [Environment]::NewLine + 'URL=https://example.invalid/'
        [IO.File]::WriteAllText($shortcut, $original)
        $link = $shell.CreateShortcut($lnk)
        $link.TargetPath = $missingExe
        $link.Save()
        $lnkHash = (Get-FileHash -LiteralPath $lnk).Hash
        Start-Sleep -Seconds 3
        Invoke-ToolkitTest @('shortcuts','save')
    }
    if (!(Test-Path 'profiles\taskbar.json') -or !(Test-Path 'profiles\shortcuts\*.json')) {
        throw 'Нет сохранённого профиля. Этап user не запускался.'
    }
    $expected = @{}
    foreach ($profile in Get-ChildItem 'profiles\shortcuts\*.json') {
        $snapshot = Get-Content -LiteralPath $profile.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($entry in $snapshot.shortcuts) {
            if ($entry.fileName -eq 'ToolkitTest.url' -and $entry.source -eq 'user') {
                $expected[$profile.Name] = $entry.contentBase64
            }
        }
    }
    if ($synthetic) {
        Test-Result 'В профиле есть координаты для .url и .lnk' (
            $snapshot.iconPositions.name -contains 'ToolkitTest' -and
            $snapshot.iconPositions.name -contains 'ToolkitMissing')
        [IO.File]::Delete($shortcut)
        [IO.File]::Delete($lnk)
    } elseif ($expected.Count) { [IO.File]::WriteAllText($shortcut, 'changed') }
    if ($TestPanelChange) {
        # Искусственное расхождение только в гостевой папке закреплённых ярлыков.
        New-Item -ItemType Directory -Force -Path $pinned | Out-Null
        $extra = Join-Path $pinned ('ToolkitExtra-' + [guid]::NewGuid().ToString('N') + '.lnk')
        $pin = $shell.CreateShortcut($extra)
        $pin.TargetPath = "$env:WINDIR\explorer.exe"
        $pin.Save()
        $panel = Get-Content 'profiles\taskbar.json' -Raw -Encoding UTF8 | ConvertFrom-Json
        $sample = $panel.pinnedFiles | Where-Object {
            $_.fileName -match '^[^\\/:]+\.lnk$' -and (Test-Path -LiteralPath (Join-Path $pinned $_.fileName))
        } | Select-Object -First 1
        if ($sample) {
            $samplePath = Join-Path $pinned $sample.fileName
            [IO.File]::Delete($samplePath)
        }
    }
    $before = @(Get-Process explorer -ErrorAction SilentlyContinue).Id
    Invoke-ToolkitTest @('user')
    Test-Result 'Реестр игрока | HKCU\Software\ToolkitTest, Phase = user' ((Get-ItemProperty 'HKCU:\Software\ToolkitTest' -ErrorAction SilentlyContinue).Phase -eq 'user')
    Test-DirectoryLink 'Ссылка GameFix игрока' "$env:LOCALAPPDATA\ToolkitPlayer"
    if ($TestPanelChange) {
        Test-Result 'Удалён лишний файл панели' (!(Test-Path -LiteralPath $extra))
        if ($sample) {
            Test-Result "Восстановлен файл панели $($sample.fileName)" (Test-Path -LiteralPath $samplePath)
        }
    }
    $userLog = Get-ChildItem "$root\logs\*-user-*.log" | Sort-Object Name -Descending | Select-Object -First 1
    $changed = $TestPanelChange -or ([IO.File]::ReadAllText($userLog.FullName) -match 'needsRestart=True')
    $restarted = @(Get-Process explorer -ErrorAction SilentlyContinue | Where-Object { $_.Id -notin $before }).Count -gt 0
    Test-Result "Проводник | нужен перезапуск=$changed, сменился процесс=$restarted" ($restarted -eq $changed)
    if ($userLog -and ([IO.File]::ReadAllText($userLog.FullName) -match 'SHORTCUT\s+loaded (.+?\.json) restored=')) {
        $loaded = [IO.Path]::GetFileName($Matches[1])
        Test-Result "Загружен профиль ярлыков $loaded" $true
        $details = [IO.File]::ReadAllText($userLog.FullName)
        Test-Result 'Совпали все координаты из профиля' ($details -match 'verify positions: matched=([1-9]\d*)/\1\b')
        Test-Result 'Проверены файлы панели и Taskband' ($details -match 'TASKBAR\s+verified files=')
        if ($synthetic) {
            Test-Result 'Заново создан .lnk с исходным содержимым' ((Test-Path -LiteralPath $lnk) -and (Get-FileHash -LiteralPath $lnk).Hash -eq $lnkHash)
            Test-Result 'Обнаружена отсутствующая программа' ($details.Contains("WARN target missing: ToolkitMissing.lnk -> $missingExe"))
        }
        if ($expected.ContainsKey($loaded)) {
            Test-Result 'Восстановление содержимого ярлыка ToolkitTest.url' ((Test-Path -LiteralPath $shortcut) -and
                [Convert]::ToBase64String([IO.File]::ReadAllBytes($shortcut)) -ceq $expected[$loaded])
        }
    } else { Test-Result 'Загрузка профиля ярлыков не подтверждена' $false }
    $before = @(Get-Process explorer -ErrorAction Stop).Id
    Invoke-ToolkitTest @('user')
    $after = @(Get-Process explorer -ErrorAction Stop).Id
    $repeatLog = Get-ChildItem "$root\logs\*-user-*.log" | Sort-Object Name -Descending | Select-Object -First 1
    Test-Result 'Повторное применение без перемещения иконок' ([IO.File]::ReadAllText($repeatLog.FullName).Contains('positions unchanged'))
    Test-Result 'Повторное применение без перезапуска Проводника' (@(Compare-Object @($before) @($after)).Count -eq 0)
} catch {
    Test-Result "Проверка прервана. $($_.Exception.Message)" $false
} finally {
    Show-ToolkitResults
    if ($transcribing) { Stop-Transcript -ErrorAction Continue | Out-Null }
    try {
        Export-ToolkitReport 'C:\ToolkitReports'
    } catch {
        Write-Host "[FAIL] Не удалось сохранить отчёт на основном ПК. $($_.Exception.Message)" -ForegroundColor Red
    }
}
