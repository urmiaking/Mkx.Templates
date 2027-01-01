param()
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_EVENT_NAME -cne 'push' -or $env:GITHUB_REF_TYPE -cne 'tag' -or
    $env:GITHUB_REF_NAME -cnotmatch '^release-.+$' -or
    $env:GITHUB_REF -cne "refs/tags/$($env:GITHUB_REF_NAME)") {
    throw 'Template publication requires an explicit release-* tag push.'
}
if ($env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$') {
    throw 'A valid triggering commit is required.'
}
$commit = git rev-parse --verify HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify checked-out commit.' }
$eventCommit = git rev-parse --verify "$($env:GITHUB_SHA)^{commit}"
if ($LASTEXITCODE -ne 0 -or $eventCommit -cne $commit) { throw 'Checkout does not match the release event.' }
$tagCommit = git rev-parse --verify "$($env:GITHUB_REF)^{commit}"
if ($LASTEXITCODE -ne 0 -or $tagCommit -cne $commit) { throw 'Release tag does not match checked-out commit.' }
git merge-base --is-ancestor $commit origin/master
if ($LASTEXITCODE -ne 0) { throw 'Release commit must already belong to master.' }
Write-Host "Verified release $($env:GITHUB_REF_NAME) at $commit."
