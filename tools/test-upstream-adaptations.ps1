$ErrorActionPreference = 'Stop'
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$scratch = Join-Path $project ('.tools/upstream-adaptations-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$utf8 = [Text.UTF8Encoding]::new($false)
function Extract([string]$source, [string]$start, [string]$end) {
  $a = $source.IndexOf($start, [StringComparison]::Ordinal)
  if ($a -lt 0) { throw "Missing production test seam: $start" }
  $b = $source.IndexOf($end, $a + $start.Length, [StringComparison]::Ordinal)
  if ($b -lt 0) { throw "Missing production test seam: $end" }
  return $source.Substring($a, $b - $a)
}
function ResponseSource([string]$source) {
  $candidate = Extract $source 'void RimeWithWeaselHandler::_GetCandidateInfo(' 'void RimeWithWeaselHandler::StartMaintenance()'
  $response = Extract $source 'inline std::string _GetLabelText(' 'static inline COLORREF blend_colors('
  return $candidate + "`n" + $response
}
# The installed 0.17.4.64 client can remain loaded in an application during an
# upgrade. Its style archive field sequence must remain identical; the new
# manifest capability is enforced by the server via annotation_position.
$oldHeader = (git -C $project show 'e023983:include/WeaselIPCData.h') -join "`n"
if ($LASTEXITCODE -ne 0) { throw 'Missing installed protocol baseline' }
$newHeader = [IO.File]::ReadAllText((Join-Path $project 'include/WeaselIPCData.h'))
$styleStart = 'void serialize(Archive& ar, weasel::UIStyle& s,'
$styleEnd = 'template <typename Archive>'
function ArchiveFields([string]$header) {
  $body = Extract $header $styleStart $styleEnd
  return ([regex]::Matches($body, 's\.[a-zA-Z_][a-zA-Z_0-9]*') | ForEach-Object { $_.Value }) -join ','
}
if ((ArchiveFields $oldHeader) -ne (ArchiveFields $newHeader)) { throw 'UIStyle archive fields differ from installed-client baseline' }
Write-Output 'PASS UIStyle archive field order matches installed 0.17.4.64 clients'
function CheckExe([string]$exe, [int]$expected = 0) {
  $log = $exe + '.stdout.log'
  $errorLog = $exe + '.stderr.log'
  $process = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $errorLog
  if (!$process.WaitForExit(30000)) {
    $process.Kill()
    throw "Isolated upstream regression timed out: $exe"
  }
  Get-Content -LiteralPath $log
  Get-Content -LiteralPath $errorLog
  if ($process.ExitCode -ne $expected) { throw "$exe expected $expected, got $($process.ExitCode)" }
}
function CompileResponse([string]$name, [string]$source, [bool]$legacy, [bool]$optimized = $false) {
  $directory = Join-Path $scratch $name
  New-Item -ItemType Directory -Path $directory | Out-Null
  [IO.File]::WriteAllText((Join-Path $directory 'response_under_test.inc'), (ResponseSource $source), $utf8)
  $flags = @('/nologo', '/EHsc', '/std:c++17', '/utf-8', '/MT', '/DUNICODE', '/D_UNICODE', '/DBOOST_USE_WINAPI_VERSION=0x0603', "/I$directory", "/I$project/include", "/I$env:BOOST_ROOT", '/Y-')
  if ($legacy) { $flags += '/DLEGACY_RESPONSE' }
  if ($optimized) { $flags += '/O2' }
  $sources = @('tests/upstream_response_test.cpp', 'WeaselIPC/ResponseParser.cpp', 'WeaselIPC/Deserializer.cpp', 'WeaselIPC/ActionLoader.cpp', 'WeaselIPC/Committer.cpp', 'WeaselIPC/ContextUpdater.cpp', 'WeaselIPC/Configurator.cpp', 'WeaselIPC/Styler.cpp')
  $exe = Join-Path $directory 'response.exe'
  & cl @flags @sources "/Fo$directory/" "/Fe:$exe" /link "/LIBPATH:$env:BOOST_ROOT/stage/lib" advapi32.lib user32.lib
  if ($LASTEXITCODE -ne 0) { throw "Response fixture compilation failed: $name" }
  CheckExe $exe
}
$responsePath = Join-Path $project 'RimeWithWeasel/RimeWithWeasel.cpp'
CompileResponse 'current' ([IO.File]::ReadAllText($responsePath)) $false
CompileResponse 'current-optimized' ([IO.File]::ReadAllText($responsePath)) $false $true
# The same client expectations must also pass on the pre-optimization responder.
$baseline = git -C $project show 'c8c3332^:RimeWithWeasel/RimeWithWeasel.cpp'
if ($LASTEXITCODE -ne 0) { throw 'Missing response baseline in Git history' }
CompileResponse 'baseline' ($baseline -join "`n") $true
$panel = [IO.File]::ReadAllText((Join-Path $project 'WeaselUI/WeaselPanel.cpp'))
$hover = Extract $panel 'LRESULT WeaselPanel::OnMouseMove(' 'LRESULT WeaselPanel::OnMouseLeave('
$hover += "`n" + (Extract $panel 'LRESULT WeaselPanel::OnLeftClickedUp(' 'LRESULT WeaselPanel::OnLeftClickedDown(')
$hover += "`n" + (Extract $panel 'LRESULT WeaselPanel::OnLeftClickedDown(' 'UINT_PTR WeaselPanel::ptimer =')
[IO.File]::WriteAllText((Join-Path $scratch 'hover_under_test.inc'), $hover, $utf8)
& cl /nologo /EHsc /std:c++17 /utf-8 /MT /DUNICODE /D_UNICODE "/I$project/include" "/I$env:BOOST_ROOT" "/I$scratch" tests/upstream_hover_test.cpp "/Fo$scratch/hover.obj" "/Fe:$scratch/hover.exe" /link user32.lib
if ($LASTEXITCODE -ne 0) { throw 'Hover fixture compilation failed' }
CheckExe "$scratch/hover.exe"
# Negative control: reproduce the unadapted upstream coordinate conversion.
$wrong = $hover.Replace('CPoint ptScreen(GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam));', 'CPoint ptScreen = point;')
if ($wrong -eq $hover) { throw 'Hover coordinate negative-control seam changed' }
[IO.File]::WriteAllText((Join-Path $scratch 'hover_under_test.inc'), $wrong, $utf8)
& cl /nologo /EHsc /std:c++17 /utf-8 /MT /DUNICODE /D_UNICODE "/I$project/include" "/I$env:BOOST_ROOT" "/I$scratch" tests/upstream_hover_test.cpp "/Fo$scratch/hover-bad.obj" "/Fe:$scratch/hover-bad.exe" /link user32.lib
if ($LASTEXITCODE -ne 0) { throw 'Hover negative-control compilation failed' }
CheckExe "$scratch/hover-bad.exe" 1
# Negative control: the editor's closed right/bottom edges are invalid for
# native word selection, even though they remain valid editor interactions.
$closed = $hover.Replace('rect.PtInRect(point)', 'ClosedHit(rect, point)')
if ($closed -eq $hover) { throw 'Native half-open negative-control seam changed' }
[IO.File]::WriteAllText((Join-Path $scratch 'hover_under_test.inc'), $closed, $utf8)
& cl /nologo /EHsc /std:c++17 /utf-8 /MT /DUNICODE /D_UNICODE "/I$project/include" "/I$env:BOOST_ROOT" "/I$scratch" tests/upstream_hover_test.cpp "/Fo$scratch/hover-closed.obj" "/Fe:$scratch/hover-closed.exe" /link user32.lib
if ($LASTEXITCODE -ne 0) { throw 'Native half-open negative-control compilation failed' }
CheckExe "$scratch/hover-closed.exe" 1
& cl /nologo /EHsc /std:c++17 /utf-8 /DVERSION_MAJOR=0 /DVERSION_MINOR=17 /DVERSION_PATCH=4 /DPRODUCT_VERSION=0.17.4.999.test "/I$project/include" tests/version_macro_test.cpp "/Fo$scratch/version.obj" "/Fe:$scratch/version.exe"
if ($LASTEXITCODE -ne 0) { throw 'Product version expansion test failed' }
CheckExe "$scratch/version.exe"
function CompileAbort([string]$name, [string]$source, [int]$expected) {
  $method = Extract $source 'void WeaselTSF::_AbortComposition(bool clear)' 'void WeaselTSF::_FinalizeComposition()'
  [IO.File]::WriteAllText((Join-Path $scratch 'abort_under_test.inc'), $method, $utf8)
  & cl /nologo /EHsc /std:c++17 /utf-8 /MT "/I$scratch" tests/upstream_abort_test.cpp "/Fo$scratch/$name.obj" "/Fe:$scratch/$name.exe"
  if ($LASTEXITCODE -ne 0) { throw 'Candidate abort test compilation failed' }
  CheckExe "$scratch/$name.exe" $expected
}
$composition = [IO.File]::ReadAllText((Join-Path $project 'WeaselTSF/Composition.cpp'))
CompileAbort 'abort-current' $composition 0
$oldComposition = git -C $project show '17b5c22:WeaselTSF/Composition.cpp'
if ($LASTEXITCODE -ne 0) { throw 'Missing host-termination baseline' }
CompileAbort 'abort-before-fix' ($oldComposition -join "`n") 1
# The Ctrl + ` switcher (schema_id ".default") must never own inline preedit:
# its caption is a panel title. Compile the production StandardLayout predicate,
# and use the pre-fix body from HEAD^ as a negative control.
function CompileSwitcherInline([string]$name, [string]$layoutSource, [int]$expected) {
  $body = Extract $layoutSource 'bool StandardLayout::IsInlinePreedit() const {' 'bool StandardLayout::ShouldDisplayStatusIcon() const {'
  [IO.File]::WriteAllText((Join-Path $scratch 'switcher_inline_preedit_under_test.inc'), $body, $utf8)
  & cl /nologo /EHsc /std:c++17 /utf-8 /MT "/I$scratch" "/I$project/include" "/I$env:BOOST_ROOT" `
    tests/switcher_inline_preedit_test.cpp "/Fo$scratch/$name.obj" "/Fe:$scratch/$name.exe"
  if ($LASTEXITCODE -ne 0) { throw "Switcher inline preedit compilation failed: $name" }
  CheckExe "$scratch/$name.exe" $expected
}
$standardLayout = [IO.File]::ReadAllText((Join-Path $project 'WeaselUI/StandardLayout.cpp'))
CompileSwitcherInline 'switcher-inline-current' $standardLayout 0
$baselineLayout = git -C $project show 'a6e00c2:WeaselUI/StandardLayout.cpp'
if ($LASTEXITCODE -ne 0) { throw 'Missing switcher inline preedit baseline' }
$legacyLayout = ($baselineLayout -join "`n")
if ($legacyLayout -notmatch 'bool StandardLayout::IsInlinePreedit\(\) const \{') {
  throw 'Switcher inline preedit negative-control seam changed'
}
if ($legacyLayout -match 'schema_id != L"\.default"') {
  throw 'Switcher inline preedit negative control is already fixed'
}
CompileSwitcherInline 'switcher-inline-before-fix' $legacyLayout 1
# Behaviour contract for the two paths that cannot be compiled in this fixture:
# the server must stop advertising inline preedit for the switcher, and the TSF
# edit session must refuse to write the caption and must clean a stale string.
$editSession = [IO.File]::ReadAllText((Join-Path $project 'WeaselTSF/EditSession.cpp'))
if ($editSession -notmatch 'config\.inline_preedit && _status\.schema_id != L"\.default"') {
  throw 'EditSession no longer gates inline preedit on the switcher schema'
}
if ($editSession -notmatch '_ClearInlinePreeditSync\(ec, _pEditSessionContext\)') {
  throw 'EditSession no longer clears a stale inline string on the switcher'
}
$compositionSource = [IO.File]::ReadAllText((Join-Path $project 'WeaselTSF/Composition.cpp'))
if ($compositionSource -notmatch 'void WeaselTSF::_ClearInlinePreeditSync\(TfEditCookie ec, ITfContext\* pContext\)') {
  throw 'Missing _ClearInlinePreeditSync definition'
}
$respondSource = [IO.File]::ReadAllText((Join-Path $project 'RimeWithWeasel/RimeWithWeasel.cpp'))
if ($respondSource -notmatch 'is_schema_menu' -or
    $respondSource -notmatch 'effective_inline_preedit') {
  throw 'Server response no longer suppresses inline preedit for the switcher'
}
if ($respondSource -match 'session_status\.style\.inline_preedit = false') {
  throw 'Server response must not rewrite the stored inline preedit setting'
}
Write-Output 'PASS upstream adaptations: real response/client and optional cursor, baseline semantics, hover, abort lifecycle with negative controls, product version, switcher inline suppression'
