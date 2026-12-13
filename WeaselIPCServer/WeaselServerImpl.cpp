#include "stdafx.h"
#include "WeaselServerImpl.h"
#include <atomic>
#include <mutex>
#include <vector>
#include <Windows.h>
#include <resource.h>
#include <WeaselUtility.h>

namespace weasel {

struct ServerSharedState {
  std::mutex api_mutex;
  ServerImpl* impl = nullptr;
};

namespace {
bool IsPipeClientTrustedForControlCommand(HANDLE pipe) {
  if (pipe == INVALID_HANDLE_VALUE || pipe == NULL)
    return false;
  if (!::ImpersonateNamedPipeClient(pipe))
    return false;

  struct RevertGuard {
    ~RevertGuard() { ::RevertToSelf(); }
  } revert_guard;

  HANDLE client_token = NULL;
  if (!::OpenThreadToken(::GetCurrentThread(), TOKEN_QUERY, TRUE,
                         &client_token))
    return false;

  bool trusted = false;
  DWORD is_app_container = 0;
  DWORD ret_len = 0;
  const bool app_container =
      ::GetTokenInformation(client_token, TokenIsAppContainer,
                            &is_app_container, sizeof(is_app_container),
                            &ret_len) &&
      is_app_container != 0;

  if (!app_container) {
    DWORD needed = 0;
    ::GetTokenInformation(client_token, TokenIntegrityLevel, NULL, 0, &needed);
    if (needed > 0) {
      std::vector<BYTE> il_buf(needed);
      if (::GetTokenInformation(client_token, TokenIntegrityLevel,
                                il_buf.data(), needed, &needed)) {
        auto* label = reinterpret_cast<TOKEN_MANDATORY_LABEL*>(il_buf.data());
        if (label->Label.Sid && ::IsValidSid(label->Label.Sid)) {
          const UCHAR sub_count =
              *::GetSidSubAuthorityCount(label->Label.Sid);
          if (sub_count > 0) {
            const DWORD rid =
                *::GetSidSubAuthority(label->Label.Sid, sub_count - 1);
            trusted = (rid >= SECURITY_MANDATORY_MEDIUM_RID);
          }
        }
      }
    }
  }

  ::CloseHandle(client_token);
  return trusted;
}
}  // namespace

class PipeServer : public PipeChannel<DWORD, PipeMessage>,
                   public std::enable_shared_from_this<PipeServer> {
 public:
  using ServerRunner = std::function<void()>;
  using Respond = std::function<void(Msg)>;
  using ServerHandler = std::function<void(HANDLE, PipeMessage, Respond)>;

  PipeServer(std::wstring&& pn_cmd, SECURITY_ATTRIBUTES* s);

 public:
  void Listen(ServerHandler handler);
  ServerRunner GetServerRunner(ServerHandler handler);
  void RequestStop() { m_stopping.store(true, std::memory_order_release); }

 private:
  void _SendServerResponse(HANDLE pipe, Msg& msg);
  void _ProcessPipeThread(HANDLE pipe, ServerHandler handler);
  std::atomic<bool> m_stopping{false};
};
}  // namespace weasel

using namespace weasel;

extern CAppModule _Module;

ServerImpl::ServerImpl()
    : m_shared_state(std::make_shared<ServerSharedState>()),
      sa(),
      channel(std::make_shared<PipeServer>(GetPipeName(), sa.get_attr())),
      m_pRequestHandler(NULL),
      m_darkMode(IsUserDarkMode()) {
  m_shared_state->impl = this;
  m_hUser32Module = GetModuleHandle(_T("user32.dll"));
}

ServerImpl::~ServerImpl() {
  _Finailize();
}

