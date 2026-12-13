#include "stdafx.h"

#include <WeaselIPCData.h>
#include <thread>
#include <shellapi.h>
#include <tlhelp32.h>
#include "WeaselTSF.h"
#include "CandidateList.h"
#include "LanguageBar.h"
#include "Compartment.h"
#include "ResponseParser.h"

static void error_message(const WCHAR* msg) {
  static DWORD next_tick = 0;
  DWORD now = GetTickCount();
  if (now > next_tick) {
    next_tick = now + 10000;  // (ms)
    MessageBox(NULL, msg, get_weasel_ime_name().c_str(), MB_ICONERROR | MB_OK);
  }
}

WeaselTSF::WeaselTSF() {
  _cRef = 1;

  _dwThreadMgrEventSinkCookie = TF_INVALID_COOKIE;

  _dwTextEditSinkCookie = TF_INVALID_COOKIE;
  _dwTextLayoutSinkCookie = TF_INVALID_COOKIE;
  _dwThreadFocusSinkCookie = TF_INVALID_COOKIE;
  _fTestKeyDownPending = FALSE;
  _fTestKeyUpPending = FALSE;

  _fCUASWorkaroundTested = _fCUASWorkaroundEnabled = FALSE;

  _cand.Attach(new CCandidateList(this));

  DllAddRef();
}

WeaselTSF::~WeaselTSF() {
  if (_pLangBarButton)
    _pLangBarButton->DetachTextService();
  if (_cand)
    _cand->DetachTextService();
  DllRelease();
}

STDMETHODIMP WeaselTSF::QueryInterface(REFIID riid, void** ppvObject) {
  if (ppvObject == NULL)
    return E_INVALIDARG;

  *ppvObject = NULL;

  if (IsEqualIID(riid, IID_IUnknown) ||
      IsEqualIID(riid, IID_ITfTextInputProcessor))
    *ppvObject = (ITfTextInputProcessor*)this;
  else if (IsEqualIID(riid, IID_ITfTextInputProcessorEx))
    *ppvObject = (ITfTextInputProcessorEx*)this;
  else if (IsEqualIID(riid, IID_ITfThreadMgrEventSink))
    *ppvObject = (ITfThreadMgrEventSink*)this;
  else if (IsEqualIID(riid, IID_ITfTextEditSink))
    *ppvObject = (ITfTextEditSink*)this;
  else if (IsEqualIID(riid, IID_ITfTextLayoutSink))
    *ppvObject = (ITfTextLayoutSink*)this;
  else if (IsEqualIID(riid, IID_ITfKeyEventSink))
    *ppvObject = (ITfKeyEventSink*)this;
  else if (IsEqualIID(riid, IID_ITfCompositionSink))
    *ppvObject = (ITfCompositionSink*)this;
  else if (IsEqualIID(riid, IID_ITfEditSession))
    *ppvObject = (ITfEditSession*)this;
  else if (IsEqualIID(riid, IID_ITfThreadFocusSink))
    *ppvObject = (ITfThreadFocusSink*)this;
  else if (IsEqualIID(riid, IID_ITfDisplayAttributeProvider))
    *ppvObject = (ITfDisplayAttributeProvider*)this;

  if (*ppvObject) {
    AddRef();
    return S_OK;
  }
  return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) WeaselTSF::AddRef() {
  return static_cast<ULONG>(InterlockedIncrement(&_cRef));
}

STDMETHODIMP_(ULONG) WeaselTSF::Release() {
  LONG cr = InterlockedDecrement(&_cRef);

  assert(cr >= 0);

  if (cr == 0)
    delete this;

  return static_cast<ULONG>(cr);
}

STDMETHODIMP WeaselTSF::Activate(ITfThreadMgr* pThreadMgr,
                                 TfClientId tfClientId) {
  return ActivateEx(pThreadMgr, tfClientId, 0U);
}

STDMETHODIMP WeaselTSF::Deactivate() {
  m_client.EndSession();

  _InitTextEditSink(com_ptr<ITfDocumentMgr>());

  _UninitThreadMgrEventSink();

  _UninitKeyEventSink();
  _UninitPreservedKey();

  _UninitLanguageBar();

  _UninitCompartment();

  _UninitThreadFocusSink();

  _pComposition = nullptr;
  _pEditSessionContext = nullptr;
  _hasPendingUI = false;
  _pendingUIContext.reset();
  _hasLastInlinePreedit = false;
  _lastInlinePreedit.clear();
  _lastInlineCursor = -1;
  _hasLastSentInputPos = false;

  _pThreadMgr = NULL;

  _tfClientId = TF_CLIENTID_NULL;

  if (_cand)
    _cand->DestroyAll();

  return S_OK;
}

STDMETHODIMP WeaselTSF::ActivateEx(ITfThreadMgr* pThreadMgr,
                                   TfClientId tfClientId,
                                   DWORD dwFlags) {
  LoadWeaselLogLevelFromRegistry();
  com_ptr<ITfDocumentMgr> pDocMgrFocus;
  _activateFlags = dwFlags;

  _pThreadMgr = pThreadMgr;
  _tfClientId = tfClientId;

  if (!_InitThreadMgrEventSink())
    goto ExitError;

  if ((_pThreadMgr->GetFocus(&pDocMgrFocus) == S_OK) &&
      (pDocMgrFocus != NULL)) {
    _InitTextEditSink(pDocMgrFocus);
  }

  if (!_InitKeyEventSink())
    goto ExitError;

  // if (!_InitDisplayAttributeGuidAtom())
  //	goto ExitError;
  //	some app might init failed because it not provide DisplayAttributeInfo,
  // like some opengl stuff
  _InitDisplayAttributeGuidAtom();

  if (!_InitPreservedKey())
    goto ExitError;

  if (!_InitLanguageBar())
    goto ExitError;

  if (!_IsKeyboardOpen())
    _SetKeyboardOpen(TRUE);

  if (!_InitCompartment())
    goto ExitError;
  if (!_InitThreadFocusSink())
    goto ExitError;

  _EnsureServerConnected();

  return S_OK;

ExitError:
  Deactivate();
  return E_FAIL;
}

