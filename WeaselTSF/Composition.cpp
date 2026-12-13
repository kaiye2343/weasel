#include "stdafx.h"
#include "WeaselTSF.h"
#include "EditSession.h"
#include "ResponseParser.h"
#include "CandidateList.h"

/* Start Composition */
class CStartCompositionEditSession : public CEditSession {
 public:
  CStartCompositionEditSession(com_ptr<WeaselTSF> pTextService,
                               com_ptr<ITfContext> pContext,
                               BOOL fCUASWorkaroundEnabled)
      : CEditSession(pTextService, pContext) {
    _fCUASWorkaroundEnabled = fCUASWorkaroundEnabled;
  }

  /* ITfEditSession */
  STDMETHODIMP DoEditSession(TfEditCookie ec);

 private:
  BOOL _fCUASWorkaroundEnabled;
};

STDMETHODIMP CStartCompositionEditSession::DoEditSession(TfEditCookie ec) {
  if (!_pTextService || !_pContext)
    return E_FAIL;
  if (!_pTextService->_StartCompositionSync(ec, _pContext,
                                            _fCUASWorkaroundEnabled))
    return E_FAIL;
  if (!_pTextService->_UpdateCompositionWindow(_pContext)) {
    _pTextService->_FlushPendingUI();
  }
  return S_OK;
}

BOOL WeaselTSF::_StartCompositionSync(TfEditCookie ec,
                                      ITfContext* pContext,
                                      BOOL fCUASWorkaroundEnabled) {
  (void)fCUASWorkaroundEnabled;
  if (!pContext)
    return FALSE;
  _cand->StartUI();

  com_ptr<ITfInsertAtSelection> pInsertAtSelection;
  com_ptr<ITfRange> pRangeComposition;
  if (pContext->QueryInterface(IID_ITfInsertAtSelection,
                               (LPVOID*)&pInsertAtSelection) != S_OK ||
      !pInsertAtSelection)
    return FALSE;
  if (pInsertAtSelection->InsertTextAtSelection(ec, TF_IAS_QUERYONLY, NULL, 0,
                                                &pRangeComposition) != S_OK ||
      !pRangeComposition)
    return FALSE;

  com_ptr<ITfContextComposition> pContextComposition;
  com_ptr<ITfComposition> pComposition;
  if (pContext->QueryInterface(IID_ITfContextComposition,
                               (LPVOID*)&pContextComposition) != S_OK ||
      !pContextComposition)
    return FALSE;
  if ((pContextComposition->StartComposition(
           ec, pRangeComposition, this, &pComposition) == S_OK) &&
      (pComposition != NULL)) {
    _SetComposition(pComposition);
    _hasLastInlinePreedit = false;
    _lastInlinePreedit.clear();
    _lastInlineCursor = -1;

    TF_SELECTION tfSelection = {};
    pRangeComposition->Collapse(ec, TF_ANCHOR_END);
    tfSelection.range = pRangeComposition;
    tfSelection.style.ase = TF_AE_NONE;
    tfSelection.style.fInterimChar = FALSE;
    pContext->SetSelection(ec, 1, &tfSelection);
    return TRUE;
  }
  return FALSE;
}

void WeaselTSF::_StartComposition(com_ptr<ITfContext> pContext,
                                  BOOL fCUASWorkaroundEnabled) {
  if (!pContext)
    return;
  com_ptr<CStartCompositionEditSession> pStartCompositionEditSession;
  pStartCompositionEditSession.Attach(
      new CStartCompositionEditSession(this, pContext, fCUASWorkaroundEnabled));
  _cand->StartUI();
  if (pStartCompositionEditSession != nullptr) {
    HRESULT hr = E_FAIL;
    pContext->RequestEditSession(_tfClientId, pStartCompositionEditSession,
                                 TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hr);
  }
}

/* End Composition */
class CEndCompositionEditSession : public CEditSession {
 public:
  CEndCompositionEditSession(com_ptr<WeaselTSF> pTextService,
                             com_ptr<ITfContext> pContext,
                             com_ptr<ITfComposition> pComposition,
                             BOOL clear = TRUE)
      : CEditSession(pTextService, pContext), _clear(clear) {
    _pComposition = pComposition;
  }

