# Installs or updates the app from a release zip. Standalone: copy this script next to the zip on any PC. No registry change, no administrator rights.
# Usage: ./update.ps1 <VersoPDF-x.y.z.zip> -Sha256 <hex printed by build.ps1 package> [-Target <folder>] [-NoShortcut]   (default: ~/Apps/<product name>)
# -SkipHashCheck instead of -Sha256 installs an unchecked zip (warning). Only a folder holding an installation of the app is ever replaced.
# The previous version is kept in <folder>.previous (one level): to roll back, close the app and swap the two folders.
# -NoShortcut leaves the Start menu as it is (otherwise its per-user shortcut is rewritten to point at the target).
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Zip,
    [string]$Sha256,
    [switch]$SkipHashCheck,
    [string]$Target,
    [switch]$NoShortcut
)
$ErrorActionPreference = 'Stop'
# The only place the product name appears in this script. $LegacyProduct: the name up to 0.5.x, whose data folders are protected too.
$Product = 'VersoPDF'
$LegacyProduct = 'PdfReader'
if (-not $Target) { $Target = Join-Path $HOME "Apps\$Product" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$Zip = (Resolve-Path -LiteralPath $Zip).Path
$Target = [IO.Path]::GetFullPath($Target)
# Drive roots first (trimmed, 'C:\' would become 'C:', a relative path); then one spelling without a trailing separator,
# which every check and derived path below relies on.
if ($Target.TrimEnd('\', '/') -eq ([IO.Path]::GetPathRoot($Target)).TrimEnd('\', '/')) { throw "refused: $Target is a drive root" }
$Target = $Target.TrimEnd('\', '/')
$previous = "$Target.previous"
# The user's data (settings, signatures, logs), under the current and the legacy name, is never a target.
$dataFolders = foreach ($base in [Environment]::GetFolderPath('ApplicationData'), [Environment]::GetFolderPath('LocalApplicationData')) {
    foreach ($name in $Product, $LegacyProduct) { Join-Path $base $name }
}
foreach ($data in $dataFolders) {
    if ("$Target\".StartsWith("$data\", [StringComparison]::OrdinalIgnoreCase)) { throw "refused: $Target is inside the user data folder $data" }
}
# Personal and system folders, their parents and drive roots are never targets.
$known = @('UserProfile', 'Desktop', 'MyDocuments', 'MyPictures', 'MyMusic', 'MyVideos', 'ApplicationData', 'LocalApplicationData', 'CommonApplicationData',
    'ProgramFiles', 'ProgramFilesX86', 'Windows', 'System') | ForEach-Object { [Environment]::GetFolderPath($_) } | Where-Object { $_ }
foreach ($k in @($known) + (Join-Path $HOME 'Downloads'), (Join-Path $HOME 'Apps')) {
    if ("$($k.TrimEnd('\'))\".StartsWith("$Target\", [StringComparison]::OrdinalIgnoreCase)) { throw "refused: $Target is (or contains) the folder $k" }
}
# An existing target or .previous must be an installation of this app: $Product.exe and only what the package installs.
# Folders and .exe files by exact name; *.dll and $Product.*.json stay patterns. Covers the self-contained layout (with createdump.exe) and the framework-dependent one of earlier releases.
# LICENSE, NOTICE and licenses\: the licence files of the package.
$packageDirs = @('bridge', 'qpdf', 'runtimes', 'web', 'licenses')
$packageFiles = @("$Product.exe", 'createdump.exe', 'LICENSE', 'NOTICE')
function Assert-ProductFolder([string]$dir) {
    if (-not (Test-Path -LiteralPath $dir)) { return }
    if (-not (Test-Path -LiteralPath (Join-Path $dir "$Product.exe"))) { throw "refused: $dir exists but holds no $Product.exe; nothing was changed" }
    $other = @(Get-ChildItem -LiteralPath $dir -Force | Where-Object {
        -not $(if ($_.PSIsContainer) { $_.Name -in $packageDirs } else { $_.Name -in $packageFiles -or $_.Extension -eq '.dll' -or $_.Name -like "$Product.*.json" }) })
    if ($other.Count -gt 0) { throw "refused: $dir holds files the package does not install ($($other.Name -join ', ')); nothing was changed" }
}
Assert-ProductFolder $Target
Assert-ProductFolder $previous
$actual = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
if ($Sha256) { if ($actual -ne $Sha256.Trim().ToLowerInvariant()) { throw "SHA-256 mismatch: expected $Sha256, got $actual" } }
elseif ($SkipHashCheck) { Write-Warning "-SkipHashCheck: the zip is not checked against the one build.ps1 package printed (SHA-256 $actual)" }
else { throw "-Sha256 is required (the value printed by ./build.ps1 package); -SkipHashCheck installs without checking" }

# Both folders are renamed: the app running from either one stops the update before any change.
foreach ($dir in $Target, $previous) {
    $running = @(Get-CimInstance Win32_Process -Filter "Name='$Product.exe'" | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith("$dir\", [StringComparison]::OrdinalIgnoreCase) })
    if ($running.Count -gt 0) { throw "$Product is running from $dir (process $($running.ProcessId -join ', ')): close it, then run update.ps1 again. Nothing was changed." }
}

# Extracted next to the target (same volume: the swap is two renames); every entry must stay inside the new folder.
$staging = "$Target.new-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
New-Item -ItemType Directory -Force (Split-Path $Target) | Out-Null
try {
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($entry in $archive.Entries) {
            $dest = [IO.Path]::GetFullPath((Join-Path $staging $entry.FullName))
            if (-not $dest.StartsWith("$staging\", [StringComparison]::OrdinalIgnoreCase)) { throw "refused: unsafe entry $($entry.FullName)" }
            if ($entry.Name -eq '') { continue }
            New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dest)
        }
    }
    finally { $archive.Dispose() }
    if (-not (Test-Path -LiteralPath (Join-Path $staging "$Product.exe"))) { throw "not a $Product package: no $Product.exe at the root of $Zip" }
    if (Get-ChildItem -LiteralPath $staging -Recurse -Filter "$Product.TestMode*") { throw "refused: $Zip contains the test-mode assembly" }
    Get-ChildItem -LiteralPath $staging -Recurse -File | Unblock-File  # otherwise SmartScreen may block the downloaded exe
    # The swap is three directory renames, each atomic ([IO.Directory]::Move; Move-Item would fall back to moving file by file
    # when one file is in use, splitting the installation). The old .previous is only set aside, and deleted after success.
    $oldPrevious = $null
    $targetMoved = $false
    try {
        if ((Test-Path -LiteralPath $Target) -and (Test-Path -LiteralPath $previous)) {
            # Recorded only once moved: the rollback must never move back a folder that was not moved.
            $aside = "$Target.previous-old-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
            [IO.Directory]::Move($previous, $aside)
            $oldPrevious = $aside
        }
        if (Test-Path -LiteralPath $Target) {
            [IO.Directory]::Move($Target, $previous)
            $targetMoved = $true
        }
        [IO.Directory]::Move($staging, $Target)
    }
    catch {
        $failure = $_
        try {
            if ($targetMoved) { [IO.Directory]::Move($previous, $Target) }
            if ($oldPrevious) { [IO.Directory]::Move($oldPrevious, $previous) }
        }
        catch { throw "update failed ($($failure.Exception.Message)) and could not be undone ($($_.Exception.Message)): the installed version is in $(if ($targetMoved) { $previous } else { $Target }), the version before it in $(if ($oldPrevious) { $oldPrevious } else { $previous })" }
        throw "update failed, nothing was changed (is $Product running, or a file of $Target or $previous open?): $($failure.Exception.Message)"
    }
}
finally { if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force } }
if ($oldPrevious) {
    try { Remove-Item -LiteralPath $oldPrevious -Recurse -Force }
    catch { Write-Warning "the version before the previous one could not be deleted ($($_.Exception.Message)): delete $oldPrevious yourself" }
}

Write-Host "Installed $(Split-Path $Zip -Leaf) in $Target"
if (Test-Path -LiteralPath $previous) { Write-Host "Previous version kept in $previous" }
Write-Host "Files unblocked: $(@(Get-ChildItem -LiteralPath $Target -Recurse -File).Count). No registry change."
# Start menu shortcut (per user): makes the app searchable and pinnable to Start/taskbar. Rewritten each time, so it follows -Target.
# A convenience: the installation has succeeded, so a failure here (COM server blocked by policy, folder denied) is a warning.
if ($NoShortcut) { Write-Host 'Start menu shortcut: left unchanged (-NoShortcut)' }
else {
    $shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) "$Product.lnk"
    try {
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
        $link.TargetPath = Join-Path $Target "$Product.exe"
        $link.WorkingDirectory = $Target
        $link.Save()
        Write-Host "Start menu shortcut: $shortcut"
    }
    catch { Write-Warning "the Start menu shortcut could not be written ($($_.Exception.Message)); the installation itself succeeded" }
}
$rc = Join-Path $Target "$Product.runtimeconfig.json"
$included = if (Test-Path -LiteralPath $rc) { @((Get-Content -LiteralPath $rc -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks) } else { @() }
if ($included.Count -gt 0 -and $included[0]) { Write-Host ("Bundled .NET runtime: " + (($included | ForEach-Object { "$($_.name) $($_.version)" }) -join ', ')) }
else { Write-Host 'Bundled .NET runtime: none (framework-dependent: needs the .NET Desktop Runtime)' }
