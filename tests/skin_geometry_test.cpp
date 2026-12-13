#include "../WeaselUI/SkinGeometry.h"
#include <cassert>

int main() {
  using namespace weasel;
  assert(ResolveCandidatePlacement(-2, false) == -1);
  assert(ResolveCandidatePlacement(-2, true) == 0);
  for (int explicitMode : {-1, 0, 1, 2}) {
    assert(ResolveCandidatePlacement(explicitMode, false) == explicitMode);
    assert(ResolveCandidatePlacement(explicitMode, true) == explicitMode);
  }
  SkinRect base{0, 0, 500, 70};
  const auto wing = PlaceSkinImage(500, 70, false, false, -12, -40, 64, 64);
  const auto character =
      PlaceSkinImage(500, 70, true, true, -12, -140, 168, 168);
  auto canvas = ExpandSkinCanvas(ExpandSkinCanvas(base, wing), character);
  assert(canvas.left == -12 && canvas.top == -70);
  assert(canvas.right == 656 && canvas.bottom == 98);
  const auto grown = PlaceSkinImage(900, 70, true, true, -12, -140, 168, 168);
  assert(grown.left - character.left == 400);
  assert(grown.top == character.top);
  const auto scaled =
      PlaceSkinImage(1000, 140, true, true, -24, -280, 336, 336);
  assert(scaled.left == character.left * 2);
  assert(scaled.bottom == character.bottom * 2);
  const auto inner = ExpandSkinCanvas(base, {10, 10, 30, 30});
  assert(inner.left == 0 && inner.top == 0 && inner.right == 500);
  // A visible frame has an origin inside the shadow canvas. Decorations must
  // use the same four frame corners as the offline designer.
  SkinRect frame{16, 20, 516, 90};
  const auto framed = PlaceSkinImage(frame, true, true, -176, -149, 221, 184);
  assert(framed.left - frame.left == 500 - 176);
  assert(framed.top - frame.top == 70 - 149);
  assert(framed.right - frame.right == 45);
  const auto leftWing = PlaceSkinImage(frame, false, false, -29, -52, 75, 62);
  assert(leftWing.left - frame.left == -29 && leftWing.top - frame.top == -52);
  // Changing shadow padding must not change relative image placement.
  SkinRect other{32, 40, 532, 110};
  const auto shifted = PlaceSkinImage(other, true, true, -176, -149, 221, 184);
  assert(shifted.left - other.left == framed.left - frame.left);
  assert(shifted.bottom - other.bottom == framed.bottom - frame.bottom);
  // Reproduce the old placement bug: aligning the frame to the caret bottom
  // puts the top decoration across the composing line.
  SkinRect caret{200, 300, 350, 324}, work{0, 0, 1200, 900};
  assert(ShouldUpdateCandidateAnchor(caret, caret, false));
  assert(!ShouldUpdateCandidateAnchor(caret, {200, 302, 350, 326}, true));
  assert(ShouldUpdateCandidateAnchor(caret, {200, 320, 350, 344}, true));
  assert(ShouldUpdateCandidateAnchor(caret, {202, 300, 352, 324}, true));
  SkinRect textFrame{30, 80, 530, 130};
  std::vector<SkinRect> images{{0, 0, 80, 100}, {480, 0, 650, 170}};
  const int oldY = caret.bottom + 6 - textFrame.top;
  assert(oldY < caret.bottom && oldY + images[0].bottom > caret.top);
  auto placed = PlaceCandidateWindow(caret, work, 650, 170, textFrame, images, 0, 6, 0, true);
  assert(placed.y == 330 && !placed.above && !placed.constrained);
  assert(placed.x + textFrame.left == caret.left);
  auto withoutImages = PlaceCandidateWindow(caret, work, 650, 170, textFrame, images, 0, 6, 0, false);
  assert(withoutImages.y == oldY);
  // A character outside the input line's horizontal range adds no extra gap.
  std::vector<SkinRect> rightOnly{images[1]};
  auto right = PlaceCandidateWindow(caret, work, 650, 170, textFrame, rightOnly, 0, 6, 0, true);
  assert(right.y == oldY);
  auto above = PlaceCandidateWindow(caret, work, 650, 170, textFrame, images, 0, 6, 2, true);
  assert(above.above && above.y + images[0].bottom <= caret.top - 6);
  // At a right edge the character moves over the input, so it must be avoided.
  SkinRect edgeCaret{1120, 300, 1180, 324};
  auto edge = PlaceCandidateWindow(edgeCaret, work, 650, 170, textFrame, rightOnly, 0, 6, 0, true);
  assert(edge.x == 550 && edge.y == 330);
  auto bottomEdge = PlaceCandidateWindow({200, 850, 350, 874}, work, 650, 170, textFrame, images, 0, 6, 1, true);
  assert(bottomEdge.above && bottomEdge.y + textFrame.bottom <= 850 - 6);
  auto topEdge = PlaceCandidateWindow({200, 10, 350, 34}, work, 650, 170, textFrame, images, 0, 6, 2, true);
  assert(!topEdge.above && topEdge.y >= 40);
  auto huge = PlaceCandidateWindow(caret, {0, 0, 400, 100}, 650, 170, textFrame, images, 256, 6, 0, true);
  assert(huge.x == 0 && huge.y == 0 && huge.constrained);
  auto negative = PlaceCandidateWindow({-900, 300, -750, 324}, {-1200, 0, 0, 900}, 650, 170, textFrame, images, -40, 6, 0, true);
  assert(negative.x == -970 && negative.y == 330);
  // Same physical results at 100%, 150%, 200%; no input rectangle mutation.
  for (int percent : {100, 150, 200}) {
    auto scale = [percent](int value) { return value * percent / 100; };
    auto rect = [&](SkinRect r) { return SkinRect{scale(r.left), scale(r.top), scale(r.right), scale(r.bottom)}; };
    std::vector<SkinRect> scaledImages; for (auto r : images) scaledImages.push_back(rect(r));
    auto atDpi = PlaceCandidateWindow(rect(caret), rect(work), scale(650), scale(170), rect(textFrame), scaledImages, scale(12), scale(6), 0, true);
    assert(atDpi.x == scale(182) && atDpi.y == scale(330));
    for (int repeat = 0; repeat < 20; ++repeat) {
      auto next = PlaceCandidateWindow(rect(caret), rect(work), scale(650), scale(170), rect(textFrame), scaledImages, scale(12), scale(6), 0, true);
      assert(next.x == atDpi.x && next.y == atDpi.y);
    }
  }
  // Collapsed/zero-width TSF start anchors and 6px IMM anchors must still avoid
  // bottom wordmarks shifted slightly right of frame.left (e.g. x = +4 DIP),
  // without letting far-right standing artwork push short compositions away.
  SkinRect frame0{0, 80, 500, 130};
  SkinRect wordmark{4, 118, 164, 156};
  SkinRect rightArt{324, -19, 545, 165};
  std::vector<SkinRect> shorekeeperLayers{{-29, 28, 46, 90}, wordmark, rightArt};
  for (int percent : {100, 150, 200}) {
    auto scale = [percent](int value) { return value * percent / 100; };
    auto rect = [&](SkinRect r) { return SkinRect{scale(r.left), scale(r.top), scale(r.right), scale(r.bottom)}; };
    std::vector<SkinRect> layers;
    for (auto r : shorekeeperLayers) layers.push_back(rect(r));
    const int minSpan = DefaultComposingSpan(scale(500), scale(96));
    assert(minSpan == scale(96));
    // Zero-width start anchor near bottom of screen flips above and clears wordmark.
    SkinRect zeroBottom{scale(200), scale(850), scale(200), scale(874)};
    auto legacyZero = PlaceCandidateWindow(zeroBottom, rect(work), scale(650), scale(170), rect(frame0), layers, 0, scale(6), 0, true);
    assert(legacyZero.above && legacyZero.y + layers[1].bottom > zeroBottom.top);
    auto fixedZero = PlaceCandidateWindow(zeroBottom, rect(work), scale(650), scale(170), rect(frame0), layers, 0, scale(6), 0, true, minSpan);
    assert(fixedZero.above && !fixedZero.constrained);
    assert(fixedZero.y + layers[1].bottom <= zeroBottom.top - scale(6));
    // 6px IMM anchor behaves identically and clears the wordmark.
    SkinRect immBottom{scale(200), scale(850), scale(206), scale(874)};
    auto fixedImm = PlaceCandidateWindow(immBottom, rect(work), scale(650), scale(170), rect(frame0), layers, 0, scale(6), 0, true, minSpan);
    assert(fixedImm.above && fixedImm.y + layers[1].bottom <= immBottom.top - scale(6));
    // Below placement with only right-side tall artwork does not add extra top gap
    // for a narrow anchor, because rightArt (left=324) stays outside minSpan (96).
    SkinRect zeroMid{scale(200), scale(300), scale(200), scale(324)};
    std::vector<SkinRect> rightArtOnly{layers[2]};
    auto midRightOnly = PlaceCandidateWindow(zeroMid, rect(work), scale(650), scale(170), rect(frame0), rightArtOnly, 0, scale(6), 0, true, minSpan);
    assert(!midRightOnly.above && midRightOnly.y == zeroMid.bottom + scale(6) - scale(frame0.top));
    // Explicit native mode (-1) and avoidDecorations=false remain unchanged.
    assert(ResolveCandidatePlacement(-1, true) == -1);
    auto noAvoid = PlaceCandidateWindow(zeroBottom, rect(work), scale(650), scale(170), rect(frame0), layers, 0, scale(6), 0, false, minSpan);
    assert(noAvoid.above && noAvoid.y == zeroBottom.top - scale(6) - scale(frame0.bottom));
  }
  // A 1.2 s option toast must dodge an already visible candidate panel. A
  // candidate panel anchored below the caret occupies the space below it, so
  // the toast moves above; an above-anchored panel pushes the toast below.
  SkinRect toastCaret{200, 300, 350, 324};
  SkinRect toastWork{0, 0, 1200, 900};
  SkinRect toastFrame{0, 0, 300, 40};
  const std::vector<SkinRect> noImages;
  auto overlaps = [](const CandidateWindowPosition& placed, SkinRect caret,
                     SkinRect frame, int height) {
    const int top = placed.y + frame.top;
    const int bottom = placed.y + frame.top + height;
    return top < caret.bottom && bottom > caret.top;
  };
  for (int candidatePreference : {0, 1, -1}) {
    const bool above =
        NotificationPanelAbove(toastCaret, toastWork, 40, candidatePreference);
    assert(!above);
    auto toasted = PlaceNotificationToast(toastCaret, toastWork, 300, 40,
                                          toastFrame, noImages, 0, 6,
                                          candidatePreference, true, true);
    assert(toasted.above && !toasted.constrained);
    assert(toasted.y == 254 && toasted.x == 200);
    // The candidate panel owns the caret's below side; the toast must clear it.
    SkinRect candidate{toasted.x, 330, toasted.x + 300, 370};
    assert(candidate.top >= toasted.y + 40);
    assert(!overlaps(toasted, toastCaret, toastFrame, 40));
  }
  {
    // An above-anchored candidate panel flips the toast to the caret's other
    // side, which is the space the panel leaves free.
    assert(NotificationPanelAbove(toastCaret, toastWork, 40, 2));
    auto toasted = PlaceNotificationToast(toastCaret, toastWork, 300, 40,
                                          toastFrame, noImages, 0, 6, 2, true,
                                          true);
    assert(!toasted.above && !toasted.constrained);
    assert(toasted.y == 330);
    SkinRect candidate{toasted.x, 254, toasted.x + 300, 294};
    assert(candidate.bottom <= toastCaret.top - 6);
    assert(!overlaps(toasted, toastCaret, toastFrame, 40));
  }
  {
    // Screen bounds win over the opposite-side preference, but the toast still
    // stays inside the work area.
    auto topEdge = PlaceNotificationToast({200, 10, 350, 34}, toastWork, 300,
                                          40, toastFrame, noImages, 0, 6, 2,
                                          true, true);
    assert(!topEdge.above && topEdge.y == 40 && !topEdge.constrained);
    auto bottomEdge = PlaceNotificationToast({200, 850, 350, 874}, toastWork,
                                             300, 40, toastFrame, noImages, 0,
                                             6, 0, true, true);
    assert(bottomEdge.above && bottomEdge.y >= toastWork.top);
    assert(bottomEdge.y + 40 <= toastWork.bottom);
    // Near the bottom band where a 140 px candidate panel flips above the caret
    // but a 40 px toast still fits below, the toast stays below instead of
    // colliding with the flipped candidate panel above.
    SkinRect bottomBandCaret{200, 776, 350, 800};
    for (int candidatePreference : {0, 1, -1}) {
      auto bottomBand = PlaceNotificationToast(
          bottomBandCaret, toastWork, 300, 40, toastFrame, noImages, 0, 6,
          candidatePreference, true, true, 140);
      assert(!bottomBand.above && !bottomBand.constrained &&
             bottomBand.y == 806);
    }
    // Symmetric top band: an above-preferred 140 px candidate panel flips below
    // the caret, leaving room for the 40 px toast above.
    auto topBand = PlaceNotificationToast({200, 80, 350, 104}, toastWork, 300,
                                          40, toastFrame, noImages, 0, 6, 2,
                                          true, true, 140);
    assert(topBand.above && !topBand.constrained && topBand.y == 34);
  }
  {
    // Repeated presses of the same shortcut must not drift: the function is
    // pure, so identical inputs give byte-identical output every time.
    auto first = PlaceNotificationToast(toastCaret, toastWork, 300, 40,
                                        toastFrame, noImages, 12, 6, 0, true,
                                        true);
    for (int repeat = 0; repeat < 30; ++repeat) {
      auto next = PlaceNotificationToast(toastCaret, toastWork, 300, 40,
                                         toastFrame, noImages, 12, 6, 0, true,
                                         true);
      assert(next.x == first.x && next.y == first.y &&
             next.above == first.above &&
             next.constrained == first.constrained);
    }
  }
  {
    // Without a visible candidate panel the historical below-first placement is
    // preserved exactly.
    auto legacy = PlaceNotificationToast(toastCaret, toastWork, 300, 40,
                                        toastFrame, noImages, 0, 6, 0, true,
                                        false);
    auto expected = PlaceCandidateWindow(toastCaret, toastWork, 300, 40,
                                        toastFrame, noImages, 0, 6, 1, true, 0);
    assert(legacy.x == expected.x && legacy.y == expected.y);
    assert(!legacy.above && legacy.y == 330);
    // Near the bottom edge the documented flip-up fallback still applies.
    auto flipped = PlaceNotificationToast({200, 850, 350, 874}, toastWork, 300,
                                          40, toastFrame, noImages, 0, 6, 0,
                                          true, false);
    assert(flipped.above && flipped.y == 804);
  }
  // The toast placement obeys DPI scaling exactly like the candidate window.
  for (int percent : {100, 150, 200}) {
    auto q = [percent](int value) { return value * percent / 100; };
    auto atDpi = PlaceNotificationToast(
        {q(200), q(300), q(350), q(324)}, {0, 0, q(1200), q(900)}, q(300),
        q(40), {0, 0, q(300), q(40)}, noImages, q(12), q(6), 0, true, true);
    // x is caret.left + offsetX; y is caret.top - gap - frame.bottom.
    assert(atDpi.above && atDpi.x == q(212) && atDpi.y == q(254));
  }
}