  /* ITfEditSession */
  STDMETHODIMP DoEditSession(TfEditCookie ec);

 private:
  com_ptr<ITfComposition> _pComposition;
  BOOL _clear;
};

STDMETHODIMP CEndCompositionEditSession::DoEditSession(TfEditCookie ec) {
  /* Clear the dummy text we set before, if any. */
  if (_pComposition == nullptr)
    return S_OK;
  // Avoid null pointer dereference
  if (!_pTextService || !_pContext)
    return S_OK;

  _pTextService->_ClearCompositionDisplayAttributes(ec, _pContext);

  com_ptr<ITfRange> pCompositionRange;
  if (_clear && _pComposition->GetRange(&pCompositionRange) == S_OK)
    pCompositionRange->SetText(ec, 0, L"", 0);

  // Drop ownership before EndComposition(). Some applications notify
  // OnCompositionTerminated synchronously while the old composition ends.
  // Keeping it as the current composition makes that normal notification
  // look like an external abort and can clear a new Rime composition during
  // auto-commit.
  if (_pTextService && _pTextService->_IsCurrentComposition(_pComposition))
    _pTextService->_FinalizeComposition();
  _pComposition->EndComposition(ec);
  return S_OK;
}

void WeaselTSF::_EndCompositionSync(TfEditCookie ec,
                                    ITfContext* pContext,
                                    BOOL clear,
                                    BOOL endUI) {
  com_ptr<ITfComposition> pComposition = _pComposition;
  if (endUI)
    _cand->EndUI();
  if (!pComposition || !pContext)
    return;

  _ClearCompositionDisplayAttributes(ec, pContext);

  com_ptr<ITfRange> pCompositionRange;
  if (clear && pComposition->GetRange(&pCompositionRange) == S_OK &&
      pCompositionRange != nullptr) {
    pCompositionRange->SetText(ec, 0, L"", 0);
  }

  if (_IsCurrentComposition(pComposition))
    _FinalizeComposition();
  _hasLastInlinePreedit = false;
  _lastInlinePreedit.clear();
  _lastInlineCursor = -1;
  pComposition->EndComposition(ec);
}

void WeaselTSF::_EndComposition(com_ptr<ITfContext> pContext,
                                BOOL clear,
                                BOOL endUI) {
  com_ptr<ITfComposition> pComposition = _pComposition;

  if (endUI)
    _cand->EndUI();
  if (!pContext)
    return;
  com_ptr<CEndCompositionEditSession> pEditSession;
  pEditSession.Attach(
      new CEndCompositionEditSession(this, pContext, pComposition, clear));
  if (pEditSession != nullptr) {
    HRESULT hr = E_FAIL;
    pContext->RequestEditSession(_tfClientId, pEditSession,
                                 TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hr);
  }
}

/* Get Text Extent */
class CGetTextExtentEditSession : public CEditSession {
 public:
  CGetTextExtentEditSession(com_ptr<WeaselTSF> pTextService,
                            com_ptr<ITfContext> pContext,
                            com_ptr<ITfContextView> pContextView,
                            com_ptr<ITfComposition> pComposition,
                            bool enhancedPosition)
      : CEditSession(pTextService, pContext) {
    _pContextView = pContextView;
    _pComposition = pComposition;
    _enhancedPosition = enhancedPosition;
  }

  /* ITfEditSession */
  STDMETHODIMP DoEditSession(TfEditCookie ec);

 private:
  com_ptr<ITfContextView> _pContextView;
  com_ptr<ITfComposition> _pComposition;
  bool _enhancedPosition;
};

