param(
    [switch]$ConsoleBuild
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$source = Join-Path $root 'CodexQuotaTray.cs'
$out = Join-Path $root 'CodexQuotaTray.exe'
$target = if ($ConsoleBuild) { 'exe' } else { 'winexe' }
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) {
    throw "Cannot find csc.exe at $csc"
}

& $csc `
    /nologo `
    "/target:$target" `
    "/out:$out" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Web.Extensions.dll `
    "$source"

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "Built $out"
