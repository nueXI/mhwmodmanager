#requires -Version 7.0
param([string]$Tag)

$ErrorActionPreference = 'Stop'
$project = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'MHWModManager.csproj') -Raw)
$version = [string]$project.Project.PropertyGroup.Version
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw 'Set Version in MHWModManager.csproj to a three-part release version.'
}
if ($Tag -and $Tag -cne "v$version") {
    throw "Tag '$Tag' does not match project version v$version."
}

$destination = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'artifacts/release')).FullName
$stage = [IO.Directory]::CreateTempSubdirectory('mhw-package-').FullName
try {
    $app = Join-Path $stage 'app'
    & (Join-Path $PSScriptRoot 'Install.ps1') -Destination $app

    $name = "MHWModManager-v$version-win-x64.zip"
    $zip = Join-Path $stage $name
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip)

    $unpacked = Join-Path $stage 'unpacked'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unpacked)
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $unpacked 'MHWModManager.exe'))
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $unpacked
    $scratch = Join-Path $stage 'package-test'
    $start.ArgumentList.Add('--self-test')
    $start.ArgumentList.Add($scratch)
    $process = [Diagnostics.Process]::Start($start)
    try {
        $process.WaitForExit()
        if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath (Join-Path $scratch 'passed.txt'))) {
            throw 'Self-test of the executable extracted from the release ZIP failed.'
        }
    } finally { $process.Dispose() }

    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zip.sha256", "$hash  $name" + [Environment]::NewLine)
    Copy-Item -LiteralPath $zip,"$zip.sha256" -Destination $destination -Force
    Write-Output "Verified release package: $(Join-Path $destination $name)"
} finally {
    $tempRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
    if ((Split-Path $stage -Parent) -eq $tempRoot -and (Split-Path $stage -Leaf) -like 'mhw-package-*') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
