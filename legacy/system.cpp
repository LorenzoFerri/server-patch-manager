#include "audit.h"
#include <windows.h>
#include <dsrole.h>

namespace audit {
using std::to_wstring;
using std::wstring;

static void marker(Report& report, REGSAM view, const wchar_t* label, const wchar_t* key) {
    HKEY handle;
    LONG code = RegOpenKeyExW(HKEY_LOCAL_MACHINE, key, 0, KEY_QUERY_VALUE | view, &handle);
    if (code == ERROR_SUCCESS) RegCloseKey(handle);
    else if (code != ERROR_FILE_NOT_FOUND && code != ERROR_PATH_NOT_FOUND) {
        report.error(wstring(label) + L" unknown, Win32 " + to_wstring(code));
        return;
    }
    report.line(wstring(label) + (code == ERROR_SUCCESS ? L" | Yes" : L" | No"));
}

static void drives(Report& report) {
    DWORD mask = GetLogicalDrives();
    if (!mask) report.error(L"Cannot enumerate drives");
    wchar_t root[] = L"A:\\";
    for (; mask; mask >>= 1, ++root[0]) {
        if (!(mask & 1) || GetDriveTypeW(root) != DRIVE_FIXED) continue;
        ULARGE_INTEGER available, total, freeBytes;
        if (GetDiskFreeSpaceExW(root, &available, &total, &freeBytes))
            report.line(wstring(L"Fixed drive | ") + root + L" | free bytes " +
                to_wstring(freeBytes.QuadPart) + L" | capacity bytes " + to_wstring(total.QuadPart));
        else report.error(wstring(L"Cannot read drive ") + root);
    }
}

bool readSystem(Report& report) {
    wchar_t name[MAX_COMPUTERNAME_LENGTH + 1];
    DWORD size = MAX_COMPUTERNAME_LENGTH + 1;
    if (GetComputerNameW(name, &size)) report.line(wstring(L"Computer | ") + name);
    else report.error(L"Computer name unavailable");

    // The embedded compatibility manifest opts into each supported version.
    OSVERSIONINFOEXW os = {};
    os.dwOSVersionInfoSize = sizeof(os);
    if (!GetVersionExW(reinterpret_cast<OSVERSIONINFOW*>(&os))) return false;
    report.line(release(os.dwBuildNumber, os.wProductType != VER_NT_WORKSTATION) +
        L" | " + to_wstring(os.dwMajorVersion) + L"." + to_wstring(os.dwMinorVersion) +
        L" | build " + to_wstring(os.dwBuildNumber) + L" | service pack " + to_wstring(os.wServicePackMajor));

    PBYTE data = nullptr;
    DWORD status = DsRoleGetPrimaryDomainInformation(nullptr, DsRolePrimaryDomainInfoBasic, &data);
    if (!status) {
        auto basic = reinterpret_cast<DSROLE_PRIMARY_DOMAIN_INFO_BASIC*>(data);
        report.line(L"Role | " + role(basic->MachineRole));
        DsRoleFreeMemory(data);
    } else report.error(L"Machine role unknown, Win32 " + to_wstring(status));

    SYSTEM_INFO cpu = {};
    GetNativeSystemInfo(&cpu);
    const bool native64 = cpu.wProcessorArchitecture != PROCESSOR_ARCHITECTURE_INTEL;
    REGSAM nativeView = native64 ? KEY_WOW64_64KEY : KEY_WOW64_32KEY;
    report.line(wstring(L"Native architecture | ") + (native64 ? L"64-bit" : L"32-bit") +
        L" | logical processors " + to_wstring(cpu.dwNumberOfProcessors));
    MEMORYSTATUSEX memory = {};
    memory.dwLength = sizeof(memory);
    if (GlobalMemoryStatusEx(&memory)) report.line(L"Physical memory bytes | " + to_wstring(memory.ullTotalPhys));
    else report.error(L"Memory size unavailable");
    report.line(L"Uptime seconds | " + to_wstring(GetTickCount64() / 1000));
    for (auto field : { L"SystemManufacturer", L"SystemProductName" }) {
        wchar_t value[512] = {};
        DWORD bytes = sizeof(value);
        if (RegGetValueW(HKEY_LOCAL_MACHINE, L"HARDWARE\\DESCRIPTION\\System\\BIOS",
                field, RRF_RT_REG_SZ, nullptr, value, &bytes) == ERROR_SUCCESS)
            report.line(wstring(field) + L" | " + value);
        else report.error(wstring(field) + L" unavailable");
    }
    drives(report);
    marker(report, nativeView, L"Servicing restart pending",
        L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Component Based Servicing\\RebootPending");
    marker(report, nativeView, L"Windows Update restart pending",
        L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\WindowsUpdate\\Auto Update\\RebootRequired");
    readInventory(report, native64);
    return true;
}
}
