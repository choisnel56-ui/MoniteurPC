; Installateur de Moniteur PC (Inno Setup 6)
; Compiler :  "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" MoniteurPC.iss
; Prérequis :  dotnet publish ..\MoniteurPC.csproj -c Release -r win-x64 --self-contained true -o app

#define AppName "Moniteur PC"
#define AppVersion "1.0.1"
#define AppExe "MoniteurPC.exe"
#define TaskName "MoniteurPC"

[Setup]
AppId={{8F3C2A51-6B7E-4D2A-9C1F-2E5B7A9D4C10}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 11 minimum
MinVersion=10.0.22000
OutputDir=Output
OutputBaseFilename=MoniteurPC-Setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
SetupLogging=yes

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; GroupDescription: "Raccourcis :"
Name: "startup"; Description: "Démarrer le widget avec Windows (sans demande d'autorisation)"; GroupDescription: "Démarrage :"
Name: "pawnio"; Description: "Installer le pilote PawnIO 2.2.0 (nécessaire pour la température et la puissance du processeur)"; GroupDescription: "Pilote :"; Check: not PawnIOInstalled

[Files]
Source: "app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; DestName: "THIRD-PARTY-NOTICES.txt"
Source: "redist\PawnIO_setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Tasks: pawnio

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\Désinstaller {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; Pilote PawnIO (installateur officiel signé, commande silencieuse documentée dans winget)
Filename: "{tmp}\PawnIO_setup.exe"; Parameters: "-install -silent"; StatusMsg: "Installation du pilote PawnIO…"; Flags: waituntilterminated; Tasks: pawnio
; Démarrage automatique : tâche planifiée à l'ouverture de session, droits élevés, sans limite de durée
Filename: "{sys}\schtasks.exe"; Parameters: "/Create /TN ""{#TaskName}"" /TR ""\""{app}\{#AppExe}\"""" /SC ONLOGON /RL HIGHEST /F /DELAY 0000:20"; StatusMsg: "Configuration du démarrage automatique…"; Flags: runhidden waituntilterminated; Tasks: startup
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""Set-ScheduledTask -TaskName '{#TaskName}' -Settings (New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries)"""; Flags: runhidden waituntilterminated; Tasks: startup
; Lancer le widget à la fin
Filename: "{app}\{#AppExe}"; Description: "Lancer {#AppName} maintenant"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
; Fermeture propre (le widget annule le Boost et rend le ventilateur au pilote), puis forcée si besoin
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""Get-Process MoniteurPC -EA 0 | % {{ $_.CloseMainWindow() | Out-Null }; Start-Sleep 3; Stop-Process -Name MoniteurPC -Force -EA 0"""; Flags: runhidden waituntilterminated; RunOnceId: "CloseWidget"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#TaskName}"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteTask"

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\MoniteurPC"

[Code]
function PawnIOInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\PawnIO');
end;

// Avant de copier les fichiers : fermer proprement un widget déjà lancé (mise à jour).
procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep = ssInstall then
    Exec('powershell.exe',
      '-NoProfile -ExecutionPolicy Bypass -Command "Get-Process MoniteurPC -EA 0 | % { $_.CloseMainWindow() | Out-Null }; Start-Sleep 3; Stop-Process -Name MoniteurPC -Force -EA 0"',
      '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if PawnIOInstalled then
    Log('PawnIO déjà installé : tâche du pilote masquée.');
end;
