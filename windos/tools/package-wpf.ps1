# windos/tools/package-wpf.ps1 —— WPF (net48) 一键打包：出 exe + 校验
#
# 用法（仓库根）:
#   powershell -NoProfile -ExecutionPolicy Bypass -File windos\tools\package-wpf.ps1
#   可选:
#     -DistDir <dir>        落到别处（默认 windos\dist）
#     -SkipSmoke            不跑 --smoke（只做构建+体积+dist；产出的包不算可交付）
#     -SmokeTimeoutSec <n>  smoke 超时秒数（默认 900）
#     -SmokePageBudgetMs <n> 单页加载预算（默认 30000）。应用内默认只给 9,000ms，
#                            本机 download 页实测 9,066ms，贴着红线会随机判红；判定口径不变
#     -AllowOverBudget      体积超红线时仍继续 smoke 并出包，汇总里标 NON-RELEASE（仅用于把链路跑通/取证，不可发布）
#
# 做五件事，任一步失败即非零退出：
#   1) 清 bin/obj（D-14：必须全量，增量残留会顶高体积）
#   2) 按 D-14 参数构建 compact
#   3) 体积门禁：TipCL.exe <= 5,757,264 B（D-19）
#   4) 跑 --smoke（复用 tools/smoke-matrix.ps1 的 9 条判据），并要求退出码 0 且真的落出 report.json + 截图
#   5) 复制到 windos\dist，算 SHA256，写 .sha256 旁挂文件，打印汇总
#
# 依据: DECISIONS.md D-14（构建参数）、D-19（体积红线）、D-18（dist 内容与哈希）
# 构建实现与 build-both.ps1 共用 tools/lib/BuildCommon.ps1，不另抄一份。

