// WeaselServer.cpp : main source file for WeaselServer.exe
//
//	WTL MessageLoop 封装了消息循环. 实现了 getmessage/dispatchmessage....

#include "stdafx.h"
#include "resource.h"
#include "WeaselService.h"
#include <WeaselIPC.h>
#include <WeaselUI.h>
#include <RimeWithWeasel.h>
#include <WeaselUtility.h>
#include <winsparkle.h>
#include <algorithm>
#include <functional>
#include <ShellScalingApi.h>
#include <WinUser.h>
#include <tlhelp32.h>
#include <memory>
#include <atlstr.h>
#pragma comment(lib, "Shcore.lib")
CAppModule _Module;

static bool WaitForCurrentSessionServerExit(DWORD timeout_ms) {
  DWORD current_session = 0;
  const bool has_session =
      ProcessIdToSessionId(GetCurrentProcessId(), &current_session) != FALSE;
  const ULONGLONG deadline = GetTickCount64() + timeout_ms;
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
                const ULONGLONG now = GetTickCount64();
                const DWORD wait_slice =
                    now < deadline
                        ? static_cast<DWORD>((std::min)(
                              static_cast<ULONGLONG>(100), deadline - now))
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
    if (GetTickCount64() >= deadline)
      return false;
    {
      weasel::Client probe;
      if (probe.Connect()) {
        probe.ShutdownServer();
        probe.Disconnect();
      }
    }
    Sleep(50);
  }
}

int WINAPI _tWinMain(HINSTANCE hInstance,
                     HINSTANCE /*hPrevInstance*/,
                     LPTSTR lpstrCmdLine,
                     int nCmdShow) {
  (void)nCmdShow;
  LoadWeaselLogLevelFromRegistry();
  LANGID langId = get_language_id();
  SetThreadUILanguage(langId);
  SetThreadLocale(langId);

  if (!IsWindowsBlueOrLaterEx()) {
    CString info, cap;
    info.LoadStringW(IDS_STR_SYSTEM_VERSION_WARNING);
    cap.LoadStringW(IDS_STR_SYSTEM_VERSION_WARNING_CAPTION);
    MessageBoxExW(NULL, info, cap, MB_ICONERROR, langId);
    return 0;
  }
  SetProcessDpiAwareness(PROCESS_PER_MONITOR_DPI_AWARE);

  // 防止服务进程开启输入法
  ImmDisableIME(-1);

  WCHAR user_name[20] = {0};
  DWORD size = _countof(user_name);
  GetUserName(user_name, &size);
  if (!_wcsicmp(user_name, L"SYSTEM")) {
    return 1;
  }

  HRESULT hRes = ::CoInitialize(NULL);
  // If you are running on NT 4.0 or higher you can use the following call
  // instead to make the EXE free threaded. This means that calls come in on a
  // random RPC thread.
  // HRESULT hRes = ::CoInitializeEx(NULL, COINIT_MULTITHREADED);
  ATLASSERT(SUCCEEDED(hRes));

  // this resolves ATL window thunking problem when Microsoft Layer for Unicode
  // (MSLU) is used
  ::DefWindowProc(NULL, 0, 0, 0L);

  AtlInitCommonControls(
      ICC_BAR_CLASSES);  // add flags to support other controls

  hRes = _Module.Init(NULL, hInstance);
  ATLASSERT(SUCCEEDED(hRes));

  std::wstring cmdLine = lpstrCmdLine ? lpstrCmdLine : L"";
  while (!cmdLine.empty() && iswspace(cmdLine.front()))
    cmdLine.erase(cmdLine.begin());
  while (!cmdLine.empty() && iswspace(cmdLine.back()))
    cmdLine.pop_back();

  auto finishEarly = [&](int code) {
    _Module.Term();
    ::CoUninitialize();
    return code;
  };

  if (cmdLine == L"/userdir") {
    CreateDirectory(WeaselUserDataPath().c_str(), NULL);
    WeaselServerApp::explore(WeaselUserDataPath());
    return finishEarly(0);
  }
  if (cmdLine == L"/skin-reload") {
    weasel::Client client;
    if (!client.Connect()) return finishEarly(2);
    return finishEarly(client.ReloadSkin() ? 0 : 3);
  }
  if (cmdLine == L"/diagnostics") {
    weasel::Client client;
    if (!client.Connect()) return finishEarly(2);
    return finishEarly(client.SaveDiagnostics() ? 0 : 3);
  }
  if (cmdLine == L"/performance-start") {
    weasel::Client client;
    if (!client.Connect()) return finishEarly(2);
    return finishEarly(client.StartPerformanceSample(30) ? 0 : 3);
  }
  if (cmdLine == L"/performance-finish") {
    weasel::Client client;
    if (!client.Connect()) return finishEarly(2);
    return finishEarly(client.FinishPerformanceSample() ? 0 : 3);
  }
  if (cmdLine == L"/weaseldir") {
    WeaselServerApp::explore(WeaselServerApp::install_dir());
    return finishEarly(0);
  }
  if (cmdLine == L"/ascii" || cmdLine == L"/nascii") {
    weasel::Client client;
    bool ascii = (cmdLine == L"/ascii");
    if (client.Connect())  // try to connect to running server
    {
      if (ascii)
        client.TrayCommand(ID_WEASELTRAY_ENABLE_ASCII);
      else
        client.TrayCommand(ID_WEASELTRAY_DISABLE_ASCII);
    }
    return finishEarly(0);
  }

  // command line option /q stops the running server
  bool quit = (cmdLine == L"/q" || cmdLine == L"/quit");
  bool check_updates = (cmdLine == L"/update");
  if (!cmdLine.empty() && !quit && !check_updates) {
    // Unknown CLI switches must fail closed instead of restarting a live server.
    return finishEarly(2);
  }
  // restart if already running
  {
    weasel::Client client;
    if (client.Connect())  // try to connect to running server
    {
      client.ShutdownServer();
      client.Disconnect();
      if (quit)
        return finishEarly(0);
      if (!WaitForCurrentSessionServerExit(10000))
        return finishEarly(0);
    } else if (quit)
      return finishEarly(0);
  }

  if (check_updates) {
    WeaselServerApp::check_update();
  }

  CreateDirectory(WeaselUserDataPath().c_str(), NULL);

  int nRet = 0;
  try {
    WeaselServerApp app;
    // HKLM\...\Run already launches WeaselServer at logon; avoid a duplicate
    // reboot-restart race while keeping automatic crash recovery.
    RegisterApplicationRestart(NULL, RESTART_NO_REBOOT);
    nRet = app.Run();
  } catch (...) {
    // bad luck...
    nRet = -1;
  }

  _Module.Term();
  ::CoUninitialize();

  return nRet;
}
