# Launch-NX.ps1
# 启动一个独立 NX 实例（用于隔离的自动化测试），并等待 Agent 上线验证。
#
# 用法:
#   .\Launch-NX.ps1                        # 启动 + 列出进程
#   .\Launch-NX.ps1 -WaitAgent             # 启动后轮询 probe 直到 Agent 在线或超时
#   .\Launch-NX.ps1 -HostDll <path>
#
# 注意：NX 12.0.2 的 Startup 自动加载 Agent 需实机核实 Custom Directory 配置。
# 当前已验证的加载方式仍是：NX 启动后按 Ctrl+U 选择 Builds\Agent\NX.LiveDebug.Agent.dll。
# 本脚本不臆造 Startup 环境变量格式。

param(
    [string]$HostDll = "",
    [switch]$WaitAgent,
    [int]$TimeoutSec = 120
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($HostDll)) {
    $HostDll = Join-Path $RepoRoot "src\NX.LiveDebug.Host\bin\Debug\net8.0-windows\NX.LiveDebug.Host.dll"
}

if (-not (Test-Path $HostDll)) {
    throw "找不到 Host 程序: $HostDll，请先执行 dotnet build NX.LiveDebug.sln"
}

Write-Host "=== 本机 NX 安装 ==="
dotnet $HostDll detect

Write-Host "`n=== 启动前 NX 进程 ==="
dotnet $HostDll list

Write-Host "`n=== 启动独立 NX 实例 ==="
$launchOutput = dotnet $HostDll launch 2>&1
$launchOutput | ForEach-Object { Write-Host $_ }

# 从输出中解析新 PID（launch 输出为 NxProcessInfo JSON，含 "pid": 数字）。
$newPid = 0
foreach ($line in $launchOutput) {
    if ($line -match '"pid"\s*:\s*(\d+)') {
        $newPid = [int]$Matches[1]
        break
    }
}

if ($newPid -le 0) {
    Write-Host "未能解析新 NX 进程 PID，请手动运行 dotnet $HostDll list 查看。" -ForegroundColor Yellow
    exit 0
}

Write-Host "`n新 NX 进程 PID = $newPid"
Write-Host "请在该实例中按 Ctrl+U 加载: $(Join-Path $RepoRoot 'Builds\Agent\NX.LiveDebug.Agent.dll')"
Write-Host "（首次加载必须人工操作；Agent 在线后测试插件由 Agent 进程内自动加载）"

if (-not $WaitAgent) {
    exit 0
}

Write-Host "`n=== 等待 Agent 上线（最长 $TimeoutSec 秒）==="
$deadline = (Get-Date).AddSeconds($TimeoutSec)
$successPattern = 'success.{0,20}true'
while ((Get-Date) -lt $deadline) {
    $probe = dotnet $HostDll probe $newPid 2>&1 | Out-String
    if ($probe -match $successPattern) {
        Write-Host "Agent 已在线 (PID=$newPid)。" -ForegroundColor Green
        dotnet $HostDll status $newPid
        exit 0
    }
    Write-Host "等待 Agent... (Ctrl+U 加载 Agent DLL 后会自动上线)"
    Start-Sleep -Seconds 3
}

Write-Host "超时：Agent 未上线。请确认已在 PID=$newPid 实例中 Ctrl+U 加载 Agent DLL。" -ForegroundColor Yellow
exit 2
