# windos/tools/lib/BuildCommon.ps1 —— 构建/发布的公共实现
#
# 本文件不是入口脚本，只供 build-both.ps1 / package-wpf.ps1 dot-source：
#   . (Join-Path $PSScriptRoot 'lib\BuildCommon.ps1')
#
# 依据: DECISIONS.md D-14（标准构建防锁参数）、D-19（compact 红线 5,757,264 B）、D-18（dist 由监工重切）
# 坑依据: progress/WP-U.md —— premium 构建后紧接 csproj 增量构建会把 exe 顶高 +512 B（残留），
#         因此每次构建前删净 bin/obj 强制全量，验收以全量构建为准。

$TipCLWinRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)   # windos/
$TipCLSolution = Join-Path $TipCLWinRoot 'TipCL.sln'
$TipCLExePath = Join-Path $TipCLWinRoot 'src\TipCL\bin\Release\net48\TipCL.exe'
$TipCLDistDir = Join-Path $TipCLWinRoot 'dist'                          # D-18: 仓库内相对路径，不再硬编码盘符
$TipCLCompactLimit = 5757264                                            # D-19（5,707,264 + 50 KB）

function Invoke-TipCLBuildServerShutdown {
    # D-14: VBCSCompiler / 悬空 dotnet host 反复锁 obj（CS2012），先关掉所有 build server
    dotnet build-server shutdown | Out-Null
}

function Clear-TipCLBuildOutput {
    # bin/obj 全删，强制全量构建；src 与 tests 都清，避免陈旧引用产物混进来
    $removed = @()
    foreach ($root in @((Join-Path $TipCLWinRoot 'src'), (Join-Path $TipCLWinRoot 'tests'))) {
        if (-not (Test-Path $root)) { continue }
        $dirs = Get-ChildItem -Path $root -Directory -Recurse -Depth 3 -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -eq 'bin' -or $_.Name -eq 'obj' }
        foreach ($d in $dirs) {
            Remove-Item -LiteralPath $d.FullName -Recurse -Force -ErrorAction SilentlyContinue
            if (-not (Test-Path $d.FullName)) { $removed += $d.FullName }
        }
    }
    return $removed
}

function Invoke-TipCLBuild {
    param(
        [ValidateSet('compact', 'premium')]
        [string]$Flavor = 'compact'
    )

    Write-Host ("`n===== 构建 {0} =====" -f $Flavor) -ForegroundColor Cyan
    Invoke-TipCLBuildServerShutdown
    $cleaned = Clear-TipCLBuildOutput
    Write-Host ("已清理 {0} 个 bin/obj 目录" -f $cleaned.Count)

    # D-14 标准参数:
    #   -c Release                       — 交付配置
    #   -p:UseSharedCompilation=false    — 不用 VBCSCompiler 共享编译进程，杜绝其锁 obj（CS2012）
    #   -p:DebugType=none                — 不产出 pdb（D-14: 使 exe 再 -512 B）
    #   -p:DebugSymbols=false            — 不嵌调试符号，与上一条配套
    #   -m:1                             — 单进程构建，避免并行节点争抢同一 obj
    #   premium 额外 -p:Premium=true     — D-6/交接必读 2.5: 同一代码树 + 编译开关双 flavor
    $buildArgs = @('build', $TipCLSolution, '-c', 'Release',
        '-p:UseSharedCompilation=false', '-p:DebugType=none', '-p:DebugSymbols=false', '-m:1')
    if ($Flavor -eq 'premium') { $buildArgs += '-p:Premium=true' }

    # 遇 CS2012（并行代理同抢 obj）: shutdown + 等 10 秒重试，最多 3 次
    $attempt = 0
    while ($true) {
        $attempt++
        $output = & dotnet @buildArgs 2>&1
        $output | ForEach-Object { Write-Host $_ }
        $exitCode = $LASTEXITCODE
        $failed = ($exitCode -ne 0) -or ($output | Where-Object { $_ -match 'error\s+CS' })
        if (-not $failed) { break }
        if (($output -match 'CS2012') -and ($attempt -le 3)) {
            Write-Warning ("检测到 CS2012 文件锁（可能与并行构建冲突），shutdown 后等 10 秒重试（第 {0} 次）..." -f $attempt)
            Invoke-TipCLBuildServerShutdown
            Start-Sleep -Seconds 10
            [void](Clear-TipCLBuildOutput)
            continue
        }
        throw ("{0} 构建失败（dotnet 退出码 {1}，或输出里有 error CS）" -f $Flavor, $exitCode)
    }
    Write-Host ("{0} 构建: 0 错误（{1} 次尝试）" -f $Flavor, $attempt) -ForegroundColor Green

    if (-not (Test-Path -LiteralPath $TipCLExePath)) {
        throw ("构建成功但找不到 exe: {0}" -f $TipCLExePath)
    }
    $cfg = $TipCLExePath + '.config'
    Set-TipCLIntegrityMedium -Path @($TipCLExePath, $cfg)
    $bytes = (Get-Item -LiteralPath $TipCLExePath).Length
    Write-Host ("{0} exe: {1} B" -f $Flavor, $bytes)

    return [pscustomobject]@{
        Flavor   = $Flavor
        Exe      = $TipCLExePath
        Bytes    = [long]$bytes
        Attempts = $attempt
    }
}


