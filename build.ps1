# Builds Swift Photo Viewer with the C# compiler that is already part of Windows. Nothing to install.
param([switch]$Tests)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path "$root\src\app.ico")) { & "$root\make-icon.ps1" }
New-Item -ItemType Directory -Force "$root\dist", "$root\obj" | Out-Null

function Invoke-Csc([string[]]$CscArgs) {
    & $csc /nologo /optimize+ /warn:4 /nowarn:0649,0169 /codepage:65001 @CscArgs
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }
}
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:Microsoft.VisualBasic.dll'
$app = Get-ChildItem "$root\src" -Recurse -Filter *.cs | ForEach-Object FullName

Invoke-Csc (@('/target:winexe', '/unsafe', '/platform:anycpu', "/out:$root\dist\SwiftPhoto.exe", "/win32icon:$root\src\app.ico",
    "/win32manifest:$root\src\app.manifest", "/resource:$root\src\app.ico,app.ico") + $refs + $app)

if (Test-Path "$root\setup\Setup.cs") {
    Invoke-Csc (@('/target:winexe', '/platform:anycpu', "/out:$root\dist\SwiftPhotoSetup.exe", "/win32icon:$root\src\app.ico",
        "/win32manifest:$root\setup\setup.manifest", "/resource:$root\src\app.ico,app.ico", "/resource:$root\dist\SwiftPhoto.exe,SwiftPhoto.exe") + $refs + "$root\setup\Setup.cs" + "$root\src\Formats.cs")
}
if ($Tests) {
    foreach ($p in 'x64', 'x86') {
        Invoke-Csc (@('/target:exe', '/unsafe', "/platform:$p", '/main:SwiftPhoto.Tests', "/out:$root\obj\Tests-$p.exe") + $refs + $app + "$root\tests\Tests.cs")
        Invoke-Csc (@('/target:exe', '/unsafe', "/platform:$p", '/main:SwiftPhoto.Editing.EditorTests', "/out:$root\obj\EditorTests-$p.exe") + $refs + $app + "$root\tests\EditorTests.cs")
    }
    Invoke-Csc (@('/target:exe', '/unsafe', '/define:SCALING_TEST', '/main:SwiftPhoto.Scaling', "/out:$root\obj\Scaling.exe", "/win32manifest:$root\src\app.manifest", "/resource:$root\src\app.ico,app.ico") + $refs + $app + "$root\setup\Setup.cs" + "$root\tests\Scaling.cs")
}
Get-ChildItem "$root\dist" | Select-Object Name, Length
