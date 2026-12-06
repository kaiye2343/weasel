// WeaselSetup.cpp : main source file for WeaselSetup.exe
//

#include "stdafx.h"

#include "resource.h"
#include "WeaselUtility.h"
#include <cwctype>
#include <exdisp.h>
#include <shldisp.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <tlhelp32.h>

#include "InstallOptionsDlg.h"

#include <ShellScalingApi.h>
#pragma comment(lib, "Shcore.lib")
CAppModule _Module;

static int Run(LPTSTR lpCmdLine);
static bool IsProcAdmin();
static int RestartAsAdmin(LPTSTR lpCmdLine);

int WINAPI _tWinMain(HINSTANCE hInstance,
                     HINSTANCE /*hPrevInstance*/,
                     LPTSTR lpstrCmdLine,
                     int /*nCmdShow*/) {
  HRESULT hRes = ::CoInitialize(NULL);
  ATLASSERT(SUCCEEDED(hRes));

  AtlInitCommonControls(
      ICC_BAR_CLASSES);  // add flags to support other controls

  hRes = _Module.Init(NULL, hInstance);
  ATLASSERT(SUCCEEDED(hRes));

  LANGID langId = get_language_id();
  SetThreadUILanguage(langId);
  SetThreadLocale(langId);

  int nRet = Run(lpstrCmdLine);

  _Module.Term();
  ::CoUninitialize();

  return nRet;
}
int install(bool hant, bool silent, bool old_ime_support);
int uninstall(bool silent);
bool has_installed();

static std::wstring install_dir() {
  WCHAR exe_path[MAX_PATH] = {0};
  DWORD len = GetModuleFileNameW(GetModuleHandle(NULL), exe_path, _countof(exe_path));
  if (len == 0 || len >= _countof(exe_path))
    return L"";
  std::wstring dir(exe_path, len);
  size_t pos = dir.find_last_of(L"\\/");
  if (pos != std::wstring::npos)
    dir.resize(pos);
  return dir;
}

static bool WaitForWeaselServerExit(DWORD timeout_ms) {
  DWORD current_session = 0;
  const bool has_session =
      ProcessIdToSessionId(GetCurrentProcessId(), &current_session) != FALSE;
  const ULONGLONG start = GetTickCount64();

  while (true) {
    bool found = false;
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap != INVALID_HANDLE_VALUE) {
      PROCESSENTRY32W pe = {sizeof(pe)};
      if (Process32FirstW(snap, &pe)) {
        do {
          if (pe.th32ProcessID != GetCurrentProcessId() &&
              _wcsicmp(pe.szExeFile, L"WeaselServer.exe") == 0) {
            DWORD pid_session = 0;
            if (!has_session ||
                (ProcessIdToSessionId(pe.th32ProcessID, &pid_session) &&
                 pid_session == current_session)) {
              found = true;
              HANDLE proc = OpenProcess(SYNCHRONIZE, FALSE, pe.th32ProcessID);
              if (proc) {
                const ULONGLONG elapsed = GetTickCount64() - start;
                const DWORD wait_slice =
                    elapsed < timeout_ms
                        ? static_cast<DWORD>(
                              (timeout_ms - elapsed) < 100
                                  ? (timeout_ms - elapsed)
                                  : 100)
                        : 0;
                WaitForSingleObject(proc, wait_slice);
                CloseHandle(proc);
              }
            }
          }
        } while (Process32NextW(snap, &pe));
      }
      CloseHandle(snap);
    }

    if (!found)
      return true;
    if (GetTickCount64() - start >= timeout_ms)
      return false;
    Sleep(50);
  }
}

static void EnableProcessPrivilege(LPCWSTR privilege_name) {
  HANDLE token = NULL;
  if (!OpenProcessToken(GetCurrentProcess(),
                        TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, &token))
    return;
  TOKEN_PRIVILEGES tp = {};
  if (LookupPrivilegeValueW(NULL, privilege_name, &tp.Privileges[0].Luid)) {
    tp.PrivilegeCount = 1;
    tp.Privileges[0].Attributes = SE_PRIVILEGE_ENABLED;
    AdjustTokenPrivileges(token, FALSE, &tp, sizeof(tp), NULL, NULL);
  }
  CloseHandle(token);
}

