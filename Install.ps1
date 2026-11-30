param([string]$Destination='D:\games\MHW')
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$target=[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($Destination)).FullName
$exe=Join-Path $target 'MHWModManager.exe'
if(Get-Process MHWModManager -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
    throw 'Close the installed manager before updating it.'
}
$stage=[IO.Directory]::CreateDirectory((Join-Path $target ('.mhw-install-'+[guid]::NewGuid().ToString('N')))).FullName
$release=Join-Path $stage 'publish'
$backup=[IO.Directory]::CreateDirectory((Join-Path $stage 'previous')).FullName
$files=@('MHWModManager.exe','MHWModManager.dll','MHWModManager.runtimeconfig.json','MHWModManager.deps.json','README.md','LICENSE','NOTICE.md','CONTRIBUTORS.md')
$written=@()
$keepRecovery=$false
try {
    dotnet publish (Join-Path $PSScriptRoot 'MHWModManager.csproj') -c Release -r win-x64 --no-self-contained --artifacts-path (Join-Path $stage 'artifacts') -o $release -p:UseSharedCompilation=false
    if($LASTEXITCODE -ne 0){throw 'Release build failed.'}
    $test=Join-Path $stage 'tests'
    dotnet (Join-Path $release 'MHWModManager.dll') --self-test $test
    if($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $test 'passed.txt'))){throw 'Release self-test failed.'}
    foreach($name in $files){
        $destinationFile=Join-Path $target $name
        if(Test-Path -LiteralPath $destinationFile){Copy-Item -LiteralPath $destinationFile -Destination (Join-Path $backup $name)}
    }
    foreach($name in $files){
        $from=Join-Path $release $name
        $to=Join-Path $target $name
        $hash=(Get-FileHash -LiteralPath $from).Hash
        [IO.File]::Move($from,$to,$true)
        $written+= $name
        if((Get-FileHash -LiteralPath $to).Hash -ne $hash){throw "Installed file verification failed for $name."}
    }
    Write-Output "Installed and verified $exe"
} catch {
    $errorRecord=$_
    try {
        foreach($name in $written){
            $prior=Join-Path $backup $name
            $to=Join-Path $target $name
            if(Test-Path -LiteralPath $prior){[IO.File]::Move($prior,$to,$true)}else{[IO.File]::Delete($to)}
        }
    } catch {
        $keepRecovery=$true
        throw "Update failed and Windows prevented rollback. Recovery files are in $backup. $errorRecord"
    }
    throw $errorRecord
} finally {
    if(!$keepRecovery -and (Split-Path $stage -Parent) -eq $target -and (Split-Path $stage -Leaf) -match '^\.mhw-install-[0-9a-f]{32}$'){
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
