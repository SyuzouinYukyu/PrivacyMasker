param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts'))
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $files = @('PrivacyMaskerNative.dll', 'eng.traineddata', 'jpn.traineddata')
    $records = Get-Content -LiteralPath 'ocr\SHA256SUMS' | Where-Object { $_ }
    foreach ($line in $records) {
        if ($line -notmatch '^([a-fA-F0-9]{64})  ([\w.-]+)$') { throw 'Invalid OCR checksum manifest.' }
        $expected = $Matches[1]
        $name = $Matches[2]
        if ($name -notin $files) { throw "Unexpected OCR resource $name." }
        $file = Join-Path 'ocr' $name
        if ((Get-FileHash -LiteralPath $file).Hash -ne $expected) { throw "Unexpected OCR resource hash for $file." }
        $files = @($files | Where-Object { $_ -ne $name })
    }
    if ($files.Count -ne 0) { throw 'The OCR checksum manifest must list all three resources.' }
    dotnet publish 'app\PrivacyMasker.csproj' -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $OutputDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Release publish failed.' }
    Get-FileHash -LiteralPath (Join-Path $OutputDirectory 'PrivacyMasker_v1.0.9.exe')
} finally {
    Pop-Location
}

