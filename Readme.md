
$dir = "$env:USERPROFILE\Desktop"
Set-Location -LiteralPath $dir

$srcPath = Join-Path $dir "iRacingSetupSorter.cs"
$outExe  = Join-Path $dir "iRacingSetupSorter.exe"
$icoPath = Join-Path $dir "app.ico"

$lines = Get-Content -LiteralPath $srcPath
$lastBraceIdx = -1
for ($i = $lines.Count - 1; $i -ge 0; $i--) {
    if ($lines[$i].Trim() -eq "}") {
        $lastBraceIdx = $i
        break
    }
}
if ($lastBraceIdx -ge 0) {
    $lines[0..$lastBraceIdx] | Set-Content -LiteralPath $srcPath -Encoding UTF8
}

$fwDir = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if (-not (Test-Path -LiteralPath "$fwDir\csc.exe")) {
    $fwDir = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319"
}
$csc    = Join-Path $fwDir "csc.exe"
$wpfDir = Join-Path $fwDir "WPF"

$refs = @(
    (Join-Path $fwDir "System.dll"),
    (Join-Path $fwDir "System.Core.dll"),
    (Join-Path $fwDir "System.Drawing.dll"),
    (Join-Path $fwDir "System.Web.Extensions.dll"),
    (Join-Path $fwDir "System.IO.Compression.dll"),
    (Join-Path $fwDir "System.IO.Compression.FileSystem.dll"),
    (Join-Path $fwDir "System.Xaml.dll"),
    (Join-Path $wpfDir "PresentationCore.dll"),
    (Join-Path $wpfDir "PresentationFramework.dll"),
    (Join-Path $wpfDir "WindowsBase.dll")
)

$argsList = @(
    "/nologo",
    "/target:winexe",
    "/out:`"$outExe`"",
    ("/r:" + ($refs -join ","))
)

if (Test-Path -LiteralPath $icoPath) {
    $argsList += "/win32icon:`"$icoPath`""
}

$argsList += "`"$srcPath`""
& $csc $argsList