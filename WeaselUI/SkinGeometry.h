#pragma once
#include <algorithm>
#include <vector>

namespace weasel {
struct SkinRect {
  int left, top, right, bottom;
};

// Offsets belong to visible frame corners, never the outer shadow canvas.
inline SkinRect PlaceSkinImage(SkinRect frame,
                               bool right,
                               bool bottom,
                               int x,
                               int y,
                               int width,
                               int height) {
  const int left = (right ? frame.right : frame.left) + x;
  const int top = (bottom ? frame.bottom : frame.top) + y;
  return {left, top, left + width, top + height};
}
inline SkinRect PlaceSkinImage(int width, int height, bool right, bool bottom,
                               int x, int y, int image_width, int image_height) {
  return PlaceSkinImage({0, 0, width, height}, right, bottom, x, y, image_width, image_height);
}

inline SkinRect ExpandSkinCanvas(SkinRect bounds, SkinRect image) {
  return {(std::min)(bounds.left, image.left),
          (std::min)(bounds.top, image.top),
          (std::max)(bounds.right, image.right),
          (std::max)(bounds.bottom, image.bottom)};
}

struct CandidateWindowPosition {
  int x, y;
  bool above, constrained;
};
// Resolve against the current style on every placement, so switching to a plain
// skin immediately restores native positioning without rewriting preferences.
inline int ResolveCandidatePlacement(int preference, bool hasDecorations) {
  return preference == -2 ? (hasDecorations ? 0 : -1) : preference;
}
inline bool ShouldUpdateCandidateAnchor(SkinRect previous, SkinRect next, bool hasPrevious) {
  // Preserve the accepted source anchor across layout refreshes, not just the
  // MoveTo call that received a host's 1-2 pixel vertical jitter.
  return !hasPrevious || previous.left != next.left || previous.right != next.right ||
      next.top - previous.top <= -6 || next.top - previous.top >= 6 ||
      next.bottom - previous.bottom <= -6 || next.bottom - previous.bottom >= 6;
}

// Minimum horizontal span (in physical pixels) protected next to a collapsed
// or narrow caret anchor when the host does not report full composition bounds.
inline int DefaultComposingSpan(int frameWidth, int preferredSpan) {
  const int halfFrame = (std::max)(1, frameWidth / 2);
  return (std::max)(1, (std::min)((std::max)(1, preferredSpan), halfFrame));
}

// All inputs are physical pixels. frame/images are relative to the window;
// caret/work are screen coordinates. Never write adjusted coordinates to caret.
inline CandidateWindowPosition PlaceCandidateWindow(
    SkinRect caret, SkinRect work, int width, int height, SkinRect frame,
    const std::vector<SkinRect>& images, int offsetX, int gap,
    int preference, bool avoidDecorations, int minComposingSpan = 0) {
  auto clamp = [](int value, int low, int high) {
    return (std::max)(low, (std::min)(value, (std::max)(low, high)));
  };
  const int x = clamp(caret.left + offsetX - frame.left,
                      work.left, work.right - width);
  const int spanRight =
      (std::max)(caret.right, caret.left + (std::max)(1, minComposingSpan));
  int top = frame.top, bottom = frame.bottom;
  if (avoidDecorations) {
    for (const auto& image : images) {
      // A right-side character need not move the text down unless it actually
      // intersects the composing text horizontally after screen-edge clamping.
      if (x + image.left < spanRight &&
          x + image.right > caret.left) {
        top = (std::min)(top, image.top);
        bottom = (std::max)(bottom, image.bottom);
      }
    }
  }
  const int below = caret.bottom + gap - top;
  const int above = caret.top - gap - bottom;
  const bool fitsBelow = below >= work.top && below + height <= work.bottom;
  const bool fitsAbove = above >= work.top && above + height <= work.bottom;
  bool useAbove = preference == 2;
  if (useAbove ? !fitsAbove : !fitsBelow) {
    if (useAbove ? fitsBelow : fitsAbove) useAbove = !useAbove;
    else useAbove = caret.top - work.top > work.bottom - caret.bottom;
  }
  const int wantedY = useAbove ? above : below;
  const int y = clamp(wantedY, work.top, work.bottom - height);
  return {x, y, useAbove, y != wantedY || width > work.right - work.left || height > work.bottom - work.top};
}

// Which vertical side a candidate panel anchored at `caret` will occupy.
// Preference follows ResolveCandidatePlacement: -1 native, 0 auto, 1 below and
// 2 above. Matches PlaceCandidateWindow's edge flip when the preferred side
// cannot fit `candidateHeight` and the opposite side has more room.
inline bool NotificationPanelAbove(SkinRect caret, SkinRect work,
                                   int candidateHeight,
                                   int candidatePreference) {
  const int belowRoom = work.bottom - caret.bottom;
  const int aboveRoom = caret.top - work.top;
  if (candidatePreference == 2)
    return !(aboveRoom < candidateHeight && belowRoom > aboveRoom);
  return belowRoom < candidateHeight && aboveRoom > belowRoom;
}

// Places a transient notification toast relative to the caret.
// When candidateActive is true (a TSF candidate panel is currently shown),
// prefers the opposite vertical side of the caret from the candidate panel to
// prevent Z-order occlusion, falling back only when screen bounds force it.
// `candidateHeightHint` estimates the candidate panel height when deciding
// whether the panel flipped near a screen edge (defaults to the toast height).
inline CandidateWindowPosition PlaceNotificationToast(
    SkinRect caret,
    SkinRect work,
    int width,
    int height,
    SkinRect frame,
    const std::vector<SkinRect>& images,
    int offsetX,
    int gap,
    int candidatePreference,
    bool avoidDecorations,
    bool candidateActive,
    int candidateHeightHint = 0) {
  // Without a visible candidate panel the historical below-first behaviour
  // stays untouched: preference 1 keeps the flip-up fallback near the edge.
  int toastPreference = 1;
  if (candidateActive) {
    const int panelHeight = (std::max)(height, candidateHeightHint);
    toastPreference = NotificationPanelAbove(caret, work, panelHeight,
                                             candidatePreference)
                          ? 1
                          : 2;
  }
  return PlaceCandidateWindow(caret, work, width, height, frame, images,
                              offsetX, gap, toastPreference, avoidDecorations,
                              0);
}
}  // namespace weasel