void ServerImpl::_Finailize() {
  if (m_shared_state) {
    std::lock_guard<std::mutex> lock(m_shared_state->api_mutex);
    m_shared_state->impl = nullptr;
  }
  if (channel) {
    channel->RequestStop();
  }
  if (pipeThread != nullptr) {
    pipeThread->interrupt();
    HANDLE wake =
        ::CreateFileW(GetPipeName().c_str(), GENERIC_READ | GENERIC_WRITE, 0,
                      NULL, OPEN_EXISTING, 0, NULL);
    if (wake != INVALID_HANDLE_VALUE) {
      ::CloseHandle(wake);
    }
    pipeThread->timed_join(boost::posix_time::milliseconds(1000));
    pipeThread = nullptr;
  } else {
    // avoid finalize again
    return;
  }

  if (IsWindow()) {
    DestroyWindow();
  }
}

LRESULT ServerImpl::OnColorChange(UINT uMsg,
                                  WPARAM wParam,
                                  LPARAM lParam,
                                  BOOL& bHandled) {
  std::lock_guard<std::mutex> lock(m_shared_state->api_mutex);
  if (IsUserDarkMode() != m_darkMode) {
    m_darkMode = IsUserDarkMode();
    if (m_pRequestHandler) {
      m_pRequestHandler->UpdateColorTheme(m_darkMode);
    }
  }
  return 0;
}

LRESULT ServerImpl::OnCreate(UINT uMsg,
                             WPARAM wParam,
                             LPARAM lParam,
                             BOOL& bHandled) {
  // not neccessary...
  ::SetWindowText(m_hWnd, WEASEL_IPC_WINDOW);
  return 0;
}

LRESULT ServerImpl::OnClose(UINT uMsg,
                            WPARAM wParam,
                            LPARAM lParam,
                            BOOL& bHandled) {
  Stop();
  return 0;
}

LRESULT ServerImpl::OnDestroy(UINT uMsg,
                              WPARAM wParam,
                              LPARAM lParam,
                              BOOL& bHandled) {
  bHandled = FALSE;
  return 1;
}

LRESULT ServerImpl::OnQueryEndSystemSession(UINT uMsg,
                                            WPARAM wParam,
                                            LPARAM lParam,
                                            BOOL& bHandled) {
  return TRUE;
}

LRESULT ServerImpl::OnEndSystemSession(UINT uMsg,
                                       WPARAM wParam,
                                       LPARAM lParam,
                                       BOOL& bHandled) {
  if (wParam == FALSE) {
    return 0;
  }
  std::lock_guard<std::mutex> lock(m_shared_state->api_mutex);
  if (m_pRequestHandler) {
    m_pRequestHandler->Finalize();
    m_pRequestHandler = nullptr;
  }
  return 0;
}

LRESULT ServerImpl::OnCommand(UINT uMsg,
                              WPARAM wParam,
                              LPARAM lParam,
                              BOOL& bHandled) {
  UINT uID = LOWORD(wParam);
  switch (uID) {
    case ID_WEASELTRAY_ENABLE_ASCII:
    case ID_WEASELTRAY_DISABLE_ASCII: {
      std::lock_guard<std::mutex> lock(m_shared_state->api_mutex);
      DWORD session = 0;
      if (m_pRequestHandler && TryProtocolSessionId(lParam, session))
        m_pRequestHandler->SetOption(
            session, "ascii_mode", uID == ID_WEASELTRAY_ENABLE_ASCII);
      return 0;
    }
    default:;
  }

  std::map<UINT, CommandHandler>::iterator it = m_MenuHandlers.find(uID);
  if (it == m_MenuHandlers.end()) {
    bHandled = FALSE;
    return 0;
  }
  it->second();  // execute command on main UI thread without holding api_mutex
  return 0;
}

LRESULT ServerImpl::OnServiceNotifyMessage(UINT uMsg,
                                           WPARAM wParam,
                                           LPARAM lParam,
                                           BOOL& bHandled) {
  // Runs on the server message thread, NOT on a pipe worker thread and
  // without holding api_mutex, so that Shell_NotifyIcon inside the tray
  // update can never deadlock against the taskbar UI thread.
  if (m_trayRefreshCallback) {
    m_trayRefreshCallback();
  }
  return 0;
}

