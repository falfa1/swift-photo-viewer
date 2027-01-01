# Installs an older version, updates it with the new setup while the old viewer is open, and checks the result.
# -Window presses the button in the real setup window; without it the update is silent. -Folder tests a custom place.
param([string]$Old, [string]$New, [string]$Photo, [string]$Psd, [string]$OutDir, [string]$Folder, [switch]$Window)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class N {
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r);
  public struct R { public int L, T, Rt, B; }
  public static void Shot(IntPtr h, string f) { R r; GetWindowRect(h, out r); using (Bitmap b = new Bitmap(r.Rt - r.L, r.B - r.T)) { using (Graphics g = Graphics.FromImage(b)) { IntPtr d = g.GetHdc(); PrintWindow(h, d, 2); g.ReleaseHdc(d); } b.Save(f); } }
}
'@
$un = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SwiftPhoto'; $bad = 0
$data = "$env:LOCALAPPDATA\SwiftPhoto"; $desk = [Environment]::GetFolderPath('DesktopDirectory') + '\Swift Photo Viewer.lnk'
function Ok($c, $n) { if ($c) { "  ok    $n" } else { "  FAIL  $n"; $script:bad++ } }
function Parts($h) { [Windows.Automation.AutomationElement]::FromHandle($h).FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) }
function Wait-Title($p, $like) { for ($i = 0; $i -lt 100; $i++) { $p.Refresh(); if ($p.MainWindowTitle -like $like) { return $true }; Start-Sleep -Milliseconds 100 }; $false }
function Helpers($p) { @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id) AND Name='SwiftPhoto.exe'") }
if (Test-Path $un) { 'Already installed; not touching it.'; exit 1 }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$newVersion = (Get-Item $New).VersionInfo.FileVersion -replace '\.0$'; $oldVersion = (Get-Item $Old).VersionInfo.FileVersion -replace '\.0$'