STDMETHODIMP CGetTextExtentEditSession::DoEditSession(TfEditCookie ec) {
  com_ptr<ITfInsertAtSelection> pInsertAtSelection;
  com_ptr<ITfRange> pRange;
  com_ptr<ITfRange> pRangeFull;
  RECT rc;
  BOOL fClipped;
  TF_SELECTION selection = {};
  ULONG nSelection = 0;

  if (FAILED(_pContext->QueryInterface(IID_ITfInsertAtSelection,
                                       (LPVOID*)&pInsertAtSelection))) {
    if (_pTextService)
      _pTextService->_FlushPendingUI();
    return E_FAIL;
  }
  if (FAILED(_pContext->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &selection,
                                     &nSelection))) {
    if (_pTextService)
      _pTextService->_FlushPendingUI();
    return E_FAIL;
  }
  com_ptr<ITfRange> pSelectionRange;
  pSelectionRange.Attach(selection.range);

  if (_pComposition != nullptr && _pComposition->GetRange(&pRange) == S_OK &&
      pRange != nullptr) {
    pRange->Clone(&pRangeFull);
    pRange->Collapse(ec, TF_ANCHOR_START);
  } else {
    // composition end
    // note: selection.range is always an empty range
    pRange = pSelectionRange;
  }

  if (pRange != nullptr &&
      (_pContextView->GetTextExt(ec, pRange, &rc, &fClipped)) == S_OK &&
      (rc.left != 0 || rc.top != 0)) {
    RECT rcFull = {};
    BOOL fClippedFull = FALSE;
    if (pRangeFull != nullptr &&
        _pContextView->GetTextExt(ec, pRangeFull, &rcFull, &fClippedFull) ==
            S_OK &&
        rcFull.right > rc.right) {
      const LONG lineHeight = (std::max)(1L, rc.bottom - rc.top);
      // Keep left alignment on the start anchor while extending horizontal
      // bounds across a single-line composition for decoration avoidance.
      if (rcFull.top <= rc.bottom && rcFull.bottom >= rc.top &&
          (rcFull.bottom - rcFull.top) <= lineHeight * 2) {
        rc.right = rcFull.right;
      }
    }
    // get the foreground window pos and check if rc from GetTextExt is out of
    // window
    if (_enhancedPosition) {
      HWND hwnd;
      RECT rcForegroundWindow;
      hwnd = GetForegroundWindow();
      ::GetWindowRect(hwnd, &rcForegroundWindow);

      if (rc.left < rcForegroundWindow.left ||
          rc.left > rcForegroundWindow.right ||
          rc.top < rcForegroundWindow.top ||
          rc.top > rcForegroundWindow.bottom) {
        POINT pt;
        bool hasCaret = ::GetCaretPos(&pt);
        int offsetx = rcForegroundWindow.left - rc.left + (hasCaret ? pt.x : 0);
        int offsety = rcForegroundWindow.top - rc.top + (hasCaret ? pt.y : 0);
        rc.left += offsetx;
        rc.right += offsetx;
        rc.top += offsety;
        rc.bottom += offsety;
      }
    }
    _pTextService->_SetCompositionPosition(rc);
  } else if (_pTextService) {
    POINT pt = {};
    HWND hwnd = GetForegroundWindow();
    if (hwnd && ::GetCaretPos(&pt) && ::ClientToScreen(hwnd, &pt) &&
        (pt.x != 0 || pt.y != 0)) {
      RECT fallbackRc = {pt.x, pt.y, pt.x + 2, pt.y + 20};
      _pTextService->_SetCompositionPosition(fallbackRc);
    } else {
      _pTextService->_FlushPendingUI();
    }
  }
  return S_OK;
}

/* Composition Window Handling */
BOOL WeaselTSF::_UpdateCompositionWindow(com_ptr<ITfContext> pContext) {
  if (!pContext)
    return FALSE;
  com_ptr<ITfContextView> pContextView;
  if (pContext->GetActiveView(&pContextView) != S_OK || !pContextView)
    return FALSE;
  com_ptr<CGetTextExtentEditSession> pEditSession;
  pEditSession.Attach(
      new CGetTextExtentEditSession(this, pContext, pContextView, _pComposition,
                                    _cand->style().enhanced_position));
  if (pEditSession == NULL) {
    return FALSE;
  }
  HRESULT hr = E_FAIL;
  HRESULT reqHr = pContext->RequestEditSession(
      _tfClientId, pEditSession, TF_ES_ASYNCDONTCARE | TF_ES_READ, &hr);
  return SUCCEEDED(reqHr) && SUCCEEDED(hr);
}

