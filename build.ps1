param([string]$ReleaseTag)

$ErrorActionPreference = 'Stop'
$app = $PSScriptRoot
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'csc.exe (.NET Framework 4) not found.' }

# Resolve the Framework assemblies beside csc explicitly so the build cannot
# pick up a newer runtime's overloads through implicit references.
$frameworkDir = Split-Path -Parent $csc
$references = @(
    foreach ($library in 'mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms', 'System.Runtime.Serialization', 'System.Xml') {
        $path = (Resolve-Path -LiteralPath (Join-Path $frameworkDir "$library.dll")).ProviderPath
        "/r:$path"
    }
)

# Windows PowerShell 5.1 / csc treat BOM-less files as ANSI, which would mangle
# the Chinese UI strings -- so make sure every source file carries a UTF-8 BOM.
foreach ($f in Get-ChildItem $app -Filter *.cs) {
    $b = [System.IO.File]::ReadAllBytes($f.FullName)
    $hasBom = $b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF
    if (-not $hasBom) {
        $txt = [System.Text.Encoding]::UTF8.GetString($b)
        [System.IO.File]::WriteAllText($f.FullName, $txt, (New-Object System.Text.UTF8Encoding($true)))
        Write-Host "added UTF-8 BOM: $($f.Name)"
    }
}

# exe name lives in a small UTF-8 file so this script can stay pure ASCII
$exeName = 'M3U8PlaylistTool.exe'
$nameFile = Join-Path $app 'appname.txt'
if (Test-Path $nameFile) {
    $n = ([System.IO.File]::ReadAllText($nameFile, [System.Text.Encoding]::UTF8)).Trim()
    if ($n) { $exeName = $n }
}

$src = @(Get-ChildItem $app -Filter *.cs | Select-Object -ExpandProperty FullName)
$out = Join-Path $app $exeName
$manifest = Join-Path $app 'app.manifest'
if (Test-Path $out) { Remove-Item $out -Force }

& $csc /nologo /noconfig /nostdlib+ /target:winexe /codepage:65001 /optimize+ /warn:4 `
    "/out:$out" "/win32manifest:$manifest" `
    $references `
    $src

if ($LASTEXITCODE -ne 0) { throw "compile failed with exit code $LASTEXITCODE" }

if ($ReleaseTag) {
    $versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($out)
    $productVersion = $versionInfo.ProductVersion
    $fileVersion = $versionInfo.FileVersion
    # Windows file versions always have four components, including for v2.33.
    $expectedFileVersion = if ($productVersion -match '^\d+\.\d+$') { "$productVersion.0.0" } else { "$productVersion.0" }
    if ($ReleaseTag -cne "v$productVersion" -or $fileVersion -cne $expectedFileVersion) {
        throw "Release tag '$ReleaseTag' does not match product version '$productVersion' and file version '$fileVersion'."
    }
}

Write-Host ""
Write-Host ("built: {0}  ({1:N0} bytes)" -f $out, (Get-Item $out).Length)
