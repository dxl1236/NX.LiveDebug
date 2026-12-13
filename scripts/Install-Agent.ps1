# Install-Agent.ps1
# 将编译好的 Agent 及依赖复制到目标部署目录。
# 用法:
#   .\Install-Agent.ps1
#   .\Install-Agent.ps1 -Source <bin目录> -Destination <部署目录>

param(
    [string]$Source = "",
    [string]$Destination = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($Source)) {
    $Source = Join-Path $RepoRoot "src\NX.LiveDebug.Agent\bin\Debug\net462"
}
if ([string]::IsNullOrWhiteSpace($Destination)) {
    $Destination = Join-Path $RepoRoot "Builds\Agent"
}

$files = @(
    "NX.LiveDebug.Agent.dll",
    "NX.LiveDebug.Agent.pdb",
    "NX.LiveDebug.Contracts.dll",
    "NX.LiveDebug.Contracts.pdb"
)

if (-not (Test-Path $Destination)) {
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
}

foreach ($file in $files) {
    $src = Join-Path $Source $file
    if (-not (Test-Path $src)) {
        throw "缺少源文件: $src（请先执行 dotnet build NX.LiveDebug.sln）"
    }
    Copy-Item -Path $src -Destination $Destination -Force
    Write-Host "已复制: $file"
}

Write-Host "Agent 已部署到: $Destination"
Write-Host "首次加载: 在 NX 中按 Ctrl+U，选择 $(Join-Path $Destination 'NX.LiveDebug.Agent.dll')"
