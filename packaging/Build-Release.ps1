[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$FfmpegPath,
    [Parameter(Mandatory)][string]$ThirdPartyPath,
    [string]$Dotnet = 'dotnet',
    [string]$Wix = 'wix',
    [string]$Gcc = 'gcc',
    [string]$Windres = 'windres'
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$ffmpeg = (Get-Item -LiteralPath $FfmpegPath).FullName
$notices = Get-Item -LiteralPath $ThirdPartyPath
if (-not $notices.PSIsContainer) { throw 'ThirdPartyPath must be a directory.' }
$icon = Join-Path $project 'Assets\StanPlayer.ico'
$name = "StanPlayer-v$Version-win-x64"
$output = Join-Path $project "bin\release-v$Version"
$bundle = Join-Path $output $name
$app = Join-Path $bundle 'app'
if (Test-Path -LiteralPath $output) {
    throw "Release folder already exists. Move it aside or choose another version: $output"
}

function Invoke-BuildTool {
    param([string]$Command, [string[]]$ToolArguments)

    & $Command @ToolArguments
    if ($LASTEXITCODE -ne 0) { throw "$Command exited with code $LASTEXITCODE." }
}

New-Item -ItemType Directory -Path $app -Force | Out-Null
Invoke-BuildTool $Dotnet @('publish', (Join-Path $project 'Play.csproj'), '-c', 'Release',
    '-r', 'win-x64', '--self-contained', '-o', $app, "-p:Version=$Version",
    '-p:DebugType=None', '-p:DebugSymbols=false', '-p:TreatWarningsAsErrors=true')
Copy-Item -LiteralPath $ffmpeg -Destination (Join-Path $app 'ffmpeg.exe')
Copy-Item -LiteralPath $notices.FullName -Destination (Join-Path $app 'ThirdParty') -Recurse
$diagnostic = Join-Path $app 'createdump.exe'
if (Test-Path -LiteralPath $diagnostic) { Remove-Item -LiteralPath $diagnostic }

$installer = Join-Path $output ($name + '-Setup.msi')
Invoke-BuildTool $Wix @('build', '-arch', 'x64', '-d', "Version=$Version", '-d', "IconPath=$icon",
    '-d', "Payload=$app", '-pdbtype', 'none', '-out', $installer, (Join-Path $PSScriptRoot 'StanPlayer.wxs'))

Push-Location $PSScriptRoot
try {
    $iconObject = Join-Path $output 'LauncherIcon.o'
    Invoke-BuildTool $Windres @('-O', 'coff', 'PortableLauncher.rc', $iconObject)
    Invoke-BuildTool $Gcc @('-municode', '-mwindows', '-O2', '-s', '-Wall', '-Wextra',
        '-Werror', '-Wno-unused-parameter', '-o', (Join-Path $bundle 'StanPlayer.exe'), 'PortableLauncher.c', $iconObject)
    Remove-Item -LiteralPath $iconObject
}
finally {
    Pop-Location
}

'解压整个 ZIP 后，双击 StanPlayer.exe。请将 app 文件夹和启动文件放在一起。',
'把本地视频拖进窗口，或按 Ctrl+O 打开。' |
    Set-Content -LiteralPath (Join-Path $bundle '使用说明.txt') -Encoding utf8

$zip = Join-Path $output ($name + '-Portable.zip')
Invoke-BuildTool 'tar.exe' @('-a', '-c', '-f', $zip, '-C', $output, $name)

$checksums = foreach ($artifact in @($installer, $zip)) {
    $hash = (Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $artifact)"
}
$checksums | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ascii