void WeaselTSF::_SetCompositionPosition(const RECT& rc) {
  /* Test if rect is valid.
   * If it is invalid during CUAS test, we need to apply CUAS workaround */
  if (!_fCUASWorkaroundTested) {
    _fCUASWorkaroundTested = TRUE;
    if (rc.top == rc.bottom) {
      _fCUASWorkaroundEnabled = TRUE;
    }
  }
  if (!_hasLastSentInputPos || !EqualRect(&_lastSentInputPos, &rc)) {
    m_client.UpdateInputPosition(rc);
    _lastSentInputPos = rc;
    _hasLastSentInputPos = true;
  }
  _cand->UpdateInputPosition(rc);
  _FlushPendingUI();
}

void WeaselTSF::_FlushPendingUI() {
  if (!_hasPendingUI || !_pendingUIContext)
    return;
  auto context = std::move(_pendingUIContext);
  auto status = _pendingUIStatus;
  _hasPendingUI = false;
  _UpdateUI(*context, status);
}

/* Inline Preedit */
class CInlinePreeditEditSession : public CEditSession {
 public:
  CInlinePreeditEditSession(com_ptr<WeaselTSF> pTextService,
                            com_ptr<ITfContext> pContext,
                            com_ptr<ITfComposition> pComposition,
                            const std::shared_ptr<weasel::Context> context)
      : CEditSession(pTextService, pContext),
        _pComposition(pComposition),
        _context(context) {}

  /* ITfEditSession */
  STDMETHODIMP DoEditSession(TfEditCookie ec);

 private:
  com_ptr<ITfComposition> _pComposition;
  const std::shared_ptr<weasel::Context> _context;
};

STDMETHODIMP CInlinePreeditEditSession::DoEditSession(TfEditCookie ec) {
  std::wstring preedit = _context->preedit.str;

  com_ptr<ITfRange> pRangeComposition;
  if (_pComposition == nullptr)
    return E_FAIL;
  if ((_pComposition->GetRange(&pRangeComposition)) != S_OK)
    return E_FAIL;

  if ((pRangeComposition->SetText(ec, 0, preedit.c_str(),
                                  static_cast<LONG>(preedit.length()))) != S_OK)
    return E_FAIL;

  /* TODO: Check the availability and correctness of these values */
  int sel_cursor = -1;
  for (size_t i = 0; i < _context->preedit.attributes.size(); i++) {
    if (_context->preedit.attributes.at(i).type == weasel::HIGHLIGHTED) {
      sel_cursor = _context->preedit.attributes.at(i).range.cursor;
      break;
    }
  }

  _pTextService->_SetCompositionDisplayAttributes(ec, _pContext,
                                                  pRangeComposition);

  /* Set caret */
  LONG cch;
  TF_SELECTION tfSelection;
  if (sel_cursor < 0) {
    pRangeComposition->Collapse(ec, TF_ANCHOR_END);
  } else {
    pRangeComposition->Collapse(ec, TF_ANCHOR_START);
    pRangeComposition->ShiftStart(ec, sel_cursor, &cch, NULL);
  }
  tfSelection.range = pRangeComposition;
  tfSelection.style.ase = TF_AE_NONE;
  tfSelection.style.fInterimChar = FALSE;
  _pContext->SetSelection(ec, 1, &tfSelection);

  return S_OK;
}

BOOL WeaselTSF::_ShowInlinePreeditSync(
    TfEditCookie ec,
    ITfContext* pContext,
    const std::shared_ptr<weasel::Context>& context) {
  if (!pContext || !context || !_pComposition)
    return FALSE;
  const std::wstring& preedit = context->preedit.str;
  int sel_cursor = -1;
  for (size_t i = 0; i < context->preedit.attributes.size(); i++) {
    if (context->preedit.attributes.at(i).type == weasel::HIGHLIGHTED) {
      sel_cursor = context->preedit.attributes.at(i).range.cursor;
      break;
    }
  }
  if (_hasLastInlinePreedit && _lastInlinePreedit == preedit &&
      _lastInlineCursor == sel_cursor) {
    return TRUE;
  }
  com_ptr<ITfRange> pRangeComposition;
  if (_pComposition->GetRange(&pRangeComposition) != S_OK || !pRangeComposition)
    return FALSE;
  if (pRangeComposition->SetText(ec, 0, preedit.c_str(),
                                 static_cast<LONG>(preedit.length())) != S_OK)
    return FALSE;

  _SetCompositionDisplayAttributes(ec, pContext, pRangeComposition);

  LONG cch = 0;
  TF_SELECTION tfSelection = {};
  if (sel_cursor < 0) {
    pRangeComposition->Collapse(ec, TF_ANCHOR_END);
  } else {
    pRangeComposition->Collapse(ec, TF_ANCHOR_START);
    pRangeComposition->ShiftStart(ec, sel_cursor, &cch, NULL);
  }
  tfSelection.range = pRangeComposition;
  tfSelection.style.ase = TF_AE_NONE;
  tfSelection.style.fInterimChar = FALSE;
  pContext->SetSelection(ec, 1, &tfSelection);
  _lastInlinePreedit = preedit;
  _lastInlineCursor = sel_cursor;
  _hasLastInlinePreedit = true;
  return TRUE;
}

