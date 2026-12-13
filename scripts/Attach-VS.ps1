# Attach-VS.ps1
# 附加 Visual Studio 调试器到运行中的 NX (ugraf.exe) 进程。
#
# 策略：
#   1) 列出 NX 进程；
#   2) 若指定 -TargetPid，尝试通过 ROT 中已运行的 VS 实例(DTE)自动附加；
#   3) 自动附加失败或未指定 TargetPid 时，给出精确的手动附加步骤与 devenv 路径。
#
# 用法:
#   .\Attach-VS.ps1                       # 列出 NX 进程 + 手动步骤
#   .\Attach-VS.ps1 -TargetPid 30584            # 尝试自动附加到指定 PID
#   .\Attach-VS.ps1 -TargetPid 30584 -LaunchVs  # 若无运行中的 VS，先启动再附加

param(
    [int]$TargetPid = 0,
    [switch]$LaunchVs
)

$ErrorActionPreference = "Stop"

function Get-NxProcesses {
    return @(Get-Process -Name ugraf -ErrorAction SilentlyContinue)
}

function Get-VsWhere {
    $pf86 = [Environment]::GetEnvironmentVariable("ProgramFiles(x86)")
    $pf = [Environment]::GetEnvironmentVariable("ProgramFiles")
    $candidates = @(
        (Join-Path $pf86 "Microsoft Visual Studio\Installer\vswhere.exe"),
        (Join-Path $pf "Microsoft Visual Studio\Installer\vswhere.exe")
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) { return $c }
    }
    return $null
}

function Get-DevEnvPath {
    $vswhere = Get-VsWhere
    if ($vswhere) {
        $p = & $vswhere -latest -property productPath 2>$null
        if ($p -and (Test-Path $p)) { return $p.Trim() }
    }
    # 回退：常见安装位置
    $fallback = @(
        "D:\Program Files\Microsoft Visual Studio\Visual Studio2022\Common7\IDE\devenv.exe",
        "$env:ProgramFiles\Microsoft Visual Studio\2022\Community\Common7\IDE\devenv.exe",
        "$env:ProgramFiles\Microsoft Visual Studio\2022\Professional\Common7\IDE\devenv.exe"
    )
    foreach ($f in $fallback) {
        if (Test-Path $f) { return $f }
    }
    return $null
}

$nx = Get-NxProcesses
if (-not $nx -or $nx.Count -eq 0) {
    Write-Host "当前没有运行中的 NX (ugraf.exe) 进程。"
    exit 0
}

Write-Host "运行中的 NX 进程:"
$nx | Select-Object Id, ProcessName, Path | Format-Table -AutoSize | Out-Host

$devenv = Get-DevEnvPath
if ($devenv) { Write-Host "Visual Studio: $devenv" }

# 未指定 Pid：只给手动步骤。
if ($TargetPid -le 0) {
    Write-Host "`n未指定 -TargetPid。手动附加步骤:"
    Write-Host "  1. 在 Visual Studio 中: 调试 -> 附加到进程"
    Write-Host "  2. 选择上表中目标 ugraf.exe (按 PID 区分多实例)"
    Write-Host "  3. 附加后设置断点，然后在 Codex 中触发 exec/verify"
    Write-Host "  4. 确保 DLL 与 PDB 来自同一次构建（见 Builds 目录）"
    if ($devenv) { Write-Host "`n启动 VS: & '$devenv'" }
    exit 0
}

# 校验 Pid 是否为 NX 进程。
$target = $nx | Where-Object { $_.Id -eq $TargetPid }
if (-not $target) {
    Write-Host "PID $TargetPid 不是运行中的 ugraf.exe 进程。" -ForegroundColor Yellow
    exit 2
}

# 尝试通过 ROT 获取已运行的 VS DTE 实例并附加。
$attached = $false
try {
    $dte = [Runtime.InteropServices.Marshal]::GetActiveObject("VisualStudio.DTE")
    if ($dte) {
        $processes = $dte.Debugger.LocalProcesses
        foreach ($proc in $processes) {
            if ($proc.ProcessID -eq $TargetPid) {
                $proc.Attach()
                $attached = $true
                Write-Host "已通过 DTE 自动附加到 NX 进程 PID=$TargetPid。" -ForegroundColor Green
                break
            }
        }
        if (-not $attached) {
            Write-Host "DTE 已连接，但进程列表中未找到 PID=$TargetPid。" -ForegroundColor Yellow
        }
    }
} catch {
    Write-Host "DTE 自动附加不可用: $($_.Exception.Message)" -ForegroundColor Yellow
}

# 自动附加失败且要求启动 VS：启动 VS（不自动附加，需用户在 VS 内操作）。
if (-not $attached -and $LaunchVs -and $devenv) {
    Write-Host "启动 Visual Studio（启动后请手动附加到 PID=$TargetPid）..."
    Start-Process -FilePath $devenv
}

if (-not $attached) {
    Write-Host "`n自动附加未成功。请手动附加:"
    Write-Host "  Visual Studio -> 调试 -> 附加到进程 -> 选择 ugraf.exe PID=$TargetPid"
    Write-Host "  目标进程路径: $($target.Path)"
    if ($devenv) { Write-Host "  VS 路径: $devenv" }
    exit 3
}
