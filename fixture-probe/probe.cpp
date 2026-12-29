#define NOMINMAX
#include <windows.h>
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

// One invocation owns one suspended child. Process exit closes the job and
// all parent handles, including on failure. No arbitrary path or command.
int wmain(int argc, wchar_t** argv) {
    wchar_t exe[MAX_PATH];
    DWORD n = GetModuleFileNameW(nullptr, exe, MAX_PATH);
    if (!n || n >= MAX_PATH) return 3;
    std::wstring dir(exe);
    dir.resize(dir.find_last_of(L'\\')+1);
    auto worker = dir + L"worker.exe";

    const auto folder = dir.substr(0, dir.size()-1);
    const auto profile = L"DTM.Fixture." + folder.substr(folder.find_last_of(L'\\')+1);
    const std::wstring mode = argc == 1 ? L"list" : argv[1];
    if (argc == 2 && mode == L"sid") {
        PSID id = nullptr;
        LPWSTR text = nullptr;
        if (FAILED(DeriveAppContainerSidFromAppContainerName(profile.c_str(), &id)) ||
            !ConvertSidToStringSidW(id, &text)) return 6;
        wprintf(L"%ls\n", text);
        return 0;
    }
    if (argc > 2 || (mode != L"list" && mode != L"hang" && mode != L"crash" && mode != L"bad"))
        return 2;
    HANDLE job = CreateJobObjectW(nullptr, nullptr);
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE |
        JOB_OBJECT_LIMIT_ACTIVE_PROCESS | JOB_OBJECT_LIMIT_PROCESS_MEMORY;
    limits.BasicLimitInformation.ActiveProcessLimit = 1;
    limits.ProcessMemoryLimit = 128u << 20;
    if (!job || !SetInformationJobObject(job, JobObjectExtendedLimitInformation, &limits, sizeof limits))
        return 4;

    SECURITY_ATTRIBUTES sa{sizeof sa, nullptr, TRUE};
    HANDLE reader, writer;
    if (!CreatePipe(&reader, &writer, &sa, 4096) ||
        !SetHandleInformation(reader, HANDLE_FLAG_INHERIT, 0)) return 5;
    SECURITY_CAPABILITIES caps{};
    HRESULT hr = CreateAppContainerProfile(profile.c_str(), L"Fixture", L"Ephemeral fixture",
                                           nullptr, 0, &caps.AppContainerSid);
    if (FAILED(hr)) {
        fprintf(stderr, "profile failed %08lx\n", hr);
        return 6;
    }
    struct Cleanup {
        const wchar_t* name;
        ~Cleanup() { DeleteAppContainerProfile(name); }
    } cleanup{profile.c_str()};
    if (GetFileAttributesW(worker.c_str()) == INVALID_FILE_ATTRIBUTES) return 36;
    STARTUPINFOEXW si{};
    si.StartupInfo.cb = sizeof si;
    SIZE_T bytes = 0;
    InitializeProcThreadAttributeList(nullptr, 2, 0, &bytes);
    si.lpAttributeList = static_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(HeapAlloc(GetProcessHeap(), 0, bytes));
    if (!si.lpAttributeList || !InitializeProcThreadAttributeList(si.lpAttributeList, 2, 0, &bytes) ||
        !UpdateProcThreadAttribute(si.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES,
                                   &caps, sizeof caps, nullptr, nullptr) ||
        !UpdateProcThreadAttribute(si.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                                   &writer, sizeof writer, nullptr, nullptr)) return 7;

    PROCESS_INFORMATION pi{};
    auto cmd = L"worker.exe " + mode + L" " + std::to_wstring(reinterpret_cast<uintptr_t>(writer));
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
    CloseHandle(writer);
    if (!AssignProcessToJobObject(job, pi.hProcess) || ResumeThread(pi.hThread) == DWORD(-1)) {
        TerminateProcess(pi.hProcess, 9);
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
        fprintf(stderr, "worker exit %08lx\n", code);
        if (code == 14) return 14;
        return code == 0xc0000602 || code == 0xc0000409 ? 31 : 34;
    }
    DWORD available = 0, got = 0;
    PClassInfo info{};
    const TUID expected = INLINE_UID(0x13C37451,0x33F94A54,0x9C3A7911,0x015789AC);
    if (!PeekNamedPipe(reader, nullptr, 0, nullptr, &available, nullptr) || available != sizeof info ||
        !ReadFile(reader, &info, sizeof info, &got, nullptr) || got != sizeof info ||
        memcmp(info.cid, expected, 16) || info.cardinality != 1 ||
        strncmp(info.name, "DTM Silent Fixture", sizeof info.name) ||
        strncmp(info.category, "Audio Module Class", sizeof info.category)) return 35;
    printf("{\"classes\":[{\"name\":\"%s\",\"category\":\"%s\",\"cidBytes\":\"", info.name, info.category);
    for (unsigned char b : info.cid) printf("%02x", unsigned(b));
    puts("\"}],\"enabled\":false}");
    return 0;
}