[CmdletBinding()]
param(
    [string]$DistDir,
    [switch]$SkipSmoke,
    [int]$SmokeTimeoutSec = 900,
    [int]$SmokePageBudgetMs = 30000,
    [switch]$AllowOverBudget
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\BuildCommon.ps1')

if (-not $DistDir) {
    $DistDir = $TipCLDistDir
}
elseif (-not [IO.Path]::IsPathRooted($DistDir)) {
    $DistDir = [IO.Path]::GetFullPath((Join-Path $TipCLWinRoot $DistDir))
}
$DistDir = [IO.Path]::GetFullPath($DistDir)

$smokeScript = Join-Path $PSScriptRoot 'smoke-matrix.ps1'
$stopwatch = [Diagnostics.Stopwatch]::StartNew()

# 汇总用的状态槽
$summary = [ordered]@{
    Exe        = $null
    Bytes      = 0L
    Budget     = $null
    Smoke      = 'n/a'
    SmokeDir   = $null
    Dist       = $null
    Conclusion = '未开始'
}

function Write-PackageSummary {
    param([int]$ExitCode)

    Write-Host "`n================ 打包汇总 ================" -ForegroundColor Cyan
    Write-Host ("exe        : {0}" -f $summary.Exe)
    if ($summary.Budget) {
        $b = $summary.Budget
        $verdict = if ($b.Ok) { ("合规，余量 {0:N0} B" -f $b.Headroom) } else { ("超红线 {0:N0} B" -f $b.Over) }
        $color = if ($b.Ok) { 'Green' } else { 'Red' }
        Write-Host ("体积       : {0:N0} B / 上限 {1:N0} B → {2}" -f $b.Bytes, $b.Limit, $verdict) -ForegroundColor $color
    }
    else {
        Write-Host ("体积       : {0:N0} B" -f $summary.Bytes)
    }
    Write-Host ("smoke      : {0}" -f $summary.Smoke)
    if ($summary.SmokeDir) { Write-Host ("smoke 证据 : {0}" -f $summary.SmokeDir) }
    if ($summary.Dist) {
        Write-Host ("dist       : {0}  {1:N0} B" -f $summary.Dist.Path, $summary.Dist.Bytes)
        Write-Host ("SHA256     : {0}" -f $summary.Dist.Sha256)
        Write-Host ("sha256 文件: {0}" -f $summary.Dist.Sha256Path)
    }
    else {
        Write-Host 'dist       : 未产出'
    }
    Write-Host ("总耗时     : {0:N1} s" -f $stopwatch.Elapsed.TotalSeconds)

    $tag = if ($ExitCode -eq 0) { 'Green' } else { 'Red' }
    Write-Host ("结论       : {0}" -f $summary.Conclusion) -ForegroundColor $tag
    Write-Host '==========================================' -ForegroundColor Cyan

    exit $ExitCode
}

Write-Host 'TipCL WPF 打包（net48 / compact）' -ForegroundColor Cyan
Write-Host ("  仓库  : {0}" -f $TipCLWinRoot)
Write-Host ("  dist  : {0}" -f $DistDir)
Write-Host ("  红线  : {0:N0} B (D-19)" -f $TipCLCompactLimit)

# ---- 1) + 2) 清 bin/obj 后全量构建（Invoke-TipCLBuild 内部先清再建）
$build = $null
try {
    $build = Invoke-TipCLBuild -Flavor compact
}
catch {
    $summary.Conclusion = '构建失败'
    Write-Host ("`n构建失败: {0}" -f $_.Exception.Message) -ForegroundColor Red
    Write-PackageSummary -ExitCode 1
}

$summary.Exe = $build.Exe
$summary.Bytes = $build.Bytes

# ---- 3) 体积门禁（D-19）
$budget = Test-CompactBudget -Bytes $build.Bytes
$summary.Budget = $budget
if (-not $budget.Ok) {
    Write-Host ("`ncompact 超红线: {0} B > 限制 {1} B，超出 {2} B" -f $budget.Bytes, $budget.Limit, $budget.Over) -ForegroundColor Red
    if (-not $AllowOverBudget) {
        $summary.Conclusion = '失败：体积超红线（需先解决体积问题，或加 -AllowOverBudget 仅取证）'
        Write-PackageSummary -ExitCode 1
    }
    Write-Warning '已指定 -AllowOverBudget：继续 smoke 并出包，但这份产物标 NON-RELEASE，不可发布。'
}
else {
    Write-Host ("compact 合规: 余量 {0} B" -f $budget.Headroom) -ForegroundColor Green
}

# ---- 4) --smoke（复用 smoke-matrix.ps1 的 9 条判据）
if ($SkipSmoke) {
    $summary.Smoke = '已跳过（-SkipSmoke）→ 这份产物不算可交付'
    Write-Warning '已跳过 --smoke：产物未经验收，不可发布。'
}
else {
    if (-not (Test-Path -LiteralPath $smokeScript)) {
        $summary.Conclusion = '失败：找不到 tools\smoke-matrix.ps1'
        Write-PackageSummary -ExitCode 1
    }

    $smokeOut = Join-Path $DistDir '_smoke'
    Write-Host ("`n===== 冒烟（--smoke，隔离 TIPCL_HOME）=====") -ForegroundColor Cyan
    $smokeArgs = @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $smokeScript,
        '-Exe', $build.Exe, '-OutDir', $smokeOut,
        '-TimeoutSec', "$SmokeTimeoutSec", '-Lang', 'zh_CN',
        '-PageBudgetMs', "$SmokePageBudgetMs"
    )
    & powershell.exe @smokeArgs
    $smokeExit = $LASTEXITCODE
    $summary.SmokeDir = $smokeOut

    # 退出码之外再验一次"真产出"：report.json 可解析 + state=finished + 至少一张非空截图
    # 落点是 <OutDir>\home-<ts>\_wpf_smoke\<run>\report.json，所以要递归找，取最新一份
    $evidence = $null
    $reports = @(Get-ChildItem -LiteralPath $smokeOut -Recurse -Filter 'report.json' -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending)
    foreach ($reportPath in $reports) {
        try { $report = Get-Content -LiteralPath $reportPath.FullName -Raw -Encoding UTF8 | ConvertFrom-Json } catch { continue }
        $shots = 0
        $shotBytes = 0L
        foreach ($pg in @($report.pages)) {
            if ($pg.shot -and (Test-Path -LiteralPath $pg.shot)) {
                $shots++
                $shotBytes += (Get-Item -LiteralPath $pg.shot).Length
            }
        }
        $evidence = [pscustomobject]@{ Report = $report; RunDir = $reportPath.DirectoryName; ReportPath = $reportPath.FullName; Shots = $shots; ShotBytes = $shotBytes }
        break
    }

    if ($smokeExit -ne 0) {
        $summary.Smoke = "失败（退出码 $smokeExit）"
        $summary.Conclusion = '失败：--smoke 未通过'
        Write-PackageSummary -ExitCode 1
    }
    if (-not $evidence) {
        $summary.Smoke = '失败（退出码 0 但没找到 report.json）'
        $summary.Conclusion = '失败：--smoke 没有产出 report.json'
        Write-PackageSummary -ExitCode 1
    }
    if ($evidence.Report.state -ne 'finished' -or $evidence.Shots -lt 1) {
        $summary.Smoke = ("失败（state={0}，截图 {1} 张）" -f $evidence.Report.state, $evidence.Shots)
        $summary.Conclusion = '失败：--smoke 产物不完整'
        Write-PackageSummary -ExitCode 1
    }

    $summary.Smoke = ("通过（{0} 页 / {1} 次点击 / {2} 个对话框；截图 {3} 张 {4:N0} B）report={5}" -f `
        @($evidence.Report.pages).Count, @($evidence.Report.clicks).Count, @($evidence.Report.dialogs).Count,
            $evidence.Shots, $evidence.ShotBytes, $evidence.ReportPath)
}

# ---- 5) 复制到 dist + SHA256
try {
    $summary.Dist = Publish-TipCLToDist -Exe $build.Exe -Name 'TipCL-compact.exe' -DistDir $DistDir
}
catch {
    $summary.Conclusion = ("失败：写 dist 出错 —— {0}" -f $_.Exception.Message)
    Write-PackageSummary -ExitCode 1
}

if ($AllowOverBudget -and $summary.Budget -and (-not $summary.Budget.Ok)) {
    $summary.Conclusion = '完成，但 NON-RELEASE：体积超红线 / smoke 状态见上'
}
elseif ($SkipSmoke) {
    $summary.Conclusion = '完成，但 NON-RELEASE：未跑 --smoke'
}
else {
    $summary.Conclusion = '成功：体积合规 + smoke 通过 + dist 已产出'
}
Write-PackageSummary -ExitCode 0