static bool LaunchViaCreateProcess(const std::wstring& exe_path,
                                   const std::wstring& params,
                                   const std::wstring& work_dir,
                                   WORD show_cmd,
                                   bool wait_for_exit) {
  std::wstring cmd = L"\"" + exe_path + L"\"";
  if (!params.empty()) {
    cmd += L" ";
    cmd += params;
  }
  STARTUPINFOW si = {sizeof(si)};
  si.dwFlags = STARTF_USESHOWWINDOW;
  si.wShowWindow = show_cmd;
  PROCESS_INFORMATION pi = {};
  if (!CreateProcessW(exe_path.c_str(), &cmd[0], NULL, NULL, FALSE, 0, NULL,
                      work_dir.empty() ? NULL : work_dir.c_str(), &si, &pi)) {
    return false;
  }
  if (wait_for_exit) {
    WaitForSingleObject(pi.hProcess, 15000);
  }
  CloseHandle(pi.hThread);
  CloseHandle(pi.hProcess);
  return true;
}

static bool LaunchViaExplorerAutomation(const std::wstring& exe_path,
                                        const std::wstring& params,
                                        const std::wstring& work_dir,
                                        WORD show_cmd) {
  CComPtr<IShellWindows> shell_windows;
  if (FAILED(shell_windows.CoCreateInstance(CLSID_ShellWindows, NULL,
                                            CLSCTX_LOCAL_SERVER)))
    return false;

  CComVariant empty;
  long desktop_hwnd = 0;
  CComPtr<IDispatch> desktop_disp;
  if (FAILED(shell_windows->FindWindowSW(&empty, &empty, SWC_DESKTOP,
                                         &desktop_hwnd, SWFO_NEEDDISPATCH,
                                         &desktop_disp)) ||
      !desktop_disp)
    return false;

  CComPtr<IServiceProvider> service_provider;
  if (FAILED(desktop_disp.QueryInterface(&service_provider)) ||
      !service_provider)
    return false;

  static const GUID kSidTopLevelBrowser = {
      0x4C96BE40,
      0x915C,
      0x11CF,
      {0x99, 0xD3, 0x00, 0xAA, 0x00, 0x4A, 0xE8, 0x37}};
  CComPtr<IShellBrowser> shell_browser;
  if (FAILED(service_provider->QueryService(kSidTopLevelBrowser,
                                            IID_PPV_ARGS(&shell_browser))) ||
      !shell_browser)
    return false;

  CComPtr<IShellView> shell_view;
  if (FAILED(shell_browser->QueryActiveShellView(&shell_view)) || !shell_view)
    return false;

  CComPtr<IDispatch> folder_disp;
  if (FAILED(shell_view->GetItemObject(SVGIO_BACKGROUND,
                                       IID_PPV_ARGS(&folder_disp))) ||
      !folder_disp)
    return false;

  CComPtr<IShellFolderViewDual> folder_view;
  if (FAILED(folder_disp.QueryInterface(&folder_view)) || !folder_view)
    return false;

  CComPtr<IDispatch> app_disp;
  if (FAILED(folder_view->get_Application(&app_disp)) || !app_disp)
    return false;

  CComPtr<IShellDispatch2> shell_dispatch;
  if (FAILED(app_disp.QueryInterface(&shell_dispatch)) || !shell_dispatch)
    return false;

  CComBSTR file_bstr(exe_path.c_str());
  CComVariant args_var(params.c_str());
  CComVariant dir_var(work_dir.c_str());
  CComVariant op_var(L"open");
  CComVariant show_var(static_cast<int>(show_cmd));
  return SUCCEEDED(shell_dispatch->ShellExecute(file_bstr, args_var, dir_var,
                                                op_var, show_var));
}

