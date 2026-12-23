#include "audit.h"
#include <windows.h>
#include <oleauto.h>
#include <wuapi.h>
#include <cwchar>
#include <string>

namespace audit {
namespace {

void check(HRESULT status) {
    if (FAILED(status)) throw status;
}

void failure(Report& report, const std::wstring& section, HRESULT status) {
    wchar_t code[11]{};
    std::swprintf(code, 11, L"0x%08X", static_cast<unsigned>(status));
    report.error(section + L" unavailable (" + code + L")");
}

// Each interface and BSTR is received once from a WUA out parameter.
template<class T>
struct Interface {
    T* value = nullptr;
    Interface() = default;
    Interface(const Interface&) = delete;
    Interface& operator=(const Interface&) = delete;
    ~Interface() { if (value) value->Release(); }
    T* operator->() const {
        if (!value) throw E_POINTER;
        return value;
    }
};

struct Text {
    BSTR value = nullptr;
    Text() = default;
    Text(const Text&) = delete;
    Text& operator=(const Text&) = delete;
    ~Text() { SysFreeString(value); }
    std::wstring str() const { return std::wstring(value ? value : L"", SysStringLen(value)); }
};

std::wstring describe(IUpdateCollection* updates, LONG index) {
    Interface<IUpdate> update;
    Interface<IUpdateIdentity> identity;
    Interface<IStringCollection> articles;
    Text id, title;
    LONG revision = 0, count = 0;
    check(updates->get_Item(index, &update.value));
    check(update->get_Identity(&identity.value));
    check(identity->get_UpdateID(&id.value));
    check(identity->get_RevisionNumber(&revision));
    check(update->get_Title(&title.value));
    check(update->get_KBArticleIDs(&articles.value));
    check(articles->get_Count(&count));
    std::wstring references;
    for (LONG i = 0; i < count; ++i) {
        Text article;
        check(articles->get_Item(i, &article.value));
        if (i) references += L", ";
        references += L"KB" + article.str();
    }
    return L"OfferedUpdate | " + id.str() + L" | Revision=" + std::to_wstring(revision)
        + L" | " + references + L" | " + title.str();
}

void searchOffers(Report& report) {
    Interface<IUpdateSession> session;
    Interface<IUpdateSearcher> searcher;
    Interface<ISearchResult> result;
    Interface<IUpdateCollection> updates;
    check(CoCreateInstance(__uuidof(UpdateSession), nullptr, CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(&session.value)));
    check(session->CreateUpdateSearcher(&searcher.value));
    check(searcher->put_CanAutomaticallyUpgradeService(VARIANT_FALSE));
    Text criteria;
    criteria.value = SysAllocString(L"Type='Software' and IsHidden=0 and IsInstalled=0");
    if (!criteria.value) throw E_OUTOFMEMORY;
    check(searcher->Search(criteria.value, &result.value));
    OperationResultCode code{};
    LONG count = 0;
    check(result->get_ResultCode(&code));
    check(result->get_Updates(&updates.value));
    check(updates->get_Count(&count));
    report.line(L"SearchResult | Code=" + std::to_wstring(static_cast<int>(code))
        + L" | Count=" + std::to_wstring(count));
    if (code != orcSucceeded) {
        report.error(L"Windows Update returned an incomplete search.");
        return;
    }
    constexpr LONG limit = 2000;
    if (count > limit) report.error(L"Only the first 2000 Windows Update offers are listed.");
    for (LONG i = 0; i < count && i < limit && !report.truncated; ++i) {
        try { report.line(describe(updates.value, i)); }
        catch (HRESULT status) { failure(report, L"Update " + std::to_wstring(i + 1), status); }
    }
}

} // namespace

void readUpdates(Report& report, bool search) {
    const HRESULT initialized = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(initialized)) {
        failure(report, L"Windows Update COM initialization", initialized);
        return;
    }
    struct Apartment { ~Apartment() { CoUninitialize(); } } apartment;
    try {
        Interface<ISystemInformation> system;
        check(CoCreateInstance(__uuidof(SystemInformation), nullptr, CLSCTX_INPROC_SERVER,
            IID_PPV_ARGS(&system.value)));
        VARIANT_BOOL pending = VARIANT_FALSE;
        check(system->get_RebootRequired(&pending));
        report.line(pending ? L"UpdateAgentRestart | Required=yes"
                            : L"UpdateAgentRestart | Required=no");
    }
    catch (HRESULT status) { failure(report, L"Windows Update restart state", status); }

    if (search) {
        try { searchOffers(report); }
        catch (HRESULT status) { failure(report, L"Windows Update search", status); }
    }
}

} // namespace audit
