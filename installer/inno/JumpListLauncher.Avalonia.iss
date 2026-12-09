#ifndef InstallerVersion
#define InstallerVersion "1.0.1"
#endif
#ifndef SetupIcon
#define SetupIcon "..\..\assets\branding\final\icon-stable.ico"
#endif
#define ProductName "JumpList Launcher"
; DEC-015: ProductName is the public display name. ShortcutName keeps the 1.0.0 Start Menu LNK name
; so an update reuses the same shortcut (pin and JumpList identity) without a duplicate.
#define ShortcutName "JumpList Launcher Avalonia"
#define InstallPath "{localappdata}\Programs\JumpListLauncher.Avalonia.General\app"

[Setup]
AppId={{A762261D-1DCA-4BB5-B481-0249DB892456}
AppName={#ProductName}
AppVersion={#InstallerVersion}
VersionInfoVersion={#InstallerVersion}
VersionInfoProductName={#ProductName}
VersionInfoDescription={#ProductName} Setup
SetupIconFile={#SetupIcon}
AppPublisher=Moz
DefaultDirName={#InstallPath}
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.22000
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
SetupArchitecture=x64
CloseApplications=no
RestartApplications=no
UninstallDisplayIcon={app}\Launcher.Avalonia.exe
OutputDir=..\output
OutputBaseFilename=JumpListLauncher-win-x64-{#InstallerVersion}-setup
Compression=lzma2

[Languages]
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"

[Files]
Source: "..\payload\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\{#ShortcutName}"; Filename: "{app}\Launcher.Avalonia.exe"; WorkingDir: "{app}"; AppUserModelID: "Moz.JumpListLauncher.Avalonia.General"

[Code]
const
  DirectoryAttribute = $10;
  ReparsePointAttribute = $400;
  InvalidAttributes = $FFFFFFFF;
  FileNotFound = 2;

var
  RemoveUserData: Boolean;

function GetFileAttributes(FileName: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall uninstallonly';



function ProductImageAvailable: Boolean;
var
  Image: String;
  Stream: TFileStream;
begin
  Result := True;
  Image := ExpandConstant('{#InstallPath}\Launcher.Avalonia.exe');
  if not FileExists(Image) then
    Exit;
  try
    Stream := TFileStream.Create(Image, fmOpenReadWrite or fmShareExclusive);
    Stream.Free;
  except
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if CompareText(WizardDirValue, ExpandConstant('{#InstallPath}')) <> 0 then
    Result := '指定された製品のインストール先を使用してください。'
  else if not ProductImageAvailable then
    Result := 'JumpList Launcher を正常終了し、製品ファイルを使用中の処理がないことを確認してください。';
end;

function InitializeUninstall: Boolean;
var
  Dialog: TSetupForm;
  Explanation: TNewStaticText;
  DeleteData: TNewCheckBox;
  ConfirmButton, CancelButton: TNewButton;
begin
  RemoveUserData := False;
  Result := False;
  if not ProductImageAvailable then begin
    Log('Product image is unavailable for exclusive access.');
    if not UninstallSilent then
      MsgBox('JumpList Launcher を正常終了してから、再度アンインストールしてください。', mbError, MB_OK);
    Exit;
  end;
  if UninstallSilent then begin
    Result := True;
    Exit;
  end;

  Dialog := CreateCustomForm(440, 180, True, True);
  try
    Dialog.Caption := 'アンインストールの確認';
    Dialog.Position := poScreenCenter;
    Explanation := TNewStaticText.Create(Dialog);
    Explanation.Parent := Dialog;
    Explanation.AutoSize := False;
    Explanation.WordWrap := True;
    Explanation.SetBounds(ScaleX(16), ScaleY(14), ScaleX(408), ScaleY(58));
    Explanation.Caption := '通常は設定を保持します。完全削除を選ぶと、設定や登録アイテムなどが削除されます。';

    DeleteData := TNewCheckBox.Create(Dialog);
    DeleteData.Parent := Dialog;
    DeleteData.SetBounds(ScaleX(16), ScaleY(82), ScaleX(408), ScaleY(28));
    DeleteData.Caption := '設定・登録アイテムなどのユーザーデータも削除する';
    DeleteData.Checked := False;

    ConfirmButton := TNewButton.Create(Dialog);
    ConfirmButton.Parent := Dialog;
    ConfirmButton.SetBounds(ScaleX(192), ScaleY(134), ScaleX(120), ScaleY(28));
    ConfirmButton.Caption := 'アンインストール';
    ConfirmButton.ModalResult := mrOk;
    ConfirmButton.Default := True;

    CancelButton := TNewButton.Create(Dialog);
    CancelButton.Parent := Dialog;
    CancelButton.SetBounds(ScaleX(320), ScaleY(134), ScaleX(104), ScaleY(28));
    CancelButton.Caption := 'キャンセル';
    CancelButton.ModalResult := mrCancel;
    CancelButton.Cancel := True;

    if Dialog.ShowModal <> mrOk then
      Exit;
    RemoveUserData := DeleteData.Checked;
    Result := True;
  finally
    Dialog.Free;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  LocalData, DataPath, Problem: String;
  Attributes: Cardinal;
  ErrorCode: Integer;
begin
  if (CurUninstallStep <> usPostUninstall) or UninstallSilent or
    not RemoveUserData then
    Exit;

  LocalData := RemoveBackslashUnlessRoot(ExpandConstant('{localappdata}'));
  Problem := '削除先を確認できませんでした。';
  // Verify the ancestors separately: DelTree checks the target and its descendants.
  if (Length(LocalData) > 3) and (Copy(LocalData, 2, 2) = ':\') and
    (CompareText(LocalData, ExpandFileName(LocalData)) = 0) then begin
    DataPath := AddBackslash(LocalData) + 'JumpListLauncher.Avalonia.General';
    Problem := '';
    while Length(LocalData) > 3 do begin
      Attributes := GetFileAttributes(LocalData);
      if (Attributes = InvalidAttributes) or
        ((Attributes and DirectoryAttribute) = 0) or
        ((Attributes and ReparsePointAttribute) <> 0) then begin
        Problem := '削除先の親フォルダーを安全に確認できませんでした。';
        Break;
      end;
      LocalData := ExtractFileDir(LocalData);
    end;

    if Problem = '' then begin
      Attributes := GetFileAttributes(DataPath);
      if Attributes = InvalidAttributes then begin
        ErrorCode := DLLGetLastError;
        if ErrorCode <> FileNotFound then
          Problem := 'データフォルダーを確認できませんでした。' +
            ' (Windows エラー ' + IntToStr(ErrorCode) + ')';
      end else if (Attributes and DirectoryAttribute) = 0 then
        Problem := '削除先がフォルダーではありません。'
      else if not DelTree(DataPath, True, True, True) then
        Problem := 'データフォルダーの一部または全部を削除できませんでした。';
    end;
  end;

  if Problem <> '' then begin
    Log('User data deletion incomplete: ' + DataPath + ' ' + Problem);
    MsgBox(Problem + #13#10 +
      'ユーザーデータが残っている可能性があります。' + #13#10 + DataPath,
      mbError, MB_OK);
  end else
    Log('User data directory removed or already absent: ' + DataPath);
end;