static bool LaunchAsDesktopUser(const std::wstring& exe_path,
                                const std::wstring& params,
                                WORD show_cmd) {
  std::wstring work_dir = exe_path;
  const size_t sep = work_dir.find_last_of(L"\\/");
  if (sep != std::wstring::npos)
    work_dir.resize(sep);
  else
    work_dir.clear();

  if (IsProcAdmin()) {
    HWND shell_wnd = GetShellWindow();
    DWORD shell_pid = 0;
    if (shell_wnd && GetWindowThreadProcessId(shell_wnd, &shell_pid) &&
        shell_pid != 0) {
      HANDLE shell_proc =
          OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, shell_pid);
      if (shell_proc) {
        HANDLE shell_token = NULL;
        bool shell_unelevated = false;
        if (OpenProcessToken(shell_proc, TOKEN_DUPLICATE | TOKEN_QUERY,
                             &shell_token)) {
          TOKEN_ELEVATION elevation = {};
          DWORD ret_len = 0;
          if (GetTokenInformation(shell_token, TokenElevation, &elevation,
                                  sizeof(elevation), &ret_len) &&
              !elevation.TokenIsElevated) {
            shell_unelevated = true;
            EnableProcessPrivilege(SE_INCREASE_QUOTA_NAME);
            EnableProcessPrivilege(SE_IMPERSONATE_NAME);
            HANDLE primary_token = NULL;
            if (DuplicateTokenEx(
                    shell_token,
                    TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_ASSIGN_PRIMARY |
                        TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID,
                    NULL, SecurityImpersonation, TokenPrimary,
                    &primary_token)) {
              std::wstring cmd = L"\"" + exe_path + L"\"";
              if (!params.empty()) {
                cmd += L" ";
                cmd += params;
              }
              STARTUPINFOW si = {sizeof(si)};
              si.dwFlags = STARTF_USESHOWWINDOW;
              si.wShowWindow = show_cmd;
              PROCESS_INFORMATION pi = {};
              const BOOL created = CreateProcessWithTokenW(
                  primary_token, 0, exe_path.c_str(), &cmd[0], 0, NULL,
                  work_dir.empty() ? NULL : work_dir.c_str(), &si, &pi);
              if (created) {
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                CloseHandle(primary_token);
                CloseHandle(shell_token);
                CloseHandle(shell_proc);
                return true;
              }
              CloseHandle(primary_token);
            }
          }
          CloseHandle(shell_token);
        }
        CloseHandle(shell_proc);

        if (shell_unelevated) {
          // Never fall back to launching WeaselServer under an elevated token
          // when an interactive non-elevated desktop shell is active.
          return LaunchViaExplorerAutomation(exe_path, params, work_dir,
                                             show_cmd);
        }
      }
    }
  }

  return LaunchViaCreateProcess(exe_path, params, work_dir, show_cmd, false);
}

static int StopRunningServer() {
  const std::wstring dir = install_dir();
  if (!dir.empty()) {
    const std::wstring server_exe = dir + L"\\WeaselServer.exe";
    if (GetFileAttributesW(server_exe.c_str()) != INVALID_FILE_ATTRIBUTES) {
      LaunchViaCreateProcess(server_exe, L"/quit", dir, SW_HIDE, true);
    }
  }
  WaitForWeaselServerExit(8000);
  return 0;
}

static int StartUserServer() {
  const std::wstring dir = install_dir();
  if (dir.empty())
    return 1;
  const std::wstring server_exe = dir + L"\\WeaselServer.exe";
  if (GetFileAttributesW(server_exe.c_str()) == INVALID_FILE_ATTRIBUTES)
    return 1;
  return LaunchAsDesktopUser(server_exe, L"", SW_SHOWNORMAL) ? 0 : 1;
}

