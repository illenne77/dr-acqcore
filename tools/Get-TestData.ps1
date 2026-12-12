# Fetches one public, de-identified chest radiograph that the simulator uses as its base image,
# and wraps it in a DICOM file (testdata\downloaded\chest.dcm).
#
# Source: NIH Clinical Center ChestX-ray14, image 00000661_000.png (Cardiomegaly, with a bounding box in
# BBox_List_2017.csv). Download site: https://nihcc.app.box.com/v/ChestXray-NIHCC
# Terms (FAQ_CHESTXRAY.pdf, Q04): usage is unrestricted; link the download site, acknowledge the
# NIH Clinical Center and cite the CVPR 2017 paper. See README.md for the citation.
#
# NIH publishes the images only as 2 GB archives. This script reads the first archive as a stream,
# keeps the one image and stores nothing else. Expect a few minutes on the first run.
# Files land in testdata\downloaded\ (git-ignored). Nothing here is redistributed or committed.
# ASCII only on purpose (Windows PowerShell 5.1 compatibility).
#
#   .\tools\Get-TestData.ps1
param()

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$repo = Split-Path $PSScriptRoot -Parent
$dir = Join-Path $repo "testdata\downloaded"
$imageName = "00000661_000.png"
$png = Join-Path $dir $imageName
$target = Join-Path $dir "chest.dcm"
$sumFile = Join-Path $PSScriptRoot "checksums.sha256"
# The first link in NIH's own images/batch_download_zips.py (images_001.tar.gz).
$url = "https://nihcc.box.com/shared/static/vfk49d74nhbxq3nqjg0900w5nvkorp5c.gz"

New-Item -ItemType Directory -Force -Path $dir | Out-Null

function Read-Exact([System.IO.Stream]$stream, [byte[]]$buffer, [int]$count) {
    $done = 0
    while ($done -lt $count) {
        $n = $stream.Read($buffer, $done, $count - $done)
        if ($n -le 0) { return $done }
        $done += $n
    }
    return $done
}

# Reads a .tar.gz from the web and writes the one wanted member to $outFile. Returns $true when found.
function Save-TarMember([string]$uri, [string]$wanted, [string]$outFile) {
    $request = [System.Net.HttpWebRequest]::Create($uri)
    $request.UserAgent = "Mozilla/5.0"
    $response = $request.GetResponse()
    try {
        $gzip = New-Object System.IO.Compression.GZipStream($response.GetResponseStream(), [System.IO.Compression.CompressionMode]::Decompress)
        $header = New-Object byte[] 512
        $chunk = New-Object byte[] (1MB)
        $seen = 0
        while ((Read-Exact $gzip $header 512) -eq 512) {
            $name = [System.Text.Encoding]::ASCII.GetString($header, 0, 100).Trim([char]0)
            if ($name.Length -eq 0) { break }   # two empty blocks end a tar file
            $sizeText = [System.Text.Encoding]::ASCII.GetString($header, 124, 12).Trim([char]0, ' ')
            $size = if ($sizeText.Length -gt 0) { [Convert]::ToInt64($sizeText, 8) } else { 0 }
            $padded = [long]([Math]::Ceiling($size / 512.0) * 512)
            $isFile = ($header[156] -eq 0) -or ($header[156] -eq 48)
            $leaf = ($name -replace "\\", "/").Split("/")[-1]
            if ($isFile -and $leaf -eq $wanted -and $size -gt 0 -and $size -lt 20MB) {
                $data = New-Object byte[] $size
                if ((Read-Exact $gzip $data $size) -ne $size) { throw "The archive ended inside $wanted." }
                [System.IO.File]::WriteAllBytes($outFile, $data)
                return $true
            }
            $left = $padded
            while ($left -gt 0) {
                $n = Read-Exact $gzip $chunk ([int][Math]::Min($left, $chunk.Length))
                if ($n -le 0) { throw "The archive ended early." }
                $left -= $n
            }
            $seen++
            if ($seen % 500 -eq 0) { Write-Output ("  {0} files read ..." -f $seen) }
        }
        return $false
    }
    finally {
        $response.Close()
    }
}

if (-not (Test-Path $png)) {
    Write-Output "GET  $imageName from images_001.tar.gz (a 2 GB stream; only this image is kept)"
    $found = Save-TarMember $url $imageName $png | Select-Object -Last 1
    if (-not $found) { throw "$imageName was not found in the archive." }
}

# The checksum was recorded when the file was first fetched. A different file is refused.
$expected = $null
foreach ($line in Get-Content $sumFile) {
    if ($line -match "^([0-9a-fA-F]{64})\s+\*?$([regex]::Escape($imageName))$") { $expected = $Matches[1].ToLower() }
}
if (-not $expected) { throw "$imageName is not listed in $sumFile" }
$hash = (Get-FileHash -Algorithm SHA256 $png).Hash.ToLower()
if ($hash -ne $expected) {
    throw "HASH MISMATCH ${imageName}: expected $expected, got $hash. Delete $png and run again."
}

