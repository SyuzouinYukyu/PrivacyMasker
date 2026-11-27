$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Expected a Windows Sandbox guest.' }
$dir = Join-Path $env:TEMP ('PrivacyMasker-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $dir | Out-Null
$exe = Join-Path $dir 'PrivacyMasker_v1.0.9.exe'
Copy-Item -LiteralPath 'C:\PMInput\PrivacyMasker_v1.0.9.exe' -Destination $exe
$report = Join-Path $dir 'self-test.json'
$env:PRIVACYMASKER_TEST_SANDBOX = '1'
$process = Start-Process -FilePath $exe -ArgumentList @('--self-test', ('"{0}"' -f $report)) -WindowStyle Hidden -Wait -PassThru
if (Test-Path -LiteralPath $report) { Copy-Item -LiteralPath $report -Destination 'C:\PMResults\self-test.json' }
[pscustomobject]@{
    ExitCode = $process.ExitCode
    InstalledNetDesktop = [bool](Test-Path (Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.WindowsDesktop.App'))
    PathTesseract = [bool](Get-Command tesseract.exe -ErrorAction SilentlyContinue)
    SandboxAccount = $true
} | ConvertTo-Json | Set-Content -LiteralPath 'C:\PMResults\guest.json' -Encoding UTF8

