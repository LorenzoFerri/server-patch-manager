#include "audit.h"
#include <windows.h>
#include <shellapi.h>
#include <cwchar>
#include <cstdint>

namespace {
using namespace audit;
using std::wstring;

// The child publishes the local results before COM calls. A stalled update
// service cannot hold the window open or discard the machine inventory.
struct Buffer {
    volatile LONG length;
    wchar_t text[maxChars];
    void publish(const Report& report) {
        const auto size = report.text.size();
        if (size >= maxChars) return;
        std::wmemcpy(text, report.text.data(), size);
        InterlockedExchange(&length, static_cast<LONG>(size));
    }
};

int worker(const wchar_t* args, bool search) {
    wchar_t* end = nullptr;
    auto value = std::wcstoul(args, &end, 10);
    if (!value || *end) return 1;
    HANDLE map = reinterpret_cast<HANDLE>(static_cast<uintptr_t>(value));
    auto buffer = static_cast<Buffer*>(MapViewOfFile(map, FILE_MAP_WRITE, 0, 0, sizeof(Buffer)));
    CloseHandle(map);
    if (!buffer) return 1;
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOOPENFILEERRORBOX);
    Report report;
    bool ok = readSystem(report);
    if (!ok) report.error(L"Operating system version unavailable");
    buffer->publish(report);
    readUpdates(report, search);
    buffer->publish(report);
    UnmapViewOfFile(buffer);
    return !ok ? 1 : report.errors ? 2 : 0;
}

class Scan {
    HANDLE map = nullptr;
    ULONGLONG deadline = 0;
public:
    HANDLE process = nullptr;
    wstring text;

    bool start(bool search) {
        wchar_t exe[32768];
        DWORD n = GetModuleFileNameW(nullptr, exe, 32768);
        if (!n || n >= 32768) return false;
        SECURITY_ATTRIBUTES attributes = { sizeof(attributes), nullptr, TRUE };
        map = CreateFileMappingW(INVALID_HANDLE_VALUE, &attributes, PAGE_READWRITE, 0, sizeof(Buffer), nullptr);
        if (!map) return false;
        auto cmd = L"\"" + wstring(exe) + L"\" --worker " +
            std::to_wstring(reinterpret_cast<uintptr_t>(map)) + (search ? L" search" : L"");
        STARTUPINFOW info = {};
        info.cb = sizeof(info);
        PROCESS_INFORMATION child = {};
        if (!CreateProcessW(exe, cmd.data(), nullptr, nullptr, TRUE, 0, nullptr, nullptr, &info, &child)) {
            CloseHandle(map);
            map = nullptr;
            return false;
        }
        CloseHandle(child.hThread);
        process = child.hProcess;
        deadline = GetTickCount64() + (search ? 15 * 60000 : 60000);
        return true;
    }

    DWORD remaining() const {
        auto now = GetTickCount64();
        return now < deadline ? static_cast<DWORD>(deadline - now) : 0;
    }

    int finish(DWORD result) {
        DWORD status = 1;
        if (result == WAIT_OBJECT_0) GetExitCodeProcess(process, &status);
        else TerminateProcess(process, 1); // Only this invocation's own inventory worker.
        CloseHandle(process);
        process = nullptr;
        auto view = static_cast<const Buffer*>(MapViewOfFile(map, FILE_MAP_READ, 0, 0, sizeof(Buffer)));
        CloseHandle(map);
        map = nullptr;
        text.clear();
        if (view) {
            const LONG size = view->length;
            if (size > 0 && size < static_cast<LONG>(maxChars)) text.assign(view->text, size);
            UnmapViewOfFile(view);
        }
        if (text.empty()) status = 1;
        if (result == WAIT_TIMEOUT) text += L"[Incomplete] Inventory time limit reached.\r\n";
        else if (status != 0 && status != 2) text += L"[Incomplete] Inventory worker failed.\r\n";
        return status == 0 ? 0 : status == 2 ? 2 : 1;
    }
};

enum { refreshId = 101, searchId, copyId };
Scan scan;
HWND output, refreshButton, updateButton, copyButton, statusLabel;

void display(bool busy, const wchar_t* status) {
    EnableWindow(refreshButton, !busy);
    EnableWindow(updateButton, !busy);
    EnableWindow(copyButton, !busy);
    SetWindowTextW(statusLabel, status);
}

void startScan(bool search) {
    if (scan.process) return;
    if (search && MessageBoxW(output,
        L"Search for visible software updates? This may contact the configured update service "
        L"and refresh local metadata. No packages will be installed.",
        L"Check for missing updates", MB_OKCANCEL | MB_ICONINFORMATION) != IDOK) return;
    if (scan.start(search)) display(true, search ? L"Searching for updates..." : L"Reading inventory...");
    else display(false, L"Worker could not start.");
}

