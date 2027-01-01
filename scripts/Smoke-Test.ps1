# Smoke-Test.ps1
# NX.LiveDebug 一键真机自检（只读为默认；-WriteTest 才做"创建块 -> 断言 -> undo 恢复"写测试）。
#
# 用法:
#   .\Smoke-Test.ps1                 # 自动发现唯一 NX 实例，执行只读自检
#   .\Smoke-Test.ps1 -NxPid 14080    # 指定 NX 进程 PID
#   .\Smoke-Test.ps1 -WriteTest      # 额外执行建模写测试（先设可见撤销标记，结束 undo 并核对基线）
#   .\Smoke-Test.ps1 -HostDll <path> # 指定 Host DLL 路径（默认 Debug 输出）
#
# 退出码: 0 全部通过；1 有检查失败；2 未找到在线 Agent；3 Host 构建失败/参数错误
#
# 前置: NX 12 已启动并在其中 Ctrl+U 加载了 Agent（或通过 Startup 自动加载）。

param(
    [int]$NxPid = 0,
    [string]$HostDll = "",
    [switch]$WriteTest
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($HostDll)) {
    $HostDll = Join-Path $RepoRoot "src\NX.LiveDebug.Host\bin\Debug\net8.0-windows\NX.LiveDebug.Host.dll"
    if (-not (Test-Path -LiteralPath $HostDll)) {
        $release = Join-Path $RepoRoot "src\NX.LiveDebug.Host\bin\Release\net8.0-windows\NX.LiveDebug.Host.dll"
        if (Test-Path -LiteralPath $release) { $HostDll = $release }
    }
} elseif (-not (Test-Path -LiteralPath $HostDll)) {
    Write-Host "指定的 HostDll 不存在: $HostDll" -ForegroundColor Red
    exit 3
}

if (-not (Test-Path -LiteralPath $HostDll)) {
    Write-Host "未找到 Host 产物，尝试编译 NX.LiveDebug.Host ..."
    $hostProj = Join-Path $RepoRoot "src\NX.LiveDebug.Host\NX.LiveDebug.Host.csproj"
    & dotnet build $hostProj -c Debug --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $HostDll)) {
        Write-Host "Host 编译失败，请手工执行: dotnet build $hostProj" -ForegroundColor Red
        exit 3
    }
}

$script:Passed = 0
$script:Failed = 0
$script:FailureDetails = @()

function Add-Result {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) {
        $script:Passed++
        Write-Host ("  [PASS] {0} - {1}" -f $Name, $Detail) -ForegroundColor Green
    } else {
        $script:Failed++
        $script:FailureDetails += ("{0}: {1}" -f $Name, $Detail)
        Write-Host ("  [FAIL] {0} - {1}" -f $Name, $Detail) -ForegroundColor Red
    }
}

function Invoke-HostJson {
    param([string[]]$HostArgs)
    $raw = & dotnet $HostDll @HostArgs 2>$null
    if ($null -eq $raw) { return $null }
    $text = ($raw | Out-String).Trim()
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    try {
        return ($text | ConvertFrom-Json)
    } catch {
        return $null
    }
}

$SnapshotFields = @("partName", "partFullPath", "bodyCount", "solidBodyCount", "sheetBodyCount", "featureCount", "objectCount")

function Get-Snapshot {
    param($PartResponse)
    if ($null -eq $PartResponse) { return $null }
    if ($PartResponse.success -ne $true) { return $null }
    if ($null -eq $PartResponse.data) { return $null }
    return $PartResponse.data.snapshot
}

function Compare-Snapshot {
    param($Expected, $Actual)
    $diffs = @()
    if ($null -eq $Expected -or $null -eq $Actual) { return @("snapshot-missing") }
    foreach ($f in $SnapshotFields) {
        $a = $Expected.$f
        $b = $Actual.$f
        if ("$a" -ne "$b") { $diffs += ("{0}:{1}->{2}" -f $f, $a, $b) }
    }
    return $diffs
}