DWORD ServerImpl::OnCommand(WEASEL_IPC_COMMAND uMsg,
                            DWORD wParam,
                            DWORD lParam) {
  const UINT uID = LOWORD(wParam);
  if (uID == ID_WEASELTRAY_ENABLE_ASCII || uID == ID_WEASELTRAY_DISABLE_ASCII) {
    if (m_pRequestHandler) {
      m_pRequestHandler->SetOption(lParam, "ascii_mode",
                                   uID == ID_WEASELTRAY_ENABLE_ASCII);
    }
    return 1;
  }
  if (m_MenuHandlers.find(uID) == m_MenuHandlers.end() || !IsWindow()) {
    return 0;
  }
  return ::PostMessage(m_hWnd, WM_COMMAND, wParam, lParam) ? 1 : 0;
}

int ServerImpl::Start() {
  std::wstring instanceName = L"(WEASEL)Furandōru-Sukāretto-";
  instanceName += getUsername();
  HANDLE hMutexOneInstance = ::CreateMutex(NULL, FALSE, instanceName.c_str());
  bool areYouOK = (::GetLastError() == ERROR_ALREADY_EXISTS ||
                   ::GetLastError() == ERROR_ACCESS_DENIED);

  if (areYouOK) {
    return 0;  // assure single instance
  }

  HWND hwnd = Create(NULL);

  return hwnd != NULL ? 1 : 0;
}

int ServerImpl::Stop() {
  // DO NOT exit process or finalize here
  // Let WeaselServer handle this
  PostMessage(WM_QUIT);
  return 0;
}

int ServerImpl::Run() {
  auto shared_state = m_shared_state;
  PipeServer::ServerHandler listener =
      [shared_state](HANDLE client_pipe, PipeMessage msg,
                     PipeServer::Respond resp) -> void {
    std::lock_guard<std::mutex> guard(shared_state->api_mutex);
    if (!shared_state->impl) {
      resp(0);
      return;
    }
    shared_state->impl->HandlePipeMessage(client_pipe, msg, resp);
  };
  auto server_channel = channel;
  pipeThread = std::make_unique<boost::thread>(
      [server_channel, listener]() { server_channel->Listen(listener); });

  CMessageLoop theLoop;
  _Module.AddMessageLoop(&theLoop);
  int nRet = theLoop.Run();
  _Module.RemoveMessageLoop();
  return nRet;
}

void ServerImpl::Finalize() {
  _Finailize();
}

DWORD ServerImpl::OnEcho(WEASEL_IPC_COMMAND uMsg, DWORD wParam, DWORD lParam) {
  if (!m_pRequestHandler)
    return 0;
  return m_pRequestHandler->FindSession(lParam);
}

DWORD ServerImpl::OnStartSession(WEASEL_IPC_COMMAND uMsg,
                                 DWORD wParam,
                                 DWORD lParam) {
  if (!m_pRequestHandler)
    return 0;
  return m_pRequestHandler->AddSession(
      reinterpret_cast<LPWSTR>(channel->ReceiveBuffer()),
      [this](std::wstring& msg) -> bool {
        *channel << msg;
        return true;
      });
}

DWORD ServerImpl::OnEndSession(WEASEL_IPC_COMMAND uMsg,
                               DWORD wParam,
                               DWORD lParam) {
  if (!m_pRequestHandler)
    return 0;
  return m_pRequestHandler->RemoveSession(lParam);
}

DWORD ServerImpl::OnKeyEvent(WEASEL_IPC_COMMAND uMsg,
                             DWORD wParam,
                             DWORD lParam) {
  if (!m_pRequestHandler /* || !m_pSharedMemory*/)
    return 0;

  auto eat = [this](std::wstring& msg) -> bool {
    *channel << msg;
    return true;
  };
  return m_pRequestHandler->ProcessKeyEvent(KeyEvent(wParam), lParam, eat);
}

DWORD ServerImpl::OnShutdownServer(WEASEL_IPC_COMMAND uMsg,
                                   DWORD wParam,
                                   DWORD lParam) {
  Stop();
  return 0;
}

DWORD ServerImpl::OnFocusIn(WEASEL_IPC_COMMAND uMsg,
                            DWORD wParam,
                            DWORD lParam) {
  if (!m_pRequestHandler)
    return 0;
  m_pRequestHandler->FocusIn(wParam, lParam);
  return 0;
}

