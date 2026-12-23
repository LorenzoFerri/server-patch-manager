#include "audit.h"

namespace audit {

void Report::line(const std::wstring& value) {
    if (truncated) return;
    if (value.size() + text.size() > maxChars - 64) {
        text += L"[Incomplete] Report size limit reached.\r\n";
        truncated = true;
        ++errors;
        return;
    }
    // Keep external registry strings and localized update titles on one line each.
    for (wchar_t c : value) text += c < L' ' ? L' ' : c;
    text += L"\r\n";
}

void Report::error(const std::wstring& message) {
    ++errors;
    line(L"[Incomplete] " + message);
}

std::wstring release(unsigned build, bool server) {
    if (!server) return L"Windows workstation";
    switch (build) {
    case 6001: return L"Windows Server 2008";
    case 6002: case 6003: return L"Windows Server 2008 SP2";
    case 7600: return L"Windows Server 2008 R2";
    case 7601: return L"Windows Server 2008 R2 SP1";
    case 9200: return L"Windows Server 2012";
    case 9600: return L"Windows Server 2012 R2";
    case 14393: return L"Windows Server 2016";
    case 17763: return L"Windows Server 2019";
    case 20348: return L"Windows Server 2022";
    case 26100: return L"Windows Server 2025";
    default: return L"Windows Server";
    }
}

// DSROLE_MACHINE_ROLE values are stable across display languages.
std::wstring role(unsigned id) {
    switch (id) {
    case 0: return L"Standalone workstation";
    case 1: return L"Member workstation";
    case 2: return L"Standalone server";
    case 3: return L"Member server";
    case 4: return L"Backup domain controller";
    case 5: return L"Primary domain controller";
    default: return L"Unknown role";
    }
}

bool selfTest() {
    const struct { unsigned build; const wchar_t* name; } cases[] = {
        {6002, L"Windows Server 2008 SP2"}, {6003, L"Windows Server 2008 SP2"},
        {7601, L"Windows Server 2008 R2 SP1"}, {9200, L"Windows Server 2012"},
        {9600, L"Windows Server 2012 R2"}, {14393, L"Windows Server 2016"},
        {17763, L"Windows Server 2019"}, {20348, L"Windows Server 2022"},
        {26100, L"Windows Server 2025"}, {99999, L"Windows Server"}
    };
    for (const auto& test : cases) {
        if (release(test.build, true) != test.name ||
            release(test.build, false) != L"Windows workstation") return false;
    }
    if (role(2) != L"Standalone server" || role(3) != L"Member server" ||
        role(5) != L"Primary domain controller" || role(6) != L"Unknown role") return false;

    Report report;
    report.line(L"\u670d\u52a1\r\nA");
    report.error(L"Unavailable");
    if (report.text != L"\u670d\u52a1  A\r\n[Incomplete] Unavailable\r\n" || report.errors != 1)
        return false;
    report.line(std::wstring(maxChars, L'x'));
    return report.truncated && report.errors == 2 && report.text.size() < maxChars;
}

}
