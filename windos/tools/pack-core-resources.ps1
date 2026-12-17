# pack-core-resources.ps1 —— 把模型规则与 Node 宿主脚本确定性 gzip 成同目录同名 .gz
#
# 用法(仓库根或任意位置均可):
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\pack-core-resources.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\pack-core-resources.ps1 -Check
#
# 词表与 SDK 声明由 csproj 在构建期从源码生成，不在源码目录写 .gz。
#
# 确定性:固定 gzip level 9 且不写 mtime/.NET GZipStream 只写 MTIME=0,同一输入必得同一字节,
# 所以重复运行不会产生 diff。
# -Check:只校验不写盘,发现 .gz 与源不一致(缺失或内容过期)时 exit 1 —— 供构建前守卫使用。

[CmdletBinding()]
param(
    [switch]$Check,
    [string]$Repo
)

$ErrorActionPreference = 'Stop'

if (-not $Repo) {
    $Repo = Split-Path -Parent $PSScriptRoot
}
$resRoot = Join-Path $Repo 'src\TipCL\Resources'
if (-not (Test-Path $resRoot)) { throw "未找到资源根: $resRoot" }

# 与 csproj 里仍使用离线 gzip 的资源一一对应。
$groups = @('ai\model_rules.json')
$phRoot = Join-Path $resRoot 'plugin-host'
foreach ($f in (Get-ChildItem $phRoot -Recurse -File | Sort-Object FullName)) {
    # 只打包 csproj 的脚本通配项；SDK 声明由构建生成，不在源码目录写 .gz。
    if ($f.Extension -notin '.mjs', '.js') { continue }
    $groups += ('plugin-host\' + $f.FullName.Substring($phRoot.Length + 1))
}

function Compress-Gzip {
    param([byte[]]$Bytes)
    $ms = New-Object System.IO.MemoryStream
    # leaveOpen:$true 以便随后取 ToArray()
    $gz = New-Object System.IO.Compression.GZipStream($ms, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    try {
        $gz.Write($Bytes, 0, $Bytes.Length)
    } finally {
        $gz.Dispose()
    }
    return $ms.ToArray()
}

$stale = New-Object System.Collections.Generic.List[string]
$raw = 0; $packed = 0

foreach ($rel in $groups) {
    $src = Join-Path $resRoot $rel
    if (-not (Test-Path $src)) { throw "缺少源文件: $src" }
    $dst = "$src.gz"
    $srcBytes = [System.IO.File]::ReadAllBytes($src)
    $newBytes = Compress-Gzip -Bytes $srcBytes

    $raw += $srcBytes.Length
    $packed += $newBytes.Length

    $isCurrent = $false
    if (Test-Path $dst) {
        $old = [System.IO.File]::ReadAllBytes($dst)
        if ($old.Length -eq $newBytes.Length) {
            $same = $true
            for ($i = 0; $i -lt $old.Length; $i++) { if ($old[$i] -ne $newBytes[$i]) { $same = $false; break } }
            $isCurrent = $same
        }
    }

    if ($isCurrent) {
        Write-Host ("  ok   {0}  {1} -> {2} B" -f $rel, $srcBytes.Length, $newBytes.Length)
    } else {
        if ($Check) {
            $stale.Add($rel)
            Write-Host ("  STALE {0}" -f $rel) -ForegroundColor Red
        } else {
            [System.IO.File]::WriteAllBytes($dst, $newBytes)
            Write-Host ("  pack {0}  {1} -> {2} B" -f $rel, $srcBytes.Length, $newBytes.Length)
        }
    }
}

Write-Host ("`n源 {0} B / 压缩后 {1} B / 可省 {2} B" -f $raw, $packed, ($raw - $packed))

if ($Check -and $stale.Count -gt 0) {
    Write-Error ("以下 .gz 缺失或已过期,请先运行 tools/pack-core-resources.ps1 : " + ($stale -join ', '))
    exit 1
}
Write-Host '完成。'
