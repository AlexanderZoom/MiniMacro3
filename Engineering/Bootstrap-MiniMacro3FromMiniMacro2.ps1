param(
    [string]$SourceRepo = "https://github.com/AlexanderZoom/MiniMacro2.git",
    [string]$SourceCommit = "0c45eed25d8a2b7d605f6c97af42f478c5e4037d"
)

$ErrorActionPreference = "Stop"
$root = (Get-Location).Path

if (-not (Test-Path (Join-Path $root ".git"))) {
    throw "Run this script from the root of the MiniMacro3 git checkout."
}

$origin = (git remote get-url origin 2>$null)
if ($LASTEXITCODE -ne 0 -or $origin -notmatch "MiniMacro3") {
    throw "Current repository does not look like MiniMacro3. origin=$origin"
}

$sourceRemote = "__mm2_frozen_source"
$existingRemote = @(git remote) -contains $sourceRemote

try {
    if (-not $existingRemote) {
        git remote add $sourceRemote $SourceRepo
        if ($LASTEXITCODE -ne 0) { throw "Unable to add temporary source remote." }
    } else {
        git remote set-url $sourceRemote $SourceRepo
        if ($LASTEXITCODE -ne 0) { throw "Unable to update temporary source remote." }
    }

    git fetch --no-tags $sourceRemote $SourceCommit
    if ($LASTEXITCODE -ne 0) { throw "Unable to fetch frozen MiniMacro2 source commit." }

    $actual = (git rev-parse FETCH_HEAD).Trim().ToLowerInvariant()
    if ($actual -cne $SourceCommit.ToLowerInvariant()) {
        throw "Source SHA mismatch: expected $SourceCommit got $actual"
    }

    $entries = @()
    foreach ($line in @(git ls-tree -r $SourceCommit)) {
        if ([string]$line -cnotmatch '^(\d{6})\s+blob\s+([0-9a-f]{40})\t(.+)$') {
            throw "Unexpected source tree entry: $line"
        }

        $entries += [pscustomobject]@{
            Mode = [string]$Matches[1]
            Blob = ([string]$Matches[2]).ToLowerInvariant()
            Path = [string]$Matches[3]
        }
    }

    if ($entries.Count -lt 1) {
        throw "Frozen MiniMacro2 source tree contains no tracked files."
    }

    foreach ($entry in $entries) {
        git update-index --add --cacheinfo $entry.Mode $entry.Blob $entry.Path
        if ($LASTEXITCODE -ne 0) {
            throw "Unable to stage exact source entry: $($entry.Path)"
        }

        git checkout-index -f -- $entry.Path
        if ($LASTEXITCODE -ne 0) {
            throw "Unable to materialize source entry: $($entry.Path)"
        }
    }

    $verified = 0
    foreach ($entry in $entries) {
        $indexLine = @(git ls-files -s -- $entry.Path)
        if ($LASTEXITCODE -ne 0 -or $indexLine.Count -ne 1) {
            throw "Unable to read staged source entry: $($entry.Path)"
        }

        if ([string]$indexLine[0] -cnotmatch '^(\d{6})\s+([0-9a-f]{40})\s+0\t(.+)$') {
            throw "Unexpected index entry: $($indexLine[0])"
        }

        $indexMode = [string]$Matches[1]
        $indexBlob = ([string]$Matches[2]).ToLowerInvariant()
        $indexPath = [string]$Matches[3]

        if ($indexMode -cne $entry.Mode -or
            $indexBlob -cne $entry.Blob -or
            $indexPath -cne $entry.Path) {
            throw "INDEX PARITY FAILED: $($entry.Path) source=$($entry.Mode)/$($entry.Blob) index=$indexMode/$indexBlob"
        }
        $verified++
    }

    Write-Host "MiniMacro3 BASELINE INDEX PARITY PASS"
    Write-Host "Source commit: $SourceCommit"
    Write-Host "Verified exact source entries: $verified"
    Write-Host "All MiniMacro2 source paths are staged with the exact frozen Git blob SHA and file mode."
    Write-Host "Review git status, then commit the baseline import BEFORE migration edits."
}
finally {
    if ((@(git remote) -contains $sourceRemote)) {
        git remote remove $sourceRemote 2>$null
    }
}
