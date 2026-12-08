param(
    [Parameter(Mandatory)][string]$InstallDirectory,
    [Parameter(Mandatory)][string]$DeltaDirectory,
    [Parameter(Mandatory)][string]$ManifestPath,
    [Parameter(Mandatory)][string]$UninstallerPath
)

$ErrorActionPreference = 'Stop'
$installRoot = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd('\', '/')
$installPrefix = $installRoot + '\'

function Get-PathAttributes([string]$Path) {
    try { [IO.File]::GetAttributes($Path) }
    catch [IO.FileNotFoundException] { $null }
    catch [IO.DirectoryNotFoundException] { $null }
}

function Get-InstallFile([string]$Relative) {
    $path = [IO.Path]::GetFullPath([IO.Path]::Combine($installRoot, $Relative))
    if (-not $path.StartsWith($installPrefix, [StringComparison]::OrdinalIgnoreCase) -or
        $path.Substring($installPrefix.Length) -cne $Relative -or $Relative.Contains(':')) {
        throw "Invalid update path: $Relative"
    }
    $current = $path
    while ($current.Length -ge $installRoot.Length) {
        $attributes = Get-PathAttributes $current
        if ($null -ne $attributes -and (($attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (($current -ne $path) -ne [bool]($attributes -band [IO.FileAttributes]::Directory)))) {
            throw "Unexpected file type in the installation: $Relative"
        }
        if ($current -eq $installRoot) { break }
        $current = [IO.Path]::GetDirectoryName($current)
    }
    return $path
}

function Get-Sha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try { return [BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '') }
    finally { $stream.Dispose() }
}

$uninstaller = Get-InstallFile 'Uninstall.exe'
if (-not [IO.File]::Exists($uninstaller)) { throw 'The installed uninstaller is missing.' }
$manifest = ConvertFrom-Json -InputObject (Get-Content -LiteralPath $ManifestPath -Encoding UTF8 -Raw)
$entries = $manifest.Files
if ($entries.Count -eq 0) { throw 'The update manifest is empty.' }
$sha256 = [Security.Cryptography.SHA256]::Create()
$staging = Join-Path $installRoot ('.update-' + [Guid]::NewGuid().ToString('N'))
$changes = [Collections.Generic.List[object]]::new()
$createdDirectories = [Collections.Generic.Stack[string]]::new()
$applied = [Collections.Generic.Stack[object]]::new()
$seen = @{}
$preserveBackups = $false

try {
    [IO.Directory]::CreateDirectory($staging) | Out-Null
    foreach ($entry in $entries) {
        $relative = [string]$entry.Path
        if ($relative -ieq 'Uninstall.exe' -or $seen.ContainsKey($relative)) {
            throw "Duplicate update path: $relative"
        }
        $seen[$relative] = $true
        $destination = Get-InstallFile $relative
        if ($entry.Before) {
            if (-not [IO.File]::Exists($destination) -or (Get-Sha256 $destination) -cne $entry.Before) {
                throw "The installed file differs from the base release: $relative"
            }
        }
        elseif ([IO.File]::Exists($destination)) {
            throw "A new release file would overwrite an existing file: $relative"
        }

        if ($entry.Before -eq $entry.After) { continue }
        $id = $changes.Count
        $incoming = if ($entry.After) {
            $newFile = Join-Path $staging "$id.new"
            [IO.File]::Copy((Join-Path $DeltaDirectory $relative), $newFile)
            if ((Get-Sha256 $newFile) -cne $entry.After) { throw "Invalid update file: $relative" }
            $newFile
        }
        $changes.Add([pscustomobject]@{
            Path = $destination; Incoming = $incoming
            Backup = (Join-Path $staging "$id.old"); Replace = [bool]$entry.Before
        })
    }
    $newUninstaller = Join-Path $staging 'uninstall.new'
    [IO.File]::Copy($UninstallerPath, $newUninstaller)
    $changes.Add([pscustomobject]@{
        Path = $uninstaller; Incoming = $newUninstaller
        Backup = (Join-Path $staging 'uninstall.old'); Replace = $true
    })

    foreach ($change in $changes) {
        $parent = [IO.Path]::GetDirectoryName($change.Path)
        $missing = [Collections.Generic.Stack[string]]::new()
        while (-not [IO.Directory]::Exists($parent)) {
            $missing.Push($parent)
            $parent = [IO.Path]::GetDirectoryName($parent)
        }
        while ($missing.Count -gt 0) {
            $directory = $missing.Pop()
            [IO.Directory]::CreateDirectory($directory) | Out-Null
            $createdDirectories.Push($directory)
        }

        if (-not $change.Incoming) {
            [IO.File]::Move($change.Path, $change.Backup)
        }
        elseif ($change.Replace) {
            # Move the original first so a failed replacement can be rolled back as well.
            [IO.File]::Move($change.Path, $change.Backup)
            $applied.Push($change)
            [IO.File]::Move($change.Incoming, $change.Path)
            continue
        }
        else {
            [IO.File]::Move($change.Incoming, $change.Path)
        }
        $applied.Push($change)
    }
}
catch {
    $failure = $_
    foreach ($change in $applied) {
        try {
            if ($change.Incoming -and -not [IO.File]::Exists($change.Incoming)) {
                [IO.File]::Delete($change.Path)
            }
            if ($change.Replace) { [IO.File]::Move($change.Backup, $change.Path) }
        }
        catch {
            $preserveBackups = $true
            Write-Warning "Could not restore $($change.Path). Backups are in $staging."
        }
    }
    foreach ($directory in $createdDirectories) {
        try { [IO.Directory]::Delete($directory) }
        catch [IO.IOException] { }
    }
    throw $failure
}
finally {
    $sha256.Dispose()
    if (-not $preserveBackups -and [IO.Directory]::Exists($staging)) {
        try { [IO.Directory]::Delete($staging, $true) }
        catch [IO.IOException] { Write-Warning "Could not clean update staging: $staging" }
        catch [UnauthorizedAccessException] { Write-Warning "Could not clean update staging: $staging" }
    }
}
