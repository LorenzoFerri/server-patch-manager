#pragma once

#include <string>

namespace audit {

constexpr unsigned maxChars = 2 * 1024 * 1024;

struct Report {
    std::wstring text;
    unsigned errors = 0;
    bool truncated = false;

    void line(const std::wstring& value);
    void error(const std::wstring& message);
};

std::wstring release(unsigned build, bool server);
std::wstring role(unsigned id);
bool selfTest();

bool readSystem(Report& report);
void readInventory(Report& report, bool native64);
void readUpdates(Report& report, bool search);

}
