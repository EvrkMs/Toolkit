$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build.ps1')
$exe = Join-Path $PSScriptRoot 'Toolkit.exe'
$script:passed = 0

function Assert-ToolkitResult([string[]]$Arguments, [int]$ExpectedCode, [string[]]$Required, [string]$Forbidden) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $exe
    $info.Arguments = '--sandbox ' + ($Arguments -join ' ')
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($info)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(8000)) {
            $process.Kill()
            throw "Timeout: $Arguments"
        }
        $output = $stdout.Result + $stderr.Result
        if ($process.ExitCode -ne $ExpectedCode) { throw "Exit $($process.ExitCode): $output" }
        foreach ($part in $Required) {
            if (-not $output.Contains($part)) { throw "Missing $part in $output" }
        }
        if ($Forbidden -and $output -match $Forbidden) { throw "Unexpected output: $output" }
        $script:passed++
        Write-Output ("PASS " + ($Arguments -notmatch "toolkit-.*json|--config" -join " "))
    } finally { $process.Dispose() }
}

# Synthetic config keeps tests independent of deployment settings.
$config = Join-Path ([IO.Path]::GetTempPath()) ('toolkit-' + [guid]::NewGuid().ToString('N') + '.json')
try {
    $cfg = @('--config', ('"' + $config + '"'))
    [IO.File]::WriteAllText($config, '{"guard":{"enabled":true},"steam":{"enabled":true,"downloadIcons":true},"symlink":{"enabled":true},"reg":{"enabled":true},"audio":{"enabled":true,"usbOnly":true},"resolutions":{"enabled":true},"scaling":{"enabled":true},"nvidia":{"enabled":true},"taskbar":{"enabled":true},"shortcuts":{"enabled":true}}')
    Assert-ToolkitResult ($cfg + 'boot') 0 @('GUARD <- start','LINK-SYSTEM','REG-BOOT','STEAMICO <- STEAM','SANDBOX simulated=5 code=0') 'GPU|EXPLORER|SHORTCUT|AUDIO'
    Assert-ToolkitResult ($cfg + 'user') 0 @('AUDIO <- start','AUDIO-OUTPUTS <- GPU, AUDIO','TASKBAR <- REG, LINK','EXPLORER <- REG, LINK, TASKBAR','SHORTCUT <- EXPLORER, SCALE, HZ','HZ <- RES, SCALE') 'GUARD|STEAM|LINK-SYSTEM|REG-BOOT'
    Assert-ToolkitResult ($cfg + 'run') 0 @('PLAN GUARD','PLAN TASKBAR','PLAN STEAM','PLAN LINK <- start') 'LINK-SYSTEM'
    Assert-ToolkitResult ($cfg + @('shortcuts','save','--resolution','2560x1440')) 0 @('save verified shortcuts=1 resolution=2560x1440')
    Assert-ToolkitResult ($cfg + @('shortcuts','load')) 0 @('load verified restored=1')
    [IO.File]::WriteAllText($config, '{"audio":{"enabled":true,"usbOnly":false},"shortcuts":{"enabled":true}}')
    Assert-ToolkitResult ($cfg + 'user') 0 @('AUDIO <- start','SHORTCUT <- EXPLORER') 'GPU|AUDIO-OUTPUTS|SCALE|HZ'
    [IO.File]::WriteAllText($config, '{"scaling":{"enabled":true},"shortcuts":{"enabled":true}}')
    Assert-ToolkitResult ($cfg + 'user') 0 @('SCALE <- GPU','SHORTCUT <- EXPLORER, SCALE') 'HZ|AUDIO|PLAN RES'
    [IO.File]::WriteAllText($config, 'invalid')
    Assert-ToolkitResult ($cfg + 'run') 1 @('FATAL config') 'PLAN'
    foreach ($bad in @('oops','shortcuts','shortcuts sav','shortcuts save extra','steam typo','user --unknown','symlink --source a','run --config','shortcuts save --resolution ../x')) {
        Assert-ToolkitResult ($bad.Split(' ')) 2 @('Toolkit.exe boot') 'PLAN'
    }
    Assert-ToolkitResult @('--help') 0 @('Toolkit.exe user','--sandbox')
    Write-Output "Passed: $script:passed"
} finally {
    [IO.File]::Delete($config)
}
