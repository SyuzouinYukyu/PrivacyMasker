param(
    [string]$Executable = (Join-Path $PSScriptRoot 'artifacts\PrivacyMasker_v1.0.9.exe'),
    [string]$Report = (Join-Path $PSScriptRoot ('artifacts\test-{0:yyyyMMdd-HHmmssfff}.json' -f (Get-Date)))
)
$ErrorActionPreference = 'Stop'
$Report = [IO.Path]::GetFullPath($Report)
if (Test-Path -LiteralPath $Report) { throw 'The report path must be new.' }
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Report)) | Out-Null
$process = Start-Process -FilePath $Executable -ArgumentList @('--self-test', ('"{0}"' -f $Report)) -WindowStyle Hidden -PassThru -Wait
if (Test-Path -LiteralPath $Report) { Get-Content -LiteralPath $Report }
if ($process.ExitCode -ne 0) { throw "Self-test failed with exit code $($process.ExitCode)." }
if (!(Test-Path -LiteralPath $Report)) { throw 'The self-test produced no report.' }

