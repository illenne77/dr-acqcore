# Downloads one public, de-identified chest radiograph that the simulator uses as its base image.
# Source: TCIA COVID-19-AR (CC BY 4.0), one CR series. See README.md for the citation.
# The file lands in testdata\downloaded\ (git-ignored). Nothing here is redistributed or committed.
# ASCII only on purpose (Windows PowerShell 5.1 compatibility).
#
#   .\tools\Get-TestData.ps1
param()

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$repo = Split-Path $PSScriptRoot -Parent
$dir = Join-Path $repo "testdata\downloaded"
$zip = Join-Path $dir "cr.zip"
$extract = Join-Path $dir "cr-series"
$target = Join-Path $dir "chest.dcm"
$sumFile = Join-Path $PSScriptRoot "checksums.sha256"
$url = "https://services.cancerimagingarchive.net/nbia-api/services/v1/getImage?SeriesInstanceUID=1.3.6.1.4.1.14519.5.2.1.9999.103.2226892066207840840424092100046"

New-Item -ItemType Directory -Force -Path $dir | Out-Null

if (-not (Test-Path $zip)) {
    Write-Output "GET  cr.zip (about 4 MB)"
    Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing
}

# The checksum was recorded when the file was first fetched. A different file is refused.
$expected = $null
foreach ($line in Get-Content $sumFile) {
    if ($line -match "^([0-9a-fA-F]{64})\s+\*?cr\.zip$") { $expected = $Matches[1].ToLower() }
}
if (-not $expected) { throw "cr.zip is not listed in $sumFile" }
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLower()
if ($hash -ne $expected) {
    throw "HASH MISMATCH cr.zip: expected $expected, got $hash. Delete $zip and run again."
}

if (Test-Path $extract) { Remove-Item $extract -Recurse -Force }
Expand-Archive -Path $zip -DestinationPath $extract

# The archive also holds a LICENSE text file. Only the DICOM file is used.
$dcm = @(Get-ChildItem $extract -Recurse -File -Filter *.dcm)
if ($dcm.Count -ne 1) { throw "Expected one DICOM file in the series, found $($dcm.Count)." }
Copy-Item $dcm[0].FullName $target -Force
Remove-Item $extract -Recurse -Force

Write-Output ("Done. {0} ({1:N1} MB)" -f $target, ((Get-Item $target).Length / 1MB))
