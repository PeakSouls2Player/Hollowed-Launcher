#pragma once

#include <string>
#include <vector>

namespace autoboot {
namespace saveredirect {

// What the [save] section asks for (saveredirect.h), parsed. Pure: no Windows calls, so test/saveredirect_test.cpp
// checks every decision offline.
struct Rule {
    std::vector<std::wstring> matches;  // save file names, lower case; a path whose file name starts with one is rewritten
    std::wstring target;                // the file the game gets instead (as written in the ini)
    std::vector<std::wstring> allow;    // folders (lower case, '\' separators, no trailing '\') a save file may be opened
                                        // in as it is: the target's own folder, plus [save] allow
    bool required = false;              // [save] required = 1: any other save file is refused and the game closed
};

enum class Verdict { Pass, Rewrite, Refuse, PassLogged };

struct Decision {
    Verdict verdict = Verdict::Pass;
    std::wstring path;  // Rewrite: the path the game gets instead
};

// "a,b; c" -> {"a", "b", "c"} (trimmed, lower case, empty entries dropped).
std::vector<std::wstring> SplitList(const std::wstring& s);

// Lower case, '/' -> '\', no trailing '\'.
std::wstring Normalize(const std::wstring& path);

// A file that can hold a Dark Souls save: any *.sl2, any *.sl2.<suffix> (DS30000.sl2.bak, .tmp), and any *.bak in a
// game's save folder (DarkSoulsIII, DarkSoulsII, NBGI\DARK SOULS REMASTERED). Takes a Normalize()d path.
bool IsSaveLike(const std::wstring& normalized);

// The rule for one path the game opens, probes, renames, copies or deletes:
//   Rewrite     its file name starts with a match name (DRAKS0005.sl2, DRAKS0005.sl2.bak -> target, target + ".bak");
//   Pass        inside an allowed folder (the copy's own), a wildcard search, or not a save file;
//   Refuse      any other save file when required (the game must not reach a save the test did not choose);
//   PassLogged  the same without required: let through, and logged once ("open (not redirected)").
Decision Decide(const Rule& rule, const std::wstring& path);

}  // namespace saveredirect
}  // namespace autoboot
