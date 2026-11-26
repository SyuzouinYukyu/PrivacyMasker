param(
    [Parameter(Mandatory)] [string]$Executable,
    [Parameter(Mandatory)] [string]$WorkDirectory
)

$ErrorActionPreference = 'Stop'
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$WorkDirectory = [IO.Path]::GetFullPath($WorkDirectory)
if (Test-Path -LiteralPath $WorkDirectory) { throw 'Use a new directory for this Windows Sandbox run.' }
$inputDir = Join-Path $WorkDirectory 'input'
$outputDir = Join-Path $WorkDirectory 'results'
New-Item -ItemType Directory -Path $inputDir, $outputDir | Out-Null
Copy-Item -LiteralPath $Executable -Destination (Join-Path $inputDir 'PrivacyMasker_v1.0.8.exe')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'guest-probe.cmd') -Destination (Join-Path $inputDir 'Run.cmd')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'guest-probe.ps1') -Destination $inputDir
$xmlInput = [Security.SecurityElement]::Escape($inputDir)
$xmlOutput = [Security.SecurityElement]::Escape($outputDir)
$config = Join-Path $WorkDirectory 'PrivacyMasker.wsb'
@"
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <PrinterRedirection>Disable</PrinterRedirection>
  <AudioInput>Disable</AudioInput>
  <VideoInput>Disable</VideoInput>
  <vGPU>Disable</vGPU>
  <MappedFolders>
    <MappedFolder><HostFolder>$xmlInput</HostFolder><SandboxFolder>C:\PMInput</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$xmlOutput</HostFolder><SandboxFolder>C:\PMResults</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>cmd.exe /d /c C:\PMInput\Run.cmd</Command></LogonCommand>
</Configuration>
"@ | Set-Content -LiteralPath $config -Encoding UTF8
Start-Process -FilePath (Join-Path $env:WINDIR 'System32\WindowsSandbox.exe') -ArgumentList ('"{0}"' -f $config) -WindowStyle Hidden
Write-Output $outputDir