void WeaselTSF::_ClearInlinePreeditSync(TfEditCookie ec, ITfContext* pContext) {
  if (!pContext || !_pComposition)
    return;
  com_ptr<ITfRange> pRangeComposition;
  if (_pComposition->GetRange(&pRangeComposition) == S_OK &&
      pRangeComposition) {
    // Drop display attributes before emptying the composition range so hosts
    // clear styling across the full preedit span rather than an empty anchor.
    _ClearCompositionDisplayAttributes(ec, pContext);
    pRangeComposition->SetText(ec, 0, L"", 0);
    pRangeComposition->Collapse(ec, TF_ANCHOR_END);
    TF_SELECTION tfSelection = {};
    tfSelection.range = pRangeComposition;
    tfSelection.style.ase = TF_AE_NONE;
    tfSelection.style.fInterimChar = FALSE;
    pContext->SetSelection(ec, 1, &tfSelection);
  }
  // Forget the cached string unconditionally: the document no longer matches
  // it, so a later _ShowInlinePreeditSync must rewrite the range.
  _hasLastInlinePreedit = false;
  _lastInlinePreedit.clear();
  _lastInlineCursor = -1;
}

BOOL WeaselTSF::_ShowInlinePreedit(
    com_ptr<ITfContext> pContext,
    const std::shared_ptr<weasel::Context> context) {
  if (!pContext)
    return FALSE;
  com_ptr<CInlinePreeditEditSession> pEditSession;
  pEditSession.Attach(
      new CInlinePreeditEditSession(this, pContext, _pComposition, context));
  if (pEditSession != NULL) {
    HRESULT hr = E_FAIL;
    pContext->RequestEditSession(_tfClientId, pEditSession,
                                 TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hr);
  }
  return TRUE;
}

/* Update Composition */
class CInsertTextEditSession : public CEditSession {
 public:
  CInsertTextEditSession(com_ptr<WeaselTSF> pTextService,
                         com_ptr<ITfContext> pContext,
                         com_ptr<ITfComposition> pComposition,
                         const std::wstring& text)
      : CEditSession(pTextService, pContext),
        _text(text),
        _pComposition(pComposition) {}

  /* ITfEditSession */
  STDMETHODIMP DoEditSession(TfEditCookie ec);

 private:
  std::wstring _text;
  com_ptr<ITfComposition> _pComposition;
};

STDMETHODIMP CInsertTextEditSession::DoEditSession(TfEditCookie ec) {
  com_ptr<ITfRange> pRange;
  TF_SELECTION tfSelection;
  HRESULT hRet = S_OK;

  if (_pComposition == nullptr)
    return E_FAIL;
  if (FAILED(_pComposition->GetRange(&pRange)))
    return E_FAIL;

  if (FAILED(pRange->SetText(ec, 0, _text.c_str(),
                             static_cast<LONG>(_text.length()))))
    return E_FAIL;

  /* update the selection to an insertion point just past the inserted text. */
  pRange->Collapse(ec, TF_ANCHOR_END);

  tfSelection.range = pRange;
  tfSelection.style.ase = TF_AE_NONE;
  tfSelection.style.fInterimChar = FALSE;

  _pContext->SetSelection(ec, 1, &tfSelection);

  return hRet;
}

