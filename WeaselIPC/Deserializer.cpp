#include "stdafx.h"
#include "Deserializer.h"
#include "ActionLoader.h"
#include "Committer.h"
#include "ContextUpdater.h"
#include "Configurator.h"
#include "Styler.h"
#include <mutex>

using namespace weasel;

std::map<std::wstring, Deserializer::Factory> Deserializer::s_factories;

namespace {
std::once_flag g_deserializer_init_once;
}

void Deserializer::Initialize(ResponseParser* pTarget) {
  std::call_once(g_deserializer_init_once, []() {
    // register factory methods
    Define(L"action", ActionLoader::Create);
    Define(L"commit", Committer::Create);
    Define(L"ctx", ContextUpdater::Create);
    Define(L"status", StatusUpdater::Create);
    Define(L"config", Configurator::Create);
    Define(L"style", Styler::Create);
  });

  // loaded by default
  Require(L"action", pTarget);
}

void Deserializer::Define(std::wstring const& action, Factory factory) {
  s_factories[action] = factory;
}

bool Deserializer::Require(std::wstring const& action,
                           ResponseParser* pTarget) {
  if (!pTarget)
    return false;

  std::map<std::wstring, Factory>::iterator i = s_factories.find(action);
  if (i == s_factories.end()) {
    // unknown action type
    return false;
  }

  Factory& factory = i->second;

  pTarget->deserializers[action] = factory(pTarget);
  return true;
}
