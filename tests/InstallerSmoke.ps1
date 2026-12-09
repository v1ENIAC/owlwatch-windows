$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP "Owlwatch installer smoke $([Guid]::NewGuid().ToString('N'))"
$installDir = Join-Path $root "User's Owlwatch"
$otherDir = Join-Path $root "Portable Owlwatch"
$installedExe = Join-Path $installDir 'Owlwatch.exe'
$oldSetup = Join-Path $root 'old-setup.exe'
$fixtureExe = Join-Path $root 'lock-holder.exe'
$portableFixture = $null
$appFixture = $null

function Invoke-Installer([string] $Executable, [string] $Name, [string[]] $Arguments) {
    $log = Join-Path $root "$Name.log"
    $argsList = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$log`"") + $Arguments
    $process = Start-Process -FilePath $Executable -ArgumentList $argsList -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        if (Test-Path $log) { Get-Content $log -Tail 80 }
        throw "$Name exited with code $($process.ExitCode)"
    }
}

function Start-LockedImage([string] $Path, [switch] $Installed) {
    # Use a Windows executable image to hold the same OS file lock, independent of WebView2 or a webcam.
    Copy-Item -LiteralPath $fixtureExe -Destination $Path -Force
    $process = if ($Installed) {
        Start-Process -FilePath $Path -ArgumentList 'installed' -PassThru
    } else {
        Start-Process -FilePath $Path -PassThru
    }
    Start-Sleep -Milliseconds 300
    if ($process.HasExited) { throw "Fixture failed to start: $Path" }
    if ($Installed) {
        $mutex = [Threading.Mutex]::OpenExisting('Global\OwlwatchDesktopSingleInstanceMutex')
        $mutex.Dispose()
    }
    return $process
}

New-Item -ItemType Directory -Force -Path $root, $otherDir | Out-Null
try {
    $fixtureSource = Join-Path $root 'lock-holder.cs'
    @'
using System.Threading;
class LockHolder
{
    static void Main(string[] args)
    {
        using (var mutex = args.Length > 0 ? new Mutex(false, @"Global\OwlwatchDesktopSingleInstanceMutex") : null)
            Thread.Sleep(-1);
    }
}
'@ | Set-Content $fixtureSource
    $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $csc /nologo /target:winexe "/out:$fixtureExe" $fixtureSource
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the Windows file-lock fixture.' }

    $publish = Join-Path $root 'publish'
    New-Item -ItemType Directory -Path $publish | Out-Null
    $portable = Join-Path $publish 'Owlwatch.exe'
    'class UpdatedOwlwatch { static void Main() {} }' | Set-Content $fixtureSource
    & $csc /nologo /target:winexe "/out:$portable" $fixtureSource
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the replacement fixture.' }

    $installerScript = Join-Path (Split-Path -Parent $PSScriptRoot) 'installer\Owlwatch.iss'
    $iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
    & $iscc "/DPublishDir=$publish" "/DOutputDirPath=$root" $installerScript
    if ($LASTEXITCODE -ne 0) { throw 'The replacement installer did not compile.' }
    $setup = Join-Path $root 'Owlwatch-Setup-x64.exe'

    $oldRelease = 'https://github.com/v1ENIAC/owlwatch-windows/releases/download/v1.7.8'
    Invoke-WebRequest "$oldRelease/Owlwatch-Setup-x64.exe" -OutFile $oldSetup
    $oldManifest = Invoke-RestMethod "$oldRelease/release-manifest-windows.json"
    if ((Get-FileHash $oldSetup -Algorithm SHA256).Hash -ne $oldManifest.sha256) {
        throw "The previous setup did not match its release manifest."
    }

    $installArgs = @("/DIR=`"$installDir`"", '/TASKS=""')
    Invoke-Installer $oldSetup 'install-old' $installArgs
    if (-not (Test-Path $installedExe)) { throw 'Previous release did not install.' }

    $appFixture = Start-LockedImage $installedExe -Installed
    $portableFixture = Start-LockedImage (Join-Path $otherDir 'Owlwatch.exe')
    Invoke-Installer $Setup 'upgrade' $installArgs
    if (-not $appFixture.WaitForExit(3000)) { throw 'Upgrade left the installed executable running.' }
    if ($portableFixture.HasExited) { throw 'Upgrade stopped the portable executable.' }
    $expected = (Get-FileHash $Portable -Algorithm SHA256).Hash
    if ((Get-FileHash $installedExe -Algorithm SHA256).Hash -ne $expected) {
        throw 'Upgrade did not install the new executable.'
    }

    $appFixture = Start-LockedImage $installedExe -Installed
    $uninstaller = Get-ChildItem -LiteralPath $installDir -Filter 'unins*.exe' | Select-Object -First 1
    if (-not $uninstaller) { throw 'Updated uninstaller missing.' }
    Invoke-Installer $uninstaller.FullName 'uninstall' @()
    if (-not $appFixture.WaitForExit(3000)) { throw 'Uninstall left the installed executable running.' }
    if (Test-Path $installedExe) { throw 'Uninstall left Owlwatch.exe behind.' }
    if ($portableFixture.HasExited) { throw 'Uninstall stopped the portable executable.' }

    Invoke-Installer $Setup 'reinstall' $installArgs
    if ((Get-FileHash $installedExe -Algorithm SHA256).Hash -ne $expected) {
        throw 'Reinstall at the same path failed.'
    }

    Write-Host 'Previous release upgrade, locked executable removal, and same-path reinstall passed.'
}
finally {
    foreach ($process in @($appFixture, $portableFixture)) {
        if ($process -and -not $process.HasExited) { Stop-Process -InputObject $process -Force }
    }
}
