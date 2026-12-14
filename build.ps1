$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Push-Location -LiteralPath $PSScriptRoot
try {
    $options = @('/nologo', '/codepage:65001', '/platform:x64', '/optimize+', '/warnaserror+')
    $test = Join-Path ([IO.Path]::GetTempPath()) ("GuardTests-" + [guid]::NewGuid() + ".exe")
    try {
        & $compiler @options "/out:$test" Guard.cs Tests.cs
        if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
        & $test
        if ($LASTEXITCODE -ne 0) { throw 'Guard tests failed.' }
        & $compiler @options "/out:$test" /main:OneDriveProxyGuard.LayoutTests /win32manifest:app.manifest Guard.cs Program.cs Dashboard.cs Tests.cs LayoutTests.cs
        if ($LASTEXITCODE -ne 0) { throw 'Layout test compilation failed.' }
        & $test
        if ($LASTEXITCODE -ne 0) { throw 'Layout tests failed.' }
    } finally {
        if (Test-Path -LiteralPath $test) { Remove-Item -LiteralPath $test }
    }
    & $compiler @options /target:winexe /out:OneDriveGuard.exe /win32manifest:app.manifest Guard.cs Program.cs Dashboard.cs
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    Write-Output 'Built OneDriveGuard.exe'
} finally {
    Pop-Location
}