# --- PNG -> 8-bit grey pixels -------------------------------------------------------------------
Add-Type -AssemblyName PresentationCore
$stream = [System.IO.File]::OpenRead($png)
try {
    $decoder = [System.Windows.Media.Imaging.BitmapDecoder]::Create(
        $stream, [System.Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,
        [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
    $frame = $decoder.Frames[0]
    $grey = New-Object System.Windows.Media.Imaging.FormatConvertedBitmap(
        $frame, [System.Windows.Media.PixelFormats]::Gray8, $null, 0)
    $width = $grey.PixelWidth
    $height = $grey.PixelHeight
    $pixels8 = New-Object byte[] ($width * $height)
    $grey.CopyPixels($pixels8, $width, 0)
}
finally {
    $stream.Dispose()
}
# Each byte becomes one little-endian 16-bit value (Latin-1 maps 0..255 to U+0000..U+00FF).
$pixels16 = [System.Text.Encoding]::Unicode.GetBytes([System.Text.Encoding]::GetEncoding(28591).GetString($pixels8))

# --- DICOM (Explicit VR Little Endian, Secondary Capture) ------------------------------------------
# Bone is bright in the PNG, so MONOCHROME2. 16 bits allocated, 8 stored: the readers here want 16.
# The identifiers are fixed, so the file is the same on every machine. No patient data: NIH removed it.
# This is a minimal container that only this repository reads, not a complete Secondary Capture object.
function Add-Element([System.IO.BinaryWriter]$w, [int]$group, [int]$element, [string]$vr, [byte[]]$value) {
    if ($value.Length % 2 -eq 1) {
        $pad = if ($vr -eq "UI" -or $vr -eq "OB") { 0 } else { 32 }
        $padded = New-Object byte[] ($value.Length + 1)
        [Array]::Copy($value, $padded, $value.Length)
        $padded[$value.Length] = [byte]$pad
        $value = $padded
    }
    $w.Write([uint16]$group); $w.Write([uint16]$element)
    $w.Write([System.Text.Encoding]::ASCII.GetBytes($vr))
    if ($vr -eq "OB" -or $vr -eq "OW") { $w.Write([uint16]0); $w.Write([uint32]$value.Length) }
    else { $w.Write([uint16]$value.Length) }
    $w.Write($value)
}
function Text([string]$s) { return ,[System.Text.Encoding]::ASCII.GetBytes($s) }
function Short([int]$v) { return ,[BitConverter]::GetBytes([uint16]$v) }

$sopClass = "1.2.840.10008.5.1.4.1.1.7"   # Secondary Capture Image Storage
$sopInstance = "2.25.285166892600189466652808433239039152136"
$studyUid = "2.25.125747792934749523697932237410795097987"
$seriesUid = "2.25.146484282458674934843332686672373952311"
$implementationUid = "2.25.174658879558353040083601830913699436704"

$metaStream = New-Object System.IO.MemoryStream
$meta = New-Object System.IO.BinaryWriter($metaStream)
Add-Element $meta 0x0002 0x0001 "OB" ([byte[]](0, 1))
Add-Element $meta 0x0002 0x0002 "UI" (Text $sopClass)
Add-Element $meta 0x0002 0x0003 "UI" (Text $sopInstance)
Add-Element $meta 0x0002 0x0010 "UI" (Text "1.2.840.10008.1.2.1")
Add-Element $meta 0x0002 0x0012 "UI" (Text $implementationUid)
$meta.Flush()

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($out)
$w.Write((New-Object byte[] 128)); $w.Write([System.Text.Encoding]::ASCII.GetBytes("DICM"))
Add-Element $w 0x0002 0x0000 "UL" ([BitConverter]::GetBytes([uint32]$metaStream.Length))
$w.Write($metaStream.ToArray())
Add-Element $w 0x0008 0x0016 "UI" (Text $sopClass)
Add-Element $w 0x0008 0x0018 "UI" (Text $sopInstance)
Add-Element $w 0x0008 0x0060 "CS" (Text "OT")
Add-Element $w 0x0008 0x0064 "CS" (Text "WSD")
Add-Element $w 0x0008 0x103E "LO" (Text "NIH ChestX-ray14 $imageName")
Add-Element $w 0x0010 0x0010 "PN" (Text "PUBLIC^SAMPLE")
Add-Element $w 0x0010 0x0020 "LO" (Text "PUBLIC-SAMPLE")
Add-Element $w 0x0020 0x000D "UI" (Text $studyUid)
Add-Element $w 0x0020 0x000E "UI" (Text $seriesUid)
Add-Element $w 0x0028 0x0002 "US" (Short 1)
Add-Element $w 0x0028 0x0004 "CS" (Text "MONOCHROME2")
Add-Element $w 0x0028 0x0010 "US" (Short $height)
Add-Element $w 0x0028 0x0011 "US" (Short $width)
Add-Element $w 0x0028 0x0100 "US" (Short 16)
Add-Element $w 0x0028 0x0101 "US" (Short 8)
Add-Element $w 0x0028 0x0102 "US" (Short 7)
Add-Element $w 0x0028 0x0103 "US" (Short 0)
Add-Element $w 0x7FE0 0x0010 "OW" $pixels16
$w.Flush()
[System.IO.File]::WriteAllBytes($target, $out.ToArray())

Write-Output ("Done. {0} ({1} x {2}, {3:N1} MB)" -f $target, $width, $height, ((Get-Item $target).Length / 1MB))
