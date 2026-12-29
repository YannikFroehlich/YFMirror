# Build YFMirror with the C# compiler of the .NET Framework (it ships with Windows), then run the logic tests and
# the self-test, which needs Windows (user interface, process handling, update script).
# The releases contain the YFMirror.exe built here; $env:VERSION sets the version it shows.
$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot\.."
$out = 'release\work\test-gui'
New-Item -ItemType Directory -Force $out | Out-Null

$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$common = '/nologo', '/codepage:65001', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', 'app\data\yfmirror\*.cs'

& $csc /target:exe /main:YFMirror.TestRunner "/out:$out\yfmirror-tests.exe" $common app\data\yfmirror\tests\TestRunner.cs
if ($LASTEXITCODE) { throw 'Build of the logic tests failed' }
& "$out\yfmirror-tests.exe"
if ($LASTEXITCODE) { throw 'Logic tests failed' }

$version = "$out\version.cs"
$attribute = if ($env:VERSION) { "[assembly: System.Reflection.AssemblyInformationalVersion(`"$env:VERSION`")]" } else { '' }
Set-Content $version $attribute -Encoding UTF8
& $csc /target:winexe /win32icon:app\data\icon.ico "/out:$out\YFMirror.exe" $common $version
if ($LASTEXITCODE) { throw 'Build of YFMirror.exe failed' }
$selfTest = Start-Process "$out\YFMirror.exe" --selftest -PassThru -Wait
if ($selfTest.ExitCode) {
    Get-Content "$env:TEMP\yfmirror-selftest-error.txt" -ErrorAction SilentlyContinue
    throw "Self-test failed: $($selfTest.ExitCode)"
}
'YFMirror self-test passed'
