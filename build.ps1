[CmdletBinding()]
param(
    [string]$OutDir = (Join-Path $env:LOCALAPPDATA 'NetPulse\dist'),
    [string]$CacheDir = (Join-Path $env:LOCALAPPDATA 'NetPulseBuildCache'),
    [string]$WebView2Version = '1.0.4370.26',
    [switch]$CreateZip,
    [string]$ZipPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$sourceRoot = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')

function Get-ExternalPath([string]$Path) {
    $fullPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    $fullPath = [IO.Path]::GetFullPath($fullPath)
    if ($fullPath.TrimEnd('\').Equals($sourceRoot, [StringComparison]::OrdinalIgnoreCase) -or
        $fullPath.StartsWith($sourceRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "构建产物和缓存须放在源码目录外。"
    }
    return $fullPath
}

$OutDir = Get-ExternalPath $OutDir
$CacheDir = Get-ExternalPath $CacheDir
if ($CreateZip) {
    if ([string]::IsNullOrWhiteSpace($ZipPath)) {
        $ZipPath = Join-Path $CacheDir 'NetPulse-win-x64-portable.zip'
    }
    $ZipPath = Get-ExternalPath $ZipPath
    if ([IO.Path]::GetExtension($ZipPath) -ne '.zip') { throw '便携包路径须以 .zip 结尾。' }
}
if ($WebView2Version -notmatch '^[0-9]+(\.[0-9]+){2,3}(-[a-z0-9.-]+)?$') {
    throw 'WebView2 版本格式无效。'
}

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw '找不到 .NET Framework x64 C# 编译器。'
}
[void][IO.Directory]::CreateDirectory($OutDir)
[void][IO.Directory]::CreateDirectory($CacheDir)
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$packageName = 'microsoft.web.webview2'
$version = $WebView2Version.ToLowerInvariant()
$packageFile = "$packageName.$version.nupkg"
$packagePath = Join-Path $CacheDir $packageFile
if (-not (Test-Path -LiteralPath $packagePath -PathType Leaf)) {
    $partial = Join-Path $CacheDir ([Guid]::NewGuid().ToString('N') + '.download')
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        $packageUrl = "https://api.nuget.org/v3-flatcontainer/$packageName/$version/$packageFile"
        Invoke-WebRequest -UseBasicParsing -Uri $packageUrl -OutFile $partial
        [IO.File]::Move($partial, $packagePath)
    } finally {
        [IO.File]::Delete($partial)
    }
}

$dependencies = [ordered]@{
    'Microsoft.Web.WebView2.Core.dll' = 'lib/net462/Microsoft.Web.WebView2.Core.dll'
    'Microsoft.Web.WebView2.WinForms.dll' = 'lib/net462/Microsoft.Web.WebView2.WinForms.dll'
    'WebView2Loader.dll' = 'runtimes/win-x64/native/WebView2Loader.dll'
}
$package = [IO.Compression.ZipFile]::OpenRead($packagePath)
try {
    foreach ($name in $dependencies.Keys) {
        if ($null -eq $package.GetEntry($dependencies[$name])) {
            throw "WebView2 包缺少 $($dependencies[$name])"
        }
    }
    foreach ($name in $dependencies.Keys) {
        $entry = $package.GetEntry($dependencies[$name])
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $OutDir $name), $true)
    }
} finally {
    $package.Dispose()
}

