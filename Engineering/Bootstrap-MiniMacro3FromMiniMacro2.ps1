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

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ("mm3-bootstrap-" + [guid]::NewGuid().ToString("N"))
$src = Join-Path $temp "source"
$zip = Join-Path $temp "baseline.zip"
$expanded = Join-Path $temp "expanded"

try {
    New-Item -ItemType Directory -Force -Path $temp | Out-Null
    git clone --no-checkout $SourceRepo $src
    if ($LASTEXITCODE -ne 0) { throw "git clone failed" }

    git -C $src checkout --detach $SourceCommit
    if ($LASTEXITCODE -ne 0) { throw "checkout of frozen source SHA failed" }

    $actual = (git -C $src rev-parse HEAD).Trim().ToLowerInvariant()
    if ($actual -cne $SourceCommit.ToLowerInvariant()) {
        throw "Source SHA mismatch: expected $SourceCommit got $actual"
    }
    $sourceTree = (git -C $src rev-parse ($SourceCommit + "^{tree}")).Trim().ToLowerInvariant()
    if ($LASTEXITCODE -ne 0 -or $sourceTree -cnotmatch '^[0-9a-f]{40}$') {
        throw "Unable to resolve frozen source tree"
    }

    git -C $src archive --format=zip --output=$zip $SourceCommit
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $zip -PathType Leaf)) { throw "git archive failed" }
    Expand-Archive -LiteralPath $zip -DestinationPath $expanded -Force

    Get-ChildItem -LiteralPath $expanded -Force | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $root -Recurse -Force
    }

    $entries = @()
    foreach ($line in @(git -C $src ls-tree -r $SourceCommit)) {
        if ([string]$line -cnotmatch '^(\d{6})\s+blob\s+([0-9a-f]{40})\t(.+)$') {
            throw "Unexpected source tree entry: $line"
        }
        $entries += [pscustomobject]@{
            Mode = [string]$Matches[1]
            Blob = ([string]$Matches[2]).ToLowerInvariant()
            Path = [string]$Matches[3]
        }
    }
    if ($entries.Count -lt 1) { throw "Frozen source tree contains no tracked files" }

    foreach ($entry in $entries) {
        $dst = Join-Path $root ($entry.Path -replace '/', [IO.Path]::DirectorySeparatorChar)
        if (-not (Test-Path -LiteralPath $dst -PathType Leaf)) {
            throw "Imported file missing: $($entry.Path)"
        }

        # git hash-object hashes the raw working-tree bytes as a Git blob.
        # -w writes the exact blob into the new repository so cacheinfo can
        # preserve both content and the original executable-bit mode without
        # line-ending/filter conversion.
        $targetBlob = (git hash-object -w -- $dst).Trim().ToLowerInvariant()
        if ($LASTEXITCODE -ne 0 -or $targetBlob -cne $entry.Blob) {
            throw "BYTE PARITY FAILED: $($entry.Path) source=$($entry.Blob) target=$targetBlob"
        }
        git update-index --add --cacheinfo ("{0},{1},{2}" -f $entry.Mode, $entry.Blob, $entry.Path)
        if ($LASTEXITCODE -ne 0) { throw "Unable to stage exact source mode/blob: $($entry.Path)" }
    }

    $stagedSource = @(git diff --cached --name-only --)
    if ($LASTEXITCODE -ne 0) { throw "Unable to inspect staged baseline" }
    foreach ($entry in $entries) {
        if ($stagedSource -cnotcontains $entry.Path) {
            throw "Imported source file is not staged in the new repository: $($entry.Path)"
        }
    }

    Write-Host "MiniMacro3 BASELINE IMPORT PARITY PASS"
    Write-Host "Source commit: $SourceCommit"
    Write-Host "Source tree:   $sourceTree"
    Write-Host "Tracked files: $($entries.Count)"
    Write-Host "Every imported file matched its source Git blob SHA and source file mode."
    Write-Host "The exact legacy files are staged. Review git status, then commit this baseline BEFORE migration edits."
}
finally {
    if (Test-Path $temp) { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue }
}
