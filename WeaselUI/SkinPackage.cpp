#include "stdafx.h"
#include <WeaselSkin.h>
#include <WeaselUtility.h>
#include <boost/json.hpp>
#include <fstream>
#include <regex>
#include <gdiplus.h>
#include "SkinAssetPath.h"

namespace weasel {
namespace {
using Object = boost::json::object;
Object ReadObject(const std::filesystem::path& path) {
  if (std::filesystem::file_size(path) > 1024 * 1024)
    throw std::runtime_error("JSON exceeds 1MiB");
  std::ifstream stream(path, std::ios::binary);
  std::string data((std::istreambuf_iterator<char>(stream)), {});
  return boost::json::parse(data).as_object();
}
std::string String(const Object& o, const char* key) {
  return std::string(o.at(key).as_string().c_str());
}
int Number(const Object& o, const char* key, int fallback, int low, int high) {
  auto* value = o.if_contains(key);
  auto n = value ? value->as_int64() : fallback;
  if (n < low || n > high) throw std::runtime_error("Style value out of range");
  return (int)n;
}
std::filesystem::path Asset(const std::filesystem::path& root,
                             const std::string& relative) {
  if (relative.empty() || relative.size() > 240 || relative.find_first_of("\\:") != std::string::npos ||
      relative[0] == '/') throw std::runtime_error("Unsafe asset path");
  std::filesystem::path rel = std::filesystem::u8path(relative);
  for (const auto& part : rel)
    if (part == L".." || part == L".") throw std::runtime_error("Unsafe asset path");
  auto result = root / rel;
  if (result.extension() != L".png" || !std::filesystem::is_regular_file(result))
    throw std::runtime_error("PNG asset missing");
  // Reparse points are rejected, including links in ancestor directories.
  for (auto check = result; check != root && !check.empty(); check = check.parent_path())
    if (GetFileAttributesW(check.c_str()) & FILE_ATTRIBUTE_REPARSE_POINT)
      throw std::runtime_error("Linked assets are not allowed");
  return ResolveSkinAssetPath(result.wstring());
}
int Color(const Object& o, const char* key, int fallback) {
  auto* value = o.if_contains(key);
  if (!value) return fallback;
  auto text = std::string(value->as_string().c_str());
  static const std::regex kColorRegex("#[0-9a-fA-F]{8}");
  if (!std::regex_match(text, kColorRegex))
    throw std::runtime_error("Colors require #AARRGGBB");
  unsigned long c = std::stoul(text.substr(1), nullptr, 16);
  return (int)((c & 0xff00ff00) | ((c & 0xff) << 16) | ((c >> 16) & 0xff));
}
long long ImageBytes(const std::filesystem::path& path) {
  Gdiplus::Bitmap image(path.c_str());
  if (image.GetLastStatus() != Gdiplus::Ok || !image.GetWidth() ||
      !image.GetHeight() || image.GetWidth() > 2048 || image.GetHeight() > 2048)
    throw std::runtime_error("Invalid PNG or dimensions");
  return (long long)image.GetWidth() * image.GetHeight() * 4;
}
void ApplyStyle(const Object& spec,
                const std::filesystem::path& root,
                UIStyle& s,
                bool partial = false) {
  if (auto* separator = spec.if_contains("annotationSeparator")) {
    const auto& line = separator->as_object();
    s.annotation_separator_enabled =
        line.if_contains("enabled")
            ? line.at("enabled").as_bool()
            : (partial ? s.annotation_separator_enabled : true);
    s.annotation_separator_color =
        Color(line, "color", partial ? s.annotation_separator_color : 0x55000000);
    s.annotation_separator_thickness = Number(
        line, "thickness", partial ? s.annotation_separator_thickness : 1, 1, 4);
    s.annotation_separator_fade =
        line.if_contains("fadeEnds")
            ? line.at("fadeEnds").as_bool()
            : (partial ? s.annotation_separator_fade : true);
  }
  if (auto* font = spec.if_contains("fontFace")) {
    s.font_face = u8tow(font->as_string().c_str());
    s.label_font_face = s.comment_font_face = s.font_face;
  } else if (!partial) {
    s.label_font_face = s.comment_font_face = s.font_face;
  }
  s.font_point = s.label_font_point = Number(spec, "fontPoint", s.font_point, 8, 48);
  s.comment_font_point = Number(
      spec, "commentFontPoint", partial ? s.comment_font_point : 11, 8, 32);
  const int padL = (partial && s.skin_padding.size() == 4) ? s.skin_padding[0] : 16;
  const int padT = (partial && s.skin_padding.size() == 4) ? s.skin_padding[1] : 12;
  const int padR = (partial && s.skin_padding.size() == 4) ? s.skin_padding[2] : 16;
  const int padB = (partial && s.skin_padding.size() == 4) ? s.skin_padding[3] : 12;
  s.skin_padding = {Number(spec, "paddingLeft", padL, 0, 256),
                    Number(spec, "paddingTop", padT, 0, 256),
                    Number(spec, "paddingRight", padR, 0, 256),
                    Number(spec, "paddingBottom", padB, 0, 256)};
  s.margin_x = s.margin_y = 0;
  s.candidate_spacing = Number(
      spec, "candidateSpacing", partial ? s.candidate_spacing : 16, 0, 256);
  s.round_corner = s.round_corner_ex =
      Number(spec, "cornerRadius", partial ? s.round_corner : 12, 0, 64);
  s.shadow_radius =
      Number(spec, "shadowRadius", partial ? s.shadow_radius : 6, 0, 32);
  s.border = Number(spec, "borderWidth", partial ? s.border : 2, 0, 12);
  s.skin_border_inset =
      Number(spec, "borderInset", partial ? s.skin_border_inset : 0, 0, 32);
  if (!partial || spec.if_contains("borderStyle")) {
    std::string border = spec.if_contains("borderStyle") ? String(spec, "borderStyle") : "solid";
    if (border != "none" && border != "solid" && border != "dash") throw std::runtime_error("Unknown border style");
    s.skin_border_style = border == "dash" ? 2 : border == "solid" ? 1 : 0;
  }
  if (!partial || spec.if_contains("annotationPosition")) {
    std::string annotation = spec.if_contains("annotationPosition") ? String(spec, "annotationPosition") : "beside";
    if (annotation != "above" && annotation != "beside" && annotation != "hidden") throw std::runtime_error("Unknown annotation position");
    s.annotation_position = annotation == "above" ? 1 : annotation == "hidden" ? 2 : 0;
  }
  s.back_color = Color(spec, "backgroundColor", s.back_color);
  s.text_color = s.candidate_text_color = s.label_text_color = Color(spec, "textColor", s.candidate_text_color);
  s.comment_text_color = s.hilited_comment_text_color = Color(spec, "commentColor", s.comment_text_color);
  s.hilited_candidate_back_color = Color(spec, "highlightColor", s.hilited_candidate_back_color);
  s.hilited_candidate_text_color = s.hilited_label_text_color = Color(spec, "highlightTextColor", s.hilited_candidate_text_color);
  s.border_color = Color(spec, "borderColor", s.border_color);
  s.shadow_color = Color(spec, "shadowColor", partial ? s.shadow_color : 0x22201810);
  if (!partial || spec.if_contains("frame")) {
    s.skin_frame_image.clear();
    s.skin_frame_slice.clear();
    if (auto* frame = spec.if_contains("frame"); frame && !frame->is_null()) {
      const auto& f = frame->as_object();
      s.skin_frame_image = Asset(root, String(f, "path")).wstring();
      Gdiplus::Bitmap frameBitmap(s.skin_frame_image.c_str());
      if (frameBitmap.GetLastStatus() != Gdiplus::Ok || !frameBitmap.GetWidth() ||
          !frameBitmap.GetHeight() || frameBitmap.GetWidth() > 2048 ||
          frameBitmap.GetHeight() > 2048)
        throw std::runtime_error("Invalid PNG or dimensions");
      const auto& slice = f.at("slice").as_array();
      if (slice.size() != 4) throw std::runtime_error("Four frame slices required");
      for (auto& n : slice) { auto v = n.as_int64(); if (v < 0 || v > 2048) throw std::runtime_error("Invalid frame slice"); s.skin_frame_slice.push_back((int)v); }
      if (s.skin_frame_slice[0] + s.skin_frame_slice[2] >= (int)frameBitmap.GetWidth() ||
          s.skin_frame_slice[1] + s.skin_frame_slice[3] >= (int)frameBitmap.GetHeight())
        throw std::runtime_error("Empty frame center");
    }
  }
}
}
std::filesystem::path SkinDataRoot() {
  wchar_t local[32768] = {};
  auto count = GetEnvironmentVariableW(L"LOCALAPPDATA", local, 32768);
  if (!count || count >= 32768) throw std::runtime_error("LOCALAPPDATA unavailable");
  return std::filesystem::path(local) / L"ShorekeeperWeasel";
}
std::vector<std::wstring> SkinStyleAssets(const UIStyle& style) {
  std::vector<std::wstring> paths;
  for (const auto& image : style.skin_images) paths.push_back(image.path);
  if (!style.skin_frame_image.empty()) paths.push_back(style.skin_frame_image);
  else if (!style.background_image.empty()) paths.push_back(style.background_image);
  return paths;
}
bool PublishSkinStyle(UIStyle& style, SkinAssetPublisher& publisher,
                      std::string& error) {
  const auto source = SkinStyleAssets(style);
  std::vector<std::wstring> published;
  if (!publisher.Publish(source, published, error)) return false;
  UIStyle next = style;
  size_t index = 0;
  for (auto& image : next.skin_images) image.path = published.at(index++);
  if (!next.skin_frame_image.empty()) {
    next.skin_frame_image = published.at(index++);
    next.background_image.clear(); // The nine-slice frame supersedes the legacy background.
  } else if (!next.background_image.empty()) next.background_image = published.at(index++);
  style = std::move(next);
  return true;
}
bool LoadSkinManifestImpl(const std::filesystem::path& manifest,
                          const std::string& variant, UIStyle& style,
                          std::string& error,
                          const std::filesystem::path& overrides,
                          long long* outLayerBytes) {
  try {
    auto data = ReadObject(manifest);
    const auto version = data.at("schemaVersion").as_int64();
    const bool v1 = version == 1 && String(data, "minEngineVersion") == "1.0" && !data.if_contains("annotationSupport");
    const auto support = data.if_contains("annotationSupport") ? String(data, "annotationSupport") : "both";
    const bool v2 = version == 2 && String(data, "minEngineVersion") == "1.1" && (support == "none" || support == "both") && data.if_contains("annotationSupport");
    if (!v1 && !v2) throw std::runtime_error("Unsupported skin version or annotation capability");
    for (auto& item : data.at("variants").as_array()) {
      const auto& v = item.as_object();
      if (String(v, "id") != variant) continue;
      UIStyle next = style;
      next.skin_supports_annotation = support != "none";
      auto root = std::filesystem::absolute(manifest).parent_path();
      ApplyStyle(v.at("style").as_object(), root, next, false);
      if (!overrides.empty()) ApplyStyle(ReadObject(overrides), root, next, true);
      next.skin_images.clear();
      long long frameBytes = next.skin_frame_image.empty() ? 0 : ImageBytes(next.skin_frame_image);
      long long layerBytes = 0;
      const auto& layers = v.at("layers").as_array();
      if (layers.size() > 8) throw std::runtime_error("Too many image layers");
      for (const auto& layer : layers) {
        const auto& l = layer.as_object(); SkinImage image;
        image.path = Asset(root, String(l, "path")).wstring(); layerBytes += ImageBytes(image.path);
        image.anchor = u8tow(String(l, "anchor"));
        if (image.anchor != L"top_left" && image.anchor != L"top_right" && image.anchor != L"bottom_left" && image.anchor != L"bottom_right")
          throw std::runtime_error("Unknown anchor");
        image.x = Number(l, "x", 0, -512, 512); image.y = Number(l, "y", 0, -512, 512);
        image.width = Number(l, "width", 0, 1, 512); image.height = Number(l, "height", 0, 1, 512);
        image.z = Number(l, "z", 0, -100, 100); next.skin_images.push_back(image);
      }
      if (frameBytes + layerBytes > 64LL * 1024 * 1024) throw std::runtime_error("Decoded skin exceeds 64MiB");
      std::stable_sort(next.skin_images.begin(), next.skin_images.end(), [](const auto& a, const auto& b) { return a.z < b.z; });
      if (!next.skin_supports_annotation) next.annotation_position = 2;
      if (outLayerBytes) *outLayerBytes = layerBytes;
      style = std::move(next); error.clear(); return true;
    }
    throw std::runtime_error("Skin variant missing");
  } catch (const std::exception& e) { error = e.what(); return false; }
}
bool LoadSkinManifest(const std::filesystem::path& manifest,
                      const std::string& variant, UIStyle& style, std::string& error,
                      const std::filesystem::path& overrides) {
  return LoadSkinManifestImpl(manifest, variant, style, error, overrides, nullptr);
}
bool LoadActiveSkin(UIStyle& style, std::string& error) {
  try {
    auto root = SkinDataRoot(); auto statePath = root / L"state.json";
    auto applyDisplay = [&root](UIStyle& target) {
      std::string reason;
      if (!LoadDisplayPreferences(root / L"display.json", target, reason)) throw std::runtime_error(reason);
    };
    if (!std::filesystem::exists(statePath)) { UIStyle next = style; next.skin_supports_annotation = true; applyDisplay(next); style = std::move(next); error.clear(); return true; }
    auto state = ReadObject(statePath);
    if (state.at("schemaVersion").as_int64() != 1) throw std::runtime_error("Unsupported selection version");
    if (!state.if_contains("skinId") || state.at("skinId").is_null()) { UIStyle next = style; next.skin_supports_annotation = true; applyDisplay(next); style = std::move(next); error.clear(); return true; }
    auto id = String(state, "skinId"), version = String(state, "skinVersion");
    static const std::regex kSkinIdRegex("[a-z0-9][a-z0-9._-]{0,63}");
    static const std::regex kSkinVersionRegex("[0-9]+\\.[0-9]+\\.[0-9]+");
    if (!std::regex_match(id, kSkinIdRegex) || id.find("..") != std::string::npos ||
        !std::regex_match(version, kSkinVersionRegex)) throw std::runtime_error("Invalid skin identity");
    auto dir = root / L"skins" / std::filesystem::u8path(id) / std::filesystem::u8path(version);
    UIStyle next = style;
    long long layerBytes = 0;
    if (!LoadSkinManifestImpl(dir / L"manifest.json", String(state, "variantId"), next, error, {}, &layerBytes)) return false;
    const auto manifestFrame = next.skin_frame_image;
    if (auto* spec = state.if_contains("styleOverride"); spec && !spec->is_null()) ApplyStyle(spec->as_object(), dir, next, true);
    if (next.skin_frame_image != manifestFrame) {
      const long long frameBytes = next.skin_frame_image.empty() ? 0 : ImageBytes(next.skin_frame_image);
      if (frameBytes + layerBytes > 64LL * 1024 * 1024) throw std::runtime_error("Decoded skin exceeds 64MiB");
    }
    applyDisplay(next);
    style = std::move(next); error.clear(); return true;
  } catch (const std::exception& e) { error = e.what(); return false; }
}
bool LoadDisplayPreferences(const std::filesystem::path& path, UIStyle& style,
                            std::string& error) {
  try {
    Object data = std::filesystem::exists(path) ? ReadObject(path) : Object{};
    const int version = Number(data, "schemaVersion", 2, 1, 2);
    UIStyle next = style;
    auto text = [&data](const char* key, const char* fallback) { return data.if_contains(key) ? String(data, key) : std::string(fallback); };
    auto position = text("annotationPosition", "skin");
    if (position != "skin" && position != "above" && position != "beside" && position != "hidden") throw std::runtime_error("Unknown annotation position");
    bool enabled = data.if_contains("annotationEnabled") ? data.at("annotationEnabled").as_bool() : true;
    if (!enabled) next.annotation_position = 2;
    else if (position != "skin") next.annotation_position = position == "above" ? 1 : position == "hidden" ? 2 : 0;
    if (version == 2) {
      auto empty = text("emptyAnnotationMode", "collapse");
      if (empty != "collapse" && empty != "reserve") throw std::runtime_error("Unknown empty annotation mode");
      if (data.if_contains("emptyAnnotationMode")) next.annotation_collapse_empty = empty == "collapse";
      auto fontMode = text("fontMode", "skin");
      if (fontMode != "user" && fontMode != "skin") throw std::runtime_error("Unknown font mode");
      int font = Number(data, "fontPoint", 12, 8, 48), comment = Number(data, "commentFontPoint", 10, 8, 32);
      if (fontMode == "user") { next.font_point = next.label_font_point = font; next.comment_font_point = comment; }
      auto density = text("density", "skin");
      if (density != "compact" && density != "standard" && density != "skin") throw std::runtime_error("Unknown display density");
      if (density != "skin") {
        int inset = density == "compact" ? 4 : 6;
        if (next.margin_x >= 0) next.margin_x = inset;
        if (next.margin_y >= 0) next.margin_y = inset;
        next.hilite_padding_x = next.hilite_padding_y = inset;
        next.candidate_spacing = density == "compact" ? 8 : 12;
        next.hilite_spacing = density == "compact" ? 2 : 3;
        next.annotation_gap = density == "compact" ? 2 : 3;
      }
    }
    if (!next.skin_supports_annotation) next.annotation_position = 2;
    style = std::move(next); error.clear(); return true;
  } catch (const std::exception& ex) { error = ex.what(); return false; }
}
bool LoadCandidatePlacement(const std::filesystem::path& path,
                            CandidatePlacement& placement, std::string& error) {
  try {
    Object data = std::filesystem::exists(path) ? ReadObject(path) : Object{};
    Number(data, "schemaVersion", 2, 1, 2);
    CandidatePlacement next;
    next.offset_x = Number(data, "candidateOffsetX", 0, -256, 256);
    next.gap = Number(data, "candidateGap", 6, 0, 128);
    auto position = data.if_contains("candidatePlacement") ? String(data, "candidatePlacement") : "default";
    if (position != "default" && position != "native" && position != "auto" && position != "below" && position != "above") throw std::runtime_error("Unknown candidate placement");
    next.preference = position == "default" ? -2 : position == "native" ? -1 : position == "above" ? 2 : position == "below" ? 1 : 0;
    next.avoid_decorations = data.if_contains("avoidDecorations") ? data.at("avoidDecorations").as_bool() : true;
    placement = next; error.clear(); return true;
  } catch (const std::exception& ex) { error = ex.what(); return false; }
}
std::string SerializeCandidatePlacement(const CandidatePlacement& placement) {
  const char* mode = placement.preference == -1 ? "native"
                   : placement.preference == 0  ? "auto"
                   : placement.preference == 1  ? "below"
                   : placement.preference == 2  ? "above"
                                                : "default";
  return std::string("{\"schemaVersion\":2,\"candidatePlacement\":\"") + mode +
         "\",\"candidateOffsetX\":" + std::to_string(placement.offset_x) +
         ",\"candidateGap\":" + std::to_string(placement.gap) +
         ",\"avoidDecorations\":" + (placement.avoid_decorations ? "true" : "false") + "}\n";
}
void TraceCandidatePresentation(const char* event, bool nativeAllowed,
                                bool windowCreated, size_t images, HRESULT result) {
  if (!IsWeaselRenderTraceEnabled())
    return;
  try {
    auto root = SkinDataRoot() / L"render-logs";
    wchar_t overrideRoot[32768] = {};
    if (GetEnvironmentVariableW(L"RIME_RENDER_LOG_ROOT", overrideRoot, 32768)) root = overrideRoot;
    std::filesystem::create_directories(root);
    auto path = root / (L"presentation-" + std::to_wstring(GetCurrentProcessId()) + L".log");
    if (std::filesystem::exists(path) && std::filesystem::file_size(path) > 128 * 1024) {
      std::filesystem::copy_file(path, path.wstring() + L".previous", std::filesystem::copy_options::overwrite_existing);
      std::ofstream reset(path, std::ios::trunc);
    }
    std::ofstream stream(path, std::ios::app);
    stream << GetTickCount64() << ' ' << event << " native_allowed=" << nativeAllowed
           << " window_created=" << windowCreated << " requested_images=" << images
           << " result=" << static_cast<long>(result) << '\n';
  } catch (const std::exception&) { }
}
}
