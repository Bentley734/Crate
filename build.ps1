<#
.SYNOPSIS
Build Crate for Windows with a .NET 6+ SDK and the inbox .NET Framework 4.8.
.EXAMPLE
.\build.ps1 -Test
#>
param([switch] $Test, [string] $OutputDirectory = 'dist')

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$build = Join-Path $PSScriptRoot 'build'
$dist = if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $PSScriptRoot $OutputDirectory }
$app = Join-Path $PSScriptRoot 'Crate'
$version = '1.0.3537.50'
$cache = Join-Path $build "WebView2-$version"
$null = [IO.Directory]::CreateDirectory($cache)
$null = [IO.Directory]::CreateDirectory($dist)

# Use only the SDK files listed below. A local copy from the neighboring
# player checkout lets the first build work fully offline when available.
$files = [ordered]@{
    'Microsoft.Web.WebView2.Core.dll' = 'E6C517412C245C0F0D65FC494D4F7BF883EBA3CFD7023C3F66CC1FE774EC0A22'
    'Microsoft.Web.WebView2.WinForms.dll' = '362EDE7ADC427FF631CD313418D6D331C01EB1F7874A5CA54911130739792145'
    'x64.WebView2Loader.dll' = '2F965E10AED3B356A408978A0E6D74EB86E3E722DD008FA9AD39F68884479E85'
    'x86.WebView2Loader.dll' = '64242980E4C4C125F91056589BEA141CFC9218A9C667BC1D5B14B5A165E78000'
    'arm64.WebView2Loader.dll' = '0F753606AAA25E21B6C6F4C270AB4A9831029E75C1741D9F27A434961EE6B657'
    'WebView2-LICENSE.txt' = '0AF8F1B807512AAE39C2AC1AA4D0CAE65CABECB6FD554B8439A5162A0D6ECA55'
    'WebView2-NOTICE.txt' = '106423785C5B7EBA0A8E61D1837F2132E9C828E20AD530F565D981C1DF60DD90'
}

function Test-CrateHash([string] $Path, [string] $Hash) {
    return (Test-Path -LiteralPath $Path -PathType Leaf) -and ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -eq $Hash)
}

# Keep Explorer, taskbar and title-bar artwork tied to the exact same source as the UI.
function New-CrateIcon([string] $Png, [string] $Output) {
    Add-Type -AssemblyName System.Drawing
    $image = [Drawing.Bitmap]::FromFile($Png)
    $sizes = 16,20,24,28,32,36,40,48,60,64,72,80,96,128,256
    $data = [IO.MemoryStream]::new()
    $icon = [IO.BinaryWriter]::new($data)
    try {
        $icon.Write([uint16]0)
        $icon.Write([uint16]1)
        $icon.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        $images = @()
        foreach ($size in $sizes) {
            $bitmap = [Drawing.Bitmap]::new($size, $size)
            $graphics = [Drawing.Graphics]::FromImage($bitmap)
            $stream = [IO.MemoryStream]::new()
            try {
                $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $graphics.DrawImage($image, 0, 0, $size, $size)
                $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
                $images += ,$stream.ToArray()
                $icon.Write([byte]($size % 256))
                $icon.Write([byte]($size % 256))
                $icon.Write([uint16]0)
                $icon.Write([uint16]1)
                $icon.Write([uint16]32)
                $icon.Write([int]$stream.Length)
                $icon.Write([int]$offset)
                $offset += $stream.Length
            } finally {
                $stream.Dispose()
                $graphics.Dispose()
                $bitmap.Dispose()
            }
        }
        foreach ($bytes in $images) { $icon.Write($bytes) }
        [IO.File]::WriteAllBytes($Output, $data.ToArray())
    } finally {
        $icon.Dispose()
        $image.Dispose()
    }
}

