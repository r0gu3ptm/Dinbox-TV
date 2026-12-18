# Build from a Windows x64 checkout using PowerShell and the .NET 10.0.116 SDK.
[CmdletBinding()]
param([string] $Destination = (Join-Path $PSScriptRoot 'bin\Standalone'))
$ErrorActionPreference = 'Stop'
$stage = (New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot 'obj\Standalone')).FullName

function Get-DinboxDependency([string] $Name, [string] $Url, [string] $SHA256) {
    $path = Join-Path $stage $Name
    if (!(Test-Path -LiteralPath $path)) {
        & curl.exe --proto '=https' --fail --silent --show-error --location --retry 2 --output $path $Url
        if ($LASTEXITCODE) { throw "Could not download $Name" }
    }
    if ((Get-FileHash -LiteralPath $path).Hash -ne $SHA256) { throw "Invalid download or checksum for $Name" }
}
Get-DinboxDependency 'WebView2.cab' 'https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/23187849-6448-4ddb-a795-f73e2e5381e5/Microsoft.WebView2.FixedVersionRuntime.159.0.4402.55.x64.cab' '959CD7B6A485455E48C4434C8A91D41D35D2F46412AB4C9A75DEF82320BE3FE4'
Get-DinboxDependency 'LibVLC-LGPL-2.1.txt' 'https://raw.githubusercontent.com/videolan/vlc/3.0.24/COPYING.LIB' 'DC626520DCD53A22F727AF3EE42C770E56C97A64FE3ADB063799D8AB032FE551'
Get-DinboxDependency 'VLC-GPL-2.txt' 'https://raw.githubusercontent.com/videolan/vlc/3.0.24/COPYING' '8177F97513213526DF2CF6184D8FF986C675AFB514D4E68A404010521B880643'
$browser = (New-Item -ItemType Directory -Force -Path "$stage\browser").FullName
& "$env:SystemRoot\System32\expand.exe" "$stage\WebView2.cab" '-F:*' $browser | Out-Null
if ($LASTEXITCODE) { throw 'WebView2 extraction failed' }
$sig = Get-AuthenticodeSignature -LiteralPath "$browser\Microsoft.WebView2.FixedVersionRuntime.159.0.4402.55.x64\msedgewebview2.exe"
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation,') {
    throw 'Invalid WebView2 publisher signature'
}
@(
'VideoLAN.LibVLC.Windows 3.0.24 (x64) - VideoLAN and contributors'
'Distributed unmodified as separate shared libraries and plugins in Player.'
'LibVLC is licensed under LGPL-2.1-or-later. Some modules use the GPL.'
'License texts: LibVLC-LGPL-2.1.txt and VLC-GPL-2.txt.'
'Source: https://download.videolan.org/pub/videolan/vlc/3.0.24/vlc-3.0.24.tar.xz'
'Windows packaging: https://code.videolan.org/videolan/libvlc-nuget'
'Binary package: https://www.nuget.org/packages/VideoLAN.LibVLC.Windows/3.0.24'
) | Set-Content -LiteralPath "$stage\VideoLAN.txt" -Encoding ascii
dotnet publish "$PSScriptRoot\SignalTV.csproj" -c Release -r win-x64 --self-contained true -p:DinboxStandalone=true -p:UseSharedCompilation=false -o $Destination
if ($LASTEXITCODE) { throw 'Publish failed' }
$exe = Join-Path $Destination 'DinboxTV.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Missing DinboxTV.exe' }
Get-FileHash -LiteralPath $exe
