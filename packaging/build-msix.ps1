# Builds the package for the Microsoft Store: artifacts\MeinBackup_<version>.msixbundle (x64 and ARM64).
# The Store signs it. Usage: powershell -ExecutionPolicy Bypass -File packaging\build-msix.ps1
param([string[]]$Architectures = @('x64', 'arm64'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'artifacts'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = "$env:ProgramFiles\dotnet\dotnet.exe" }
function Run($exe) { & $exe @args | Out-Host; if ($LASTEXITCODE) { throw "$exe failed ($LASTEXITCODE)" } }

$id = Get-Content (Join-Path $PSScriptRoot 'identity.json') -Raw -Encoding UTF8 | ConvertFrom-Json
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = "$($props.Project.PropertyGroup.Version).0"

Run $dotnet restore (Join-Path $PSScriptRoot 'tools.proj') -v q
[xml]$tools = Get-Content (Join-Path $PSScriptRoot 'tools.proj')
$toolVersion = $tools.Project.ItemGroup.PackageDownload.Version.Trim('[', ']')
$cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE\.nuget\packages" }
$bin = (Get-ChildItem "$cache\microsoft.windows.sdk.buildtools\$toolVersion\bin\*\x64\makeappx.exe" | Select-Object -Last 1).DirectoryName

$packages = Join-Path $out 'msix'
if (Test-Path $packages) { Remove-Item $packages -Recurse -Force }
New-Item -ItemType Directory -Force $packages | Out-Null
foreach ($arch in $Architectures) {
    $layout = Join-Path $out "layout-$arch"
    if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
    Run $dotnet publish (Join-Path $root 'src\LocalBackup.App') -c Release -r "win-$arch" --self-contained true '-p:PublishReadyToRun=true' '-p:DebugType=none' -o $layout -v q -nologo
    Copy-Item (Join-Path $PSScriptRoot 'Assets') $layout -Recurse
    Copy-Item (Join-Path $PSScriptRoot 'Strings') $layout -Recurse
    Copy-Item (Join-Path $root 'LICENSE') $layout
    $manifest = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'AppxManifest.xml'))
    $values = @{ Name = $id.Name; Publisher = $id.Publisher; PublisherDisplayName = $id.PublisherDisplayName; Version = $version; Architecture = $arch }
    foreach ($k in $values.Keys) { $manifest = $manifest.Replace("{$k}", [Security.SecurityElement]::Escape($values[$k])) }
    [IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest)
    # Index of the icon sizes; everything stays in one package.
    $config = Join-Path $out 'priconfig.xml'
    Run "$bin\makepri.exe" createconfig /cf $config /dq en /pv 10.0.0 /o
    [xml]$x = Get-Content $config
    [void]$x.resources.RemoveChild($x.resources.packaging)
    $x.Save($config)
    Run "$bin\makepri.exe" new /pr $layout /cf $config /mn (Join-Path $layout 'AppxManifest.xml') /of (Join-Path $layout 'resources.pri') /o
    Run "$bin\makeappx.exe" pack /d $layout /p (Join-Path $packages "MeinBackup_${version}_$arch.msix") /o
}
$bundle = Join-Path $out "MeinBackup_$version.msixbundle"
Run "$bin\makeappx.exe" bundle /d $packages /p $bundle /bv $version /o
"Fertig: $bundle ($([Math]::Round((Get-Item $bundle).Length / 1MB)) MB)"