STDMETHODIMP WeaselTSF::OnSetThreadFocus() {
  const ULONGLONG nowTick = GetTickCount64();
  if (nowTick >= _toggleImeNextCheckTick) {
    std::wstring _ToggleImeOnOpenClose{};
    RegGetStringValue(HKEY_CURRENT_USER, L"Software\\Rime\\weasel",
                      L"ToggleImeOnOpenClose", _ToggleImeOnOpenClose);
    _isToOpenClose = (_ToggleImeOnOpenClose == L"yes");
    _toggleImeNextCheckTick = nowTick + 5000;
  }
  if (_cand && (nowTick - _lastFocusSyncTick >= 100 || _IsComposing())) {
    if (m_client.Echo()) {
      _lastFocusSyncTick = nowTick;
      m_client.ProcessKeyEvent(0);
      weasel::ResponseParser parser(NULL, NULL, &_status, NULL, &_cand->style());
      bool ok = m_client.GetResponseData(std::ref(parser));
      if (ok)
        _UpdateLanguageBar(_status);
    }
  }
  return S_OK;
}
STDMETHODIMP WeaselTSF::OnKillThreadFocus() {
  _AbortComposition();
  return S_OK;
}
BOOL WeaselTSF::_InitThreadFocusSink() {
  com_ptr<ITfSource> pSource;
  if (FAILED(_pThreadMgr->QueryInterface(&pSource)))
    return FALSE;
  if (FAILED(pSource->AdviseSink(IID_ITfThreadFocusSink,
                                 (ITfThreadFocusSink*)this,
                                 &_dwThreadFocusSinkCookie)))
    return FALSE;
  return TRUE;
}
void WeaselTSF::_UninitThreadFocusSink() {
  if (!_pThreadMgr || _dwThreadFocusSinkCookie == TF_INVALID_COOKIE)
    return;
  com_ptr<ITfSource> pSource;
  if (SUCCEEDED(_pThreadMgr->QueryInterface(&pSource)) && pSource) {
    pSource->UnadviseSink(_dwThreadFocusSinkCookie);
  }
  _dwThreadFocusSinkCookie = TF_INVALID_COOKIE;
}

STDMETHODIMP WeaselTSF::OnActivated(REFCLSID clsid,
                                    REFGUID guidProfile,
                                    BOOL isActivated) {
  if (!IsEqualCLSID(clsid, c_clsidTextService)) {
    return S_OK;
  }

  if (isActivated) {
    _ShowLanguageBar(TRUE);
    _UpdateLanguageBar(_status);
  } else {
    _DeleteCandidateList();
    _ShowLanguageBar(FALSE);
  }
  return S_OK;
}

void WeaselTSF::_Reconnect() {
  _hasLastSentInputPos = false;
  m_client.Disconnect();
  m_client.Connect(NULL);
  m_client.StartSession();
  weasel::ResponseParser parser(NULL, NULL, &_status, NULL, &_cand->style());
  bool ok = m_client.GetResponseData(std::ref(parser));
  if (ok) {
    _UpdateLanguageBar(_status);
  }
}

bool WeaselTSF::_EnsureServerConnected() {
  if (m_client.Echo()) {
    return true;
  }
  _Reconnect();
  if (m_client.Echo()) {
    return true;
  }
  const ULONGLONG nowTick = GetTickCount64();
  if (_lastServerLaunchTick != 0 && nowTick - _lastServerLaunchTick < 3000) {
    return false;
  }
  _lastServerLaunchTick = nowTick;
  HANDLE hMutex = CreateMutexW(NULL, FALSE, L"WeaselDeployerExclusiveMutex");
  const DWORD mutexErr = GetLastError();
  const auto count_server_process = []() -> int {
    DWORD currentSession = 0;
    const bool hasSession =
        ProcessIdToSessionId(GetCurrentProcessId(), &currentSession) != FALSE;
    int count = 0;
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE)
      return 0;
    PROCESSENTRY32W pe = {};
    pe.dwSize = sizeof(pe);
    if (Process32FirstW(snap, &pe)) {
      do {
        if (_wcsicmp(pe.szExeFile, L"WeaselServer.exe") == 0) {
          DWORD pidSession = 0;
          if (!hasSession ||
              (ProcessIdToSessionId(pe.th32ProcessID, &pidSession) &&
               pidSession == currentSession)) {
            count++;
          }
        }
      } while (Process32NextW(snap, &pe));
    }
    CloseHandle(snap);
    return count;
  };
  if (mutexErr != ERROR_ALREADY_EXISTS && !count_server_process()) {
    const std::wstring dir = _GetRootDir();
    if (!dir.empty()) {
      const std::wstring exe = dir + L"\\WeaselServer.exe";
      std::wstring cmd = L"\"" + exe + L"\"";
      STARTUPINFOW si = {};
      si.cb = sizeof(si);
      PROCESS_INFORMATION pi = {};
      if (CreateProcessW(exe.c_str(), cmd.data(), NULL, NULL, FALSE,
                         CREATE_NO_WINDOW, NULL, dir.c_str(), &si, &pi)) {
        if (pi.hThread)
          CloseHandle(pi.hThread);
        if (pi.hProcess)
          CloseHandle(pi.hProcess);
      }
    }
  }
  if (hMutex) {
    CloseHandle(hMutex);
  }
  return (m_client.Echo() != 0);
}