DWORD ServerImpl::OnFocusOut(WEASEL_IPC_COMMAND uMsg,
                             DWORD wParam,
                             DWORD lParam) {
  if (!m_pRequestHandler)
    return 0;
  m_pRequestHandler->FocusOut(wParam, lParam);
  return 0;
}

DWORD ServerImpl::OnUpdateInputPosition(WEASEL_IPC_COMMAND uMsg,
                                        DWORD wParam,
                                        DWORD lParam) {
  if (!m_pRequestHandler)
    return 0;
  RECT rc;
  int hi_res = (wParam >> 31) & 0x01;
  rc.left = ((wParam & 0x7ff) - (wParam & 0x800)) << hi_res;
  rc.top = (((wParam >> 12) & 0x7ff) - ((wParam >> 12) & 0x800)) << hi_res;
  const int width = 6;
  int height = ((wParam >> 24) & 0x7f) << hi_res;
  rc.right = rc.left + width;
  rc.bottom = rc.top + height;

  if (m_hUser32Module) {
    using PPTLPFPMDPI = BOOL(WINAPI*)(HWND, LPPOINT);
    PPTLPFPMDPI PhysicalToLogicalPointForPerMonitorDPI =
        (PPTLPFPMDPI)::GetProcAddress(m_hUser32Module,
                                      "PhysicalToLogicalPointForPerMonitorDPI");
    if (PhysicalToLogicalPointForPerMonitorDPI) {
      POINT lt = {rc.left, rc.top};
      POINT rb = {rc.right, rc.bottom};
      PhysicalToLogicalPointForPerMonitorDPI(NULL, &lt);
      PhysicalToLogicalPointForPerMonitorDPI(NULL, &rb);
      rc = {lt.x, lt.y, rb.x, rb.y};
    }
  }

  m_pRequestHandler->UpdateInputPosition(rc, lParam);
  return 0;
}

DWORD ServerImpl::OnStartMaintenance(WEASEL_IPC_COMMAND uMsg,
                                     DWORD wParam,
                                     DWORD lParam) {
  if (m_pRequestHandler)
    m_pRequestHandler->StartMaintenance();
  return 0;
}

DWORD ServerImpl::OnEndMaintenance(WEASEL_IPC_COMMAND uMsg,
                                   DWORD wParam,
                                   DWORD lParam) {
  if (m_pRequestHandler)
    m_pRequestHandler->EndMaintenance();
  return 0;
}

DWORD ServerImpl::OnCommitComposition(WEASEL_IPC_COMMAND uMsg,
                                      DWORD wParam,
                                      DWORD lParam) {
  if (m_pRequestHandler)
    m_pRequestHandler->CommitComposition(lParam);
  return 0;
}

DWORD ServerImpl::OnClearComposition(WEASEL_IPC_COMMAND uMsg,
                                     DWORD wParam,
                                     DWORD lParam) {
  if (m_pRequestHandler)
    m_pRequestHandler->ClearComposition(lParam);
  return 0;
}

DWORD ServerImpl::OnSelectCandidateOnCurrentPage(WEASEL_IPC_COMMAND uMsg,
                                                 DWORD wParam,
                                                 DWORD lParam) {
  if (m_pRequestHandler)
    m_pRequestHandler->SelectCandidateOnCurrentPage(wParam, lParam);
  return 0;
}

DWORD ServerImpl::OnHighlightCandidateOnCurrentPage(WEASEL_IPC_COMMAND uMsg,
                                                    DWORD wParam,
                                                    DWORD lParam) {
  if (m_pRequestHandler) {
    auto eat = [this](std::wstring& msg) -> bool {
      *channel << msg;
      return true;
    };
    return m_pRequestHandler->HighlightCandidateOnCurrentPage(wParam, lParam,
                                                              eat)
               ? 1
               : 0;
  }
  return 0;
}

DWORD ServerImpl::OnChangePage(WEASEL_IPC_COMMAND uMsg,
                               DWORD wParam,
                               DWORD lParam) {
  if (m_pRequestHandler) {
    auto eat = [this](std::wstring& msg) -> bool {
      *channel << msg;
      return true;
    };
    return m_pRequestHandler->ChangePage(wParam != 0, lParam, eat) ? 1 : 0;
  }
  return 0;
}

