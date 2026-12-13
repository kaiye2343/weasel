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

bool GetCurrentUserSidBytes(std::vector<BYTE>& out_sid) {
  HANDLE token = NULL;
  if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token))
    return false;
  DWORD needed = 0;
  GetTokenInformation(token, TokenUser, NULL, 0, &needed);
  if (needed == 0) {
    CloseHandle(token);
    return false;
  }
  std::vector<BYTE> buffer(needed);
  bool ok = false;
  if (GetTokenInformation(token, TokenUser, buffer.data(), needed, &needed)) {
    auto* user = reinterpret_cast<TOKEN_USER*>(buffer.data());
    if (user->User.Sid && IsValidSid(user->User.Sid)) {
      const DWORD sid_len = GetLengthSid(user->User.Sid);
      out_sid.resize(sid_len);
      ok = CopySid(sid_len, out_sid.data(), user->User.Sid) != FALSE;
    }
  }
  CloseHandle(token);
  return ok;
}

bool FindAllowedAceMask(PACL dacl, PSID target_sid, ACCESS_MASK& out_mask) {
  ACL_SIZE_INFORMATION info = {};
  if (!GetAclInformation(dacl, &info, sizeof(info), AclSizeInformation))
    return false;
  for (DWORD i = 0; i < info.AceCount; ++i) {
    LPVOID ace_ptr = NULL;
    if (!GetAce(dacl, i, &ace_ptr) || !ace_ptr)
      continue;
    auto* header = reinterpret_cast<PACE_HEADER>(ace_ptr);
    if (header->AceType != ACCESS_ALLOWED_ACE_TYPE)
      continue;
    auto* allowed = reinterpret_cast<PACCESS_ALLOWED_ACE>(ace_ptr);
    PSID ace_sid = reinterpret_cast<PSID>(&allowed->SidStart);
    if (EqualSid(ace_sid, target_sid)) {
      out_mask = allowed->Mask;
      return true;
    }
  }
  return false;
}

bool FindAllowedAceMaskBySddlSid(PACL dacl,
                                 LPCWSTR sid_str,
                                 ACCESS_MASK& out_mask) {
  PSID sid = NULL;
  if (!ConvertStringSidToSidW(sid_str, &sid) || !sid)
    return false;
  const bool found = FindAllowedAceMask(dacl, sid, out_mask);
  LocalFree(sid);
  return found;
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

  SECURITY_DESCRIPTOR_CONTROL control = 0;
  DWORD revision = 0;
  if (!GetSecurityDescriptorControl(attr->lpSecurityDescriptor, &control,
                                    &revision) ||
      (control & SE_DACL_PROTECTED) == 0) {
    return Fail("Pipe security descriptor must have protected DACL");
  }

  BOOL dacl_present = FALSE;
  BOOL dacl_defaulted = FALSE;
  PACL dacl = NULL;
  if (!GetSecurityDescriptorDacl(attr->lpSecurityDescriptor, &dacl_present,
                                 &dacl, &dacl_defaulted) ||
      !dacl_present || !dacl) {
    return Fail("Pipe security descriptor must have a non-null DACL");
  }

  ACCESS_MASK mask = 0;
  if (!FindAllowedAceMaskBySddlSid(dacl, L"S-1-5-18", mask) ||
      mask != FILE_ALL_ACCESS) {
    return Fail("Pipe DACL must grant FILE_ALL_ACCESS to SYSTEM");
  }
  if (!FindAllowedAceMaskBySddlSid(dacl, L"S-1-5-32-544", mask) ||
      mask != FILE_ALL_ACCESS) {
    return Fail("Pipe DACL must grant FILE_ALL_ACCESS to Administrators");
  }

  std::vector<BYTE> user_sid;
  if (!GetCurrentUserSidBytes(user_sid) ||
      !FindAllowedAceMask(dacl, user_sid.data(), mask) ||
      mask != FILE_ALL_ACCESS) {
    return Fail("Pipe DACL must grant FILE_ALL_ACCESS to current user SID");
  }

  constexpr ACCESS_MASK kExpectedAppMask =
      FILE_GENERIC_READ | FILE_GENERIC_WRITE;
  constexpr ACCESS_MASK kForbiddenAppBits = WRITE_DAC | WRITE_OWNER | DELETE;
  if (!FindAllowedAceMaskBySddlSid(dacl, L"S-1-15-2-1", mask) ||
      (mask & kExpectedAppMask) != kExpectedAppMask ||
      (mask & kForbiddenAppBits) != 0) {
    return Fail("Pipe DACL must grant RW-only access to AppContainers");
  }
  if (!FindAllowedAceMaskBySddlSid(dacl, L"S-1-15-2-2", mask) ||
      (mask & kExpectedAppMask) != kExpectedAppMask ||
      (mask & kForbiddenAppBits) != 0) {
    return Fail(
        "Pipe DACL must grant RW-only access to Restricted AppContainers (LPAC)");
  }
  if (FindAllowedAceMaskBySddlSid(dacl, L"S-1-1-0", mask)) {
    return Fail("Pipe DACL must not grant access to Everyone");
  }

  LPWSTR label_sddl_raw = NULL;
  if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(
          attr->lpSecurityDescriptor, SDDL_REVISION_1,
          LABEL_SECURITY_INFORMATION, &label_sddl_raw, NULL) ||
      !label_sddl_raw) {
    return Fail("ConvertSecurityDescriptorToStringSecurityDescriptorW failed");
  }
  const std::wstring label_sddl(label_sddl_raw);
  LocalFree(label_sddl_raw);
  if (label_sddl.find(L"ML;;NW;;;LW") == std::wstring::npos) {
    return Fail("Pipe SACL must carry Low mandatory integrity label");
  }

  std::cout << "PASS session-isolated pipe, root lookup helper, and binary DACL/LPAC/SACL"
            << std::endl;
  return 0;
}
