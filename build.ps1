# Builds dist\ScanTool.exe with the C# compiler that ships with Windows. Nothing to install.
#   .\build.ps1          release build
#   .\build.ps1 -Test    also runs the checks
param([switch]$Test, [string]$TestDir)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319'
$out = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $out | Out-Null

# --- icon: drawn here, in the same manner as Disk Duplicator ---
Add-Type -AssemblyName System.Drawing
function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = $r * 2
  $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure(); , $p
}
function New-IconPng([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 31, 30, 29))
  $ac = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 217, 119, 87))
  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(170, 217, 119, 87)), ([single]($s * 0.07))
  $g.FillPath($bg, (New-RoundRect 0 0 $s $s ($s * 0.22)))
  $g.DrawPath($pen, (New-RoundRect ($s * 0.28) ($s * 0.18) ($s * 0.44) ($s * 0.64) ($s * 0.09)))
  $g.FillPath($ac, (New-RoundRect ($s * 0.14) ($s * 0.42) ($s * 0.72) ($s * 0.16) ($s * 0.07)))
  $g.Dispose()
  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
  , $ms.ToArray()
}
$sizes = 256, 64, 48, 32, 24, 16
$pngs = $sizes | ForEach-Object { , (New-IconPng $_) }
$ico = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $ico
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $bw.Write([byte]($sizes[$i] % 256)); $bw.Write([byte]($sizes[$i] % 256)); $bw.Write([uint16]0)
  $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
  $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write([byte[]]$p) }
[System.IO.File]::WriteAllBytes((Join-Path $root 'src\app.ico'), $ico.ToArray())

# --- compile ---
$refs = @('WPF\PresentationFramework.dll', 'WPF\PresentationCore.dll', 'WPF\WindowsBase.dll', 'System.Xaml.dll', 'System.dll',
  'System.Core.dll', 'System.Xml.dll', 'System.Xml.Linq.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll',
  'System.Management.dll', 'System.Web.Extensions.dll', 'Microsoft.CSharp.dll', 'System.Runtime.dll', 'System.Runtime.WindowsRuntime.dll', 'System.IO.Compression.dll') | ForEach-Object { '/r:' + (Join-Path $fw $_) }
# Built-in Windows 10/11 OCR (WinRT). Windows 7 lacks these types; the program never touches them there.
$refs += 'Foundation', 'Media', 'Graphics', 'Storage', 'Globalization' | ForEach-Object { '/r:' + (Join-Path $env:windir "System32\WinMetadata\Windows.$_.winmd") }
$src = Get-ChildItem (Join-Path $root 'src\*.cs') | ForEach-Object { $_.FullName }
# x86: 32-bit TWAIN drivers load only into a 32-bit process.
$common = @('/nologo', '/optimize+', '/platform:x86', '/codepage:65001', '/utf8output', '/warn:4', '/nowarn:618',
  ('/resource:' + (Join-Path $root 'src\MainWindow.xaml') + ',MainWindow.xaml'),
  ('/win32icon:' + (Join-Path $root 'src\app.ico')),
  ('/win32manifest:' + (Join-Path $root 'src\app.manifest'))) + $refs

& "$fw\csc.exe" /target:winexe /main:ScanTool.Program "/out:$out\ScanTool.exe" $common $src
if ($LASTEXITCODE) { throw 'Build failed' }
Write-Output "Built: $out\ScanTool.exe"

if ($Test) {
  if (-not $TestDir) { $TestDir = Join-Path $env:TEMP ('scantool-test-' + [guid]::NewGuid().ToString('N').Substring(0, 8)) }
  New-Item -ItemType Directory -Force $TestDir | Out-Null
  & "$fw\csc.exe" /target:exe /main:ScanTool.Tests "/out:$TestDir\tests.exe" $common $src (Join-Path $root 'tests\Tests.cs')
  if ($LASTEXITCODE) { throw 'Test build failed' }
  & "$TestDir\tests.exe" (Join-Path $TestDir 'run')
  if ($LASTEXITCODE) { throw 'Checks failed' }
}
