param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipPortableBuild,
    [string]$NsisCompilerPath = $env:NSIS_COMPILER,
    [string]$SignCommand = $env:ADB_MIRROR_SIGN_COMMAND,
    [string[]]$IncrementalFromPortable
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
. (Join-Path $PSScriptRoot 'release-common.ps1')
$commercialRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$releaseScript = Join-Path $PSScriptRoot 'build-release.ps1'
$installerScript = Join-Path $commercialRoot 'installer\AdbMirrorStudio.nsi'
$installerRoot = Join-Path $commercialRoot 'artifacts\installer'
$releaseRoot = Join-Path $commercialRoot 'artifacts\release'
$stagingDirectory = Join-Path $installerRoot ".staging-$([Guid]::NewGuid().ToString('N'))"
$payloadDirectory = Join-Path $stagingDirectory 'payload'
$licensePath = Join-Path $stagingDirectory 'FREE-USE-LICENSE.txt'
$uninstallInclude = Join-Path $stagingDirectory 'uninstall-files.nsh'

$releaseVersion = Get-ReleaseVersion -CommercialRoot $commercialRoot
$version = $releaseVersion.Version
$fileVersion = $releaseVersion.FileVersion
$productVersion = "V$version"
$legacyPortableName = "AdbMirrorStudio-$productVersion-win-x64.zip"
$portableArchive = $null

Assert-ReleaseChildPath -Root $commercialRoot -Path $stagingDirectory

if ($SkipPortableBuild) {
    $datedNamePattern = '^AdbMirrorStudio-' + [regex]::Escape($productVersion) + '-[0-9]{4}\.[0-9]{2}\.[0-9]{2}-win-x64\.zip$'
    $latestArchive = Get-ChildItem -LiteralPath $releaseRoot -File -Filter "AdbMirrorStudio-$productVersion-*-win-x64.zip" -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -cmatch $datedNamePattern } |
        Sort-Object Name -Descending | Select-Object -First 1
    $portableArchive = if ($latestArchive) { $latestArchive.FullName } else { Join-Path $releaseRoot $legacyPortableName }
}
else {
    & $releaseScript -Configuration $Configuration | ForEach-Object {
        if ($_.PSObject.Properties['Archive']) { $portableArchive = $_.Archive }
        $_
    }
}
if (-not $portableArchive -or -not (Test-Path -LiteralPath $portableArchive -PathType Leaf)) {
    throw "未找到 $productVersion 的便携发行包，请先构建便携包。"
}
Assert-ReleaseChildPath -Root $commercialRoot -Path $portableArchive

