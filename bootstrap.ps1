$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$revision = 'cc5ee47d4aa2dba953ab3c964295e3778d33f0a1'
if (!(Test-Path vendor/openphonos)) {
    git clone --no-checkout https://github.com/amp64/openphonos.git vendor/openphonos
    if ($LASTEXITCODE) { throw 'Clone failed' }
    git -C vendor/openphonos checkout --detach $revision
    if ($LASTEXITCODE) { throw 'Checkout failed' }
}
if ((git -C vendor/openphonos rev-parse HEAD) -ne $revision) { throw 'Unexpected OpenPhonos revision' }
$patch = Join-Path $PSScriptRoot 'OpenPhonos-unsubscribe.patch'
git -C vendor/openphonos apply --reverse --check --quiet $patch
if ($LASTEXITCODE) {
    git -C vendor/openphonos apply $patch
    if ($LASTEXITCODE) { throw 'Could not apply OpenPhonos unsubscribe fix' }
}
dotnet build SonoLyrics.slnx -c Release
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet test Tests -c Release --no-build
if ($LASTEXITCODE) { throw 'Tests failed' }
