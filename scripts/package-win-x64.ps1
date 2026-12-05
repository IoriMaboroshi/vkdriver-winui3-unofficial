[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+([-.][0-9A-Za-z.-]+)?$')]
    [string]$Version,

    [string]$PublishDir = 'artifacts/publish',
    [string]$ArtifactDir = 'artifacts'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$publish = [IO.Path]::GetFullPath((Join-Path $root $PublishDir))
$artifacts = [IO.Path]::GetFullPath((Join-Path $root $ArtifactDir))
$buildOutput = Join-Path $root 'VkDriver.App\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64'

if (-not (Test-Path -LiteralPath (Join-Path $publish 'VkDriver.App.exe'))) {
    throw "Published application not found at $publish"
}

New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

# MSBuild's WinUI publish target omits compiled XAML resources.
Get-ChildItem -LiteralPath $buildOutput -Recurse -File -Filter '*.xbf' | ForEach-Object {
    $relative = [IO.Path]::GetRelativePath($buildOutput, $_.FullName)
    $destination = Join-Path $publish $relative
    New-Item -ItemType Directory -Force -Path (Split-Path $destination) | Out-Null
    Copy-Item -LiteralPath $_.FullName -Destination $destination -Force
}

$projectText = Get-Content -LiteralPath (Join-Path $root 'VkDriver.App\VkDriver.App.csproj') -Raw
$sdkVersionMatch = [regex]::Match(
    $projectText,
    'PackageReference Include="Microsoft.WindowsAppSDK" Version="([^"]+)"')
if (-not $sdkVersionMatch.Success) {
    throw 'Unable to determine the Microsoft.WindowsAppSDK package version.'
}

$sdkVersion = $sdkVersionMatch.Groups[1].Value
$msixDirectory = Join-Path $env:USERPROFILE ".nuget\packages\microsoft.windowsappsdk\$sdkVersion\tools\Msix\win10-x64"
$runtimeMsix = Get-ChildItem -LiteralPath $msixDirectory -File -Filter 'Microsoft.WindowsAppRuntime.*.msix' |
    Where-Object { $_.Name -notmatch '\.(DDLM|Main|Singleton)\.' } |
    Sort-Object Name |
    Select-Object -First 1
if ($null -eq $runtimeMsix) {
    throw "Windows App Runtime MSIX not found in $msixDirectory"
}

$runtimeExtract = Join-Path $env:TEMP ('vkdriver-winappsdk-' + [Guid]::NewGuid().ToString('N'))
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($runtimeMsix.FullName, $runtimeExtract)
$runtimeResources = Join-Path $runtimeExtract 'resources.pri'
if (-not (Test-Path -LiteralPath $runtimeResources)) {
    throw 'Windows App Runtime resources.pri was not found in the MSIX package.'
}
Copy-Item -LiteralPath $runtimeResources -Destination (Join-Path $publish 'resources.pri') -Force

# Symbols are not needed in user-facing archives.
Get-ChildItem -LiteralPath $publish -File -Filter '*.pdb' | Remove-Item -Force

foreach ($document in @('README.md', 'README.en.md', 'LICENSE')) {
    Copy-Item -LiteralPath (Join-Path $root $document) -Destination $publish -Force
}

$portableZip = Join-Path $artifacts "VkDriver-v$Version-win-x64-portable.zip"
if (Test-Path -LiteralPath $portableZip) {
    Remove-Item -LiteralPath $portableZip -Force
}
Compress-Archive -LiteralPath (Get-ChildItem -LiteralPath $publish | ForEach-Object FullName) `
    -DestinationPath $portableZip -CompressionLevel Optimal

$iscc = @(
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe',
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if ($null -eq $iscc) {
    throw 'Inno Setup 6 (ISCC.exe) was not found.'
}

& $iscc `
    "/DAppVersion=$Version" `
    "/DAppFileVersion=$Version.0" `
    (Join-Path $root 'installer\VkDriver.iss')
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compilation failed with exit code $LASTEXITCODE."
}

$setup = Join-Path $artifacts "VkDriver-Setup-$Version-win-x64.exe"
if (-not (Test-Path -LiteralPath $setup)) {
    throw "Installer output not found at $setup"
}

$checksumFile = Join-Path $artifacts 'SHA256SUMS.txt'
$releaseFiles = @($setup, $portableZip)
$lines = foreach ($file in $releaseFiles) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($file))"
}
[IO.File]::WriteAllLines($checksumFile, $lines)

Get-Item -LiteralPath $setup, $portableZip, $checksumFile |
    Select-Object Name, Length, LastWriteTime |
    Format-Table -AutoSize
