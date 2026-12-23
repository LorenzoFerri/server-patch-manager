#include "audit.h"
#include <windows.h>
#include <winsvc.h>
#include <cstring>
#include <string>
#include <vector>

namespace audit {
namespace {
using std::wstring;

void failure(Report& report, const wstring& context, DWORD code) {
    report.error(context + L" (Win32 " + std::to_wstring(code) + L")");
}

struct ServiceManager {
    SC_HANDLE handle = OpenSCManagerW(nullptr, nullptr, SC_MANAGER_ENUMERATE_SERVICE);
    ServiceManager() = default;
    ServiceManager(const ServiceManager&) = delete;
    ServiceManager& operator=(const ServiceManager&) = delete;
    ~ServiceManager() { if (handle) CloseServiceHandle(handle); }
};

void runningServices(Report& report) {
    ServiceManager manager;
    if (!manager.handle) {
        const DWORD code = GetLastError();
        failure(report, L"OpenSCManager", code);
        return;
    }

    constexpr DWORD pageSize = 256 * 1024;
    std::vector<BYTE> page(pageSize);
    DWORD resume = 0;
    while (!report.truncated) {
        DWORD needed = 0, count = 0;
        const BOOL done = EnumServicesStatusExW(manager.handle, SC_ENUM_PROCESS_INFO, SERVICE_WIN32,
            SERVICE_ACTIVE, page.data(), pageSize, &needed, &count, &resume, nullptr);
        const DWORD code = done ? ERROR_SUCCESS : GetLastError();
        if (!done && (code != ERROR_MORE_DATA || count == 0)) {
            failure(report, L"EnumServicesStatusEx", code);
            return;
        }
        // SERVICE_ACTIVE also includes pending and paused services.
        const auto* entries = reinterpret_cast<const ENUM_SERVICE_STATUS_PROCESSW*>(page.data());
        for (DWORD i = 0; i < count; ++i) {
            if (entries[i].ServiceStatusProcess.dwCurrentState == SERVICE_RUNNING)
                report.line(wstring(L"RunningService | ") + entries[i].lpServiceName);
        }
        if (done) return;
    }
}

struct RegistryKey {
    HKEY handle = nullptr;
    RegistryKey() = default;
    RegistryKey(const RegistryKey&) = delete;
    RegistryKey& operator=(const RegistryKey&) = delete;
    ~RegistryKey() { if (handle) RegCloseKey(handle); }
};

wstring field(Report& report, HKEY entry, const wstring& context, const wchar_t* name) {
    wchar_t data[32768];
    DWORD type = 0, size = sizeof(data);
    const DWORD flags = RRF_NOEXPAND | RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ | RRF_RT_REG_DWORD;
    const LSTATUS code = RegGetValueW(entry, nullptr, name, flags, &type, data, &size);
    if (code == ERROR_FILE_NOT_FOUND) return {};
    if (code != ERROR_SUCCESS || size % sizeof(wchar_t) != 0 || (type == REG_DWORD && size != sizeof(DWORD))) {
        failure(report, context + L" | " + name, code == ERROR_SUCCESS ? ERROR_INVALID_DATA : code);
        return {};
    }
    if (type == REG_DWORD) {
        DWORD value = 0;
        std::memcpy(&value, data, sizeof(value));
        return std::to_wstring(value);
    }
    const auto count = size / sizeof(wchar_t);
    return wstring(data, count && data[count - 1] == L'\0' ? count - 1 : count);
}

void applications(Report& report, HKEY hive, REGSAM view, const wstring& scope) {
    constexpr auto path = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall";
    RegistryKey root;
    LSTATUS code = RegOpenKeyExW(hive, path, 0, KEY_ENUMERATE_SUB_KEYS | view, &root.handle);
    if (code == ERROR_FILE_NOT_FOUND) return;
    if (code != ERROR_SUCCESS) {
        failure(report, scope + L" uninstall registry", code);
        return;
    }
    for (DWORD index = 0; !report.truncated; ++index) {
        wchar_t name[256];
        DWORD length = 256;
        code = RegEnumKeyExW(root.handle, index, name, &length, nullptr, nullptr, nullptr, nullptr);
        if (code == ERROR_NO_MORE_ITEMS) return;
        if (code != ERROR_SUCCESS) {
            failure(report, scope + L" RegEnumKeyEx", code);
            return;
        }
        const auto context = scope + L" | " + name;
        RegistryKey key;
        code = RegOpenKeyExW(root.handle, name, 0, KEY_QUERY_VALUE | view, &key.handle);
        if (code != ERROR_SUCCESS) {
            failure(report, context, code);
            continue;
        }
        const auto read = [&](const wchar_t* value) { return field(report, key.handle, context, value); };
        if (read(L"SystemComponent") == L"1") continue;
        const auto label = read(L"DisplayName");
        if (!label.empty())
            report.line(L"Application | " + context + L" | " + label + L" | " +
                read(L"DisplayVersion") + L" | " + read(L"Publisher"));
    }
}
}  // namespace

void readInventory(Report& report, bool native64) {
    runningServices(report);
    if (native64) applications(report, HKEY_LOCAL_MACHINE, KEY_WOW64_64KEY, L"Machine64");
    applications(report, HKEY_LOCAL_MACHINE, KEY_WOW64_32KEY, L"Machine32");
    // The current user's uninstall branch is shared across both registry views.
    applications(report, HKEY_CURRENT_USER, 0, L"CurrentUser");
}
}  // namespace audit
