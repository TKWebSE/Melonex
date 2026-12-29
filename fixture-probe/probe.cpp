#define NOMINMAX
#include "scope.h"
#include <userenv.h>
#include <sddl.h>
#include <cstdio>
#include <string>
#include <cstring>
#include "pluginterfaces/base/fplatform.h"
#undef SMTG_EXPORT_SYMBOL
#define SMTG_EXPORT_SYMBOL
#include "pluginterfaces/base/ipluginbase.h"

using namespace Steinberg;

// Keep a non-delete-sharing directory handle and a read-only module handle
// through child exit. A trusted private build root is still required.
static bool sharingDenied(const std::wstring& path, DWORD access) {
    Handle attempt(CreateFileW(path.c_str(), access, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                               nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr));
    return attempt == INVALID_HANDLE_VALUE && GetLastError() == ERROR_SHARING_VIOLATION;
}

static int inspect(int argc, wchar_t** argv, PClassInfo& info, HRESULT& cleanup) {
    wchar_t exe[MAX_PATH];
    DWORD n = GetModuleFileNameW(nullptr, exe, MAX_PATH);
    if (!n || n >= MAX_PATH) return 3;
    const std::wstring original(exe);
    const auto folder = original.substr(0, original.find_last_of(L'\\'));
    Handle directory(CreateFileW(folder.c_str(), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr));
    BY_HANDLE_FILE_INFORMATION attrs{};
    if (!GetFileInformationByHandle(directory, &attrs) || (attrs.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT))
        return 38;
    // Normalize both sides via pinned handles. Ancestor aliases are allowed,
    // but the staging directory itself and the module must not be links.
    constexpr DWORD flags = FILE_NAME_NORMALIZED | VOLUME_NAME_DOS;
    wchar_t resolved[MAX_PATH+4];
    DWORD length = GetFinalPathNameByHandleW(directory, resolved, MAX_PATH+4, flags);
    if (!length || length >= MAX_PATH+4) return 38;
    const std::wstring root(resolved, length);
    if (root.size() < 7 || root.compare(0, 4, L"\\\\?\\") != 0 ||
        root[5] != L':' || root[6] != L'\\') return 38;
    const auto dir = root.substr(4) + L"\\";
    const auto worker = dir + L"worker.exe";
    if (worker.size() >= MAX_PATH) return 38;
    const auto profile = L"DTM.Fixture." + root.substr(root.find_last_of(L'\\')+1);
    const std::wstring mode = argc == 1 ? L"list" : argv[1];
    if (argc == 2 && mode == L"sid") {
        PSID id = nullptr;
        LPWSTR text = nullptr;
        Finally freeText([&] { if (text) LocalFree(text); });
        Finally freeId([&] { if (id) FreeSid(id); });
        if (FAILED(DeriveAppContainerSidFromAppContainerName(profile.c_str(), &id)) ||
            !ConvertSidToStringSidW(id, &text)) return 6;
        wprintf(L"%ls\n", text);
        return 0;
    }
    if (argc > 2 || (mode != L"list" && mode != L"hang" && mode != L"crash" && mode != L"bad" &&
                     mode != L"identity" && mode != L"cleanup" && mode != L"status" && mode != L"init" && mode != L"lock"))
        return 2;
    const auto module = dir + L"Silent.vst3";
    Handle pinned(CreateFileW(module.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                              FILE_FLAG_OPEN_REPARSE_POINT, nullptr));
    if (!GetFileInformationByHandle(pinned, &attrs) || attrs.nNumberOfLinks != 1 ||
        (attrs.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT))) return 14;
    wchar_t canonical[MAX_PATH+4];
    DWORD size = GetFinalPathNameByHandleW(pinned, canonical, MAX_PATH+4, flags);
    if (!size || size >= MAX_PATH+4 ||
        std::wstring(canonical, size) != root + L"\\Silent.vst3") return 14;
    if (mode == L"lock" && (!sharingDenied(module, GENERIC_WRITE) || !sharingDenied(module, DELETE)))
        return 39;
    Handle job(CreateJobObjectW(nullptr, nullptr));
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE |
        JOB_OBJECT_LIMIT_ACTIVE_PROCESS | JOB_OBJECT_LIMIT_PROCESS_MEMORY;
    limits.BasicLimitInformation.ActiveProcessLimit = 1;
    limits.ProcessMemoryLimit = 128u << 20;
    if (!job || !SetInformationJobObject(job, JobObjectExtendedLimitInformation, &limits, sizeof limits))
        return 4;

    SECURITY_ATTRIBUTES sa{sizeof sa, nullptr, TRUE};
    Handle reader, writer;
    if (!CreatePipe(&reader.value, &writer.value, &sa, 4096) ||
        !SetHandleInformation(reader, HANDLE_FLAG_INHERIT, 0)) return 5;
    SECURITY_CAPABILITIES caps{};
    HRESULT hr = CreateAppContainerProfile(profile.c_str(), L"Fixture", L"Ephemeral fixture",
                                           nullptr, 0, &caps.AppContainerSid);
    if (FAILED(hr)) {
        fprintf(stderr, "profile failed %08lx\n", hr);
        return 6;
    }
    Finally releaseProfile([&] {
        // Close the kill-on-close job before attempting profile deletion,
        // including when an explicit termination could not be confirmed.
        job.reset();
        FreeSid(caps.AppContainerSid);
        for (int attempt = 0; attempt < 3; ++attempt) {
            cleanup = DeleteAppContainerProfile(profile.c_str());
            if (SUCCEEDED(cleanup)) break;
            if (attempt < 2) Sleep(100);
        }
    });
    if (GetFileAttributesW(worker.c_str()) == INVALID_FILE_ATTRIBUTES) return 36;
    STARTUPINFOEXW si{};
    si.StartupInfo.cb = sizeof si;
    SIZE_T bytes = 0;
    InitializeProcThreadAttributeList(nullptr, 2, 0, &bytes);
    si.lpAttributeList = static_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(HeapAlloc(GetProcessHeap(), 0, bytes));
    if (!si.lpAttributeList) return 7;
    Finally freeList([&] { HeapFree(GetProcessHeap(), 0, si.lpAttributeList); });
    if (!InitializeProcThreadAttributeList(si.lpAttributeList, 2, 0, &bytes)) return 7;
    Finally deleteList([&] { DeleteProcThreadAttributeList(si.lpAttributeList); });
    if (!UpdateProcThreadAttribute(si.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES,
                                   &caps, sizeof caps, nullptr, nullptr) ||
        !UpdateProcThreadAttribute(si.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                                   &writer.value, sizeof writer.value, nullptr, nullptr)) return 7;

    PROCESS_INFORMATION pi{};
    // Exercise cross-process comparison without replacing the test module.
    if (mode == L"identity") attrs.nFileIndexLow ^= 1;
    auto cmd = L"worker.exe " + mode + L" " + std::to_wstring(reinterpret_cast<uintptr_t>(writer.value)) +
               L" " + fileIdentity(attrs);
    // Windows derives the container's private directories from the user profile.
    // Copy only OS directory variables, never the runner's tokens or search path.
    std::wstring env;
    for (auto key : {L"ALLUSERSPROFILE", L"APPDATA", L"LOCALAPPDATA", L"ProgramData",
                     L"SystemDrive", L"SystemRoot", L"TEMP", L"TMP", L"USERPROFILE", L"windir"}) {
        wchar_t value[MAX_PATH];
        DWORD size = GetEnvironmentVariableW(key, value, MAX_PATH);
        if (!size || size >= MAX_PATH) return 37;
        env += key;
        env += L"=";
        env += value;
        env += L'\0';
    }
    env += L'\0';
    if (!CreateProcessW(worker.c_str(), cmd.data(), nullptr, nullptr, TRUE,
            CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT | EXTENDED_STARTUPINFO_PRESENT | CREATE_NO_WINDOW,
            env.data(), L"C:\\Windows\\System32", &si.StartupInfo, &pi)) {
        fprintf(stderr, "AppContainer launch failed %lu\n", GetLastError());
        return 8;
    }
    Handle process(pi.hProcess), thread(pi.hThread);
    writer.reset();
    if (!AssignProcessToJobObject(job, pi.hProcess) || ResumeThread(pi.hThread) == DWORD(-1)) {
        if (!TerminateProcess(pi.hProcess, 9) || WaitForSingleObject(pi.hProcess, 2000) != WAIT_OBJECT_0)
            return 32;
        return 9;
    }
    DWORD wait = WaitForSingleObject(pi.hProcess, 5000);
    if (wait != WAIT_OBJECT_0) {
        if (!TerminateJobObject(job, 30) || WaitForSingleObject(pi.hProcess, 2000) != WAIT_OBJECT_0) return 32;
        return wait == WAIT_TIMEOUT ? 30 : 32;
    }
    DWORD code = 0;
    if (!GetExitCodeProcess(pi.hProcess, &code)) return 33;
    if (code) {
        if ((code & 0xc0000000UL) == 0xc0000000UL || code == 0x80000003UL) {
            fprintf(stderr, "worker exception status 0x%08lx\n", code);
            return 31;
        }
        if (code == 16) {
            fprintf(stderr, "InitDll rejected fixture\n");
            return 16;
        }
        fprintf(stderr, "worker failure %lu\n", code);
        return code == 14 ? 14 : 34;
    }
    DWORD available = 0, got = 0;
    const TUID expected = INLINE_UID(0x13C37451,0x33F94A54,0x9C3A7911,0x015789AC);
    if (!PeekNamedPipe(reader, nullptr, 0, nullptr, &available, nullptr) || available != sizeof info ||
        !ReadFile(reader, &info, sizeof info, &got, nullptr) || got != sizeof info ||
        memcmp(info.cid, expected, 16) || info.cardinality != 1 ||
        strncmp(info.name, "DTM Silent Fixture", sizeof info.name) ||
        strncmp(info.category, "Audio Module Class", sizeof info.category)) return 35;
    return 0;
}

int wmain(int argc, wchar_t** argv) {
    PClassInfo info{};
    HRESULT cleanup = S_OK;
    int status = inspect(argc, argv, info, cleanup);
    // Inject a reporting failure only AFTER a real successful cleanup.
    if (!status && SUCCEEDED(cleanup) && argc == 2 && std::wstring(argv[1]) == L"cleanup")
        cleanup = E_FAIL;
    if (FAILED(cleanup)) {
        fprintf(stderr, "profile removal failed 0x%08lx (probe %d)\n", cleanup, status);
        return 40;
    }
    if (status || (argc == 2 && std::wstring(argv[1]) == L"sid")) return status;
    printf("{\"classes\":[{\"name\":\"%s\",\"category\":\"%s\",\"cidBytes\":\"", info.name, info.category);
    for (unsigned char b : info.cid) printf("%02x", unsigned(b));
    puts("\"}],\"enabled\":false}");
    return 0;
}