static int CustomInstall(bool installing) {
  bool hant = false;
  bool silent = false;
  bool old_ime_support = false;
  std::wstring user_dir;

  const WCHAR KEY[] = L"Software\\Rime\\Weasel";
  HKEY hKey;
  LSTATUS ret = RegOpenKey(HKEY_CURRENT_USER, KEY, &hKey);
  if (ret == ERROR_SUCCESS) {
    WCHAR value[MAX_PATH] = {0};
    DWORD len = sizeof(value);
    DWORD type = 0;
    DWORD data = 0;
    ret =
        RegQueryValueEx(hKey, L"RimeUserDir", NULL, &type, (LPBYTE)value, &len);
    if (ret == ERROR_SUCCESS && type == REG_SZ) {
      user_dir = value;
    }
    len = sizeof(data);
    ret = RegQueryValueEx(hKey, L"Hant", NULL, &type, (LPBYTE)&data, &len);
    if (ret == ERROR_SUCCESS && type == REG_DWORD) {
      hant = (data != 0);
      if (installing)
        silent = true;
    }
    RegCloseKey(hKey);
  }
  bool _has_installed = !installing && has_installed();
  if (!silent) {
    InstallOptionsDialog dlg;
    dlg.installed = _has_installed;
    dlg.hant = hant;
    dlg.user_dir = user_dir;
    if (IDOK != dlg.DoModal()) {
      if (!installing)
        return 1;  // aborted by user
    } else {
      hant = dlg.hant;
      user_dir = dlg.user_dir;
      old_ime_support = dlg.old_ime_support;
      _has_installed = dlg.installed;
    }
  }
  if (!_has_installed)
    if (0 != install(hant, silent, old_ime_support))
      return 1;

  if (user_dir.empty()) {
    // default user dir %APPDATA%\Rime
    WCHAR _path[MAX_PATH] = {0};
    ExpandEnvironmentStringsW(L"%APPDATA%\\Rime", _path, _countof(_path));
    user_dir = std::wstring(_path);
  }
  ret = SetRegKeyValue(HKEY_CURRENT_USER, KEY, L"RimeUserDir", user_dir.c_str(),
                       REG_SZ, false);
  if (FAILED(HRESULT_FROM_WIN32(ret))) {
    MSG_BY_IDS(IDS_STR_ERR_WRITE_USER_DIR, IDS_STR_INSTALL_FAILED,
               MB_ICONERROR | MB_OK);
    return 1;
  }
  ret = SetRegKeyValue(HKEY_CURRENT_USER, KEY, L"Hant", (hant ? 1 : 0),
                       REG_DWORD, false);
  if (FAILED(HRESULT_FROM_WIN32(ret))) {
    MSG_BY_IDS(IDS_STR_ERR_WRITE_HANT, IDS_STR_INSTALL_FAILED,
               MB_ICONERROR | MB_OK);
    return 1;
  }
  if (_has_installed) {
    const std::wstring dir = install_dir();
    if (!dir.empty()) {
      const std::wstring server_exe = dir + L"\\WeaselServer.exe";
      const std::wstring deployer_exe = dir + L"\\WeaselDeployer.exe";
      if (GetFileAttributesW(server_exe.c_str()) != INVALID_FILE_ATTRIBUTES) {
        LaunchViaCreateProcess(server_exe, L"/q", dir, SW_HIDE, true);
        WaitForWeaselServerExit(5000);
        LaunchAsDesktopUser(server_exe, L"", SW_SHOWNORMAL);
      }
      if (GetFileAttributesW(deployer_exe.c_str()) != INVALID_FILE_ATTRIBUTES) {
        LaunchAsDesktopUser(deployer_exe, L"/deploy", SW_HIDE);
      }
    }
    MSG_BY_IDS(IDS_STR_MODIFY_SUCCESS_INFO, IDS_STR_MODIFY_SUCCESS_CAP,
               MB_ICONINFORMATION | MB_OK);
  }

  return 0;
}

LPCTSTR GetParamByPrefix(LPCTSTR lpCmdLine, LPCTSTR prefix) {
  return (wcsncmp(lpCmdLine, prefix, wcslen(prefix)) == 0)
             ? (lpCmdLine + wcslen(prefix))
             : 0;
}