#define MAP_PIPE_MSG_HANDLE(__msg, __wParam, __lParam) \
  {                                                    \
    auto lParam = __lParam;                            \
    auto wParam = __wParam;                            \
    DWORD _result = 0;                                 \
    switch (__msg) {
#define PIPE_MSG_HANDLE(__msg, __func)       \
  case __msg:                                \
    _result = __func(__msg, wParam, lParam); \
    break;

#define END_MAP_PIPE_MSG_HANDLE(__result) \
  }                                       \
  __result = _result;                     \
  }

template <typename _Resp>
void ServerImpl::HandlePipeMessage(HANDLE client_pipe,
                                   PipeMessage pipe_msg,
                                   _Resp resp) {
  if (pipe_msg.Msg == WEASEL_IPC_SHUTDOWN_SERVER ||
      pipe_msg.Msg == WEASEL_IPC_START_MAINTENANCE ||
      pipe_msg.Msg == WEASEL_IPC_END_MAINTENANCE ||
      pipe_msg.Msg == WEASEL_IPC_RELOAD_SKIN ||
      pipe_msg.Msg == WEASEL_IPC_DIAGNOSTICS ||
      (pipe_msg.Msg == WEASEL_IPC_TRAY_COMMAND &&
       LOWORD(pipe_msg.wParam) != ID_WEASELTRAY_ENABLE_ASCII &&
       LOWORD(pipe_msg.wParam) != ID_WEASELTRAY_DISABLE_ASCII)) {
    if (!IsPipeClientTrustedForControlCommand(client_pipe)) {
      resp(0);
      return;
    }
  }

  DWORD result = 0;

  MAP_PIPE_MSG_HANDLE(pipe_msg.Msg, pipe_msg.wParam, pipe_msg.lParam)
  PIPE_MSG_HANDLE(WEASEL_IPC_ECHO, OnEcho)
  PIPE_MSG_HANDLE(WEASEL_IPC_START_SESSION, OnStartSession)
  PIPE_MSG_HANDLE(WEASEL_IPC_END_SESSION, OnEndSession)
  PIPE_MSG_HANDLE(WEASEL_IPC_PROCESS_KEY_EVENT, OnKeyEvent)
  PIPE_MSG_HANDLE(WEASEL_IPC_SHUTDOWN_SERVER, OnShutdownServer)
  PIPE_MSG_HANDLE(WEASEL_IPC_FOCUS_IN, OnFocusIn)
  PIPE_MSG_HANDLE(WEASEL_IPC_FOCUS_OUT, OnFocusOut)
  PIPE_MSG_HANDLE(WEASEL_IPC_UPDATE_INPUT_POS, OnUpdateInputPosition)
  PIPE_MSG_HANDLE(WEASEL_IPC_START_MAINTENANCE, OnStartMaintenance)
  PIPE_MSG_HANDLE(WEASEL_IPC_END_MAINTENANCE, OnEndMaintenance)
  PIPE_MSG_HANDLE(WEASEL_IPC_COMMIT_COMPOSITION, OnCommitComposition)
  PIPE_MSG_HANDLE(WEASEL_IPC_CLEAR_COMPOSITION, OnClearComposition);
  PIPE_MSG_HANDLE(WEASEL_IPC_SELECT_CANDIDATE_ON_CURRENT_PAGE,
                  OnSelectCandidateOnCurrentPage);
  PIPE_MSG_HANDLE(WEASEL_IPC_HIGHLIGHT_CANDIDATE_ON_CURRENT_PAGE,
                  OnHighlightCandidateOnCurrentPage);
  PIPE_MSG_HANDLE(WEASEL_IPC_CHANGE_PAGE, OnChangePage);
  PIPE_MSG_HANDLE(WEASEL_IPC_TRAY_COMMAND, OnCommand);
  case WEASEL_IPC_RELOAD_SKIN:
    _result = m_pRequestHandler && m_pRequestHandler->ReloadSkin();
    break;
  case WEASEL_IPC_DIAGNOSTICS:
    if (!m_pRequestHandler) {
      _result = 0;
    } else if (wParam == 1) {
      _result = m_pRequestHandler->StartPerformanceSample(lParam ? lParam : 30)
                    ? 1
                    : 0;
    } else if (wParam == 2) {
      _result = m_pRequestHandler->FinishPerformanceSample() ? 1 : 0;
    } else {
      _result = m_pRequestHandler->SaveDiagnostics() ? 1 : 0;
    }
    break;
  END_MAP_PIPE_MSG_HANDLE(result);

  resp(result);
}

