[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'src'
$outDir = Join-Path $PSScriptRoot 'build'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The 64-bit .NET Framework C# compiler (csc.exe) was not found.'
}

New-Item -Path $outDir -ItemType Directory -Force | Out-Null
$outFile = Join-Path $outDir 'VST3-Installer.exe'
$manifest = Join-Path $source 'app.manifest'
$worker = Join-Path $source 'InstallerWorker.ps1'
$window = Join-Path $source 'InstallerWindow.cs'
$compilerArgs = @(
    '/nologo', '/target:winexe', '/optimize+', '/platform:x64', '/codepage:65001',
    '/reference:System.Web.Extensions.dll', "/win32manifest:$manifest",
    "/resource:$worker,InstallerWorker.ps1", "/out:$outFile", $window
)
& $compiler @compilerArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Output $outFile