function Initialize-CrateSdk {
    $previous = Join-Path $PSScriptRoot 'source\build\release-windows\resources'
    $licenses = Join-Path $PSScriptRoot 'source\dist\iPlex.Windows.zip'
    foreach ($name in $files.Keys) {
        $target = Join-Path $cache $name
        if (Test-CrateHash $target $files[$name]) { continue }
        $local = Join-Path $previous "Desktop.$name"
        if ($name.EndsWith('.dll') -and (Test-CrateHash $local $files[$name])) {
            Copy-Item -LiteralPath $local -Destination $target -Force
        } elseif ($name.EndsWith('.txt') -and (Test-Path -LiteralPath $licenses -PathType Leaf)) {
            $zip = [IO.Compression.ZipFile]::OpenRead($licenses)
            try {
                $entry = $zip.GetEntry("Notices/$name")
                if ($entry) { [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true) }
            } finally { $zip.Dispose() }
        }
        if (!(Test-CrateHash $target $files[$name])) {
            $package = Join-Path $cache 'Microsoft.Web.WebView2.nupkg'
            $hash = '5EA526BBD728ADDA0DA4D31219267E96460494A427E4894C4E09D9F320F4B9AA'
            if (!(Test-CrateHash $package $hash)) {
                $url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
                Invoke-WebRequest -Uri $url -UseBasicParsing -OutFile $package
            }
            if (!(Test-CrateHash $package $hash)) { throw 'Unexpected WebView2 SDK checksum.' }
            $zip = [IO.Compression.ZipFile]::OpenRead($package)
            try {
                foreach ($file in $files.Keys) {
                    if ($file.EndsWith('.txt')) { $path = $file.Substring(9) }
                    elseif ($file.StartsWith('Microsoft.')) { $path = "lib/net462/$file" }
                    else { $path = 'runtimes/win-' + $file.Split('.')[0] + '/native/WebView2Loader.dll' }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($path), (Join-Path $cache $file), $true)
                }
            } finally { $zip.Dispose() }
            break
        }
    }
    foreach ($name in $files.Keys) {
        if (!(Test-CrateHash (Join-Path $cache $name) $files[$name])) { throw "Corrupt WebView2 SDK file $name." }
    }
}

$sdk = dotnet --list-sdks | Select-Object -Last 1
if (!$sdk -or $sdk -notmatch '^((\d+)\.\S+) \[(.+)\]$' -or [int]$Matches[2] -lt 6) {
    throw 'Install a .NET SDK version 6 or later to build Crate.'
}
$compiler = Join-Path $Matches[3] ($Matches[1] + '\Roslyn\bincore\csc.dll')
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
Initialize-CrateSdk
New-CrateIcon (Join-Path $app 'Web\crate.png') (Join-Path $app 'Crate.ico')

$flags = @($compiler, '/nologo', '/noconfig', '/nostdlib+', '/langversion:10', '/platform:anycpu', '/optimize+', '/deterministic+', '/codepage:65001')
foreach ($ref in 'mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms', 'System.Web.Extensions', 'System.Net.Http', 'System.Security', 'System.IO.Compression', 'System.Xml') {
    $flags += '/reference:' + (Join-Path $framework "$ref.dll")
}
foreach ($name in $files.Keys) {
    $path = Join-Path $cache $name
    if ($name.StartsWith('Microsoft.')) { $flags += "/reference:$path" }
    if ($name.EndsWith('.dll')) { $flags += "/resource:$path,Crate.$name" }
}
foreach ($asset in Get-ChildItem -LiteralPath (Join-Path $app 'Web') -File | Sort-Object Name) {
    if ($asset.Extension -in '.html', '.css', '.js', '.png', '.svg', '.jpg', '.woff2') {
        $flags += '/resource:' + $asset.FullName + ',Crate.Web.' + $asset.Name
    }
}
$flags += @(Get-ChildItem -LiteralPath $app -Filter '*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName })

if ($Test) {
    $runner = Join-Path $build 'Crate.Tests.exe'
    $tests = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Tests') -Filter '*.cs' -File | ForEach-Object { $_.FullName })
    & dotnet @flags '/target:exe' '/define:TESTS' '/main:Crate.TestProgram' "/out:$runner" @tests
    if ($LASTEXITCODE -ne 0) { throw 'Crate test compilation failed.' }
    & $runner
    if ($LASTEXITCODE -ne 0) { throw 'Crate tests failed.' }
}

$exe = Join-Path $dist 'Crate.exe'
& dotnet @flags '/target:winexe' "/out:$exe" "/win32icon:$app\Crate.ico" "/win32manifest:$app\app.manifest"
if ($LASTEXITCODE -ne 0) { throw 'Crate compilation failed.' }
$archive = Join-Path $dist 'Crate.Windows.zip'
$stream = [IO.File]::Create($archive)
try {
    $bundle = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $exe, (Join-Path $PSScriptRoot 'README.md'), (Join-Path $cache 'WebView2-LICENSE.txt'), (Join-Path $cache 'WebView2-NOTICE.txt')) {
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($bundle, $file, [IO.Path]::GetFileName($file))
        }
    } finally { $bundle.Dispose() }
} finally { $stream.Dispose() }
$digest = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$archive.sha256", "$digest  Crate.Windows.zip`n", [Text.Encoding]::ASCII)
Write-Output "Built $exe and $archive"