PipeServer::PipeServer(std::wstring&& pn_cmd, SECURITY_ATTRIBUTES* s)
    : PipeChannel(std::move(pn_cmd), s) {}

void PipeServer::Listen(ServerHandler handler) {
  while (!m_stopping.load(std::memory_order_acquire)) {
    HANDLE pipe = INVALID_HANDLE_VALUE;
    try {
      boost::this_thread::interruption_point();
      pipe = _ConnectServerPipe(pname);
      if (m_stopping.load(std::memory_order_acquire)) {
        _FinalizePipe(pipe);
        break;
      }
      auto self = shared_from_this();
      boost::thread th(
          [self, handler, pipe] { self->_ProcessPipeThread(pipe, handler); });
      th.detach();
    } catch (DWORD) {
      _FinalizePipe(pipe);
      if (m_stopping.load(std::memory_order_acquire)) {
        break;
      }
    }
    boost::this_thread::interruption_point();
  }
}

PipeServer::ServerRunner PipeServer::GetServerRunner(ServerHandler handler) {
  auto self = shared_from_this();
  return [self, handler]() { self->Listen(handler); };
}

void PipeServer::_SendServerResponse(HANDLE pipe, Msg& msg) {
  auto ctx = _GetContext();
  char* pbuff = ctx->buffer.get();
  *reinterpret_cast<Msg*>(pbuff) = msg;
  size_t body_bytes = 0;
  if (ctx->has_body && ctx->write_stream) {
    std::streampos pos = ctx->write_stream->tellp();
    if (pos != std::streampos(-1)) {
      body_bytes = static_cast<size_t>(pos) * sizeof(wchar_t);
    }
  }
  size_t data_sz = ctx->has_body ? (sizeof(Msg) + body_bytes) : sizeof(Msg);
  if (data_sz > buff_size)
    data_sz = buff_size;

  try {
    _WritePipe(pipe, data_sz, pbuff);
    ClearBufferStream();
  } catch (...) {
    ClearBufferStream();
    throw;
  }
}

void PipeServer::_ProcessPipeThread(HANDLE pipe, ServerHandler handler) {
  try {
    while (!m_stopping.load(std::memory_order_acquire)) {
      Res msg;
      _Receive(pipe, &msg, sizeof(msg));
      if (m_stopping.load(std::memory_order_acquire))
        break;
      handler(pipe, msg,
              [this, pipe](Msg resp) { _SendServerResponse(pipe, resp); });
    }
  } catch (...) {
  }
  _FinalizePipe(pipe);
}

// weasel::Server

Server::Server() : m_pImpl(new ServerImpl) {}

Server::~Server() {
  if (m_pImpl)
    delete m_pImpl;
}

int Server::Start() {
  return m_pImpl->Start();
}

void Server::Finalize() {
  m_pImpl->Finalize();
}

int Server::Stop() {
  return m_pImpl->Stop();
}

int Server::Run() {
  return m_pImpl->Run();
}

void Server::SetRequestHandler(RequestHandler* pHandler) {
  m_pImpl->SetRequestHandler(pHandler);
}

void Server::AddMenuHandler(UINT uID, CommandHandler handler) {
  m_pImpl->AddMenuHandler(uID, handler);
}

void Server::SetTrayRefreshCallback(std::function<void()> callback) {
  m_pImpl->SetTrayRefreshCallback(callback);
}

HWND Server::GetHWnd() {
  return m_pImpl->m_hWnd;
}