LRESULT CALLBACK procedure(HWND window, UINT message, WPARAM w, LPARAM l) {
    switch (message) {
    case WM_CREATE: {
        const auto control = [window](const wchar_t* type, const wchar_t* label, DWORD style, int id) {
            HWND child = CreateWindowExW(0, type, label, WS_CHILD | WS_VISIBLE | style,
                0, 0, 0, 0, window, reinterpret_cast<HMENU>(static_cast<uintptr_t>(id)),
                GetModuleHandleW(nullptr), nullptr);
            SendMessageW(child, WM_SETFONT, reinterpret_cast<WPARAM>(GetStockObject(DEFAULT_GUI_FONT)), TRUE);
            return child;
        };
        refreshButton = control(L"BUTTON", L"Refresh", WS_TABSTOP, refreshId);
        updateButton = control(L"BUTTON", L"Search updates...", WS_TABSTOP, searchId);
        copyButton = control(L"BUTTON", L"Copy report", WS_TABSTOP, copyId);
        statusLabel = control(L"STATIC", L"", 0, 4);
        output = control(L"EDIT", L"", WS_BORDER | WS_VSCROLL | WS_HSCROLL | ES_MULTILINE |
            ES_READONLY | ES_AUTOHSCROLL | ES_AUTOVSCROLL | WS_TABSTOP, 5);
        if (!output || !refreshButton || !updateButton || !copyButton || !statusLabel) return -1;
        SendMessageW(output, EM_SETLIMITTEXT, maxChars + 256, 0);
        return 0;
    }
    case WM_GETMINMAXINFO:
        reinterpret_cast<MINMAXINFO*>(l)->ptMinTrackSize = { 490, 280 };
        return 0;
    case WM_SIZE:
        if (w != SIZE_MINIMIZED) {
            MoveWindow(refreshButton, 10, 8, 100, 30, TRUE);
            MoveWindow(updateButton, 118, 8, 150, 30, TRUE);
            MoveWindow(copyButton, 276, 8, 112, 30, TRUE);
            MoveWindow(statusLabel, 10, 47, LOWORD(l) - 20, 20, TRUE);
            MoveWindow(output, 10, 70, LOWORD(l) - 20, HIWORD(l) - 80, TRUE);
        }
        return 0;
    case WM_COMMAND:
        if (HIWORD(w) == BN_CLICKED) {
            if (LOWORD(w) == refreshId || LOWORD(w) == searchId) startScan(LOWORD(w) == searchId);
            if (LOWORD(w) == copyId) {
                SendMessageW(output, EM_SETSEL, 0, -1);
                SendMessageW(output, WM_COPY, 0, 0);
            }
        }
        return 0;
    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(window, message, w, l);
}

int gui(HINSTANCE instance, int show) {
    WNDCLASSW wc = {};
    wc.lpfnWndProc = procedure;
    wc.hInstance = instance;
    wc.lpszClassName = L"ServerPatchLegacyAudit";
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.hbrBackground = reinterpret_cast<HBRUSH>(COLOR_BTNFACE + 1);
    if (!RegisterClassW(&wc)) return 1;
    HWND window = CreateWindowW(wc.lpszClassName, L"Server Patch Manager | Read-only inventory",
        WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT, 780, 540, nullptr, nullptr, instance, nullptr);
    if (!window) return 1;
    ShowWindow(window, show);
    startScan(false);
    for (;;) {
        DWORD count = scan.process ? 1 : 0;
        auto ready = MsgWaitForMultipleObjectsEx(count, &scan.process,
            count ? scan.remaining() : INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        if (count && ready != WAIT_OBJECT_0 + count) {
            int status = scan.finish(ready);
            SetWindowTextW(output, scan.text.c_str());
            display(false, status ? L"Incomplete inventory. See report for details." :
                L"Inventory complete. Keep the report private.");
        } else if (ready == WAIT_FAILED) return 1;
        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            if (msg.message == WM_QUIT) {
                if (scan.process) scan.finish(WAIT_FAILED);
                return 0;
            }
            if (!IsDialogMessageW(window, &msg)) {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
    }
}
}

// Use Windows tokenization for quoted shortcuts, PowerShell and worker launches.
static int dispatch(HINSTANCE instance, int show, int count, LPWSTR* args) {
    if (count == 1) return gui(instance, show);
    if (count == 2 && !std::wcscmp(args[1], L"--self-test")) return selfTest() ? 0 : 1;
    if ((count == 3 || (count == 4 && !std::wcscmp(args[3], L"search"))) &&
        !std::wcscmp(args[1], L"--worker"))
        return worker(args[2], count == 4);
    if (count == 2 && !std::wcscmp(args[1], L"--probe")) {
        if (!scan.start(false)) return 1;
        // Optional Windows components may be disabled on the probe host.
        return scan.finish(WaitForSingleObject(scan.process, scan.remaining())) == 1 ? 1 : 0;
    }
    return 64;
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, LPWSTR, int show) {
    int count = 0;
    LPWSTR* args = CommandLineToArgvW(GetCommandLineW(), &count);
    if (!args) return 1;
    const int result = dispatch(instance, show, count, args);
    LocalFree(args);
    return result;
}
