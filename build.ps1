param([switch]$Test)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    New-Item -ItemType Directory -Force bin | Out-Null
    & $compiler /nologo /warnaserror /out:bin\StardewModManager.exe /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll GameLauncher.cs PackStore.cs PackMenu.cs ModScanner.cs GameLocatorService.cs Program.cs
    if ($LASTEXITCODE) { throw 'Build failed' }
    if ($Test) {
        & $compiler /nologo /warnaserror /target:winexe /out:bin\FakeSmapi.exe FakeSmapi.cs
        if ($LASTEXITCODE) { throw 'Fake SMAPI build failed' }
        & $compiler /nologo /warnaserror /out:bin\Tests.exe /main:Tests /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll GameLauncher.cs PackStore.cs PackMenu.cs ModScanner.cs GameLocatorService.cs Program.cs Tests.cs PackTests.cs
        if ($LASTEXITCODE) { throw 'Test build failed' }
        & .\bin\Tests.exe
        if ($LASTEXITCODE) { throw 'Tests failed' }
    }
} finally { Pop-Location }