static int Run(LPTSTR lpCmdLine) {
  constexpr bool silent = true;
  constexpr bool old_ime_support = false;
  while (*lpCmdLine && iswspace(*lpCmdLine)) {
    ++lpCmdLine;
  }
  // parameter /? or /help to show commandline args
  if (!wcscmp(L"/?", lpCmdLine) || !wcscmp(L"/help", lpCmdLine)) {
    WCHAR msg[1024] = {0};
    if (LoadString(GetModuleHandle(NULL), IDS_STR_HELP, msg,
                   sizeof(msg) / sizeof(TCHAR))) {
      MessageBox(NULL, msg, L"WeaselSetup", MB_ICONINFORMATION | MB_OK);
    } else {
      MessageBox(
          NULL,
          L"Usage: WeaselSetup.exe [options]\n"
          L"/? or /help    - Show this help message\n"
          L"/u             - Uninstall Weasel\n"
          L"/i             - Install Weasel\n"
          L"/s             - Install Weasel (Simplified Chinese)\n"
          L"/t             - Install Weasel (Traditional Chinese)\n"
          L"/stop-server   - Stop running WeaselServer and wait for exit\n"
          L"/start-server  - Start WeaselServer as desktop user\n"
          L"/ls            - Set Weasel language to Simplified Chinese\n"
          L"/lt            - Set Weasel language to Traditional Chinese\n"
          L"/le            - Set Weasel language to English\n"
          L"/eu            - Enable automatic update check\n"
          L"/du            - Disable automatic update check\n"
          L"/toggleime     - Toggle IME on open/close(ctrl+space)\n"
          L"/toggleascii   - Toggle ASCII on open/close(ctrl+space)\n"
          L"/testing       - Set update channel to testing\n"
          L"/release       - Set update channel to release\n"
          L"/userdir:<dir> - Set user directory\n",
          L"WeaselSetup", MB_ICONINFORMATION | MB_OK);
    }
    return 0;
  }
  if (!wcscmp(L"/stop-server", lpCmdLine)) {
    return StopRunningServer();
  }
  if (!wcscmp(L"/start-server", lpCmdLine)) {
    return StartUserServer();
  }

  bool uninstalling = !wcscmp(L"/u", lpCmdLine);
  if (uninstalling) {
    if (IsProcAdmin())
      return uninstall(silent);
    else
      return RestartAsAdmin(lpCmdLine);
  }

  if (auto res = GetParamByPrefix(lpCmdLine, L"/userdir:")) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel",
                          L"RimeUserDir", res, REG_SZ);
  }

  if (!wcscmp(L"/ls", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel",
                          L"Language", L"chs", REG_SZ);
  } else if (!wcscmp(L"/lt", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel",
                          L"Language", L"cht", REG_SZ);
  } else if (!wcscmp(L"/le", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel",
                          L"Language", L"eng", REG_SZ);
  }

  if (!wcscmp(L"/eu", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel\\Updates",
                          L"CheckForUpdates", L"1", REG_SZ);
  }
  if (!wcscmp(L"/du", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel\\Updates",
                          L"CheckForUpdates", L"0", REG_SZ);
  }

  if (!wcscmp(L"/toggleime", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel",
                          L"ToggleImeOnOpenClose", L"yes", REG_SZ);
  }
  if (!wcscmp(L"/toggleascii", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel",
                          L"ToggleImeOnOpenClose", L"no", REG_SZ);
  }
  if (!wcscmp(L"/testing", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel",
                          L"UpdateChannel", L"testing", REG_SZ);
  }
  if (!wcscmp(L"/release", lpCmdLine)) {
    return SetRegKeyValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel",
                          L"UpdateChannel", L"release", REG_SZ);
  }

  const bool hans = !wcscmp(L"/s", lpCmdLine);
  const bool hant = !wcscmp(L"/t", lpCmdLine);
  const bool installing = !wcscmp(L"/i", lpCmdLine);
  const bool gui_default = (lpCmdLine[0] == L'\0');
  if (!hans && !hant && !installing && !gui_default) {
    return 2;
  }

  if (!IsProcAdmin()) {
    return RestartAsAdmin(lpCmdLine);
  }

  if (hans)
    return install(false, silent, old_ime_support);
  if (hant)
    return install(true, silent, old_ime_support);
  return CustomInstall(installing);
}

// https://learn.microsoft.com/zh-cn/windows/win32/api/securitybaseapi/nf-securitybaseapi-checktokenmembership
bool IsProcAdmin() {
  BOOL b = FALSE;
  SID_IDENTIFIER_AUTHORITY NtAuthority = SECURITY_NT_AUTHORITY;
  PSID AdministratorsGroup;
  b = AllocateAndInitializeSid(&NtAuthority, 2, SECURITY_BUILTIN_DOMAIN_RID,
                               DOMAIN_ALIAS_RID_ADMINS, 0, 0, 0, 0, 0, 0,
                               &AdministratorsGroup);

  if (b) {
    if (!CheckTokenMembership(NULL, AdministratorsGroup, &b)) {
      b = FALSE;
    }
    FreeSid(AdministratorsGroup);
  }

  return (b);
}

int RestartAsAdmin(LPTSTR lpCmdLine) {
  SHELLEXECUTEINFO execInfo{0};
  TCHAR path[MAX_PATH];
  GetModuleFileName(GetModuleHandle(NULL), path, _countof(path));
  execInfo.lpFile = path;
  execInfo.lpParameters = lpCmdLine;
  execInfo.lpVerb = _T("runas");
  execInfo.cbSize = sizeof(execInfo);
  execInfo.nShow = SW_SHOWNORMAL;
  execInfo.fMask = SEE_MASK_NOASYNC | SEE_MASK_NOCLOSEPROCESS;
  execInfo.hwnd = NULL;
  execInfo.hProcess = NULL;
  if (::ShellExecuteEx(&execInfo) && execInfo.hProcess != NULL) {
    ::WaitForSingleObject(execInfo.hProcess, INFINITE);
    DWORD dwExitCode = 0;
    ::GetExitCodeProcess(execInfo.hProcess, &dwExitCode);
    ::CloseHandle(execInfo.hProcess);
    return dwExitCode;
  }
  return -1;
}