BOOL WeaselTSF::_InsertTextSync(TfEditCookie ec,
                                ITfContext* pContext,
                                const std::wstring& text) {
  if (!pContext)
    return FALSE;
  com_ptr<ITfRange> pRange;
  if (_pComposition != nullptr && SUCCEEDED(_pComposition->GetRange(&pRange)) &&
      pRange != nullptr) {
    if (FAILED(pRange->SetText(ec, 0, text.c_str(),
                               static_cast<LONG>(text.length()))))
      return FALSE;
  } else {
    com_ptr<ITfInsertAtSelection> pInsertAtSelection;
    if (FAILED(pContext->QueryInterface(IID_ITfInsertAtSelection,
                                        (LPVOID*)&pInsertAtSelection)) ||
        !pInsertAtSelection)
      return FALSE;
    if (FAILED(pInsertAtSelection->InsertTextAtSelection(
            ec, 0, text.c_str(), static_cast<ULONG>(text.length()), &pRange)) ||
        !pRange)
      return FALSE;
  }

  pRange->Collapse(ec, TF_ANCHOR_END);
  TF_SELECTION tfSelection = {};
  tfSelection.range = pRange;
  tfSelection.style.ase = TF_AE_NONE;
  tfSelection.style.fInterimChar = FALSE;
  pContext->SetSelection(ec, 1, &tfSelection);
  _hasLastInlinePreedit = false;
  _lastInlinePreedit.clear();
  _lastInlineCursor = -1;
  return TRUE;
}

BOOL WeaselTSF::_InsertText(com_ptr<ITfContext> pContext,
                            const std::wstring& text) {
  if (!pContext)
    return FALSE;
  com_ptr<CInsertTextEditSession> pEditSession;
  pEditSession.Attach(
      new CInsertTextEditSession(this, pContext, _pComposition, text));
  if (pEditSession != nullptr) {
    HRESULT hr = E_FAIL;
    pContext->RequestEditSession(_tfClientId, pEditSession,
                                 TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hr);
  }

  return TRUE;
}

void WeaselTSF::_UpdateComposition(com_ptr<ITfContext> pContext) {
  if (!pContext)
    return;
  HRESULT hr = E_FAIL;

  _pEditSessionContext = pContext;

  _pEditSessionContext->RequestEditSession(
      _tfClientId, this, TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hr);
  _async_edit = !!(hr == TF_S_ASYNC);
}

/* Composition State */
STDMETHODIMP WeaselTSF::OnCompositionTerminated(TfEditCookie ecWrite,
                                                ITfComposition* pComposition) {
  // NOTE:
  // This will be called when an edit session ended up with an empty composition
  // string, Even if it is closed normally. Silly M$.

  // EndComposition() may generate this callback for the composition we just
  // closed. Only an active, matching composition is an external termination.
  if (!_IsCurrentComposition(pComposition))
    return S_OK;

  // A host may terminate the empty TSF composition used for a non-inline
  // preedit. Keep Rime's composing state; the next key will create a fresh
  // TSF composition. Only an inactive Rime session should be aborted here.
  if (_status.composing) {
    _FinalizeComposition();
    return S_OK;
  }

  _AbortComposition();
  return S_OK;
}

void WeaselTSF::_AbortComposition(bool clear) {
  m_client.ClearComposition();
  if (_IsComposing()) {
    _EndComposition(_pEditSessionContext, clear);
  } else {
    // The host may terminate the TSF composition before focus-loss cleanup.
    // End the candidate UI even when the composition pointer is already gone.
    _cand->EndUI();
  }
  _committed = TRUE;
  _cand->Destroy();
}

void WeaselTSF::_FinalizeComposition() {
  _pComposition = nullptr;
  _hasLastInlinePreedit = false;
  _lastInlinePreedit.clear();
  _lastInlineCursor = -1;
}

void WeaselTSF::_SetComposition(com_ptr<ITfComposition> pComposition) {
  _pComposition = pComposition;
}

BOOL WeaselTSF::_IsComposing() {
  return _pComposition != NULL;
}

BOOL WeaselTSF::_IsCurrentComposition(ITfComposition* pComposition) {
  return _pComposition != nullptr && _pComposition == pComposition;
}
