# Drives the real window: posts keys and wheel turns to it and captures only that window.
param([string]$Exe, [string]$Photo, [string]$OutDir, [string[]]$Steps, [int]$Width = 1280, [int]$Height = 820)
Add-Type -AssemblyName System.Windows.Forms
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class U {
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeoutW(IntPtr h, int m, IntPtr w, IntPtr l, uint f, uint ms, out IntPtr r);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point p);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int w, int t, uint f);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }
  public static void Shot(IntPtr h, string f) { R r; GetWindowRect(h, out r); using (Bitmap b = new Bitmap(Math.Max(1, r.Rt - r.L), Math.Max(1, r.B - r.T))) { using (Graphics g = Graphics.FromImage(b)) { IntPtr d = g.GetHdc(); PrintWindow(h, d, 2); g.ReleaseHdc(d); } b.Save(f); } }
  [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
  public static void HoverShot(IntPtr h, double x, double y, string f) { Point p = Abs(h, x, y); R r; GetWindowRect(h, out r); using (Bitmap b = new Bitmap(r.Rt - r.L, r.B - r.T)) { using (Graphics g = Graphics.FromImage(b)) { IntPtr d = g.GetHdc(); SendMessageW(h, 0x200, IntPtr.Zero, Pt(p.X, p.Y)); PrintWindow(h, d, 0); g.ReleaseHdc(d); } b.Save(f); } }
  public static void Key(IntPtr h, int k, bool repeat) { PostMessageW(h, 0x100, (IntPtr)k, (IntPtr)(repeat ? 0x40000001 : 1)); if (!repeat) PostMessageW(h, 0x101, (IntPtr)k, (IntPtr)unchecked((int)0xC0000001)); }
  static IntPtr Pt(int x, int y) { return (IntPtr)((y << 16) | (x & 0xFFFF)); }
  public static Point Abs(IntPtr h, double fx, double fy) { R c; GetClientRect(h, out c); return new Point((int)(c.Rt * fx), (int)(c.B * fy)); }
  public static void Wheel(IntPtr h, double fx, double fy, int d) { Point p = Abs(h, fx, fy); ClientToScreen(h, ref p); PostMessageW(h, 0x20A, (IntPtr)(d << 16), Pt(p.X, p.Y)); }
  public static void Click(IntPtr h, double fx, double fy) { Point p = Abs(h, fx, fy); PostMessageW(h, 0x200, IntPtr.Zero, Pt(p.X, p.Y)); PostMessageW(h, 0x201, (IntPtr)1, Pt(p.X, p.Y)); PostMessageW(h, 0x202, IntPtr.Zero, Pt(p.X, p.Y)); }
  public static void Drag(IntPtr h, double x0, double y0, double x1, double y1) { Point a = Abs(h, x0, y0), b = Abs(h, x1, y1); PostMessageW(h, 0x201, (IntPtr)1, Pt(a.X, a.Y)); for (int i = 1; i <= 20; i++) { PostMessageW(h, 0x200, (IntPtr)1, Pt(a.X + (b.X - a.X) * i / 20, a.Y + (b.Y - a.Y) * i / 20)); System.Threading.Thread.Sleep(8); } PostMessageW(h, 0x202, IntPtr.Zero, Pt(b.X, b.Y)); }
  delegate bool EP(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EP p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, System.Text.StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder s, int n);
  public static string Windows(int pid) { string o = ""; EnumWindows(delegate(IntPtr h, IntPtr l) { int q; GetWindowThreadProcessId(h, out q); if (q == pid && IsWindowVisible(h)) { System.Text.StringBuilder t = new System.Text.StringBuilder(200), c = new System.Text.StringBuilder(200); GetWindowTextW(h, t, 200); GetClassNameW(h, c, 200); o += " [" + c + " \"" + t + "\" " + (IsWindowEnabled(h) ? "enabled" : "disabled") + "]"; } return true; }, IntPtr.Zero); return o; }
  [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr p, uint f);
  public static bool Alive(IntPtr h) { IntPtr r; return SendMessageTimeoutW(h, 0, IntPtr.Zero, IntPtr.Zero, 2, 5000, out r) != IntPtr.Zero; }
}
'@
[void][U]::SetProcessDPIAware()
New-Item -ItemType Directory -Force $OutDir | Out-Null
$trace = Join-Path $OutDir 'trace.txt'; if (Test-Path $trace) { Clear-Content $trace }
$env:SWIFTPHOTO_TRACE = $trace
$start = New-Object Diagnostics.ProcessStartInfo $Exe; $start.UseShellExecute = $false
if ($Photo) { $start.Arguments = '"' + $Photo + '"' }
$clock = [Diagnostics.Stopwatch]::StartNew()
$p = [Diagnostics.Process]::Start($start)
while (-not $p.MainWindowHandle -or $p.MainWindowHandle -eq 0) { Start-Sleep -Milliseconds 5; $p.Refresh(); if ($p.HasExited -or $clock.ElapsedMilliseconds -gt 15000) { 'NO WINDOW'; exit 1 } }
"window after $($clock.ElapsedMilliseconds) ms"
$h = $p.MainWindowHandle
if ($Width -gt 0) { [void][U]::SetWindowPos($h, 0, 60, 40, $Width, $Height, 0x14) }
Start-Sleep -Milliseconds 500
foreach ($s in $Steps) {
    $a = $s -split ':'
    switch ($a[0]) {
        'key'   { $n = if ($a.Count -gt 2) { [int]$a[2] } else { 1 }; for ($i = 0; $i -lt $n; $i++) { [U]::Key($h, [int][Windows.Forms.Keys]$a[1], $false); if ($a.Count -gt 3) { Start-Sleep -Milliseconds ([int]$a[3]) } } }
        'wheel' { [U]::Wheel($h, [double]$a[1], [double]$a[2], [int]$a[3]) }
        'click' { [U]::Click($h, [double]$a[1], [double]$a[2]) }
        'drag'  { [U]::Drag($h, [double]$a[1], [double]$a[2], [double]$a[3], [double]$a[4]) }
        'size'  { [void][U]::SetWindowPos($h, 0, 60, 40, [int]$a[1], [int]$a[2], 0x14) }
        'wait'  { Start-Sleep -Milliseconds ([int]$a[1]) }
        'shot'  { [U]::Shot($h, (Join-Path $OutDir ($a[1] + '.png'))) }
        'hammer' {
            $r = New-Object Random 5; $end = [Diagnostics.Stopwatch]::StartNew(); $count = 0
            while ($end.ElapsedMilliseconds -lt [int]$a[1] -and -not $p.HasExited) {
                if ($count % 6 -eq 0) { [U]::Wheel($h, 0.5, 0.4, $(if ($r.Next(2)) { 360 } else { -360 })) }
                [void][U]::SetWindowPos($h, 0, 60, 40, $r.Next(900, 2400), $r.Next(700, 1350), 0x14); $count++
            }
            "hammer: $count resizes"
        }
        'mash'  {
            $r = New-Object Random ([int]$a[1]); $end = [Diagnostics.Stopwatch]::StartNew(); $count = 0
            $keys = 'Right','Right','Right','Left','Home','End','R','H','T','I','D0','D1','Oemplus','OemMinus','F5','F1','F11','Escape','S','Space'
            while ($end.ElapsedMilliseconds -lt [int]$a[2]) {
                $count++
                switch ($r.Next(12)) {
                    0 { [U]::Wheel($h, $r.NextDouble(), $r.NextDouble() * 0.8, 120 * $r.Next(-6, 7)) }
                    1 { [U]::Click($h, $r.NextDouble(), 0.3 + $r.NextDouble() * 0.6) }
                    2 { [U]::Drag($h, $r.NextDouble(), 0.3, $r.NextDouble(), 0.6) }
                    3 { [void][U]::SetWindowPos($h, 0, 60, 40, $r.Next(200, 1900), $r.Next(150, 1100), 0x14) }
                    4 { if ($a[3] -eq 'kill') { Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)" | ForEach-Object { try { [Diagnostics.Process]::GetProcessById($_.ProcessId).Kill() } catch { } }; $kills++ } }
                    default { [U]::Key($h, [int][Windows.Forms.Keys]$keys[$r.Next($keys.Count)], $r.Next(5) -eq 0) }
                }
                if ($r.Next(4) -eq 0) { Start-Sleep -Milliseconds $r.Next(1, 40) }
                if ($p.HasExited) { break }
                if ($count % 40 -eq 0 -and -not [U]::Alive($h)) { "STOPPED RESPONDING after $count actions"; break }
            }
            "mash: $count random actions, $([int]$kills) rounds of killed helpers"
        }
        'hovershot' { [void][U]::SetWindowPos($h, 0, 0, 0, 0, 0, 0x17); [U]::HoverShot($h, [double]$a[1], [double]$a[2], (Join-Path $OutDir ($a[3] + '.png'))) }
        'mem'   { $p.Refresh(); $kids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)"); "$($a[1]): viewer $([int]($p.PrivateMemorySize64/1MB)) MB, $($kids.Count) helpers $([int](($kids | Measure-Object PrivatePageCount -Sum).Sum/1MB)) MB, handles $($p.HandleCount), GDI $([U]::GetGuiResources($p.Handle, 0)), USER $([U]::GetGuiResources($p.Handle, 1))" }
    }
    if ($p.HasExited) { "VIEWER EXITED during $s, code $($p.ExitCode)"; exit 1 }
}
"responding: $([U]::Alive($h))"
$kids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)" | ForEach-Object ProcessId)
[void]$p.CloseMainWindow()
if ($p.WaitForExit(5000)) { "closed cleanly, code $($p.ExitCode)" } else { "DID NOT CLOSE, open windows: $([U]::Windows($p.Id)), responding $([U]::Alive($h))"; $p.Kill() }
Start-Sleep -Milliseconds 300
"helpers left behind: $(@($kids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue }).Count)"
