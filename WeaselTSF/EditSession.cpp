#include "stdafx.h"
#include "WeaselTSF.h"
#include "CandidateList.h"
#include "ResponseParser.h"

STDMETHODIMP WeaselTSF::DoEditSession(TfEditCookie ec) {
  // get commit string from server
  std::wstring commit;
  weasel::Config config;
  auto context = std::make_shared<weasel::Context>();
  weasel::ResponseParser parser(&commit, context.get(), &_status, &config,
                                &_cand->style());

  bool ok = m_client.GetResponseData(std::ref(parser));

  _UpdateLanguageBar(_status);

  bool compositionEnded = false;
  if (ok && _status.composing) {
    _pendingUIContext = context;
    _pendingUIStatus = _status;
    _hasPendingUI = true;
  }
  if (ok) {
    compositionEnded = false;
    if (!commit.empty()) {
      // Execute commit and optional replacement composition synchronously with
      // the active read-write TfEditCookie so direct commits and auto-commits
      // never lose text across deferred RequestEditSession queues.
      if (!_IsComposing()) {
        _StartCompositionSync(
            ec, _pEditSessionContext,
            _fCUASWorkaroundEnabled && !config.inline_preedit);
      }
      _InsertTextSync(ec, _pEditSessionContext, commit);
      _EndCompositionSync(ec, _pEditSessionContext, false, !_status.composing);
      compositionEnded = true;
      _committed = TRUE;
    } else {
      _committed = FALSE;
    }
    if (_status.composing && (compositionEnded || !_IsComposing())) {
      _StartCompositionSync(ec, _pEditSessionContext,
                            _fCUASWorkaroundEnabled && !config.inline_preedit);
    } else if (!_status.composing && _IsComposing()) {
      _EndCompositionSync(ec, _pEditSessionContext, true, TRUE);
    }
    if (_IsComposing() && config.inline_preedit) {
      _ShowInlinePreeditSync(ec, _pEditSessionContext, context);
    }
  }

  // Position the candidate panel from the post-edit range; if scheduling the
  // extent session fails, flush pending UI immediately so candidates never stall.
  if (ok && _IsComposing()) {
    if (!_UpdateCompositionWindow(_pEditSessionContext)) {
      _FlushPendingUI();
    }
  }

  // Wait for the current composition's real text extent before painting new
  // candidates. This avoids one frame at the previous caret position.
  if (!(_status.composing && _IsComposing())) {
    _hasPendingUI = false;
    _pendingUIContext.reset();
    _UpdateUI(*context, _status);
  }

  return S_OK;
}
