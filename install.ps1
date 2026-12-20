<#
.SYNOPSIS
    Installiert oder entfernt FanMonitor fuer den aktuellen Benutzer (ohne Administratorrechte). Das installierte Programm selbst braucht fuer die Lueftersteuerung Administratorrechte (es bietet dafuer den Neustart per UAC an).

.DESCRIPTION
    Fehlt die .NET-9-Desktop-Runtime (oder zum Bauen das .NET-9-SDK), wird sie automatisch installiert:
    zuerst per winget (systemweit, Windows fragt einmal nach Administratorrechten), sonst mit dem
    offiziellen dotnet-install-Skript von Microsoft fuer den aktuellen Benutzer. -NoAutoInstall schaltet das ab.
    Mit -SelfContained wird die Runtime in die App eingebaut; dann braucht der PC keine .NET-Runtime
    (zum Bauen ist weiterhin das SDK noetig, es sei denn, -NoBuild verwendet einen fertigen Ordner).

    Installieren: baut die Release-Version (dotnet publish), kopiert sie nach
    %LOCALAPPDATA%\Programs\FanMonitor, legt eine Startmenue-Verknuepfung an und startet auf Wunsch.
    Deinstallieren (-Uninstall): beendet das Programm und entfernt Programmordner, Verknuepfungen
    und Startmenue-Eintraege. Die Daten (CS_003.02_FanMonitor) bleiben erhalten, ausser mit -RemoveData.
    Mit -WhatIf wird nur angezeigt, was passieren wuerde.

.EXAMPLE
    .\install.ps1
    Baut und installiert mit Startmenue-Verknuepfung.

.EXAMPLE
    .\install.ps1 -DesktopShortcut -Autostart -Start
    Zusaetzlich Desktop-Verknuepfung, Autostart mit Administratorrechten und Programmstart.

.EXAMPLE
    .\install.ps1 -AutostartOnly
    Richtet nur den Autostart ein (geplante Aufgabe), ohne neu zu bauen oder zu installieren.

.EXAMPLE
    .\install.ps1 -Uninstall -RemoveData -WhatIf
    Zeigt, was eine vollstaendige Deinstallation entfernen wuerde.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\FanMonitor'),
    [switch]$Uninstall,
    [switch]$NoBuild,          # vorhandenen Ordner "publish" verwenden statt neu zu bauen
    [switch]$NoStartMenu,
    [switch]$DesktopShortcut,
    [switch]$Start,
    [switch]$Autostart,        # Autostart bei der Anmeldung MIT Administratorrechten (geplante Aufgabe, einmal UAC beim Einrichten)
    [switch]$AutostartOnly,    # nur den Autostart einrichten, nichts bauen oder installieren
    [switch]$RemoveData,       # nur mit -Uninstall: auch den Datenordner loeschen
    [switch]$NoAutoInstall,    # fehlendes .NET nicht automatisch installieren
    [switch]$SelfContained,    # .NET-Runtime in die App einbauen (groesser, braucht aber keine Runtime auf dem PC)
    [string]$DotnetInstallDir = (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'),  # Ziel der Benutzer-Installation
    [switch]$AssumeMissing     # nur zum Testen: so tun, als waere .NET nicht vorhanden
)

$ErrorActionPreference = 'Stop'
$App      = 'FanMonitor'
$Exe      = 'FanMonitor.exe'
$Project  = 'src\FanMonitor\FanMonitor.csproj'
$DataName = 'CS_003.02_FanMonitor'
$Root     = $PSScriptRoot
$InstallDir = [IO.Path]::GetFullPath($InstallDir)

$StartMenuLnk = Join-Path ([Environment]::GetFolderPath('Programs')) "$App.lnk"
$DesktopLnk   = Join-Path ([Environment]::GetFolderPath('Desktop')) "$App.lnk"

function Get-DataDir {
    $base = $env:MWG_DATASPACE
    if ([string]::IsNullOrWhiteSpace($base)) { $base = 'D:\Dataspace' }
    Join-Path $base $DataName
}

function Stop-App {
    # Beendet nur Instanzen, die aus dem Installationsordner laufen.
    Get-Process -Name $App -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object {
            if ($PSCmdlet.ShouldProcess("$App (PID $($_.Id))", 'Beenden')) {
                $_ | Stop-Process -Force
                $_ | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
            }
        }
}

