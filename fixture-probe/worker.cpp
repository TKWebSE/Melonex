#define NOMINMAX
#include "scope.h"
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
    Handle token;
    BOOL inJob = FALSE;
    if (argc != 3 || !OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token.value) ||
        !GetTokenInformation(token, TokenIsAppContainer, &low, sizeof low, &len) || !low ||
        !IsProcessInJob(GetCurrentProcess(), nullptr, &inJob) || !inJob)
        return 10;
    token.reset();
    const std::wstring mode(argv[1]);
    Handle pipe(reinterpret_cast<HANDLE>(_wcstoui64(argv[2], nullptr, 10)));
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
    Handle file(CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                              FILE_FLAG_OPEN_REPARSE_POINT, nullptr));
    BY_HANDLE_FILE_INFORMATION details{};
    if (file == INVALID_HANDLE_VALUE || !GetFileInformationByHandle(file, &details) ||
        (details.dwFileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) ||
        details.nNumberOfLinks != 1 || !matches(file)) return 14;
    wchar_t canonical[MAX_PATH+4];
    DWORD size = GetFinalPathNameByHandleW(file, canonical, MAX_PATH+4, FILE_NAME_NORMALIZED);
    if (!size || size >= MAX_PATH+4 || _wcsicmp(canonical, (L"\\\\?\\" + path).c_str())) return 14;
    HMODULE dll = LoadLibraryExW(canonical, nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!dll) return 15;
    Finally unload([&] { if (dll) FreeLibrary(dll); });
    auto init = reinterpret_cast<bool(*)()>(GetProcAddress(dll, "InitDll"));
    auto finish = reinterpret_cast<bool(*)()>(GetProcAddress(dll, "ExitDll"));
    auto factory = reinterpret_cast<GetFactoryProc>(GetProcAddress(dll, "GetPluginFactory"));
    if (!init || !finish || !factory) return 21;
    if (mode == L"init") {
        auto reject = reinterpret_cast<void(*)()>(GetProcAddress(dll, "RejectFixtureInit"));
        if (!reject) return 21;
        reject();
    }
    if (!init()) return 16;
    Finally exitModule([&] { if (finish) finish(); });
    auto f = factory();
    if (!f) return 17;
    Finally release([&] { if (f) f->release(); });
    if (f->countClasses() != 1) return 17;
    PClassInfo info{};
    if (f->getClassInfo(0, &info) != kResultOk) return 18;
    if (mode == L"status") ExitProcess(0xc0000005); // synthetic exception status
    if (mode == L"hang") Sleep(INFINITE);
    if (mode == L"crash") RaiseFailFastException(nullptr, nullptr, 0);
    if (mode == L"bad") memset(info.name, 'X', sizeof info.name);
    f->release();
    f = nullptr;
    bool finished = finish();
    finish = nullptr;
    if (!finished || !FreeLibrary(dll)) return 19;
    dll = nullptr;
    DWORD written = 0;
    return WriteFile(pipe, &info, sizeof info, &written, nullptr) && written == sizeof info ? 0 : 20;
}
