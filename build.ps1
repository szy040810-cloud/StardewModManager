param([switch]$Test)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    New-Item -ItemType Directory -Force bin | Out-Null
    & $compiler /nologo /warnaserror /out:bin\StardewModManager.Cli.exe /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll GameLauncher.cs PackStore.cs PackMenu.cs ModScanner.cs GameLocatorService.cs Program.cs
    if ($LASTEXITCODE) { throw 'Build failed' }
    $wpf = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\WPF"
    $desktop = @('/nologo','/warnaserror',"/r:$wpf\WindowsBase.dll","/r:$wpf\PresentationCore.dll",
        "/r:$wpf\PresentationFramework.dll",'/r:System.Xaml.dll','/r:System.Security.dll','/r:System.Windows.Forms.dll',
        '/r:System.Web.Extensions.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll','Sharing.cs','ArchiveImport.cs','Translations.cs','ModManagement.cs','Upgrade.cs','/resource:Assets\Junimo.png,Junimo.png','/resource:Desktop.xaml,Desktop.xaml','Desktop.cs','GameLauncher.cs',
        'PackStore.cs','PackMenu.cs','ModScanner.cs','GameLocatorService.cs','Program.cs')
    & $compiler /target:winexe /main:Desktop /win32icon:Assets\Junimo.ico /out:bin\StardewModManager.exe @desktop
    if ($LASTEXITCODE) { throw 'Desktop build failed' }
    if ($Test) {
        & $compiler /nologo /warnaserror /target:winexe /out:bin\FakeSmapi.exe FakeSmapi.cs
        if ($LASTEXITCODE) { throw 'Fake SMAPI build failed' }
        & $compiler /nologo /warnaserror /out:bin\Tests.exe /main:Tests /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll GameLauncher.cs PackStore.cs PackMenu.cs ModScanner.cs GameLocatorService.cs Program.cs Tests.cs PackTests.cs
        if ($LASTEXITCODE) { throw 'Test build failed' }
        & .\bin\Tests.exe
        if ($LASTEXITCODE) { throw 'Tests failed' }
        & $compiler /main:DesktopTests /out:bin\DesktopTests.exe @desktop DesktopTests.cs
        if ($LASTEXITCODE) { throw 'Desktop test build failed' }
        & .\bin\DesktopTests.exe
        if ($LASTEXITCODE) { throw 'Desktop tests failed' }
    }
} finally { Pop-Location }
