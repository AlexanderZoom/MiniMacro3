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
    if ($LASTEXITCODE -ne 0) { throw "checkout of frozen MiniMacro2 SHA failed" }

    $actual = (git -C $src rev-parse HEAD).Trim()
    if ($actual -ne $SourceCommit) { throw "Source SHA mismatch: expected $SourceCommit got $actual" }

    git -C $src archive --format=zip --output=$zip $SourceCommit
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $zip)) { throw "git archive failed" }

    Expand-Archive -LiteralPath $zip -DestinationPath $expanded -Force
    Get-ChildItem -LiteralPath $expanded -Force | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $root -Recurse -Force
    }

    $sourceFiles = @(git -C $src ls-tree -r --name-only $SourceCommit)
    foreach ($rel in $sourceFiles) {
        $dst = Join-Path $root ($rel -replace '/', [IO.Path]::DirectorySeparatorChar)
        if (-not (Test-Path -LiteralPath $dst -PathType Leaf)) {
            throw "Imported file missing: $rel"
        }
    }

    Write-Host "MiniMacro3 baseline working tree imported from $SourceCommit"
    Write-Host "Tracked source file count: $($sourceFiles.Count)"
    Write-Host "Review git status, then commit the baseline import BEFORE migration edits."
}
finally {
    if (Test-Path $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
