$ErrorActionPreference = 'Stop'
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$scratch = Join-Path $project ('.tools/native-session-startup-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch -Force | Out-Null
$utf8 = [Text.UTF8Encoding]::new($false)

# Source contract checks for reboot reliability and 64-bit registry lookup.
$serverCpp = [IO.File]::ReadAllText((Join-Path $project 'WeaselServer/WeaselServer.cpp'), $utf8)
if ($serverCpp -notmatch 'RegisterApplicationRestart\s*\(\s*NULL\s*,\s*RESTART_NO_REBOOT\s*\)') {
  throw 'WeaselServer.cpp must pass RESTART_NO_REBOOT to RegisterApplicationRestart'
}
if ($serverCpp -notmatch 'WaitForCurrentSessionServerExit') {
  throw 'WeaselServer.cpp must wait for the previous same-session server to exit'
}

$serverAppCpp = [IO.File]::ReadAllText((Join-Path $project 'WeaselServer/WeaselServerApp.cpp'), $utf8)
$serverFinIdx = $serverAppCpp.IndexOf('m_server.Finalize();', [StringComparison]::Ordinal)
$handlerFinIdx = $serverAppCpp.IndexOf('m_handler->Finalize();', [StringComparison]::Ordinal)
if ($serverFinIdx -lt 0 -or $handlerFinIdx -lt 0 -or $serverFinIdx -gt $handlerFinIdx) {
  throw 'WeaselServerApp::Run must call m_server.Finalize() before m_handler->Finalize()'
}

$serverImplH = [IO.File]::ReadAllText((Join-Path $project 'WeaselIPCServer/WeaselServerImpl.h'), $utf8)
$saIdx = $serverImplH.IndexOf('SecurityAttribute sa;', [StringComparison]::Ordinal)
$channelIdx = $serverImplH.IndexOf('std::shared_ptr<PipeServer> channel;', [StringComparison]::Ordinal)
if ($saIdx -lt 0 -or $channelIdx -lt 0 -or $saIdx -gt $channelIdx) {
  throw 'ServerImpl must declare SecurityAttribute sa before channel'
}

$serverImplCpp = [IO.File]::ReadAllText((Join-Path $project 'WeaselIPCServer/WeaselServerImpl.cpp'), $utf8)
if ($serverImplCpp -notmatch 'OnEndSystemSession[\s\S]*?if\s*\(\s*wParam\s*==\s*FALSE\s*\)') {
  throw 'ServerImpl::OnEndSystemSession must ignore cancelled logoff/shutdown (wParam == FALSE)'
}

$langBarCpp = [IO.File]::ReadAllText((Join-Path $project 'WeaselTSF/LanguageBar.cpp'), $utf8)
if ($langBarCpp -match 'GetWeaselRegName' -or $langBarCpp -notmatch 'QueryWeaselRootDir') {
  throw 'WeaselTSF/LanguageBar.cpp must resolve WeaselRoot via QueryWeaselRootDir'
}

$tsfCpp = [IO.File]::ReadAllText((Join-Path $project 'WeaselTSF/WeaselTSF.cpp'), $utf8)
if ($tsfCpp -notmatch 'ProcessIdToSessionId') {
  throw 'WeaselTSF::_EnsureServerConnected must filter WeaselServer.exe by current session ID'
}

$switcherCpp = [IO.File]::ReadAllText((Join-Path $project 'WeaselDeployer/SwitcherSettingsDialog.cpp'), $utf8)
if ($switcherCpp -notmatch 'QueryWeaselRootDir') {
  throw 'SwitcherSettingsDialog.cpp must resolve WeaselRoot via QueryWeaselRootDir'
}

# Compile and run the native runtime contract test against production headers & SecurityAttribute.cpp.
[IO.File]::WriteAllText((Join-Path $scratch 'stdafx.h'), "#pragma once`r`n#include <windows.h>`r`n", $utf8)
Copy-Item -LiteralPath (Join-Path $project 'WeaselIPCServer/SecurityAttribute.h') -Destination (Join-Path $scratch 'SecurityAttribute.h')
Copy-Item -LiteralPath (Join-Path $project 'WeaselIPCServer/SecurityAttribute.cpp') -Destination (Join-Path $scratch 'SecurityAttribute.cpp')

$testSource = Join-Path $project 'tests/native_session_startup_test.cpp'
$secSource = Join-Path $scratch 'SecurityAttribute.cpp'
$objectDir = Join-Path $scratch 'obj'
New-Item -ItemType Directory -Path $objectDir -Force | Out-Null
$exe = Join-Path $scratch 'native_session_startup_test.exe'

& cl /nologo /EHsc /std:c++17 /W4 /WX /utf-8 /MT /DUNICODE /D_UNICODE /DBOOST_USE_WINAPI_VERSION=0x0603 "/I$scratch" "/I$project/include" "/external:I$env:BOOST_ROOT" /external:W0 /Y- $testSource $secSource "/Fo$objectDir/" "/Fe:$exe" /link "/LIBPATH:$env:BOOST_ROOT/stage/lib" advapi32.lib
if ($LASTEXITCODE -ne 0) { throw "Native session/startup fixture compilation failed: $LASTEXITCODE" }
& $exe
if ($LASTEXITCODE -ne 0) { throw "Native session/startup fixture failed: $LASTEXITCODE" }

Write-Output "Fixture retained for review: $scratch"
Write-Output 'PASS native session isolation, startup lifecycle, and registry view contracts'