"[$oldVersion to $newVersion]"
$a = '/S /desktop'; if ($Folder) { $a += " `"/D=$Folder`"" }
Start-Process $Old $a -Wait
$k = Get-ItemProperty $un; $app = $k.InstallLocation; $exe = "$app\SwiftPhoto.exe"; $hash0 = (Get-FileHash $exe).Hash
Ok ($k.DisplayVersion -eq $oldVersion) "version $($k.DisplayVersion) installed in $(if ($Folder) { 'a custom folder' } else { 'the usual folder' })"
$v = Start-Process $exe "`"$Photo`"" -PassThru; Ok (Wait-Title $v '*Swift Photo Viewer') 'old version is open with a photo'
$vh = $v.MainWindowHandle       # kept: a tooltip can pass for the main window later
New-Item -ItemType Directory -Force $data | Out-Null; Set-Content "$data\upgrade-test.txt" 'mine'

if ($Window) {
    $p = Start-Process $New -PassThru; for ($i = 0; $i -lt 50 -and $p.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 100; $p.Refresh() }
    $h = $p.MainWindowHandle; Start-Sleep -Milliseconds 400; [N]::Shot($h, "$OutDir\update-$oldVersion.png")
    '  says: ' + ((Parts $h | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join ' | ')
    $b = Parts $h | Where-Object { $_.Current.Name -eq 'Update' -and $_.Current.NativeWindowHandle } | Select-Object -First 1; Ok ($null -ne $b) 'setup offers Update'
    if ($b) { [void][N]::PostMessageW([IntPtr]$b.Current.NativeWindowHandle, 0xF5, 0, 0) }
    for ($i = 0; $i -lt 100 -and -not ((Parts $h | ForEach-Object { $_.Current.Name }) -match '^(All done|Updated)'); $i++) { Start-Sleep -Milliseconds 100 }
    [N]::Shot($h, "$OutDir\updated-$oldVersion.png"); [void]$p.CloseMainWindow(); Ok ($p.WaitForExit(5000)) 'setup finished'
} else { $p = Start-Process $New '/S' -PassThru -Wait; Ok ($p.ExitCode -eq 0) 'silent update finished' }

$k = Get-ItemProperty $un
Ok ($k.DisplayVersion -eq $newVersion) "Windows now lists version $($k.DisplayVersion)"
Ok ($k.InstallLocation -eq $app) 'same folder as before'
$hash = (Get-FileHash $exe).Hash; Ok ($hash -ne $hash0 -and $hash -eq (Get-FileHash (Join-Path (Split-Path $New) 'SwiftPhoto.exe')).Hash) 'program is the new one'
Ok ((Test-Path $desk) -and (New-Object -ComObject WScript.Shell).CreateShortcut($desk).TargetPath -eq $exe) 'desktop shortcut kept'
Ok ((Get-Content "$data\upgrade-test.txt") -eq 'mine') 'settings folder kept'; Remove-Item "$data\upgrade-test.txt"
Ok ((Get-Item 'HKCU:\Software\Classes\.psd\OpenWithProgids' -ErrorAction SilentlyContinue).GetValueNames() -contains 'SwiftPhoto.AssocFile.psd') 'new file types added'
$v.Refresh(); Ok (-not $v.HasExited -and $v.Responding) 'old window survived the update'
# The old window now has to work with helpers from the new version.
$gone = @(Helpers $v); foreach ($q in $gone) { try { [Diagnostics.Process]::GetProcessById($q.ProcessId).Kill() } catch { } }
foreach ($i in 1..3) { [void][N]::PostMessageW($vh, 0x100, 0x27, 1); Start-Sleep -Milliseconds 400 }
$now = @(Helpers $v | Where-Object { $gone.ProcessId -notcontains $_.ProcessId }); [N]::Shot($vh, "$OutDir\oldwindow-$oldVersion.png")
Ok ($now.Count -gt 0 -and $v.Responding) "old window still opens photos ($($now.Count) new helpers)"
[void][N]::PostMessageW($vh, 0x10, 0, 0); Ok ($v.WaitForExit(5000)) 'old window closes'
$e = Start-Process $exe "`"$Psd`"" -PassThru; Ok (Wait-Title $e '*Swift Photo Editor') 'after restarting, the new editor is there'; [void]$e.CloseMainWindow(); [void]$e.WaitForExit(5000)

'[same version again, then a newer one already there]'
$p = Start-Process $New '/S' -PassThru -Wait; Ok ($p.ExitCode -eq 0) 'installing the same version again works'
$fake = "$OutDir\fake-$PID.exe"; Add-Type -OutputAssembly $fake -OutputType ConsoleApplication -TypeDefinition '[assembly: System.Reflection.AssemblyFileVersion("9.9.9.0")] public static class Fake { public static void Main() { } }'
Copy-Item $fake $exe -Force; $hash = (Get-FileHash $exe).Hash
$p = Start-Process $New '/S' -PassThru -Wait; Ok ($p.ExitCode -eq 1638 -and (Get-FileHash $exe).Hash -eq $hash) 'a newer version is left alone'
$p = Start-Process $New -PassThru; for ($i = 0; $i -lt 50 -and $p.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 100; $p.Refresh() }; Start-Sleep -Milliseconds 300
$says = (Parts $p.MainWindowHandle | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join ' | '; "  says: $says"; [void]$p.CloseMainWindow()
Ok ($p.WaitForExit(5000) -and $says -like '*newer version, 9.9.9*' -and $says -cnotmatch '\| (Update|Install|Reinstall|Add|Make)') 'the setup window says so and offers nothing else'

Start-Process "$app\uninstall.exe" '/uninstall /S' -Wait; for ($i = 0; $i -lt 60 -and ((Test-Path $exe) -or (Test-Path $un)); $i++) { Start-Sleep -Milliseconds 150 }; Start-Sleep -Milliseconds 500
Ok (-not (Test-Path $un) -and -not (Test-Path $app) -and -not (Test-Path $desk)) "uninstalling removes everything, old copies too$(if (Test-Path $app) { ': ' + ((Get-ChildItem $app).Name -join ', ') })"
if ($bad) { "$bad FAILED"; exit 1 } else { 'UPDATE: ALL PASSED' }
