$ErrorActionPreference = "Stop"
$appDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $appDir
$icoPath = Join-Path $appDir "app.ico"
$outExe  = Join-Path $rootDir "Clash节点与反重力体检.exe"

# 1. 生成高清 PNG-in-ICO 应用图标 (256x256)
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap(256, 256)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::Transparent)

$rect = New-Object System.Drawing.Rectangle(16, 16, 224, 224)
$brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    $rect,
    [System.Drawing.Color]::FromArgb(37, 99, 235),
    [System.Drawing.Color]::FromArgb(16, 185, 129),
    45.0
)
$g.FillEllipse($brush, $rect)

$ringPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(220, 255, 255, 255), 14.0)
$g.DrawEllipse($ringPen, 54, 54, 148, 148)

$chkPen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 22.0)
$chkPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$chkPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$chkPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
$pts = [System.Drawing.Point[]]@(
    (New-Object System.Drawing.Point(84, 132)),
    (New-Object System.Drawing.Point(116, 164)),
    (New-Object System.Drawing.Point(176, 96))
)
$g.DrawLines($chkPen, $pts)

$pngMs = New-Object System.IO.MemoryStream
$bmp.Save($pngMs, [System.Drawing.Imaging.ImageFormat]::Png)
$pngBytes = $pngMs.ToArray()

$icoFs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($icoFs)
$bw.Write([UInt16]0)          # Reserved
$bw.Write([UInt16]1)          # Type = ICO
$bw.Write([UInt16]1)          # Count = 1
$bw.Write([Byte]0)            # Width 256 -> 0
$bw.Write([Byte]0)            # Height 256 -> 0
$bw.Write([Byte]0)            # ColorCount
$bw.Write([Byte]0)            # Reserved
$bw.Write([UInt16]1)          # Planes
$bw.Write([UInt16]32)         # BitCount
$bw.Write([UInt32]$pngBytes.Length)
$bw.Write([UInt32]22)         # Offset (6 + 16)
$bw.Write($pngBytes)
$bw.Flush()
$icoFs.Close()
$g.Dispose()
$bmp.Dispose()

# 2. 使用系统内置 .NET Framework 4.8 C# 编译器编译单文件无黑框原生 EXE
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$refs = @(
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Web.Extensions.dll"
)
$sources = @(
    (Join-Path $appDir "Program.cs"),
    (Join-Path $appDir "MainForm.cs"),
    (Join-Path $appDir "NodeReportForm.cs"),
    (Join-Path $appDir "NodePurityInspector.cs"),
    (Join-Path $appDir "MihomoClient.cs"),
    (Join-Path $appDir "AgDoctorAndScanner.cs")
)

# 若旧版体检软件窗口正打开占用 EXE 文件，先关闭该体检小窗口再覆写编译产物
Get-Process -Name "Clash节点与反重力体检" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 200

& $csc /nologo /optimize+ /target:winexe /platform:anycpu "/win32icon:$icoPath" "/out:$outExe" @refs @sources
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}
$item = Get-Item $outExe
Write-Output ("BUILD_SUCCESS: " + $item.FullName + " (" + [Math]::Round($item.Length / 1KB, 1) + " KB)")
