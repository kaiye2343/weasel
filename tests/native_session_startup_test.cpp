#include <windows.h>
#include <tchar.h>
#include <sddl.h>
#include <chrono>
#include <iomanip>
#include <iostream>
#include <string>
#include <vector>

#pragma warning(push, 3)
#pragma warning(disable : 4100 4244 4267 4458)
#include <WeaselIPC.h>
#pragma warning(pop)
#include "SecurityAttribute.h"

namespace {
int Fail(const char* reason) {
  std::cerr << "FAIL: " << reason << std::endl;
  return 1;
}

std::wstring GetCurrentUserSidString() {
  HANDLE token = NULL;
  if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token))
    return L"";
  DWORD needed = 0;
  GetTokenInformation(token, TokenUser, NULL, 0, &needed);
  if (needed == 0) {
    CloseHandle(token);
    return L"";
  }
  std::vector<BYTE> buffer(needed);
  std::wstring result;
  if (GetTokenInformation(token, TokenUser, buffer.data(), needed, &needed)) {
    auto* user = reinterpret_cast<TOKEN_USER*>(buffer.data());
    LPWSTR sid_str = NULL;
    if (ConvertSidToStringSidW(user->User.Sid, &sid_str) && sid_str) {
      result = sid_str;
      LocalFree(sid_str);
    }
  }
  CloseHandle(token);
  return result;
}
}  // namespace

int main() {
  DWORD session_id = 0;
  if (!ProcessIdToSessionId(GetCurrentProcessId(), &session_id)) {
    return Fail("ProcessIdToSessionId failed for current process");
  }

  const std::wstring pipe = weasel::GetPipeName();
  const std::wstring expected_suffix =
      L"\\" + std::to_wstring(session_id) + L"\\" + WEASEL_IPC_PIPE_NAME;
  if (pipe.size() <= expected_suffix.size() ||
      pipe.compare(pipe.size() - expected_suffix.size(), expected_suffix.size(),
                   expected_suffix) != 0) {
    std::wcerr << L"unexpected pipe name: " << pipe << std::endl;
    return Fail("GetPipeName must isolate named pipes by Windows session ID");
  }

  // Verify QueryWeaselRootDir executes cleanly on both x64 and Win32 builds
  // without crashing even when Weasel is not installed on the CI runner.
  std::wstring root_dir;
  (void)QueryWeaselRootDir(root_dir);

  weasel::SecurityAttribute sa;
  SECURITY_ATTRIBUTES* attr = sa.get_attr();
  if (!attr || !attr->lpSecurityDescriptor) {
    return Fail("SecurityAttribute failed to initialize security descriptor");
  }
  if (attr->bInheritHandle != FALSE) {
    return Fail("SecurityAttribute must not make pipe handles inheritable");
  }

  LPWSTR sddl_raw = NULL;
  if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(
          attr->lpSecurityDescriptor, SDDL_REVISION_1,
          DACL_SECURITY_INFORMATION | LABEL_SECURITY_INFORMATION, &sddl_raw,
          NULL) ||
      !sddl_raw) {
    return Fail("ConvertSecurityDescriptorToStringSecurityDescriptorW failed");
  }
  const std::wstring sddl(sddl_raw);
  LocalFree(sddl_raw);

  if (sddl.find(L"ML;;NW;;;LW") == std::wstring::npos) {
    return Fail("Pipe SACL must carry Low mandatory integrity label");
  }
  if (sddl.find(L"(A;;FA;;;SY)") == std::wstring::npos ||
      sddl.find(L"(A;;FA;;;BA)") == std::wstring::npos) {
    return Fail("Pipe DACL must grant full access to SYSTEM and Administrators");
  }
  // ConvertSecurityDescriptorToStringSecurityDescriptorW serializes
  // FILE_GENERIC_READ | FILE_GENERIC_WRITE (FRFW) as 0x12019f (no WRITE_DAC,
  // WRITE_OWNER, or DELETE).
  if (sddl.find(L"(A;;0x12019f;;;AC)") == std::wstring::npos &&
      sddl.find(L"(A;;FRFW;;;AC)") == std::wstring::npos) {
    std::wcerr << L"unexpected SDDL: " << sddl << std::endl;
    return Fail("Pipe DACL must grant read/write access to AppContainers");
  }
  if (sddl.find(L"(A;;0x12019f;;;S-1-15-2-2)") == std::wstring::npos &&
      sddl.find(L"(A;;FRFW;;;S-1-15-2-2)") == std::wstring::npos) {
    std::wcerr << L"unexpected SDDL: " << sddl << std::endl;
    return Fail("Pipe DACL must grant read/write access to Restricted AppContainers (LPAC)");
  }
  const std::wstring user_sid = GetCurrentUserSidString();
  if (!user_sid.empty() &&
      sddl.find(L"(A;;FA;;;" + user_sid + L")") == std::wstring::npos) {
    return Fail("Pipe DACL must grant full access to the current user SID");
  }

  std::cout << "PASS session-isolated pipe, root lookup helper, and pipe DACL/LPAC"
            << std::endl;
  return 0;
}
