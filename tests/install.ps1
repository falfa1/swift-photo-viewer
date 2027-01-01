# Installs, upgrades while running, launches and uninstalls, checking what is left behind each time.
param([string]$Setup, [string]$Photo, [string]$Psd, [string]$Work)
$app = "$env:LOCALAPPDATA\Programs\SwiftPhoto"; $exe = "$app\SwiftPhoto.exe"
$lnk = [Environment]::GetFolderPath('Programs') + '\Swift Photo Viewer.lnk'; $dlnk = [Environment]::GetFolderPath('DesktopDirectory') + '\Swift Photo Viewer.lnk'
$un = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SwiftPhoto'; $bad = 0
function Ok($c, $n) { if ($c) { "  ok    $n" } else { "  FAIL  $n"; $script:bad++ } }
# Walks every key under HKCU\Software in-process; reg.exe takes over a minute for the same scan.
Add-Type @"
using System; using Microsoft.Win32;
public static class RegScan {
  public static int Count(string s) { using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Software")) return Walk(k, s, 0); }
  static bool Has(object o, string s) { string t = o as string; return t != null && t.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0; }
  static int Walk(RegistryKey k, string s, int depth) {
    int n = 0;
    foreach (string v in k.GetValueNames()) if (Has(v, s) || Has(k.GetValue(v, null, RegistryValueOptions.DoNotExpandEnvironmentNames), s)) n++;
    if (depth < 40) foreach (string c in k.GetSubKeyNames()) { if (c == "AppListBackup" || c == "CloudStore" || c == "QuietHours" || c == "MuiCache" || c == "FeatureUsage") continue; /* history Windows keeps about every program */ if (Has(c, s)) n++; try { using (RegistryKey x = k.OpenSubKey(c)) if (x != null) n += Walk(x, s, depth + 1); } catch (Exception) { } }
    return n; } }
"@
function Traces { [RegScan]::Count("SwiftPhoto") }
function Wait-Gone { for ($i = 0; $i -lt 60 -and (Test-Path $exe); $i++) { Start-Sleep -Milliseconds 150 }; for ($i = 0; $i -lt 40 -and (Get-Process SwiftPhoto-uninstall* -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 150 } }
if (Test-Path $app) { "Already installed; not touching it."; exit 1 }
$before = Traces; $ext0 = (& reg.exe query 'HKCU\Software\Classes\.jpg' /s 2>$null) -join "`n"
"registry entries mentioning SwiftPhoto before: $before"

'[silent install]'
$p = Start-Process $Setup '/S /desktop' -PassThru -Wait
Ok ($p.ExitCode -eq 0) 'exit code 0'
Ok ((Get-FileHash $exe).Hash -eq (Get-FileHash (Join-Path (Split-Path $Setup) 'SwiftPhoto.exe')).Hash) 'installed program is identical to the built one'
Ok ((Test-Path $lnk) -and (Test-Path $dlnk)) 'Start menu and desktop shortcuts'
$t = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk).TargetPath; Ok ($t -eq $exe) "shortcut points to the program"
Ok ((Get-ItemProperty $un).DisplayName -eq 'Swift Photo Viewer') 'listed in Apps & features'
Ok ((Get-Item 'HKCU:\Software\Classes\.jpg\OpenWithProgids').GetValueNames() -contains 'SwiftPhoto.AssocFile.jpg') 'offered in Open with for .jpg'
Ok ((Get-Item 'HKCU:\Software\SwiftPhoto\Capabilities\FileAssociations').ValueCount -eq 33) 'all 33 file types registered for Default apps'

'[run and upgrade while open]'
$v = Start-Process $exe "`"$Photo`"" -PassThru; Start-Sleep 2; $v.Refresh()
Ok ($v.MainWindowTitle -like '*Swift Photo Viewer') "installed copy opens a photo ($($v.MainWindowTitle))"
$p = Start-Process $Setup '/S' -PassThru -Wait
Ok ($p.ExitCode -eq 0) 'update succeeds while the viewer is open'
$v.Refresh(); Ok (-not $v.HasExited -and $v.Responding) 'open viewer keeps running through the update'
$doc = "$Work\edit test.psd"; Copy-Item $Psd $doc -Force
$e = Start-Process $exe "`"$doc`"" -PassThru; for ($i = 0; $i -lt 60 -and $e.MainWindowTitle -notlike 'edit test.psd*Editor'; $i++) { Start-Sleep -Milliseconds 100; $e.Refresh() }
Ok ($e.MainWindowTitle -like 'edit test.psd*Editor') "installed copy opens a PSD in the editor ($($e.MainWindowTitle))"

'[silent uninstall while open]'
$cmd = (Get-ItemProperty $un).QuietUninstallString; Ok ($cmd -eq "`"$app\uninstall.exe`" /uninstall /S") 'uninstall command'
Start-Process "$app\uninstall.exe" '/uninstall /S' -Wait; Wait-Gone
Ok ($v.HasExited) 'viewer was closed'
Ok ($e.HasExited) 'editor was closed'
Ok (-not (Test-Path $app)) 'program folder removed'
Ok (-not (Test-Path $lnk) -and -not (Test-Path $dlnk)) 'shortcuts removed'
Ok (-not (Test-Path "$env:LOCALAPPDATA\SwiftPhoto")) 'settings folder removed'
$after = Traces; Ok ($after -eq $before) "no registry entries left ($after)"
Ok ((Test-Path $Photo)) 'photo untouched'

'[custom folder with spaces, and a file that is not ours]'
$d = "$Work\My Apps é\Swift Photo"
$p = Start-Process $Setup "/S `"/D=$d`"" -PassThru -Wait; Ok (($p.ExitCode -eq 0) -and (Test-Path "$d\SwiftPhoto.exe")) 'installs there'
Set-Content "$d\my notes.txt" 'keep me'
$safe = "$env:LOCALAPPDATA\SwiftPhoto\recovery\installer-test.sphoto"; New-Item -ItemType Directory -Force (Split-Path $safe) | Out-Null; Set-Content $safe 'unsaved work'
Start-Process "$d\uninstall.exe" '/uninstall /S' -Wait; for ($i = 0; $i -lt 60 -and (Test-Path "$d\uninstall.exe"); $i++) { Start-Sleep -Milliseconds 150 }; Wait-Gone
Ok (-not (Test-Path "$d\SwiftPhoto.exe") -and (Test-Path "$d\my notes.txt")) 'removes the program but keeps a file it did not create'
Ok (Test-Path $safe) 'unsaved edits are kept'; Remove-Item $safe; foreach ($f in (Split-Path $safe), "$env:LOCALAPPDATA\SwiftPhoto") { if ((Test-Path $f) -and -not (Get-ChildItem $f -Force)) { Remove-Item $f } }
Ok ((Traces) -eq $before) 'no registry entries left'
if ($bad) { "$bad FAILED"; exit 1 } else { 'INSTALLER: ALL PASSED' }