if ([string]::IsNullOrWhiteSpace($NsisCompilerPath)) {
    $command = Get-Command 'makensis.exe' -ErrorAction SilentlyContinue
    if ($command) { $NsisCompilerPath = $command.Source }
}
if ([string]::IsNullOrWhiteSpace($NsisCompilerPath)) {
    $compilerCandidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\NSIS\makensis.exe'),
        (Join-Path $env:ProgramFiles 'NSIS\makensis.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'NSIS\makensis.exe')
    )
    $NsisCompilerPath = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if ([string]::IsNullOrWhiteSpace($NsisCompilerPath) -or -not (Test-Path -LiteralPath $NsisCompilerPath)) {
    throw '未找到 NSIS 编译器。请安装 NSIS 3，或通过 NSIS_COMPILER 指定 makensis.exe。'
}
if (-not [string]::IsNullOrWhiteSpace($SignCommand) -and -not $SignCommand.Contains('%1')) {
    throw '签名命令必须包含由 NSIS 替换为目标文件路径的 %1 占位符。'
}

function Build-StagedInstaller {
    param([string]$SourceDirectory, [string]$BaseVersion, [string]$ManifestPath)

    $name = if ($BaseVersion) { "ADB-Mirror-Studio-Update-$BaseVersion-to-$displayVersion-win-x64.exe" }
        else { "ADB-Mirror-Studio-Setup-$displayVersion-win-x64.exe" }
    $path = Join-Path $stagingDirectory $name
    $compilerArguments = @(
        '/INPUTCHARSET', 'UTF8', '/WX', '/V3',
        "/DAPP_FILE_VERSION=$fileVersion", "/DAPP_DISPLAY_VERSION=$displayVersion",
        "/DSOURCE_DIR=$SourceDirectory", "/DLICENSE_FILE=$licensePath", "/DOUTPUT_DIR=$stagingDirectory",
        "/DUNINSTALL_INCLUDE=$uninstallInclude", "/DESTIMATED_SIZE_KB=$estimatedSizeKb"
    )
    if ($BaseVersion) {
        $compilerArguments += "/DBASE_DISPLAY_VERSION=$BaseVersion", "/DDELTA_MANIFEST=$ManifestPath"
    }
    if (-not [string]::IsNullOrWhiteSpace($SignCommand)) { $compilerArguments += "/DSIGN_COMMAND=$SignCommand" }

    & $NsisCompilerPath @compilerArguments $installerScript | Out-Host
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "NSIS 未能生成 $name。"
    }
    $metadata = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
    if ($metadata.FileVersion -cne $fileVersion -or $metadata.ProductVersion -cne $displayVersion -or
        $metadata.OriginalFilename -cne $name) {
        throw '安装器的版本或原始文件名与便携包不一致。'
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if (-not [string]::IsNullOrWhiteSpace($SignCommand) -and $signature.Status -ne 'Valid') {
        throw '指定了签名命令，但安装器未通过 Authenticode 签名验证。'
    }
    [pscustomobject]@{
        Name = $name
        StagedPath = $path
        BaseVersion = $BaseVersion
        Sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        SizeBytes = (Get-Item -LiteralPath $path).Length
        SignatureStatus = $signature.Status
    }
}

New-Item -ItemType Directory -Path $payloadDirectory -Force | Out-Null
try {
    Expand-Archive -LiteralPath $portableArchive -DestinationPath $payloadDirectory -Force
    $displayVersion = Assert-ReleasePayload -PayloadDirectory $payloadDirectory -ExpectedFileVersion $fileVersion -PassThru
    $portableName = [IO.Path]::GetFileName($portableArchive)
    if ($portableName -cne "AdbMirrorStudio-$displayVersion-win-x64.zip" -and $portableName -cne $legacyPortableName) {
        throw '便携包文件名与包内完整版本不一致。'
    }
    Write-UninstallPayloadInclude -PayloadDirectory $payloadDirectory -OutputPath $uninstallInclude

    $privacyText = Get-Content (Join-Path $commercialRoot 'PRIVACY.md') -Encoding UTF8 -Raw
    $licenseText = Get-Content (Join-Path $commercialRoot 'FREE-USE-LICENSE.md') -Encoding UTF8 -Raw
    $installerNotice = "$privacyText`r`n`r`n========================================`r`n`r`n$licenseText"
    [System.IO.File]::WriteAllText($licensePath, ($installerNotice -replace "`r?`n", "`r`n"), [System.Text.UTF8Encoding]::new($true))
    $payloadBytes = (Get-ChildItem $payloadDirectory -Recurse -File | Measure-Object -Property Length -Sum).Sum
    $estimatedSizeKb = [Math]::Ceiling($payloadBytes / 1KB)

    $fullInstaller = Build-StagedInstaller -SourceDirectory $payloadDirectory
    $installers = [Collections.Generic.List[object]]::new()
    $installers.Add($fullInstaller)
    $baseVersions = @{}
    foreach ($archive in $IncrementalFromPortable) {
        $archivePath = (Get-Item -LiteralPath $archive).FullName
        $deltaStaging = Join-Path $stagingDirectory ('.delta-' + [Guid]::NewGuid().ToString('N'))
        $baseDirectory = Join-Path $deltaStaging 'base'
        $deltaDirectory = Join-Path $deltaStaging 'delta'
        $manifestPath = Join-Path $deltaStaging 'manifest.json'
        Expand-Archive -LiteralPath $archivePath -DestinationPath $baseDirectory
        $baseFileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo(
            (Join-Path $baseDirectory 'AdbMirrorStudio.App.dll')).FileVersion
        if ($baseFileVersion -notmatch '^\d+\.\d+\.\d+\.0$') { throw "无效的增量基线版本：$archivePath" }
        $baseVersion = Assert-ReleasePayload -PayloadDirectory $baseDirectory -ExpectedFileVersion $baseFileVersion -PassThru
        $coreComparison = ([version]$baseFileVersion).CompareTo([version]$fileVersion)
        if ($coreComparison -gt 0 -or ($coreComparison -eq 0 -and [string]::CompareOrdinal($baseVersion, $displayVersion) -ge 0)) {
            throw "增量基线 $baseVersion 必须早于 $displayVersion。"
        }
        if ($baseVersions.ContainsKey($baseVersion)) { throw "增量基线重复：$baseVersion" }
        $baseVersions[$baseVersion] = $true
        Write-IncrementalPayload -BaseDirectory $baseDirectory -TargetDirectory $payloadDirectory `
            -DeltaDirectory $deltaDirectory -ManifestPath $manifestPath
        $deltaInstaller = Build-StagedInstaller -SourceDirectory $deltaDirectory -BaseVersion $baseVersion -ManifestPath $manifestPath
        if ($deltaInstaller.SizeBytes -ge $fullInstaller.SizeBytes) {
            Write-Warning "跳过 $baseVersion 的增量包，因为它不小于完整安装包。"
            continue
        }
        $installers.Add($deltaInstaller)
    }

    foreach ($build in $installers) {
        $installerPath = Join-Path $installerRoot $build.Name
        if (Test-Path -LiteralPath $installerPath) { Remove-Item -LiteralPath $installerPath -Force }
        [IO.File]::Move($build.StagedPath, $installerPath)
        [pscustomobject]@{
            Version = $productVersion
            DisplayVersion = $displayVersion
            BaseVersion = $build.BaseVersion
            Installer = $installerPath
            Sha256 = $build.Sha256
            SizeBytes = $build.SizeBytes
            SignatureStatus = $build.SignatureStatus
        }
    }
}
finally {
    Remove-ReleaseStagingDirectory -Root $commercialRoot -StagingDirectory $stagingDirectory
}
