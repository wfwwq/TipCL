<#
.SYNOPSIS
  在非 ASCII 仓库路径（本机 D:\项目\...）上可靠地跑 windos 测试。

.DESCRIPTION
  与仓库根 tools/test.ps1 同一根因：检出目录被沙箱进程整棵标成 Low 完整性，
  vstest 在 VSTest 目标内部会重新复制一份 testhost.exe，它启动后读不了同目录下的
  runtimeconfig.json，报 `Cannot use file stream for [...]: Permission denied`
  （控制台把路径截成 [D:\）。

  可靠做法固定为两步：先 build，再显式删掉 testhost.exe，最后 `dotnet test --no-build`，
  vstest 于是回落 `dotnet exec testhost.dll`。ASCII 路径下这两步也完全正常，不需要分支判断。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File windos/tools/test.ps1
  powershell -ExecutionPolicy Bypass -File windos/tools/test.ps1 -Filter "FullyQualifiedName~TimeMachine"
#>
param(
    [string]$Filter = '',
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'

# $PSScriptRoot 在 -File 下是本脚本所在目录（windos\tools）；用 PSCommandPath 兜底。
$toolsDir = $PSScriptRoot
if (-not $toolsDir) { $toolsDir = Split-Path -Parent $PSCommandPath }
$winRoot = Split-Path -Parent $toolsDir
$proj = Join-Path $winRoot 'tests\TipCL.Tests\TipCL.Tests.csproj'
$outDir = Join-Path $winRoot ("tests\TipCL.Tests\bin\{0}\net8.0" -f $Configuration)

& dotnet build $proj --nologo -c $Configuration
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

foreach ($exe in @('testhost.exe', 'testhost.x86.exe')) {
    $p = Join-Path $outDir $exe
    if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force }
}

$testArgs = @('test', $proj, '--no-build', '-c', $Configuration)
if ($Filter -ne '') { $testArgs += @('--filter', $Filter) }
& dotnet @testArgs
exit $LASTEXITCODE
