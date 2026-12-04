# tools/build-both.ps1 — TipCL compact / premium 一键双版构建脚本（WP-S1）
# 用法:
#   .\tools\build-both.ps1              # 默认 -Both: 先 compact 后 premium
#   .\tools\build-both.ps1 -Premium     # 只构 premium
#   .\tools\build-both.ps1 -Compact     # 只构 compact
#   .\tools\build-both.ps1 -Both -Dist  # 构建后复制到 windos\dist\ 并输出 SHA256（dist 正式重切由监工做，默认不开）
#
# 依据: DECISIONS.md D-14（标准构建防锁参数）、D-19（compact 红线 5,757,264 B）、D-18（dist 由监工统一重切）
# 实现: 构建/清理/dist 逻辑在 tools/lib/BuildCommon.ps1，本脚本与 tools/package-wpf.ps1 共用同一份。

[CmdletBinding()]
param(
    [switch]$Premium,
    [switch]$Compact,
    [switch]$Both,
    [switch]$Dist
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\BuildCommon.ps1')
Set-Location $TipCLWinRoot

# 决定要构建哪些 flavor
$flavors = @()
if ($Both -or (-not $Premium -and -not $Compact)) { $flavors = @('compact', 'premium') }
elseif ($Premium) { $flavors = @('premium') }
else { $flavors = @('compact') }

$results = @()
foreach ($f in $flavors) {
    try {
        $r = Invoke-TipCLBuild -Flavor $f
    }
    catch {
        Write-Error $_.Exception.Message
        exit 1
    }

    if ($f -eq 'compact') {
        # D-19: compact 红线 5,757,264 B，超限即失败（premium 只记录不设限）
        $budget = Test-CompactBudget -Bytes $r.Bytes
        if (-not $budget.Ok) {
            Write-Error ("compact 超红线: {0} B > 限制 {1} B，超出 {2} B" -f $budget.Bytes, $budget.Limit, $budget.Over)
            exit 1
        }
        Write-Host ("compact 合规: 余量 {0} B" -f $budget.Headroom) -ForegroundColor Green
    }

    # -Dist 修复（WP-S5）: premium 后构建会覆盖 bin，必须在此处（每个 flavor 构建完立即）
    # 复制并算哈希，不能等全部构建完再统一复制（否则 compact 副本错拿 premium）
    $published = $null
    if ($Dist) {
        $published = Publish-TipCLToDist -Exe $r.Exe -Name ("TipCL-{0}.exe" -f $f)
        Write-Host ("dist: {0}  {1} B  SHA256 {2}" -f $published.Path, $published.Bytes, $published.Sha256) -ForegroundColor Green
    }

    $results += [pscustomobject]@{ Name = $f; Exe = $r.Exe; Bytes = $r.Bytes; Dist = $published }
}

Write-Host "`n===== 汇总 =====" -ForegroundColor Cyan
foreach ($r in $results) {
    Write-Host ("{0,-8} {1,12} B  {2}" -f $r.Name, $r.Bytes, $r.Exe)
}

if ($Dist) {
    # D-18: dist 正式重切由监工统一做；本开关复制+哈希已在各 flavor 构建完立即完成（WP-S5 修复）
    # 此处只汇总复核 dist 文件实际哈希，防止再出张冠李戴
    foreach ($r in $results) {
        $sha = (Get-FileHash -LiteralPath $r.Dist.Path -Algorithm SHA256).Hash
        Write-Host ("dist 复核: {0}  SHA256 {1}" -f $r.Dist.Path, $sha)
    }
}

Write-Host "`n全部完成。" -ForegroundColor Green
exit 0
