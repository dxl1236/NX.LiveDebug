param(
    [Parameter(Mandatory=$true)][string]$SourcePath,
    [Parameter(Mandatory=$true)][int]$Line,
    [Parameter(Mandatory=$true)][int]$TargetPid,
    [switch]$ClearOnly,
    [switch]$Detach
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $SourcePath)) { throw "源码文件不存在: $SourcePath" }
if (-not ([System.Management.Automation.PSTypeName]'NxLiveDebug.RunningObject').Type) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace NxLiveDebug {
 [ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 public interface IOleMessageFilter {
  [PreserveSig] int HandleInComingCall(int type, IntPtr task, int elapsed, IntPtr info);
  [PreserveSig] int RetryRejectedCall(IntPtr task, int elapsed, int rejectType);
  [PreserveSig] int MessagePending(IntPtr task, int elapsed, int pendingType);
 }
 public sealed class RetryFilter : IOleMessageFilter {
  public int HandleInComingCall(int type, IntPtr task, int elapsed, IntPtr info) { return 0; }
  public int RetryRejectedCall(IntPtr task, int elapsed, int rejectType) { return elapsed < 30000 ? 100 : -1; }
  public int MessagePending(IntPtr task, int elapsed, int pendingType) { return 2; }
  public static void Register() { IOleMessageFilter old; CoRegisterMessageFilter(new RetryFilter(), out old); }
  [DllImport("ole32.dll")] static extern int CoRegisterMessageFilter(IOleMessageFilter next, out IOleMessageFilter previous);
 }
 public static class RunningObject {
  [DllImport("oleaut32.dll", PreserveSig=false)] static extern void GetActiveObject(ref Guid id, IntPtr reserved, [MarshalAs(UnmanagedType.Interface)] out object value);
  [DllImport("ole32.dll", CharSet=CharSet.Unicode, PreserveSig=false)] static extern void CLSIDFromProgID(string progId, out Guid id);
  public static object Get(string progId) { Guid id; CLSIDFromProgID(progId,out id); object value; GetActiveObject(ref id,IntPtr.Zero,out value); return value; }
 }
}
'@
}
[NxLiveDebug.RetryFilter]::Register()
$dte = [NxLiveDebug.RunningObject]::Get('VisualStudio.DTE')
if ($null -eq $dte) { throw 'ROT 返回的 VisualStudio.DTE 为空。' }
$source = [IO.Path]::GetFullPath($SourcePath)
$dte.MainWindow.Activate()
$document = $dte.Documents.Open($source)
if ($null -eq $document) { throw "VS 未能打开源码文档: $source" }
$document.Activate()
$selection = $dte.ActiveDocument.Selection
if ($null -eq $selection) { throw '源码已打开，但 ActiveDocument.Selection 为空。' }
$selection.GotoLine($Line, $true)
if (-not $ClearOnly) {
    $breakpoint = $dte.Debugger.Breakpoints.Add('', $source, $Line, 1, '', 0, '', '', 1, '', 0)
    if ($null -eq $breakpoint) { throw "VS 未创建断点: $source`:$Line" }
    $attached = $false
    foreach ($process in $dte.Debugger.LocalProcesses) {
        if ($process.ProcessID -eq $TargetPid) { $process.Attach(); $attached = $true; break }
    }
    if (-not $attached) { throw "VS 当前进程列表未找到 PID=$TargetPid；已打开源码并尝试设置断点。" }
    Write-Output "已设置断点: $source`:$Line；已附加 PID=$TargetPid。请触发插件调用，断点暂停后在 VS 按 F5。"
} elseif ($Detach) {
    foreach ($process in $dte.Debugger.LocalProcesses) { if ($process.ProcessID -eq $TargetPid) { $process.Detach(); Write-Output "已断开 PID=$TargetPid"; break } }
} else {
    foreach ($breakpoint in $dte.Debugger.Breakpoints) { if ($breakpoint.File -and $breakpoint.File.Equals($source,[StringComparison]::OrdinalIgnoreCase)) { $breakpoint.Delete() } }
    Write-Output "已清除文件断点: $source"
}
