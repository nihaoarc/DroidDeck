#Requires -Version 5.1
# Build the optional source companion. Downloads are verified before writing.
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$dir = Join-Path $PSScriptRoot 'build\third-party-sources'
[IO.Directory]::CreateDirectory($dir) | Out-Null
$zipPath = Join-Path $dir 'DroidDeck-dependency-sources.zip'
$utf8 = [Text.UTF8Encoding]::new($false)

# FFmpeg, libusb, SDL and dav1d match the SHA-256 values under
# https://github.com/Genymobile/scrcpy/tree/v5.1/app/deps
# Other hashes pin the archives retrieved from the linked upstream locations.
$sources = @(
    @('ffmpeg-9.1.tar.xz', 'https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz', '1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433'),
    @('libusb-1.0.30.tar.gz', 'https://codeload.github.com/libusb/libusb/tar.gz/refs/tags/v1.0.30', '2ae28adb0bb9558c86135c4e1c11b320b0805461e207a64a6e520a114094bf07'),
    @('SDL-3.4.22.tar.gz', 'https://codeload.github.com/libsdl-org/SDL/tar.gz/refs/tags/release-3.4.22', '57f2e10625fcc9190e3393d1c28dc9162e86c72414c50fff679d3e3c3519c349'),
    @('dav1d-1.5.5.tar.xz', 'https://downloads.videolan.org/pub/videolan/dav1d/1.5.5/dav1d-1.5.5.tar.xz', 'ca96b1d0ba3f01f55de7231d775892b64994ba061aaeeaaa4f662a390b3abf9e'),
    @('zlib-1.3.1.tar.gz', 'https://zlib.net/fossils/zlib-1.3.1.tar.gz', '9a93b2b7dfdac77ceba5a558a580e74667dd6fede4585b91eefb60f03b72df23'),
    @('scrcpy-5.1.tar.gz', 'https://codeload.github.com/Genymobile/scrcpy/tar.gz/refs/tags/v5.1', 'af919613f5676cd5310e5b0a4a9bbf58f8f34dd35ff34f00d3ba5f2d93958763'),
    @('QRCoder-1.10.0.tar.gz', 'https://codeload.github.com/Shane32/QRCoder/tar.gz/5b9e5213b89adacf5354a7297b1c32ffb6507676', '1915d1323c8bb35fc0be57c9e40678080f6e386a835dc709b2eff6bd049f8627')
)

$oldTls = [Net.ServicePointManager]::SecurityProtocol
$web = [Net.WebClient]::new()
$web.Headers['User-Agent'] = 'DroidDeck-dependency-sources'
try {
    [Net.ServicePointManager]::SecurityProtocol = $oldTls -bor [Net.SecurityProtocolType]::Tls12
    foreach ($item in $sources) {
        $name, $uri, $expected = $item
        $path = Join-Path $dir $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            Write-Host "Fetching $name"
            $bytes = $web.DownloadData($uri)
            $sha = [Security.Cryptography.SHA256]::Create()
            try {
                $actual = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '')
            } finally { $sha.Dispose() }
            if ($actual -ne $expected) { throw "Unexpected SHA-256 from $uri" }
            [IO.File]::WriteAllBytes($path, $bytes)
        }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expected) {
            throw "Unexpected SHA-256 in $path"
        }
        Write-Host "Verified $name"
    }
} finally {
    $web.Dispose()
    [Net.ServicePointManager]::SecurityProtocol = $oldTls
}

$checks = foreach ($item in $sources) { $item[2] + '  ' + $item[0] }
[IO.File]::WriteAllLines((Join-Path $dir 'SHA256SUMS'), [string[]]$checks, $utf8)

$members = [ordered]@{}
foreach ($item in $sources) { $members[$item[0]] = Join-Path $dir $item[0] }
$members['SHA256SUMS'] = Join-Path $dir 'SHA256SUMS'
$members['dependency-sources.ps1'] = $PSCommandPath
$members['THIRD-PARTY.md'] = Join-Path $PSScriptRoot 'THIRD-PARTY.md'
foreach ($license in (Get-ChildItem -File -LiteralPath (Join-Path $PSScriptRoot 'notices') -Filter '*.txt' | Sort-Object Name)) {
    $members['notices/' + $license.Name] = $license.FullName
}
$out = [IO.File]::Open($zipPath, [IO.FileMode]::Create, [IO.FileAccess]::Write)
try {
    $archive = [IO.Compression.ZipArchive]::new($out, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($entry in $members.GetEnumerator()) {
            $lvl = [IO.Compression.CompressionLevel]::Optimal
            if ($entry.Key -match '\.tar\.(xz|gz)$') { $lvl = [IO.Compression.CompressionLevel]::NoCompression }
            $e = $archive.CreateEntry($entry.Key, $lvl)
            $e.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $inStream = [IO.File]::OpenRead($entry.Value)
            try {
                $member = $e.Open()
                try { $inStream.CopyTo($member) } finally { $member.Dispose() }
            } finally { $inStream.Dispose() }
        }
    } finally { $archive.Dispose() }
} finally { $out.Dispose() }
Get-FileHash -LiteralPath $zipPath -Algorithm SHA256

