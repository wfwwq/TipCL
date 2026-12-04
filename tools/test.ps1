param(
    [string]$Filter = ''
)
# Runs the test suite on a checkout where `dotnet test` cannot start the test host.
#
# Why: on some machines the checkout carries a Low-integrity DACL (sandbox token), and the
# testhost.exe apphost that vstest copies next to the test dll cannot read its own
# runtimeconfig.json -> "Cannot use file stream for [...]: Permission denied". The console
# truncates that path at the first non-ASCII character, so it looks like an encoding bug.
# A plain `dotnet test` re-copies the apphost inside the VSTest target, so the reliable recipe
# is: build first (tests/Directory.Build.targets drops the apphost for non-ASCII paths), then
# run with --no-build; vstest then falls back to `dotnet exec testhost.dll`.
# Details and evidence: tests/README.md.
$dn = 'dotnet'
$repo = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $repo 'tests\TipCL.Tests\TipCL.Tests.csproj'
Push-Location $repo
try {
    & $dn build $proj --nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $testArgs = @('test', $proj, '--no-build')
    if ($Filter -ne '') { $testArgs += @('--filter', $Filter) }
    & $dn @testArgs
    exit $LASTEXITCODE
} finally { Pop-Location }
