#pragma once
#include <windows.h>

// Bind each cleanup to the acquisition site, including early returns.
template<class F> struct Finally {
    F fn;
    explicit Finally(F f) : fn(f) {}
    Finally(const Finally&) = delete;
    ~Finally() { fn(); }
};

struct Handle {
    HANDLE value;
    explicit Handle(HANDLE h = nullptr) : value(h) {}
    Handle(const Handle&) = delete;
    operator HANDLE() const { return value; }
    void reset() {
        if (value && value != INVALID_HANDLE_VALUE) CloseHandle(value);
        value = nullptr;
    }
    ~Handle() { reset(); }
};

#include <string>
inline std::wstring fileIdentity(const BY_HANDLE_FILE_INFORMATION& info) {
    return std::to_wstring(info.dwVolumeSerialNumber) + L":" +
           std::to_wstring(info.nFileIndexHigh) + L":" + std::to_wstring(info.nFileIndexLow);
}
