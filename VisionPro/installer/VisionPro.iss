#ifndef PayloadDir
  #error PayloadDir must be supplied
#endif
#ifndef PackageOutputDir
  #error PackageOutputDir must be supplied
#endif
#ifndef ProductVersion
  #error ProductVersion must be supplied
#endif

[Setup]
AppId={{C132E571-C57D-4216-B232-53ADFF65486F}
AppName=VisionPro DEVELOPMENT
AppVersion={#ProductVersion}
AppVerName=VisionPro {#ProductVersion} DEVELOPMENT (unsigned)
DefaultDirName={autopf}\VisionPro Development
DefaultGroupName=VisionPro DEVELOPMENT
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
PrivilegesRequired=admin
OutputDir={#PackageOutputDir}
OutputBaseFilename=VisionPro-DEVELOPMENT-Windows-x64-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName=VisionPro DEVELOPMENT
UninstallDisplayIcon={app}\VisionPro.exe
CloseApplications=no
RestartApplications=no
SetupLogging=yes
SignedUninstaller=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Excludes: "*LicenseIssuer*,*.pem,*.pfx,*.p12,*.key,*.snk,*.pvk,*.der,*.pkcs8,*.jks,*.keystore,*.kdbx"; Flags: ignoreversion recursesubdirs createallsubdirs

[Dirs]
; Do not modify an existing customer directory or its permissions.
Name: "{commonappdata}\VisionPro"; Permissions: users-modify; Flags: uninsneveruninstall; Check: CreateNewDataDirectory

[Icons]
Name: "{group}\VisionPro DEVELOPMENT"; Filename: "{app}\VisionPro.exe"; WorkingDir: "{app}"
Name: "{group}\Uninstall VisionPro DEVELOPMENT"; Filename: "{uninstallexe}"

[Code]
function CreateNewDataDirectory: Boolean;
begin
  Result := not DirExists(ExpandConstant('{commonappdata}\VisionPro'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  { Refuse /DIR overrides that could overwrite customer data. }
  if CompareText(RemoveBackslashUnlessRoot(ExpandConstant('{app}')),
    RemoveBackslashUnlessRoot(ExpandConstant('{autopf}\VisionPro Development'))) <> 0 then
    Result := 'The DEVELOPMENT installer must use its dedicated Program Files directory.';
  if FileExists(ExpandConstant('{commonappdata}\VisionPro')) then
    Result := 'The ProgramData data path is occupied by a file.';
end;