function Set-TipCLIntegrityMedium {
    # 沙箱/Low 完整性检出里构建出来的文件会带 Low 强制标签，.NET Framework 的 shim 在
    # Low 进程里起不来 CLR（退出码 0x80131700），表现为「This application could not be started」。
    # 建完/复制完把标签提到 Medium；icacls 失败不致命，只提示。
    param([Parameter(Mandatory = $true)][string[]]$Path)
    foreach ($p in $Path) {
        if (-not (Test-Path -LiteralPath $p)) { continue }
        $out = & icacls $p /setintegritylevel M 2>&1
        if ($LASTEXITCODE -ne 0) {
            Write-Host ("[warn] 无法把完整性标签提到 Medium: {0}" -f $p) -ForegroundColor Yellow
        }
    }
}

function Test-CompactBudget {
    # D-19 体积门禁。只算数，不打印、不退出 —— 判定话术留给调用方（两边的汇总格式不同）
    param([Parameter(Mandatory = $true)][long]$Bytes)

    $delta = $Bytes - $TipCLCompactLimit
    $over = 0L
    $headroom = 0L
    if ($delta -gt 0) { $over = $delta } else { $headroom = -$delta }

    return [pscustomobject]@{
        Bytes    = $Bytes
        Limit    = $TipCLCompactLimit
        Ok       = ($delta -le 0)
        Over     = [long]$over
        Headroom = [long]$headroom
    }
}

function Publish-TipCLToDist {
    # 复制到 dist + 算 SHA256，并复核副本哈希（WP-S5 的教训：不能张冠李戴）
    param(
        [Parameter(Mandatory = $true)][string]$Exe,
        [Parameter(Mandatory = $true)][string]$Name,
        [string]$DistDir = $TipCLDistDir
    )

    New-Item -ItemType Directory -Force -Path $DistDir | Out-Null
    $dest = Join-Path $DistDir $Name
    $runtime = Join-Path $TipCLWinRoot '..\tools\package-runtime.py'
    $zip = [IO.Path]::ChangeExtension($dest, '.zip')
    & python -I $runtime $Exe --copy-to $DistDir --wpf-zip $zip | Out-Host
    if ($LASTEXITCODE -ne 0) { throw '官方规则打包失败' }
    Copy-Item -LiteralPath $Exe -Destination $dest -Force

    Set-TipCLIntegrityMedium -Path @($dest)

    $srcHash = (Get-FileHash -LiteralPath $Exe -Algorithm SHA256).Hash
    $dstHash = (Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash
    if ($srcHash -ne $dstHash) {
        throw ("dist 复制校验失败：副本 {0} != 源 {1}" -f $dstHash, $srcHash)
    }

    # 旁挂 .sha256（`<hash>  <文件名>`，sha256sum -c 可直接校验；无 BOM）
    $shaPath = $dest + '.sha256'
    $shaLine = ("{0}  {1}`n" -f $dstHash.ToLowerInvariant(), $Name)
    [IO.File]::WriteAllText($shaPath, $shaLine, (New-Object System.Text.UTF8Encoding($false)))

    return [pscustomobject]@{
        Path      = $dest
        Bytes     = [long](Get-Item -LiteralPath $dest).Length
        Sha256    = $dstHash.ToUpperInvariant()
        Sha256Path = $shaPath
    }
}
