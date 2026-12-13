$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build.ps1')
$payload = Join-Path $PSScriptRoot 'WindowsSandbox'
$reports = Join-Path $PSScriptRoot 'SandboxReports'
New-Item -ItemType Directory -Path $reports -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Toolkit.exe') -Destination $payload -Force
[xml]$config = @'
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Enable</ClipboardRedirection>
  <AudioInput>Disable</AudioInput>
  <VGpu>Disable</VGpu>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>payload</HostFolder>
      <SandboxFolder>C:\ToolkitInput</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>reports</HostFolder>
      <SandboxFolder>C:\ToolkitReports</SandboxFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -NoExit -ExecutionPolicy Bypass -File C:\ToolkitInput\Guest.ps1</Command>
  </LogonCommand>
</Configuration>
'@
$config.Configuration.MappedFolders.MappedFolder[0].HostFolder = $payload
$config.Configuration.MappedFolders.MappedFolder[1].HostFolder = $reports
$path = Join-Path $PSScriptRoot 'Toolkit.wsb'
$config.Save($path)
Write-Output "Ready: $path"
$config.Configuration.LogonCommand.Command += ' -TestPanelChange'
$config.Save((Join-Path $PSScriptRoot 'Toolkit-PanelTest.wsb'))
