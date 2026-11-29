param([Parameter(Mandatory = $true)][string]$ScriptPath)

$ErrorActionPreference = 'Stop'
$ScriptPath = (Resolve-Path $ScriptPath).Path
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class BackgroundDesktop {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct StartupInfo {
        public int cb;
        public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInfo { public IntPtr process, thread; public int processId, threadId; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devmode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateProcess(string application, StringBuilder command, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] public static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll")] public static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
}
'@

# No SwitchDesktop call: windows and dialogs stay off the user's input desktop.
$name = 'ScanStudio-' + [Guid]::NewGuid().ToString('N')
$desktop = [BackgroundDesktop]::CreateDesktop($name, [IntPtr]::Zero, [IntPtr]::Zero, 0, 0x01FF, [IntPtr]::Zero)
if ($desktop -eq [IntPtr]::Zero) { throw "CreateDesktop failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
$process = New-Object BackgroundDesktop+ProcessInfo
try {
    $startup = New-Object BackgroundDesktop+StartupInfo
    $startup.cb = [Runtime.InteropServices.Marshal]::SizeOf($startup)
    $startup.lpDesktop = "winsta0\$name"
    $powershell = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $command = New-Object Text.StringBuilder('"' + $powershell + '" -NoProfile -ExecutionPolicy Bypass -STA -File "' + $ScriptPath + '"')
    if (-not [BackgroundDesktop]::CreateProcess($powershell, $command, [IntPtr]::Zero, [IntPtr]::Zero, $false, 0x08000000, [IntPtr]::Zero, (Split-Path $ScriptPath), [ref]$startup, [ref]$process)) {
        throw "CreateProcess failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())"
    }
    Write-Host "Testprozess $($process.processId) auf nicht eingeblendetem Desktop $name"
    if ([BackgroundDesktop]::WaitForSingleObject($process.process, 600000) -ne 0) {
        [BackgroundDesktop]::TerminateProcess($process.process, 1) | Out-Null
        throw 'Background test exceeded ten minutes.'
    }
    $code = [uint32]0
    [BackgroundDesktop]::GetExitCodeProcess($process.process, [ref]$code) | Out-Null
    if ($code -ne 0) { throw "Background test failed (exit $code)." }
} finally {
    if ($process.thread -ne [IntPtr]::Zero) { [BackgroundDesktop]::CloseHandle($process.thread) | Out-Null }
    if ($process.process -ne [IntPtr]::Zero) { [BackgroundDesktop]::CloseHandle($process.process) | Out-Null }
    [BackgroundDesktop]::CloseDesktop($desktop) | Out-Null
}
