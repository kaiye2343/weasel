#include "stdafx.h"
#include <WeaselUI.h>
#include "WeaselPanel.h"

using namespace weasel;

class weasel::UIImpl {
 public:
  WeaselPanel panel;

  UIImpl(weasel::UI& ui) : panel(ui), shown(false), painted_while_hidden(false) {}
  ~UIImpl() {
    if (panel.IsWindow()) {
      KillTimer(panel.m_hWnd, AUTOHIDE_TIMER);
      RemovePropW(panel.m_hWnd, L"Weasel.UIImpl");
    }
    if (timer == UINT_PTR(this))
      timer = 0;
  }
  void Refresh() {
    if (!panel.IsWindow())
      return;
    if (timer) {
      Hide();
      KillTimer(panel.m_hWnd, AUTOHIDE_TIMER);
      if (timer == UINT_PTR(this))
        timer = 0;
    }
    panel.Refresh();
    if (!shown && panel.PaintedInLastRefresh())
      painted_while_hidden = true;
  }
  void Show();
  void Hide();
  void ShowWithTimeout(size_t millisec);
  bool IsShown() const { return shown; }

  static VOID CALLBACK OnTimer(_In_ HWND hwnd,
                               _In_ UINT uMsg,
                               _In_ UINT_PTR idEvent,
                               _In_ DWORD dwTime);
  static const int AUTOHIDE_TIMER = 20121220;
  static UINT_PTR timer;
  bool shown;
  bool painted_while_hidden;
};

UINT_PTR UIImpl::timer = 0;

void UIImpl::Show() {
  if (!panel.IsWindow())
    return;
  // A normal candidate display always drops the transient notification marker
  // so a stale toast never keeps steering later placements.
  panel.SetToastNotification(false);
  bool needsPaint = !shown || !panel.IsWindowVisible();
  const bool wasRepositioned = panel.GetIsReposition();
  if (!shown) panel.ReloadPlacement();
  const bool repositionFlipped = (panel.GetIsReposition() != wasRepositioned);
  const bool skipDuplicatePaint =
      !shown && painted_while_hidden && !repositionFlipped;
  panel.ShowWindow(SW_SHOWNA);
  shown = true;
  painted_while_hidden = false;
  if (needsPaint && !skipDuplicatePaint) panel.RedrawWindow();
  if (timer) {
    KillTimer(panel.m_hWnd, AUTOHIDE_TIMER);
    timer = 0;
  }
}

void UIImpl::Hide() {
  if (!panel.IsWindow())
    return;
  panel.SetToastNotification(false);
  panel.ShowWindow(SW_HIDE);
  shown = false;
  painted_while_hidden = false;
  if (timer) {
    KillTimer(panel.m_hWnd, AUTOHIDE_TIMER);
    timer = 0;
  }
}

void UIImpl::ShowWithTimeout(size_t millisec) {
  if (!panel.IsWindow())
    return;
  DLOG(INFO) << "ShowWithTimeout: " << millisec;
  // Mark the window as a transient notification and refresh local placement
  // so the toast dodges a candidate panel already on screen. Update() stretched
  // the layout just before this call, so reloading also repositions it.
  panel.SetToastNotification(true);
  panel.ReloadPlacement();
  panel.ShowWindow(SW_SHOWNA);
  shown = true;
  SetPropW(panel.m_hWnd, L"Weasel.UIImpl", reinterpret_cast<HANDLE>(this));
  SetTimer(panel.m_hWnd, AUTOHIDE_TIMER, static_cast<UINT>(millisec),
           &UIImpl::OnTimer);
  timer = UINT_PTR(this);
}
VOID CALLBACK UIImpl::OnTimer(_In_ HWND hwnd,
                              _In_ UINT uMsg,
                              _In_ UINT_PTR idEvent,
                              _In_ DWORD dwTime) {
  (void)uMsg;
  (void)dwTime;
  DLOG(INFO) << "OnTimer:";
  KillTimer(hwnd, idEvent);
  UIImpl* self = reinterpret_cast<UIImpl*>(GetPropW(hwnd, L"Weasel.UIImpl"));
  timer = 0;
  if (self) {
    self->Hide();
    self->shown = false;
  }
}

bool UI::Create(HWND parent) {
  if (pimpl_) {
    pimpl_->shown = false;
    pimpl_->painted_while_hidden = false;
    pimpl_->panel.SetPlacementPath(placement_preferences_path_);
    pimpl_->panel.Create(
        parent, 0, 0, WS_POPUP,
        WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
        0U, 0);
    if (has_input_position_) pimpl_->panel.MoveTo(input_position_);
    return true;
  }

  pimpl_ = new UIImpl(*this);
  if (!pimpl_)
    return false;

  pimpl_->panel.SetPlacementPath(placement_preferences_path_);
  pimpl_->panel.Create(
      parent, 0, 0, WS_POPUP,
      WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT,
      0U, 0);
  if (has_input_position_) pimpl_->panel.MoveTo(input_position_);
  return true;
}

void UI::Destroy(bool full) {
  if (pimpl_) {
    if (pimpl_->panel.IsWindow()) {
      KillTimer(pimpl_->panel.m_hWnd, UIImpl::AUTOHIDE_TIMER);
      RemovePropW(pimpl_->panel.m_hWnd, L"Weasel.UIImpl");
      pimpl_->panel.DestroyWindow();
    }
    if (UIImpl::timer == UINT_PTR(pimpl_))
      UIImpl::timer = 0;
    if (full) {
      delete pimpl_;
      pimpl_ = 0;
      pDWR.reset();
    }
  }
}

bool UI::GetIsReposition() {
  if (pimpl_)
    return pimpl_->panel.GetIsReposition();
  else
    return false;
}

void UI::Show() {
  if (pimpl_) {
    pimpl_->Show();
  }
}

HWND UI::GetCandidateWindow() const {
  return pimpl_ && pimpl_->panel.IsWindow() ? pimpl_->panel.m_hWnd : nullptr;
}

void UI::Hide() {
  if (pimpl_) {
    pimpl_->Hide();
  }
}

void UI::ShowWithTimeout(size_t millisec) {
  if (pimpl_) {
    pimpl_->ShowWithTimeout(millisec);
  }
}

bool UI::IsCountingDown() const {
  return pimpl_ && pimpl_->timer != 0;
}

bool UI::IsShown() const {
  return pimpl_ && pimpl_->IsShown();
}

void UI::Refresh() {
  if (pimpl_) {
    pimpl_->Refresh();
  }
}
void UI::SetPlacementPreferencesPath(const std::filesystem::path& path) {
  placement_preferences_path_ = path;
  if (pimpl_) pimpl_->panel.SetPlacementPath(path);
}

void UI::UpdateInputPosition(RECT const& rc) {
  input_position_ = rc; has_input_position_ = true;
  if (pimpl_ && pimpl_->panel.IsWindow()) {
    pimpl_->panel.MoveTo(rc);
  }
}

void UI::Update(const Context& ctx, const Status& status) {
  if (ctx_ == ctx && status_ == status)
    return;
  ctx_ = ctx;
  status_ = status;
  if (style_.candidate_abbreviate_length > 0) {
    for (auto& c : ctx_.cinfo.candies) {
      if (c.str.length() > (size_t)style_.candidate_abbreviate_length) {
        c.str =
            c.str.substr(0, (size_t)style_.candidate_abbreviate_length - 1) +
            L"..." + c.str.substr(c.str.length() - 1);
      }
    }
  }
  Refresh();
}
