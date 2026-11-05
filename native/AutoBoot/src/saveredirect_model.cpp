#include "saveredirect_model.h"

#include <cwctype>

namespace autoboot {
namespace saveredirect {
namespace {

bool EndsWith(const std::wstring& s, const std::wstring& tail) {
    return s.size() >= tail.size() && s.compare(s.size() - tail.size(), tail.size(), tail) == 0;
}

std::wstring Trim(const std::wstring& s) {
    size_t a = 0, b = s.size();
    while (a < b && iswspace(s[a])) ++a;
    while (b > a && iswspace(s[b - 1])) --b;
    return s.substr(a, b - a);
}

}  // namespace

std::wstring Normalize(const std::wstring& path) {
    std::wstring s = path;
    for (auto& c : s) c = c == L'/' ? L'\\' : static_cast<wchar_t>(towlower(c));
    while (s.size() > 1 && s.back() == L'\\') s.pop_back();
    return s;
}

std::vector<std::wstring> SplitList(const std::wstring& s) {
    std::vector<std::wstring> out;
    size_t start = 0;
    for (size_t i = 0; i <= s.size(); ++i) {
        if (i == s.size() || s[i] == L',' || s[i] == L';') {
            std::wstring item = Trim(s.substr(start, i - start));
            if (!item.empty()) out.push_back(Normalize(item));
            start = i + 1;
        }
    }
    return out;
}

bool IsSaveLike(const std::wstring& p) {
    size_t slash = p.find_last_of(L'\\');
    std::wstring name = slash == std::wstring::npos ? p : p.substr(slash + 1);
    if (EndsWith(name, L".sl2") || name.find(L".sl2.") != std::wstring::npos) return true;
    if (!EndsWith(name, L".bak")) return false;
    for (const wchar_t* folder : {L"\\darksoulsiii\\", L"\\darksoulsii\\", L"\\nbgi\\dark souls remastered\\"})
        if (p.find(folder) != std::wstring::npos) return true;
    return false;
}

Decision Decide(const Rule& rule, const std::wstring& path) {
    std::wstring p = Normalize(path);
    size_t slash = p.find_last_of(L'\\');
    std::wstring name = slash == std::wstring::npos ? p : p.substr(slash + 1);
    for (const auto& m : rule.matches) {
        if (!m.empty() && name.compare(0, m.size(), m) == 0)
            return {Verdict::Rewrite, rule.target + path.substr(path.size() - (name.size() - m.size()))};
    }
    for (const auto& dir : rule.allow)
        if (!dir.empty() && p.size() > dir.size() && p.compare(0, dir.size(), dir) == 0 && p[dir.size()] == L'\\')
            return {};
    // A search pattern (FindFirstFile "...\*.sl2") lists files; it opens none of them.
    if (p.find_first_of(L"*?") != std::wstring::npos) return {};
    if (!IsSaveLike(p)) return {};
    return {rule.required ? Verdict::Refuse : Verdict::PassLogged, {}};
}

}  // namespace saveredirect
}  // namespace autoboot
