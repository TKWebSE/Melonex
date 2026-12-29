#define NOMINMAX
#include <windows.h>
#include "pluginterfaces/base/fplatform.h"
#undef SMTG_EXPORT_SYMBOL
#define SMTG_EXPORT_SYMBOL
#include "pluginterfaces/base/ipluginbase.h"
#include <cstring>
#include <cstdlib>
#include <string>

using namespace Steinberg;

// Compare the only allowed module against a build-time copy in this executable.
// Keep the file open without write/delete sharing through unload.
static bool matches(HANDLE file) {
    HRSRC res = FindResourceW(nullptr, MAKEINTRESOURCEW(101), RT_RCDATA);
    if (!res) return false;
    DWORD size = SizeofResource(nullptr, res);
    auto bytes = static_cast<const BYTE*>(LockResource(LoadResource(nullptr, res)));
    LARGE_INTEGER length{};
    if (!bytes || !size || !GetFileSizeEx(file, &length) || length.QuadPart != size) return false;
    BYTE chunk[4096];
    for (DWORD i = 0; i < size;) {
        DWORD n = 0;
        if (!ReadFile(file, chunk, sizeof chunk, &n, nullptr) || !n ||
            n > size-i || memcmp(chunk, bytes+i, n)) return false;
        i += n;
    }
    return true;
}

int wmain(int argc, wchar_t** argv) {
    DWORD low = 0, len = 0;
    HANDLE token;
    if (argc != 3 || !OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token) ||
        !GetTokenInformation(token, TokenIsAppContainer, &low, sizeof low, &len) || !low ||
        !IsProcessInJob(GetCurrentProcess(), nullptr, reinterpret_cast<BOOL*>(&low)) || !low)
        return 10;
    CloseHandle(token);
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    if (!SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32)) return 11;
    wchar_t exe[MAX_PATH];
    DWORD n = GetModuleFileNameW(nullptr, exe, MAX_PATH);
    if (!n || n >= MAX_PATH) return 12;
    std::wstring path(exe);
    path.resize(path.find_last_of(L'\\')+1);
    path += L"Silent.vst3";
    DWORD attr = GetFileAttributesW(path.c_str());
    if (attr == INVALID_FILE_ATTRIBUTES || (attr & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY))) return 13;
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                              FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (file == INVALID_HANDLE_VALUE || !matches(file)) return 14;
    HMODULE dll = LoadLibraryExW(path.c_str(), nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!dll) return 15;
    auto init = reinterpret_cast<bool(*)()>(GetProcAddress(dll, "InitDll"));
    auto finish = reinterpret_cast<bool(*)()>(GetProcAddress(dll, "ExitDll"));
    auto factory = reinterpret_cast<GetFactoryProc>(GetProcAddress(dll, "GetPluginFactory"));
    if (!init || !finish || !factory || !init()) return 16;
    auto f = factory();
    if (!f || f->countClasses() != 1) return 17;
    PClassInfo info{};
    if (f->getClassInfo(0, &info) != kResultOk) return 18;
    std::wstring mode(argv[1]);
    if (mode == L"hang") Sleep(INFINITE);
    if (mode == L"crash") RaiseFailFastException(nullptr, nullptr, 0);
    if (mode == L"bad") memset(info.name, 'X', sizeof info.name);
    f->release();
    if (!finish() || !FreeLibrary(dll)) return 19;
    CloseHandle(file);
    HANDLE pipe = reinterpret_cast<HANDLE>(_wcstoui64(argv[2], nullptr, 10));
    DWORD written = 0;
    return WriteFile(pipe, &info, sizeof info, &written, nullptr) && written == sizeof info ? 0 : 20;
}
