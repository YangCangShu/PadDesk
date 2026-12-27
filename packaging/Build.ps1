#requires -Version 7.0
[CmdletBinding()]
param([switch]$SkipTests)
$ErrorActionPreference = "Stop"
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$artifacts = Join-Path $root 'artifacts'
$portable = Join-Path $artifacts 'PadDesk-win-x64'
$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$oldTmp = $env:TMP
$oldTemp = $env:TEMP

function Invoke-PadDeskBuildCommand {
    param([string]$File,[string[]]$Parameters)
    & $File @Parameters
    if ($LASTEXITCODE -ne 0) { throw "$File exited with code $LASTEXITCODE" }
}
function Write-PadDeskArchive {
    param([string]$Output,[string]$Base,[System.IO.FileInfo[]]$Files,[string]$Prefix)
    $stream = [System.IO.File]::Create($Output)
    $zip = [System.IO.Compression.ZipArchive]::new($stream,[System.IO.Compression.ZipArchiveMode]::Create,$false,[System.Text.Encoding]::UTF8)
    try {
        foreach ($file in $Files) {
            $relative = [System.IO.Path]::GetRelativePath($Base,$file.FullName).Replace('\','/')
            if ($relative.StartsWith('..')) { throw 'Archive input is outside its base path.' }
            $mode=if($file.Extension -eq '.exe') {[System.IO.Compression.CompressionLevel]::NoCompression} else {[System.IO.Compression.CompressionLevel]::Optimal}
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,"$Prefix/$relative",$mode) | Out-Null
        }
    } finally { $zip.Dispose(); $stream.Dispose() }
}

Push-Location -LiteralPath $root
try {
    [System.IO.Directory]::CreateDirectory($portable) | Out-Null
    $work = Join-Path $artifacts 'scratch'
    [System.IO.Directory]::CreateDirectory($work) | Out-Null
    $env:TEMP=$work
    $env:TMP=$work
    Invoke-PadDeskBuildCommand 'dotnet' @('build','PadDesk.slnx','-c','Release','-m:1','--nologo','-p:UseSharedCompilation=false')
    if (-not $SkipTests) {
        Invoke-PadDeskBuildCommand 'tests\PadDesk.CoreChecks\bin\Release\net10.0\PadDesk.CoreChecks.exe' @()
        Invoke-PadDeskBuildCommand 'tests\PadDesk.Checks\bin\Release\net10.0-windows\PadDesk.Checks.exe' @()
    }
    Invoke-PadDeskBuildCommand 'dotnet' @('publish','src\PadDesk\PadDesk.csproj','-c','Release','-m:1','-r','win-x64','--self-contained','true',
        '-p:PublishSingleFile=true','-p:PublishTrimmed=false','-p:IncludeNativeLibrariesForSelfExtract=true','-p:EnableCompressionInSingleFile=true',
        '-p:UseSharedCompilation=false','--nologo','-o',$portable)
    $notice = Join-Path $portable 'Licenses'
    [System.IO.Directory]::CreateDirectory($notice) | Out-Null
    $assets = Get-Content -LiteralPath 'src\PadDesk\obj\project.assets.json' -Raw | ConvertFrom-Json -AsHashtable
    $folders = $assets.packageFolders.Keys
    foreach ($package in @('microsoft.netcore.app.runtime.win-x64','microsoft.windowsdesktop.app.runtime.win-x64')) {
        $path = $assets.libraries.Values | Where-Object { $_.path -like "$package/*" } | Select-Object -First 1 -ExpandProperty path
        if (-not $path) {
            $path = $assets.project.frameworks.Values.downloadDependencies | Where-Object { $_.name -eq $package } | ForEach-Object {
                $package + '/' + (($_.version -replace '\[|\]','').Split(',')[0].Trim())
            } | Select-Object -First 1
        }
        if(-not $path) {throw "Cannot locate runtime package $package"}
        $files = foreach ($folder in $folders) {
            Get-ChildItem -LiteralPath (Join-Path $folder $path) -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)(\.txt)?$' }
        }
        if (-not $files) {throw "Missing runtime licensing information for $package"}
        foreach ($file in $files) {Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $notice ($package+'-'+$file.BaseName+'.txt')) -Force}
    }
    Copy-Item -LiteralPath 'docs\使用说明.html' -Destination $portable -Force
    $runZip=Join-Path $artifacts "PadDesk-$version-win-x64.zip"
    $srcZip=Join-Path $artifacts "PadDesk-$version-source.zip"
    $distribution=@(Get-Item -LiteralPath (Join-Path $portable 'PadDesk.exe'),(Join-Path $portable '使用说明.html')) +
        @(Get-ChildItem -LiteralPath $notice -File | Where-Object { $_.Name -like 'microsoft.*.txt' })
    Write-PadDeskArchive $runZip $portable $distribution 'PadDesk'
    $sources = @(Get-Item -LiteralPath 'Directory.Build.props','PadDesk.slnx','README.md','.gitignore','.gitattributes' -Force) +
        @(Get-ChildItem -LiteralPath 'src','tests','docs','packaging' -Recurse -File |
            Where-Object { [System.IO.Path]::GetRelativePath($root,$_.FullName) -notmatch '[\\/](bin|obj|artifacts)[\\/]' -and $_.Extension -in '.cs','.csproj','.manifest','.xaml','.ico','.ps1','.html','.md' })
    if ('.csproj' -notin $sources.Extension -or '.cs' -notin $sources.Extension) { throw 'Incomplete source archive inputs' }
    Write-PadDeskArchive $srcZip $root $sources 'PadDesk'
    $hashes = Get-FileHash -LiteralPath $runZip,$srcZip,(Join-Path $portable 'PadDesk.exe') -Algorithm SHA256
    $hashes | ForEach-Object { $_.Hash.ToLowerInvariant() + '  ' + [System.IO.Path]::GetRelativePath($artifacts,$_.Path).Replace('\','/') } |
        Set-Content -LiteralPath (Join-Path $artifacts 'SHA256SUMS.txt') -Encoding utf8NoBOM
    Get-Item -LiteralPath $runZip,$srcZip,(Join-Path $portable 'PadDesk.exe') | Select-Object FullName,Length
} finally {
    $env:TMP = $oldTmp
    $env:TEMP = $oldTemp
    Pop-Location
}
