#include "stdafx.h"
#include "SecurityAttribute.h"
#include <Sddl.h>
#include <string>
#include <vector>

#ifndef SDDL_ALL_APP_PACKAGES
#define SDDL_ALL_APP_PACKAGES TEXT("AC")
#endif

namespace weasel {

namespace {
std::wstring GetCurrentProcessUserSidString() {
  HANDLE token = NULL;
  if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token))
    return std::wstring();

  DWORD needed = 0;
  GetTokenInformation(token, TokenUser, NULL, 0, &needed);
  if (needed == 0) {
    CloseHandle(token);
    return std::wstring();
  }

  std::vector<BYTE> buffer(needed);
  std::wstring result;
  if (GetTokenInformation(token, TokenUser, buffer.data(), needed, &needed)) {
    auto* token_user = reinterpret_cast<TOKEN_USER*>(buffer.data());
    LPWSTR sid_str = NULL;
    if (ConvertSidToStringSidW(token_user->User.Sid, &sid_str) && sid_str) {
      result = sid_str;
      LocalFree(sid_str);
    }
  }
  CloseHandle(token);
  return result;
}
}  // namespace

void SecurityAttribute::_Init() {
  // Low mandatory label allows sandboxed / Protected Mode client apps of the
  // current user to connect for text input, while protected DACL restricts
  // full control to SYSTEM / Administrators / current user SID and grants only
  // read/write (no WRITE_DAC, WRITE_OWNER, or DELETE) to AppContainers (AC)
  // and Restricted AppContainers / LPAC (S-1-15-2-2).
  const std::wstring user_sid = GetCurrentProcessUserSidString();
  std::wstring sddl = L"S:(ML;;NW;;;LW)D:P(A;;FA;;;SY)(A;;FA;;;BA)";
  if (!user_sid.empty()) {
    sddl += L"(A;;FA;;;" + user_sid + L")";
  } else {
    sddl += L"(A;;FRFW;;;AU)";
  }
  sddl += L"(A;;FRFW;;;AC)(A;;FRFW;;;S-1-15-2-2)";

  ConvertStringSecurityDescriptorToSecurityDescriptorW(
      sddl.c_str(), SDDL_REVISION_1, &pd, NULL);
  sa.nLength = sizeof(SECURITY_ATTRIBUTES);
  sa.lpSecurityDescriptor = pd;
  sa.bInheritHandle = FALSE;
}

SECURITY_ATTRIBUTES* SecurityAttribute::get_attr() {
  return &sa;
}
};  // namespace weasel