function Assert-SafeInstallDir {
    # Verhindert, dass ein falsch gesetzter Pfad einen fremden Ordner loescht.
    if (-not (Test-Path $InstallDir)) { return }
    $hasFiles = [bool](Get-ChildItem $InstallDir -Force -ErrorAction SilentlyContinue | Select-Object -First 1)
    if ($hasFiles -and -not (Test-Path (Join-Path $InstallDir $Exe))) {
        throw "Der Ordner '$InstallDir' enthaelt Dateien, aber kein $Exe. Aus Sicherheitsgruenden wird er nicht angefasst."
    }
}

function New-Shortcut([string]$Path) {
    if ($PSCmdlet.ShouldProcess($Path, 'Verknuepfung anlegen')) {
        $shell = New-Object -ComObject WScript.Shell
        $lnk = $shell.CreateShortcut($Path)
        $lnk.TargetPath = Join-Path $InstallDir $Exe
        $lnk.WorkingDirectory = $InstallDir
        $lnk.Description = $App
        # Das Symbol ausdruecklich angeben, damit Startmenue, Desktop und Taskleiste nicht ein altes aus dem Symbolcache zeigen.
        $lnk.IconLocation = "$(Join-Path $InstallDir $Exe),0"
        $lnk.Save()
        # "Als Administrator ausfuehren" setzen (Bit 0x20 im Flag-Byte 0x15 der .lnk-Datei): Die Lueftersteuerung braucht
        # Administratorrechte, Windows fragt dann bei jedem Start per UAC nach.
        $bytes = [IO.File]::ReadAllBytes($Path)
        $bytes[0x15] = $bytes[0x15] -bor 0x20
        [IO.File]::WriteAllBytes($Path, $bytes)
    }
}

function Remove-ShortcutIfOurs([string]$Path) {
    # Nur Verknuepfungen entfernen, die auf diese Installation zeigen.
    if (-not (Test-Path $Path)) { return }
    $target = (New-Object -ComObject WScript.Shell).CreateShortcut($Path).TargetPath
    if ($target -and $target.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase)) {
        if ($PSCmdlet.ShouldProcess($Path, 'Verknuepfung entfernen')) { Remove-Item $Path -Force }
    }
}

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Invoke-Elevated([string]$Command) {
    # Fuehrt Befehle mit Administratorrechten aus; ohne diese fragt Windows einmal per UAC nach.
    if (Test-Admin) { & ([scriptblock]::Create($Command)); return }
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Command))
    $p = Start-Process powershell -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', $encoded -Verb RunAs -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "Der Befehl mit Administratorrechten ist fehlgeschlagen (Exit $($p.ExitCode))." }
}

function Register-AutostartTask {
    # Geplante Aufgabe "bei Anmeldung, mit hoechsten Rechten": Ein Eintrag im Benutzerprofil (Run-Schluessel) kann keine
    # Administratorrechte anfordern, eine solche Aufgabe schon - ohne UAC-Rueckfrage bei jeder Anmeldung.
    $exePath = Join-Path $InstallDir $Exe
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    if (-not $PSCmdlet.ShouldProcess("Aufgabe $App (bei Anmeldung, hoechste Rechte)", 'Autostart einrichten')) { return }
    Invoke-Elevated @"
`$a = New-ScheduledTaskAction -Execute '$exePath' -WorkingDirectory '$InstallDir'
`$t = New-ScheduledTaskTrigger -AtLogOn -User '$user'
`$pr = New-ScheduledTaskPrincipal -UserId '$user' -LogonType Interactive -RunLevel Highest
`$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName '$App' -Action `$a -Trigger `$t -Principal `$pr -Settings `$s -Force | Out-Null
"@
    Write-Host "Autostart eingerichtet: geplante Aufgabe '$App' (bei Anmeldung, mit Administratorrechten)."
}

function Unregister-AutostartTask {
    if (-not (Get-ScheduledTask -TaskName $App -ErrorAction SilentlyContinue)) { return }
    if ($PSCmdlet.ShouldProcess("Aufgabe $App", 'Autostart entfernen')) {
        Invoke-Elevated "Unregister-ScheduledTask -TaskName '$App' -Confirm:`$false"
    }
}

function Find-Dotnet {
    if ($AssumeMissing) { return $null }
    $candidates = @()
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $candidates += $cmd.Source }
    if ($env:DOTNET_ROOT) { $candidates += (Join-Path $env:DOTNET_ROOT 'dotnet.exe') }
    $candidates += (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe')
    $candidates += (Join-Path $DotnetInstallDir 'dotnet.exe')
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    return $null
}

