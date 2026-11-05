// Offline checks of the [save] redirect's rule (src/saveredirect_model.h): what is rewritten, what is let through and
// what is refused. No game, no file is opened.
// Build (llvm-mingw): x86_64-w64-mingw32-g++ -std=c++17 -static -O2 -Isrc test/saveredirect_test.cpp src/saveredirect_model.cpp -o srt.exe
#include <cstdio>
#include <string>

#include "saveredirect_model.h"

using namespace autoboot::saveredirect;

static int g_fail = 0, g_pass = 0;

static const char* Name(Verdict v) {
    switch (v) {
        case Verdict::Pass: return "Pass";
        case Verdict::Rewrite: return "Rewrite";
        case Verdict::Refuse: return "Refuse";
        default: return "PassLogged";
    }
}

static void Expect(const char* what, const Rule& rule, const std::wstring& path, Verdict want, const std::wstring& to = L"") {
    Decision d = Decide(rule, path);
    bool ok = d.verdict == want && (to.empty() || d.path == to);
    (ok ? g_pass : g_fail)++;
    std::printf("%s  %s: %s%s%ls\n", ok ? "PASS" : "FAIL", what, Name(d.verdict), d.path.empty() ? "" : " -> ", d.path.c_str());
}

int main() {
    const std::wstring live3 = L"C:\\Users\\player\\AppData\\Roaming/DarkSoulsIII/0110000100bc614e\\";
    const std::wstring live2 = L"C:\\Users\\player\\AppData\\Roaming\\DarkSoulsII\\0110000100bc614e\\";
    const std::wstring liveR = L"C:\\Users\\player\\OneDrive\\Documents\\NBGI\\DARK SOULS REMASTERED\\12345678\\";
    const std::wstring copy = L"C:\\Modding\\scratch\\run\\saves\\ds3\\BonfireCollection.sl2";

    Rule r;
    r.matches = SplitList(L"BonfireCollection.sl2");
    r.target = copy;
    r.allow = {Normalize(L"C:\\Modding\\scratch\\run\\saves\\ds3")};
    r.required = true;

    // matched: the chosen save (and its .bak) goes to the copy
    Expect("matched open", r, live3 + L"BonfireCollection.sl2", Verdict::Rewrite, copy);
    Expect("matched .bak", r, live3 + L"BonfireCollection.sl2.bak", Verdict::Rewrite, copy + L".bak");
    Expect("matched, other case", r, live3 + L"BONFIRECOLLECTION.SL2", Verdict::Rewrite, copy);
    // the 2026-11-05 incident: me3's savefile named BonfireCollection-master.sl2, the match did not cover it
    Expect("unmatched read (the -master incident)", r, live3 + L"BonfireCollection-master.sl2", Verdict::Refuse);
    Expect("unmatched write (Classic's DS30000)", r, live3 + L"DS30000.sl2", Verdict::Refuse);
    Expect("unmatched .sl2.bak", r, live3 + L"DS30000.sl2.bak", Verdict::Refuse);
    Expect("unmatched .bak in a save folder", r, live3 + L"backup.bak", Verdict::Refuse);
    Expect("unmatched DS2 save", r, live2 + L"DS2SOFS0000.sl2", Verdict::Refuse);
    Expect("unmatched DSR save", r, liveR + L"DRAKS0005.sl2", Verdict::Refuse);
    Expect("an .sl2 anywhere", r, L"D:\\elsewhere\\x.sl2", Verdict::Refuse);
    Expect("seeding the copy from DS30000 (source refused)", r, live3 + L"DS30000.sl2", Verdict::Refuse);
    // allowed as they are
    Expect("the copy itself", r, copy, Verdict::Rewrite, copy);
    Expect("another file in the copy's folder", r, L"C:\\Modding\\scratch\\run\\saves\\ds3\\Fresh.sl2", Verdict::Pass);
    Expect("a folder that only starts like the copy's", r, L"C:\\Modding\\scratch\\run\\saves\\ds3x\\a.sl2", Verdict::Refuse);
    Expect("a search pattern", r, live3 + L"*.sl2", Verdict::Pass);
    Expect("a .bak outside the save folders", r, L"C:\\Games\\DARK SOULS III\\Game\\data.bak", Verdict::Pass);
    Expect("not a save", r, live3 + L"GraphicsConfig.xml", Verdict::Pass);
    Expect("the game's own files", r, L"C:\\Games\\DARK SOULS III\\Game\\Data1.bdt", Verdict::Pass);

    // a list of names, and an extra allowed folder
    Rule list = r;
    list.matches = SplitList(L"BonfireCollection.sl2, BonfireCollection-master.sl2; DS30000.sl2");
    list.allow.push_back(Normalize(L"C:\\Modding\\scratch\\kits\\"));
    Expect("list: -master matched", list, live3 + L"BonfireCollection-master.sl2", Verdict::Rewrite, copy);
    Expect("list: DS30000 matched", list, live3 + L"DS30000.sl2", Verdict::Rewrite, copy);
    Expect("allow folder", list, L"C:\\Modding\\scratch\\kits\\kit.sl2", Verdict::Pass);
    Expect("list: an unlisted save still refused", list, live3 + L"Other.sl2", Verdict::Refuse);

    // required = 0: normal play unchanged (let through, logged)
    Rule loose = r;
    loose.required = false;
    Expect("not required: unmatched read let through, logged", loose, live3 + L"BonfireCollection-master.sl2", Verdict::PassLogged);
    Expect("not required: matched still rewritten", loose, live3 + L"BonfireCollection.sl2", Verdict::Rewrite, copy);

    std::printf("RESULT: %d passed, %d failed\n", g_pass, g_fail);
    return g_fail == 0 ? 0 : 1;
}
