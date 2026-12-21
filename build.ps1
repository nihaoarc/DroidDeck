#Requires -Version 5.1
[CmdletBinding()]
param([switch]$Offline, [switch]$Test)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Get-PinnedArchive([string]$Url,[string]$Hash) {
    $path = Join-Path $PSScriptRoot ('build\' + ($Url.Split('/')[-1]))
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        if ($Offline) { throw "Missing offline dependency $path" }
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $path
    }
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash -ne $Hash) {
        throw "Invalid SHA-256 for $path"
    }
    return $path
}

Push-Location -LiteralPath $PSScriptRoot
try {
    foreach ($name in 'dist','build') {
        [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot $name)) | Out-Null
    }
    $runtime = Get-PinnedArchive 'https://github.com/Genymobile/scrcpy/releases/download/v5.1/scrcpy-win64-v5.1.zip' 'c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4'
    $qr = Get-PinnedArchive 'https://api.nuget.org/v3-flatcontainer/qrcoder/1.10.0/qrcoder.1.10.0.nupkg' '83f6eeaa4151fd990c8187b0797341bcee00a598a9d41940fca4cfd69d5c6254'
    $archive = [IO.Compression.ZipFile]::OpenRead($qr)
    try {
        $lib = Join-Path $PSScriptRoot 'build\QRCoder.dll'
        [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('lib/net40/QRCoder.dll'),$lib,$true)
    } finally { $archive.Dispose() }

    $legal = Join-Path $PSScriptRoot 'build\notices.zip'
    $stream = [IO.File]::Create($legal)
    try {
        $bundle = [IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create)
        try {
            $files = @(Get-Item -LiteralPath 'THIRD-PARTY.md') + @(Get-ChildItem -LiteralPath 'notices' -Filter '*.txt' -File)
            foreach ($f in $files) {
                $entry = $f.FullName.Substring($PSScriptRoot.Length + 1).Replace('\','/')
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($bundle,$f.FullName,$entry) | Out-Null
            }
        } finally { $bundle.Dispose() }
    } finally { $stream.Dispose() }

    $fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
    $wpf = "$fx\WPF"
    $common = @('/nologo','/langversion:5','/optimize+','/platform:x64','/codepage:65001',
        '/r:System.dll','/r:System.Core.dll','/r:System.Xml.dll','/r:System.Drawing.dll',
        '/r:System.Windows.Forms.dll','/r:System.IO.Compression.dll','/r:System.Xaml.dll',
        "/r:$wpf\WindowsBase.dll","/r:$wpf\PresentationCore.dll","/r:$wpf\PresentationFramework.dll",
        '/r:build\QRCoder.dll','/resource:build\QRCoder.dll,QRCoder.dll',
        '/resource:build\notices.zip,notices.zip',"/resource:$runtime,runtime.zip")
    $sources = @(Get-ChildItem -LiteralPath 'src' -Filter '*.cs' -File | ForEach-Object { 'src\' + $_.Name })
    & "$fx\csc.exe" @common /target:winexe /win32icon:src\DroidDeck.ico /out:dist\DroidDeck.exe @sources
    if ($LASTEXITCODE) { throw 'Build failed' }
    $sum = (Get-FileHash -LiteralPath 'dist\DroidDeck.exe').Hash.ToLowerInvariant()
    "$sum  DroidDeck.exe" | Set-Content -LiteralPath 'dist\SHA256SUMS.txt' -Encoding ascii
    Write-Host "DroidDeck.exe  $sum"

    if ($Test) {
        $testSources = @(Get-ChildItem -LiteralPath 'tests' -Filter '*.cs' -File | ForEach-Object { 'tests\' + $_.Name })
        & "$fx\csc.exe" @common /target:exe /main:DeckTests /out:build\DeckTests.exe @sources @testSources
        if ($LASTEXITCODE) { throw 'Test build failed' }
        & '.\build\DeckTests.exe'
        if ($LASTEXITCODE) { throw 'Tests failed' }

        $clean = Join-Path $PSScriptRoot ('build\standalone ' + [Guid]::NewGuid().ToString('N'))
        [IO.Directory]::CreateDirectory($clean) | Out-Null
        Copy-Item -LiteralPath 'dist\DroidDeck.exe' -Destination $clean
        foreach ($round in 1,2) {
            $p = Start-Process -FilePath (Join-Path $clean 'DroidDeck.exe') -ArgumentList '--check' -WorkingDirectory $clean -PassThru -Wait -WindowStyle Hidden
            if ($p.ExitCode -ne 0) { throw "Standalone check $round failed: $($p.ExitCode)" }
            Write-Host "PASS standalone EXE, run $round"
        }
    }
} finally { Pop-Location }