function Format-Snapshot {
    param($Snap)
    if ($null -eq $Snap) { return "<null>" }
    return ("part={0} body={1} solid={2} sheet={3} feature={4} object={5}" -f `
        $Snap.partName, $Snap.bodyCount, $Snap.solidBodyCount, $Snap.sheetBodyCount, $Snap.featureCount, $Snap.objectCount)
}

# ---------- 1. 定位在线 Agent ----------
Write-Host "=== NX.LiveDebug Smoke Test ==="

if ($NxPid -le 0) {
    $pipePids = @()
    try {
        $pipePids = Get-ChildItem -Path '\\.\pipe\' -ErrorAction SilentlyContinue |
            ForEach-Object { if ($_.Name -match '^NX\.LiveDebug\.(\d+)$') { [int]$Matches[1] } } |
            Sort-Object -Unique
    } catch { }

    if ($pipePids.Count -eq 0) {
        Write-Host "未发现 NX.LiveDebug.* 命名管道：请先在 NX 中 Ctrl+U 加载 Agent DLL（见 docs/INSTALLATION.md）。" -ForegroundColor Red
        exit 2
    }
    if ($pipePids.Count -gt 1) {
        Write-Host ("发现多个 Agent 管道，请用 -NxPid 指定: {0}" -f ($pipePids -join ", ")) -ForegroundColor Yellow
        exit 2
    }
    $NxPid = $pipePids[0]
}

Write-Host "目标 NX PID: $NxPid"
Write-Host "Host: $HostDll"
if ($WriteTest) {
    Write-Host "模式: 只读 + 写测试（-WriteTest；会创建临时块并 undo，请确认当前部件可撤销）" -ForegroundColor Yellow
} else {
    Write-Host "模式: 只读（不修改模型）"
}
Write-Host ""

# ---------- 2. probe / runtime / 基线快照 ----------
$probe = Invoke-HostJson @("probe", "$NxPid")
$probeOk = ($null -ne $probe) -and ($probe.success -eq $true)
Add-Result "probe" $probeOk ("message=" + $(if ($probeOk) { $probe.data.message } else { "<无响应>" }))
if (-not $probeOk) {
    Write-Host "Agent 未响应，终止自检。" -ForegroundColor Red
    exit 2
}

$runtime = Invoke-HostJson @("runtime", "$NxPid")
$runtimeMsg = ""
if ($null -ne $runtime -and $runtime.success -eq $true) { $runtimeMsg = [string]$runtime.data.message }
$runtimeOk = ($runtimeMsg -match 'activeClients=\d+') -and ($runtimeMsg -match 'cancellationRequested=False')
Add-Result "runtime" $runtimeOk ("message=" + $(if ($runtimeMsg) { $runtimeMsg } else { "<空>" }))

$partResp = Invoke-HostJson @("part", "$NxPid")
$base = Get-Snapshot $partResp
Add-Result "baseline-part" ($null -ne $base) (Format-Snapshot $base)
if ($null -eq $base) {
    Write-Host "无法读取部件快照，终止自检。" -ForegroundColor Red
    exit 1
}

# ---------- 3. run-source 只读源码 ----------
$probeSource = @'
using System;
using NXOpen;
using NX.LiveDebug.Contracts;
public class SmokeProbe
{
    public static string Run(string ctx)
    {
        Session s = Session.GetSession();
        Part p = s.Parts.Work;
        int bodies = p == null ? -1 : p.Bodies.ToArray().Length;
        int features = p == null ? -1 : p.Features.ToArray().Length;
        AgentTrace.Emit("smoke", "run_source ok",
            "part", p == null ? "<null>" : p.Leaf,
            "bodies", bodies.ToString(),
            "features", features.ToString());
        return "SMOKE_OK part=" + (p == null ? "<null>" : p.Leaf) + " bodies=" + bodies + " features=" + features;
    }
}
'@

$tmpProbe = Join-Path $env:TEMP ("NXLiveDebug_SmokeProbe_" + [Guid]::NewGuid().ToString("N") + ".cs")
[System.IO.File]::WriteAllText($tmpProbe, $probeSource, (New-Object System.Text.UTF8Encoding($false)))

try {
    $rs = Invoke-HostJson @("run-source", "$NxPid", $tmpProbe, "SmokeProbe", "Run", "{}")
    $rsOk = ($null -ne $rs) -and ($rs.success -eq $true)
    $rv = ""
    $traceCount = 0
    $onMain = $false
    $traceHasSmoke = $false
    if ($rsOk) {
        $rv = [string]$rs.data.result.returnValue
        $trace = @($rs.data.trace)
        $traceCount = $trace.Count
        $onMain = [bool]$rs.data.result.executedOnMainThread
        foreach ($t in $trace) { if ($t.message -eq "run_source ok") { $traceHasSmoke = $true } }
    }
    $rvOk = $rsOk -and ($rv -like "SMOKE_OK*")
    if ($rvOk -and $base.partName) {
        $expectedTail = ("part={0} bodies={1} features={2}" -f $base.partName, $base.bodyCount, $base.featureCount)
        $rvOk = $rv -like ("*" + $expectedTail + "*")
    }
    Add-Result "run-source(read-only)" $rvOk ("returnValue=" + $(if ($rv) { $rv } else { "<空>" }))
    Add-Result "run-source(main-thread)" $onMain ("executedOnMainThread=" + $onMain)
    Add-Result "run-source(trace)" ($traceCount -ge 1 -and $traceHasSmoke) ("traceEvents=$traceCount hasSmokeEvent=$traceHasSmoke")
} finally {
    if (Test-Path -LiteralPath $tmpProbe) { Remove-Item -LiteralPath $tmpProbe -Force -ErrorAction SilentlyContinue }
}

# ---------- 4. 只读后模型必须与基线一致 ----------
$partAfterRead = Invoke-HostJson @("part", "$NxPid")
$afterRead = Get-Snapshot $partAfterRead
$readDiffs = Compare-Snapshot $base $afterRead
Add-Result "model-unchanged(read)" ($readDiffs.Count -eq 0) ($(if ($readDiffs.Count -eq 0) { Format-Snapshot $afterRead } else { "差异: " + ($readDiffs -join "; ") }))

# ---------- 5. 日志落盘校验 ----------
$logs = Invoke-HostJson @("logs", "$NxPid")
$logText = ""
if ($null -ne $logs -and $logs.success -eq $true) { $logText = [string]$logs.data.message }
$logOk = ($logText.Length -gt 0) -and ($logText -match 'run_source ok')
Add-Result "logs" $logOk ("logLength=" + $logText.Length + " hasTraceLine=" + ($logText -match 'run_source ok'))

# ---------- 6. 可选：写测试 + undo 恢复 ----------
if ($WriteTest) {
    Write-Host ""
    Write-Host "--- 写测试（SetUndoMark -> 创建块 -> 断言 -> undo） ---"

    if ([string]::IsNullOrEmpty([string]$base.partName)) {
        Add-Result "write-test" $false "当前没有工作部件，无法执行写测试"
    } else {
        $writeSource = @'
using System;
using NXOpen;
using NXOpen.Features;
using NX.LiveDebug.Contracts;
public class SmokeWrite
{
    public static string Run(string ctx)
    {
        Session s = Session.GetSession();
        Part p = s.Parts.Work;
        if (p == null) return "SMOKE_WRITE no_work_part";
        int featuresBefore = p.Features.ToArray().Length;
        int bodiesBefore = p.Bodies.ToArray().Length;
        s.SetUndoMark(Session.MarkVisibility.Visible, "NXLiveDebug_Smoke");
        BlockFeatureBuilder b = p.Features.CreateBlockFeatureBuilder(null);
        try
        {
            b.SetOriginAndLengths(new Point3d(0.0, 0.0, 0.0), "10.0", "20.0", "30.0");
            NXObject committed = b.Commit();
            AgentTrace.Emit("smoke", "block created",
                "type", committed == null ? "<null>" : committed.GetType().Name);
        }
        finally
        {
            b.Destroy();
        }
        int featuresAfter = p.Features.ToArray().Length;
        int bodiesAfter = p.Bodies.ToArray().Length;
        return "SMOKE_WRITE featureDelta=" + (featuresAfter - featuresBefore)
            + " bodyDelta=" + (bodiesAfter - bodiesBefore)
            + " before=" + featuresBefore + " after=" + featuresAfter;
    }
}
'@
        $tmpWrite = Join-Path $env:TEMP ("NXLiveDebug_SmokeWrite_" + [Guid]::NewGuid().ToString("N") + ".cs")
        [System.IO.File]::WriteAllText($tmpWrite, $writeSource, (New-Object System.Text.UTF8Encoding($false)))

        $changed = $false
        try {
            $ws = Invoke-HostJson @("run-source", "$NxPid", $tmpWrite, "SmokeWrite", "Run", "{}")
            $wsOk = ($null -ne $ws) -and ($ws.success -eq $true)
            $wrv = ""
            if ($wsOk) { $wrv = [string]$ws.data.result.returnValue }
            Add-Result "write-run-source" ($wsOk -and ($wrv -like "SMOKE_WRITE*") -and ($wrv -match 'featureDelta=1') -and ($wrv -match 'bodyDelta=1')) ("returnValue=" + $(if ($wrv) { $wrv } else { "<空>" }))

            $partAfterWrite = Invoke-HostJson @("part", "$NxPid")
            $afterWrite = Get-Snapshot $partAfterWrite
            if ($null -ne $afterWrite) {
                $fd = [int]$afterWrite.featureCount - [int]$base.featureCount
                $bd = [int]$afterWrite.bodyCount - [int]$base.bodyCount
                $sd = [int]$afterWrite.solidBodyCount - [int]$base.solidBodyCount
                Add-Result "write-delta" (($fd -eq 1) -and ($bd -eq 1) -and ($sd -eq 1)) ("featureDelta=$fd bodyDelta=$bd solidDelta=$sd  after: " + (Format-Snapshot $afterWrite))
                $changed = ((Compare-Snapshot $base $afterWrite).Count -gt 0)
            } else {
                Add-Result "write-delta" $false "写测试后无法读取快照"
                $changed = $true
            }
        } catch {
            Add-Result "write-run-source" $false ("异常: " + $_.Exception.Message)
            $changed = $true
        } finally {
            if (Test-Path -LiteralPath $tmpWrite) { Remove-Item -LiteralPath $tmpWrite -Force -ErrorAction SilentlyContinue }
            if ($changed) {
                $undo = Invoke-HostJson @("undo", "$NxPid")
                $undoOk = ($null -ne $undo) -and ($undo.success -eq $true)
                Add-Result "undo" $undoOk ("message=" + $(if ($undoOk) { $undo.data.message } else { "<无响应>" }))

                $partAfterUndo = Invoke-HostJson @("part", "$NxPid")
                $afterUndo = Get-Snapshot $partAfterUndo
                $undoDiffs = Compare-Snapshot $base $afterUndo
                Add-Result "model-restored" ($undoDiffs.Count -eq 0) ($(if ($undoDiffs.Count -eq 0) { Format-Snapshot $afterUndo } else { "残留差异: " + ($undoDiffs -join "; ") + "（请立即在 NX 中检查/撤销！）" }))
            } else {
                Write-Host "  模型未发生变更，跳过 undo。" -ForegroundColor DarkGray
            }
        }
    }
}

# ---------- 7. 汇总 ----------
Write-Host ""
Write-Host ("=== 汇总: PASS={0} FAIL={1} ===" -f $script:Passed, $script:Failed)
if ($script:Failed -gt 0) {
    Write-Host "失败项:" -ForegroundColor Red
    foreach ($d in $script:FailureDetails) { Write-Host ("  - " + $d) -ForegroundColor Red }
    exit 1
}
Write-Host "自检全部通过。" -ForegroundColor Green
exit 0
