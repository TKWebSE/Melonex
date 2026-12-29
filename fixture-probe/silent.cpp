// Factory-only fixture. No component, audio device, processor or editor.
#include "pluginterfaces/base/ipluginbase.h"
#include <atomic>
#include <cstring>

using namespace Steinberg;

class SilentFactory final : public IPluginFactory {
    std::atomic<uint32> refs{0};
public:
    uint32 PLUGIN_API addRef() override { return ++refs; }
    uint32 PLUGIN_API release() override { return --refs; }
    tresult PLUGIN_API queryInterface(const TUID iid, void** out) override {
        if (!out) return kInvalidArgument;
        *out = nullptr;
        if (memcmp(iid, FUnknown_iid, 16) && memcmp(iid, IPluginFactory_iid, 16))
            return kNoInterface;
        *out = static_cast<IPluginFactory*>(this);
        addRef();
        return kResultOk;
    }
    tresult PLUGIN_API getFactoryInfo(PFactoryInfo* out) override {
        if (!out) return kInvalidArgument;
        *out = PFactoryInfo("DTM", "", "", 0);
        return kResultOk;
    }
    int32 PLUGIN_API countClasses() override { return 1; }
    tresult PLUGIN_API getClassInfo(int32 index, PClassInfo* out) override {
        if (!out || index != 0) return kInvalidArgument;
        const TUID id = INLINE_UID(0x13C37451,0x33F94A54,0x9C3A7911,0x015789AC);
        *out = PClassInfo(id, 1, "Audio Module Class", "DTM Silent Fixture");
        return kResultOk;
    }
    tresult PLUGIN_API createInstance(FIDString, FIDString, void** out) override {
        if (out) *out = nullptr;
        return kNotImplemented;
    }
};

// Only the pinned test module exposes this fault injection hook.
static bool rejectInit = false;
extern "C" __declspec(dllexport) void RejectFixtureInit() { rejectInit = true; }
extern "C" __declspec(dllexport) bool InitDll() { return !rejectInit; }
extern "C" __declspec(dllexport) bool ExitDll() { return true; }
extern "C" __declspec(dllexport) IPluginFactory* PLUGIN_API GetPluginFactory() {
    static SilentFactory factory;
    factory.addRef();
    return &factory;
}
