# Run the installer on two local fixtures. All file replacements are confined to a fresh test directory.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$test = Join-Path $root ('build\install-' + [Guid]::NewGuid().ToString('N'))
$sdk = dotnet --list-sdks | Select-Object -Last 1
if ($sdk -notmatch '^(\S+) \[(.+)\]$') { throw 'Install a .NET SDK version 6 or newer.' }
$compiler = Join-Path $Matches[2] ($Matches[1] + '\Roslyn\bincore\csc.dll')
$flags = @($compiler, '/nologo', '/noconfig', '/nostdlib+', '/langversion:10', '/codepage:65001', '/target:exe', '/nowarn:0649')
foreach ($ref in 'mscorlib','System','System.Core','System.Net.Http','System.Windows.Forms','System.Web.Extensions','System.IO.Compression','System.Security') {
    $flags += '/reference:' + (Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\$ref.dll")
}
foreach ($file in 'UpdateInstaller','Models','Preferences','ReleaseClient','UpdateService') {
    $flags += Join-Path $root "Crate\$file.cs"
}
$flags += Join-Path $PSScriptRoot 'InstallerProbe.cs'
foreach ($mode in 'install','rollback') {
    $dir = Join-Path $test $mode
    $null = [IO.Directory]::CreateDirectory((Join-Path $dir 'next'))
    $exe = Join-Path $dir 'Crate.exe'
    $next = Join-Path $dir 'next\Crate.exe'
    & dotnet @flags '/define:INSTALLER_PROBE' "/out:$exe"
    if ($LASTEXITCODE) { throw 'Old app build failed.' }
    & dotnet @flags '/define:INSTALLER_PROBE,NEXT' "/out:$next"
    if ($LASTEXITCODE) { throw 'New app build failed.' }
    $expected = '2.0.0'
    $hash = (Get-FileHash -LiteralPath $next).Hash
    if ($mode -eq 'rollback') {
        $expected = '1.0.0'
        $hash = (Get-FileHash -LiteralPath $exe).Hash
        [IO.File]::WriteAllText((Join-Path $dir 'simulate-failure'), '')
    }
    $process = Start-Process -FilePath $exe -ArgumentList 'begin' -WorkingDirectory $dir -WindowStyle Hidden -PassThru -Wait
    $result = Join-Path $dir 'reopened.txt'
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath $result) -or
        [IO.File]::ReadAllText($result) -ne $expected -or (Get-FileHash -LiteralPath $exe).Hash -ne $hash -or
        (Get-ChildItem -LiteralPath $dir -Directory -Filter '.crate-update-*')) {
        throw "Failed $mode check. Inspect $dir"
    }
    Write-Output "Verified $mode and restart of Crate $expected."
}