function New-NetPulseIcon([string]$Path) {
    $images = New-Object 'System.Collections.Generic.List[byte[]]'
    foreach ($size in @(16, 32, 48, 256)) {
        $bitmap = New-Object System.Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $memory = New-Object IO.MemoryStream
        $ring = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 43, 139, 244)), 3.6
        $pulse = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 117, 236, 210)), 5.6
        $gradient = New-Object Drawing.Drawing2D.LinearGradientBrush (
            [Drawing.Rectangle]::new(0, 0, 64, 64)
        ), ([Drawing.Color]::FromArgb(255, 28, 52, 87)), ([Drawing.Color]::FromArgb(255, 10, 23, 44)), 55
        try {
            $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $graphics.ScaleTransform($size / 64.0, $size / 64.0)
            $graphics.FillEllipse($gradient, 2, 2, 60, 60)
            $graphics.DrawEllipse($ring, 4, 4, 56, 56)
            $pulse.StartCap = [Drawing.Drawing2D.LineCap]::Round
            $pulse.EndCap = [Drawing.Drawing2D.LineCap]::Round
            $pulse.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
            [Drawing.PointF[]]$points = @(
                [Drawing.PointF]::new(13, 33), [Drawing.PointF]::new(23, 33),
                [Drawing.PointF]::new(29, 19), [Drawing.PointF]::new(36, 44),
                [Drawing.PointF]::new(42, 33), [Drawing.PointF]::new(51, 33)
            )
            $graphics.DrawLines($pulse, $points)
            $bitmap.Save($memory, [Drawing.Imaging.ImageFormat]::Png)
            $images.Add($memory.ToArray())
        } finally {
            $gradient.Dispose()
            $pulse.Dispose()
            $ring.Dispose()
            $memory.Dispose()
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    }
    $file = [IO.File]::Open($Path, [IO.FileMode]::Create)
    $writer = New-Object IO.BinaryWriter $file
    try {
        $writer.Write([UInt16]0)
        $writer.Write([UInt16]1)
        $writer.Write([UInt16]$images.Count)
        $offset = 6 + 16 * $images.Count
        $sizes = @(16, 32, 48, 0)
        for ($index = 0; $index -lt $images.Count; $index++) {
            $writer.Write([byte]$sizes[$index])
            $writer.Write([byte]$sizes[$index])
            $writer.Write([byte]0)
            $writer.Write([byte]0)
            $writer.Write([UInt16]1)
            $writer.Write([UInt16]32)
            $writer.Write([UInt32]$images[$index].Length)
            $writer.Write([UInt32]$offset)
            $offset += $images[$index].Length
        }
        foreach ($image in $images) { $writer.Write([byte[]]$image) }
    } finally {
        $writer.Dispose()
        $file.Dispose()
    }
}

$icon = Join-Path $CacheDir 'NetPulse.ico'
New-NetPulseIcon $icon
$executable = Join-Path $OutDir 'NetPulse.exe'
$manifest = Join-Path $sourceRoot 'app.manifest'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $sourceRoot 'src') -Filter '*.cs' -File |
    Sort-Object Name | ForEach-Object { $_.FullName })
if ($sources.Count -eq 0) { throw 'src 目录没有 C# 源文件。' }
$compilerArgs = @(
    '/nologo', '/target:winexe', '/platform:x64', '/langversion:5', '/optimize+', '/warnaserror+', '/utf8output', '/codepage:65001',
    "/out:$executable", "/win32manifest:$manifest", "/win32icon:$icon"
)
foreach ($assembly in @('System', 'System.Core', 'System.Drawing', 'System.Net.Http',
        'System.Runtime.Serialization', 'System.Web.Extensions', 'System.Windows.Forms')) {
    $compilerArgs += '/reference:' + (Join-Path $framework "$assembly.dll")
}
$compilerArgs += '/reference:' + (Join-Path $OutDir 'Microsoft.Web.WebView2.Core.dll')
$compilerArgs += '/reference:' + (Join-Path $OutDir 'Microsoft.Web.WebView2.WinForms.dll')
& $compiler @compilerArgs @sources
$compilerExit = $LASTEXITCODE
if ($compilerExit -ne 0) { throw "csc.exe 编译失败，退出码 $compilerExit。" }

$uiDir = Join-Path $OutDir 'ui'
[void][IO.Directory]::CreateDirectory($uiDir)
$uiFiles = @(Get-ChildItem -LiteralPath (Join-Path $sourceRoot 'ui') -File)
foreach ($asset in $uiFiles) { Copy-Item -LiteralPath $asset.FullName -Destination $uiDir -Force }

if ($CreateZip) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($ZipPath))
    $zipTemp = $ZipPath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $zip = [IO.Compression.ZipFile]::Open($zipTemp, [IO.Compression.ZipArchiveMode]::Create)
        try {
            $include = @('NetPulse.exe') + @($dependencies.Keys)
            foreach ($name in $include) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $OutDir $name), $name)
            }
            foreach ($asset in $uiFiles) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $uiDir $asset.Name), ('ui/' + $asset.Name))
            }
            $license = Join-Path $sourceRoot 'LICENSE'
            if (Test-Path -LiteralPath $license -PathType Leaf) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $license, 'LICENSE')
            }
            [void]$zip.CreateEntry('portable.flag')
        } finally {
            $zip.Dispose()
        }
        if ([IO.File]::Exists($ZipPath)) { [IO.File]::Replace($zipTemp, $ZipPath, [NullString]::Value) }
        else { [IO.File]::Move($zipTemp, $ZipPath) }
        Write-Host "便携包已生成 $ZipPath"
    } finally {
        [IO.File]::Delete($zipTemp)
    }
}
Write-Host "NetPulse 已构建 $executable"
