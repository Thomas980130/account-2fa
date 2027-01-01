# Build with the .NET Framework compiler that ships with Windows. -TestDir also builds the tests there.
param([string]$TestDir)
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$src = Join-Path $PSScriptRoot 'src'
$ico = Join-Path $src 'app.ico'

if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object Drawing.Bitmap 256, 256
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $green = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#0B6B53'))
    $g.FillEllipse($green, 4, 4, 248, 248)
    $pen = New-Object Drawing.Pen ([Drawing.Color]::White), 24
    $g.DrawEllipse($pen, 52, 88, 80, 80)
    $g.DrawLine($pen, 132, 128, 212, 128)
    $g.DrawLine($pen, 200, 128, 200, 168)
    $g.DrawLine($pen, 164, 128, 164, 156)
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $png = $ms.ToArray()
    $w = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1)
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$png.Length); $w.Write([uint32]22)
    $w.Write($png); $w.Close()
}

$common = @('/nologo', '/codepage:65001', '/utf8output', '/optimize+', '/platform:anycpu', "/lib:$fw\WPF",
    '/r:PresentationFramework.dll', '/r:PresentationCore.dll', '/r:WindowsBase.dll', "/r:$fw\System.Xaml.dll",
    '/r:System.Security.dll', "/res:$src\Main.xaml,Main.xaml", "/res:$ico,app.ico", "$src\Core.cs", "$src\App.cs")
$name = 'GPT' + [char]0x7BA1 + [char]0x7406 + [char]0x5668 + '.exe'
& "$fw\csc.exe" /target:winexe /main:GptManager.Program "/win32icon:$ico" "/out:$(Join-Path $PSScriptRoot $name)" $common
if ($LASTEXITCODE) { throw 'build failed' }
if ($TestDir) {
    & "$fw\csc.exe" /target:exe /main:GptManager.Tests "/out:$TestDir\tests.exe" $common "$src\Tests.cs"
    if ($LASTEXITCODE) { throw 'test build failed' }
}
