# Use a disposable index so untracked files are included without changing staging.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$previousIndex = $env:GIT_INDEX_FILE
$tempIndex = Join-Path $root ('artifacts\review-index-' + [Guid]::NewGuid().ToString('N'))
Push-Location $root
try {
    New-Item -ItemType Directory -Path (Join-Path $root 'artifacts') -Force | Out-Null
    $env:GIT_INDEX_FILE = $tempIndex
    & git rev-parse --quiet --verify HEAD | Out-Null
    if ($LASTEXITCODE -eq 0) { & git read-tree HEAD }
    else { & git read-tree --empty }
    if ($LASTEXITCODE -ne 0) { throw 'Cannot initialize review index.' }
    & git -c core.safecrlf=false add -A -- .
    if ($LASTEXITCODE -ne 0) { throw 'Cannot collect review files.' }
    & git diff --cached --binary --output=review.diff
    if ($LASTEXITCODE -ne 0) { throw 'Cannot export review.diff.' }
    # Validate against the base in this disposable index; never apply to the working tree.
    & git rev-parse --quiet --verify HEAD | Out-Null
    if ($LASTEXITCODE -eq 0) { & git read-tree HEAD }
    else { & git read-tree --empty }
    if ($LASTEXITCODE -ne 0) { throw 'Cannot initialize validation index.' }
    & git apply --check --cached review.diff
    if ($LASTEXITCODE -ne 0) { throw 'review.diff validation failed.' }
    Write-Output ("review.diff: {0} bytes" -f (Get-Item -LiteralPath (Join-Path $root 'review.diff')).Length)
}
finally {
    $env:GIT_INDEX_FILE = $previousIndex
    # These exact, non-recursive paths are generated inside this repository.
    foreach ($file in @($tempIndex, "$tempIndex.lock")) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
    }
    Pop-Location
}
