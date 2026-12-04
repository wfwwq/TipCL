# 时光机真机验收的入口：构建并运行 windos/tools/tm-accept（net48 控制台，引用 WPF 版 TipCL）。
# 原存档默认是 C:\Users\Administrator\.capy\work\tm-lz4\saves\tm3（只读），副本写到 -Instance 下。
param(
    [string]$Command = "run",
    [string]$Save = "C:\Users\Administrator\.capy\work\tm-lz4\saves\tm3",
    [string]$Instance = "$env:USERPROFILE\.capy\work\tm-accept",
    [string]$Configuration = "Release",
    [switch]$NoBuild,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Rest
)

$ErrorActionPreference = "Stop"
$proj = Join-Path $PSScriptRoot "tm-accept\TmAccept.csproj"
$exe = Join-Path $PSScriptRoot "tm-accept\bin\$Configuration\net48\TmAccept.exe"

if (-not $NoBuild) {
    dotnet build $proj -c $Configuration -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false -m:1
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if (-not (Test-Path $exe)) { throw "找不到 $exe（先不加 -NoBuild 跑一次）" }

& $exe $Command --save $Save --instance $Instance @Rest
exit $LASTEXITCODE
