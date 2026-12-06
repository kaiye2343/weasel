#include "stdafx.h"

#include <PipeChannel.h>

using namespace weasel;
using namespace std;
using namespace boost;

#define _ThrowLastError throw ::GetLastError()
#define _ThrowCode(__c) throw __c
#define _ThrowIfNot(__c)                 \
  {                                      \
    DWORD err;                           \
    if ((err = ::GetLastError()) != __c) \
      throw err;                         \
  }

PipeChannelBase::PipeChannelBase(std::wstring&& pn_cmd,
                                 size_t bs = 4 * 1024,
                                 SECURITY_ATTRIBUTES* s = NULL)
    : pname(pn_cmd), buff_size(bs), sa(s) {
  CheckedPipeSize(buff_size);
}

PipeChannelBase::~PipeChannelBase() {
  // Thread-specific pointers are cleaned up automatically
}

bool PipeChannelBase::_Ensure() {
  try {
    HANDLE* phandle = _GetPipeHandle();
    if (_Invalid(*phandle)) {
      *phandle = _Connect(pname.c_str());
      return !_Invalid(*phandle);
    }
  } catch (...) {
    return false;
  }

  return true;
}

HANDLE PipeChannelBase::_Connect(const wchar_t* name) {
  HANDLE pipe = INVALID_HANDLE_VALUE;
  int attempts = 0;
  while (_Invalid(pipe = _TryConnect())) {
    if (++attempts > 10) {
      _ThrowCode(static_cast<DWORD>(ERROR_SEM_TIMEOUT));
    }
    ::WaitNamedPipe(name, 200);
  }
  DWORD mode = PIPE_READMODE_MESSAGE;
  if (!SetNamedPipeHandleState(pipe, &mode, NULL, NULL)) {
    const DWORD err = ::GetLastError();
    ::CloseHandle(pipe);
    throw err;
  }
  return pipe;
}

void PipeChannelBase::_Reconnect() {
  HANDLE* phandle = _GetPipeHandle();
  _FinalizePipe(*phandle);
  _Ensure();
}

HANDLE PipeChannelBase::_TryConnect() {
  auto pipe = ::CreateFile(pname.c_str(), GENERIC_READ | GENERIC_WRITE, 0, NULL,
                           OPEN_EXISTING, 0, NULL);
  if (!_Invalid(pipe)) {
    // connected to the pipe
    return pipe;
  }
  // being busy is not really an error since we just need to wait.
  _ThrowIfNot(ERROR_PIPE_BUSY);
  // All pipe instances are busy
  return INVALID_HANDLE_VALUE;
}

size_t PipeChannelBase::_WritePipe(HANDLE pipe, size_t s, char* b) {
  const DWORD write_size = CheckedPipeSize(s);
  DWORD lwritten = 0;
  if (!::WriteFile(pipe, b, write_size, &lwritten, NULL) || lwritten <= 0) {
    _ThrowLastError;
  }
  ::FlushFileBuffers(pipe);
  return lwritten;
}

void PipeChannelBase::_FinalizePipe(HANDLE& p) {
  if (!_Invalid(p)) {
    DisconnectNamedPipe(p);
    CloseHandle(p);
  }
  p = INVALID_HANDLE_VALUE;
}

void PipeChannelBase::_Receive(HANDLE pipe, LPVOID msg, size_t rec_len) {
  const DWORD receive_size = CheckedPipeSize(rec_len);
  DWORD lread = 0;
  BOOL success = ::ReadFile(pipe, msg, receive_size, &lread, NULL);
  if (!success) {
    _ThrowIfNot(ERROR_MORE_DATA);

    auto ctx = _GetContext();
    memset(ctx->buffer.get(), 0, buff_size);
    const size_t max_body_bytes =
        buff_size > sizeof(wchar_t) ? (buff_size - sizeof(wchar_t)) : buff_size;
    success = ::ReadFile(pipe, ctx->buffer.get(),
                         CheckedPipeSize(max_body_bytes), &lread, NULL);
    if (!success) {
      _ThrowLastError;
    }
  } else if (context.get() != nullptr && buff_size >= 16) {
    memset(context->buffer.get(), 0, 16);
  }
  _GetContext()->has_body = false;
}

HANDLE PipeChannelBase::_ConnectServerPipe(std::wstring& pn) {
  const DWORD buffer_size = CheckedPipeSize(buff_size);
  const DWORD open_mode =
      (sa != NULL && first_server_instance.exchange(false))
          ? (PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE)
          : PIPE_ACCESS_DUPLEX;
  HANDLE pipe =
      CreateNamedPipe(pn.c_str(), open_mode,
                      PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_WAIT,
                      PIPE_UNLIMITED_INSTANCES, buffer_size, buffer_size, 0, sa);
  if (pipe == INVALID_HANDLE_VALUE) {
    _ThrowLastError;
  }
  if (!::ConnectNamedPipe(pipe, NULL)) {
    const DWORD err = ::GetLastError();
    if (err != ERROR_PIPE_CONNECTED) {
      ::CloseHandle(pipe);
      throw err;
    }
  }
  return pipe;
}