function Get-DotnetState {
    $exe = Find-Dotnet
    if (-not $exe) { return [pscustomobject]@{ Path = $null; Runtime = $false; Sdk = $false } }
    $runtimes = & $exe --list-runtimes 2>$null
    $sdks     = & $exe --list-sdks 2>$null
    [pscustomobject]@{
        Path    = $exe
        Runtime = [bool]($runtimes | Select-String 'Microsoft\.WindowsDesktop\.App 9\.')
        Sdk     = [bool]($sdks | Select-String '^9\.')
    }
}

function Update-SessionPath {
    # Nach einer Installation die neuen Pfade in diese Sitzung uebernehmen.
    $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $user    = [Environment]::GetEnvironmentVariable('Path', 'User')
    $env:Path = "$machine;$user"
}

function Test-GlobalDotnet {
    # Gibt es bereits ein systemweites .NET (Programme, PATH)? Dann darf DOTNET_ROOT nicht umgebogen werden.
    if ($AssumeMissing) { return $false }
    if (Test-Path (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe')) { return $true }
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    return [bool]($cmd -and -not $cmd.Source.StartsWith($DotnetInstallDir, [StringComparison]::OrdinalIgnoreCase))
}

function Test-DotnetOk($State, [bool]$NeedSdk, [bool]$NeedRuntime) {
    return ($State.Path -and (-not $NeedRuntime -or $State.Runtime) -and (-not $NeedSdk -or $State.Sdk))
}

function Install-Dotnet([bool]$NeedSdk, [bool]$NeedRuntime) {
    $what = if ($NeedSdk) { '.NET-9-SDK' } else { '.NET-9-Desktop-Runtime' }
    $id   = if ($NeedSdk) { 'Microsoft.DotNet.SDK.9' } else { 'Microsoft.DotNet.DesktopRuntime.9' }
    if ($NoAutoInstall) {
        throw "$what nicht gefunden. Automatische Installation ist mit -NoAutoInstall abgeschaltet. Manuell: https://dotnet.microsoft.com/download/dotnet/9.0"
    }
    Write-Host "$what fehlt und wird installiert ..."
    if (-not $PSCmdlet.ShouldProcess($what, 'Installieren (winget, sonst dotnet-install)')) { return }

    # 1. winget: systemweit, Windows fragt einmal nach Administratorrechten.
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        Write-Host "  winget install $id (Windows fragt eventuell nach Administratorrechten) ..."
        & winget install --id $id -e --silent --accept-package-agreements --accept-source-agreements
        Update-SessionPath
        if (Test-DotnetOk (Get-DotnetState) $NeedSdk $NeedRuntime) { return }
        Write-Warning 'winget hat .NET nicht bereitgestellt. Versuche das dotnet-install-Skript von Microsoft.'
    }

    # 2. dotnet-install.ps1: nur fuer den aktuellen Benutzer, keine Administratorrechte.
    $globalExists = Test-GlobalDotnet
    if ($NeedRuntime -and $globalExists) {
        # Ein benutzerweites DOTNET_ROOT wuerde die Runtimes aller anderen .NET-Programme verdecken.
        throw ('Auf diesem PC gibt es ein systemweites .NET ohne die benoetigte Desktop-Runtime. ' +
               'Eine benutzerweite Installation wuerde andere .NET-Programme stoeren. ' +
               'Bitte als Administrator installieren (winget install Microsoft.DotNet.DesktopRuntime.9) ' +
               'oder mit -SelfContained eine App ohne benoetigte Runtime bauen.')
    }
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $script = Join-Path ([IO.Path]::GetTempPath()) 'dotnet-install.ps1'
    Write-Host '  Lade das offizielle dotnet-install-Skript (https://dot.net/v1/dotnet-install.ps1) ...'
    Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script -UseBasicParsing
    if ($NeedSdk) {
        & $script -Channel 9.0 -InstallDir $DotnetInstallDir -NoPath
    } else {
        & $script -Channel 9.0 -Runtime windowsdesktop -InstallDir $DotnetInstallDir -NoPath
    }
    if ($NeedRuntime) {
        # Es gibt kein anderes .NET: die benutzerweite Installation per DOTNET_ROOT bekannt machen.
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT', $DotnetInstallDir, 'User')
        $env:DOTNET_ROOT = $DotnetInstallDir
        Write-Host "  .NET liegt in $DotnetInstallDir. DOTNET_ROOT ist fuer Ihr Konto gesetzt."
        Write-Host '  Programme aus dem Startmenue sehen die neue Variable erst nach einer erneuten Windows-Anmeldung.'
    } else {
        Write-Host "  .NET-SDK liegt in $DotnetInstallDir (nur zum Bauen, keine Umgebungsvariable gesetzt)."
    }
    if (-not (Test-DotnetOk (Get-DotnetState) $NeedSdk $NeedRuntime)) {
        throw "$what konnte nicht installiert werden. Bitte manuell installieren: https://dotnet.microsoft.com/download/dotnet/9.0"
    }
}

function Confirm-Dotnet([bool]$NeedSdk, [bool]$NeedRuntime) {
    if (-not $NeedSdk -and -not $NeedRuntime) { return 'dotnet' }   # nichts zu pruefen
    $state = Get-DotnetState
    if (Test-DotnetOk $state $NeedSdk $NeedRuntime) { return $state.Path }
    Install-Dotnet $NeedSdk $NeedRuntime
    $state = Get-DotnetState
    if ($state.Path) { return $state.Path }
    return 'dotnet'   # nur im -WhatIf-Lauf erreichbar
}

# ---------------------------------------------------------------- Deinstallieren
if ($Uninstall) {
    Write-Host "Deinstalliere $App aus $InstallDir ..."
    Stop-App
    Remove-ShortcutIfOurs $StartMenuLnk
    Remove-ShortcutIfOurs $DesktopLnk
    Unregister-AutostartTask
    Assert-SafeInstallDir
    if (Test-Path $InstallDir) {
        if ($PSCmdlet.ShouldProcess($InstallDir, 'Programmordner loeschen')) { Remove-Item $InstallDir -Recurse -Force }
    }
    $data = Get-DataDir
    if ($RemoveData) {
        if (Test-Path $data) {
            if ($PSCmdlet.ShouldProcess($data, 'Datenordner loeschen')) { Remove-Item $data -Recurse -Force }
        }
    } else {
        Write-Host "Die Daten bleiben erhalten: $data  (zum Loeschen: -RemoveData)"
    }
    Write-Host 'Fertig.'
    return
}

# ---------------------------------------------------------------- Nur Autostart
if ($AutostartOnly) {
    Register-AutostartTask
    return
}

# ---------------------------------------------------------------- Installieren
# Zum Bauen wird das SDK gebraucht, zum Ausfuehren die Desktop-Runtime (ausser bei -SelfContained).
$DotnetExe = Confirm-Dotnet (-not $NoBuild) (-not $SelfContained)

if ($NoBuild) {
    $source = Join-Path $Root 'publish'
    if (-not (Test-Path (Join-Path $source $Exe))) { throw "Kein $Exe unter '$source'. Zuerst bauen oder -NoBuild weglassen." }
} else {
    $source = Join-Path ([IO.Path]::GetTempPath()) "$App-publish"
    if (Test-Path $source) { Remove-Item $source -Recurse -Force }
    Write-Host "Baue $App ..."
    if ($PSCmdlet.ShouldProcess($Project, 'Bauen (dotnet publish)')) {
        $publishArgs = @('publish', (Join-Path $Root $Project), '-c', 'Release', '-o', $source, '--nologo', '-v', 'quiet')
        if ($SelfContained) { $publishArgs += @('--self-contained', 'true', '-r', 'win-x64') }
        & $DotnetExe @publishArgs
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish ist fehlgeschlagen (Exit $LASTEXITCODE)." }
    }
}

Assert-SafeInstallDir
Stop-App

if ($PSCmdlet.ShouldProcess($InstallDir, "Programmdateien kopieren (aus $source)")) {
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    Copy-Item (Join-Path $source '*') $InstallDir -Recurse -Force
}

if (-not $NoStartMenu)  { New-Shortcut $StartMenuLnk }
if ($DesktopShortcut)   { New-Shortcut $DesktopLnk }
if ($Autostart) { Register-AutostartTask }

Write-Host "$App installiert nach $InstallDir"
Write-Host "Daten: $(Get-DataDir)"
if ($Start) {
    if ($PSCmdlet.ShouldProcess((Join-Path $InstallDir $Exe), 'Starten')) { Start-Process (Join-Path $InstallDir $Exe) }
}
