param([switch]$Test, [switch]$Inspect, [string]$Capture)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata'
$winmd = Get-ChildItem -Path "$sdk\10.*\Windows.winmd" -ErrorAction SilentlyContinue |
    Sort-Object { [version]$_.Directory.Name } -Descending | Select-Object -First 1
if (!$winmd) { throw 'Install the Windows 10 or 11 SDK to build from source.' }
$argsList = @('/nologo','/optimize+','/platform:x64','/warnaserror+','/codepage:65001',
    "/r:$($winmd.FullName)","/r:$framework\System.Runtime.dll",
    "/r:$framework\System.Runtime.InteropServices.WindowsRuntime.dll",
    "/r:$framework\System.Runtime.WindowsRuntime.dll","/r:$framework\System.Xaml.dll",
    "/r:$framework\WPF\PresentationCore.dll","/r:$framework\WPF\PresentationFramework.dll",
    "/r:$framework\WPF\WindowsBase.dll","/r:System.Windows.Forms.dll","/r:System.Drawing.dll",
    "/resource:$PSScriptRoot\Panel.xaml,Panel.xaml","/resource:$PSScriptRoot\Hotspot.ico,Hotspot.ico",
    "/r:Microsoft.CSharp.dll","$PSScriptRoot\Startup.cs","$PSScriptRoot\Hotspot.cs",
    "$PSScriptRoot\WindowsNetwork.cs","$PSScriptRoot\Tray.cs","$PSScriptRoot\App.cs")
if ($Test -or $Inspect -or $Capture) {
    $out = Join-Path ([IO.Path]::GetTempPath()) ("HotspotTests-" + [Guid]::NewGuid() + '.exe')
    try {
        & $compiler /target:exe /main:HotspotSwitch.Tests "/out:$out" @argsList "$PSScriptRoot\Tests.cs"
        if ($LASTEXITCODE) { throw 'Test compilation failed.' }
        $testArgs = @()
        if ($Inspect) { $testArgs += '--inspect' }
        if ($Capture) { $testArgs += @('--capture', $Capture) }
        & $out @testArgs
        if ($LASTEXITCODE) { throw 'Tests failed.' }
    } finally {
        if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out }
    }
} else {
    $out = Join-Path (Split-Path -Parent $PSScriptRoot) 'Hotspot Switch.exe'
    & $compiler /target:winexe "/out:$out" "/win32icon:$PSScriptRoot\Hotspot.ico" @argsList
    if ($LASTEXITCODE) { throw 'Build failed.' }
    Get-Item -LiteralPath $out | Select-Object FullName,Length
}
