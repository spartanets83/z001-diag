#ifndef Rid
  #define Rid "win-x64"
#endif
#ifndef ReleaseVersion
  #error ReleaseVersion required
#endif
#define Input "..\artifacts\stage-7-rc10\" + Rid
[Setup]
AppId=Z001Diag
AppName=Z001 Diag
AppVersion={#ReleaseVersion}
AppPublisher=Z001 Diag contributors
DefaultDirName={localappdata}\Programs\Z001Diag
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
#if Rid == "win-arm64"
ArchitecturesAllowed=arm64
#else
ArchitecturesAllowed=x64compatible
#endif
OutputDir=..\artifacts\stage-7-rc10
OutputBaseFilename=z001-diag-{#Rid}-setup
UninstallDisplayIcon={app}\App\Z001Diag.App.exe
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "{#Input}\*"; DestDir: "{app}"; Excludes: "portable.flag,App\portable.flag"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{userprograms}\Z001 Diag"; Filename: "{app}\App\Z001Diag.App.exe"; WorkingDir: "{app}\App"

[CustomMessages]
en.RemoveSessions=Also delete Z001 Diag sessions in the following folder? This cannot be undone.%n%1
ru.RemoveSessions=Удалить также сессии Z001 Diag из этой папки? Восстановить их будет нельзя.%n%1

[Code]
function Attributes(Path: string): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function PlainDir(Path: string): Boolean;
begin
  Result := DirExists(Path) and ((Attributes(Path) and $400) = 0);
end;

function SessionName(Name: string): Boolean;
var
  I: Integer;
begin
  Result := False;
  if Length(Name) <> 32 then Exit;
  for I := 1 to 32 do
    if Pos(Name[I], '0123456789abcdef') = 0 then Exit;
  Result := True;
end;

procedure RemoveSessions(Root: string);
var
  Item: TFindRec;
  Path: string;
  Marker: AnsiString;
begin
  if not PlainDir(Root) then Exit;
  if UninstallSilent then Exit;
  if MsgBox(FmtMessage(CustomMessage('RemoveSessions'), [Root]),
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then Exit;
  if FindFirst(Root + '\*', Item) then
  try
    repeat
      Path := Root + '\' + Item.Name;
      if SessionName(Item.Name) and PlainDir(Path) and FileExists(Path + '\records.sqlite') and
          FileExists(Path + '\z001.session') and
          ((Attributes(Path + '\z001.session') and $400) = 0) and
          LoadStringFromFile(Path + '\z001.session', Marker) and (String(Marker) = Item.Name) then
      begin
        DeleteFile(Path + '\records.sqlite-wal');
        DeleteFile(Path + '\records.sqlite-shm');
        DeleteFile(Path + '\records.sqlite');
        DeleteFile(Path + '\trace.jsonl');
        DeleteFile(Path + '\z001.session');
        RemoveDir(Path);
      end;
    until not FindNext(Item);
  finally
    FindClose(Item);
  end;
  RemoveDir(Root);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Config: string;
  Item: TFindRec;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  Config := ExpandConstant('{userappdata}\Z001Diag');
  if PlainDir(Config) then
  begin
    DeleteFile(Config + '\settings.json');
    DeleteFile(Config + '\settings.json.tmp');
    if PlainDir(Config + '\logs') then
    begin
      if FindFirst(Config + '\logs\diag*.log', Item) then
      try
        repeat
          if (Item.Name = 'diag.log') or
              ((Copy(Item.Name, 1, 5) = 'diag_') and
               (StrToIntDef(Copy(Item.Name, 6, Length(Item.Name) - 9), -1) >= 0)) then
            DeleteFile(Config + '\logs\' + Item.Name);
        until not FindNext(Item);
      finally
        FindClose(Item);
      end;
      RemoveDir(Config + '\logs');
    end;
    RemoveDir(Config);
  end;
  RemoveSessions(ExpandConstant('{userdocs}\Z001Diag'));
end;
