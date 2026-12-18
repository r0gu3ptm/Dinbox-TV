# Run in PowerShell 7 on Windows with the .NET 10 SDK and Inno Setup 6.
[CmdletBinding()]
param(
    [string]$Compiler = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    [switch]$LocalPackages,
    [switch]$AppOnly,
    [switch]$InstallerOnly
)
$ErrorActionPreference = 'Stop'
$stage = (New-Item -ItemType Directory -Path "$PSScriptRoot\obj\OnlineSetup" -Force).FullName
if (!$InstallerOnly) {
    # Cache the existing WPF guide rendition where it saves space. Never recompress JPEG
    # or FilmBox banners, whose original pixel coordinates are used by the player.
    Add-Type -AssemblyName PresentationCore
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $source = [IO.Compression.ZipFile]::OpenRead("$PSScriptRoot\ChannelLogos.zip")
    $output = [IO.File]::Create("$stage\GuideLogos.zip")
    $cache = [IO.Compression.ZipArchive]::new($output, [IO.Compression.ZipArchiveMode]::Create)
    $saved = 0
    try {
        foreach ($entry in $source.Entries) {
            $bytes = [IO.MemoryStream]::new()
            $stream = $entry.Open()
            try { $stream.CopyTo($bytes) } finally { $stream.Dispose() }
            if ($entry.Name -like '*.png' -and $entry.Name -notlike 'FILMBOX+*' -and $entry.Length -gt 5000) {
                $bytes.Position = 0
                $bitmap = [Windows.Media.Imaging.BitmapImage]::new()
                $bitmap.BeginInit()
                $bitmap.CacheOption = [Windows.Media.Imaging.BitmapCacheOption]::OnLoad
                $bitmap.DecodePixelWidth = 136
                $bitmap.StreamSource = $bytes
                $bitmap.EndInit()
                $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
                $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
                $png = [IO.MemoryStream]::new()
                $encoder.Save($png)
                if ($png.Length -lt $bytes.Length) {
                    $bytes.Dispose()
                    $bytes = $png
                    $saved++
                } else { $png.Dispose() }
            }
            $out = $cache.CreateEntry($entry.FullName, [IO.Compression.CompressionLevel]::NoCompression).Open()
            try { $bytes.WriteTo($out) } finally { $out.Dispose(); $bytes.Dispose() }
        }
        Write-Output "Preserved $($source.Entries.Count) logo entries, $saved cached at guide resolution."
    } finally { $cache.Dispose(); $output.Dispose(); $source.Dispose() }
    $options = @()
    if ($LocalPackages) {
        $env:NUGET_PACKAGES = "$PSScriptRoot\obj\packages"
        $options = @('--source', $env:NUGET_PACKAGES, '-p:NuGetAudit=false')
    }
    dotnet publish "$PSScriptRoot\SignalTV.csproj" -c Release -r win-x64 --self-contained false -p:DinboxOnline=true -p:UseSharedCompilation=false -o "$stage\App" @options
    if ($LASTEXITCODE) { throw 'Online build failed' }
    $packages = $env:NUGET_PACKAGES
    if (!$packages) { $packages = "$HOME\.nuget\packages" }
    $sdk = "$packages\microsoft.web.webview2\1.0.4402.50"
    foreach ($name in 'LICENSE.txt','NOTICE.txt') { Copy-Item -LiteralPath "$sdk\$name" -Destination "$stage\App" }
    if ($AppOnly) { return }
}
& $Compiler /Q "$PSScriptRoot\OnlineSetup.iss"
if ($LASTEXITCODE) { throw 'Installer build failed' }
Get-Item -LiteralPath "$PSScriptRoot\..\DinboxTV-OnlineSetup.exe" | Select-Object Name, Length
