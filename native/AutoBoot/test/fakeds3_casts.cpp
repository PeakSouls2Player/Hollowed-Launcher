// Offline test for dscboot's DS3 casts per spell, built as DarkSoulsIII.exe and run under Wine or Windows.
// It plants the WorldChrMan, GameDataMan and Loading patterns, a player data module (HP/FP), a
// PlayerGameData with attributes and an attunement block, then plays a script: cast until the
// spell is out, switch spells, rest, die. Exit code 0 = every check passed.
// Built under any name (e.g. fakeds3_casts.exe): its dscboot.ini says [selftest] fake_game = ds3, so it never shows up as a
// running DarkSoulsIII.exe to the other threads' one-game checks.
// Arguments (any order):
//   selftest   also turn on [casts] self_test; the fake starts on its loading card (loading flag on) and the
//              self-test must wait for it (casts-test4, 2026-11-03), then report without sending input (no window).
//   twocopies  a stale second copy of the block (identical, never changes) sits next to the live one: FP is left
//              alone until the live copy's selected record changes, then only the live copy counts.
//   stuck      with twocopies + selftest: nothing ever changes, so the self-test reports "block not resolved".
//   inputs     the self-test's real presses against a fake game window; with "overwrite", "padonly", "nopad" or
//              "weaponwrite" (switches never reach the game, as in fx-test1; self_test_weapon_write=1 writes the
//              active left slot in PlayerGameData+0x2BC, the left hand holds Shield / Flame / Talisman).
#include <windows.h>
#include <xinput.h>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string_view>

#include "selftest.h"  // header-only key records (build with -I src)

static uintptr_t g_worldChrMan = 0, g_gameDataMan = 0;
static uint8_t g_wcm[0x100], g_playerIns[0x2000], g_bag[0x40], g_data[0x200];
static uint8_t g_gdm[0x40], g_pgd[0x3000];
static uint8_t g_loading[16];  // int32 loading flag: dscboot reads it one byte before the address the pattern resolves to
static volatile int32_t g_realMax = 93;  // DS3 keeps its own max FP and puts it back (casts-test5); the fake does so every ms
static volatile LONG g_overMax = 0;      // moments seen with FP above max FP (must stay 0)

static uint8_t g_code[] = {
    // WorldChrMan: 48 8b 0d rel32 | 45 33 c0 48 8d 55 e7 e8 rel32 0f 2f 73 70 72 0d f3 x8 0f 11 43 70
    0x48, 0x8b, 0x0d, 0, 0, 0, 0, 0x45, 0x33, 0xc0, 0x48, 0x8d, 0x55, 0xe7, 0xe8, 1, 2, 3, 4,
    0x0f, 0x2f, 0x73, 0x70, 0x72, 0x0d, 0xf3, 9, 9, 9, 9, 9, 9, 9, 9, 0x0f, 0x11, 0x43, 0x70,
    0xcc, 0xcc,
    // GameDataMan (offset 40): 48 8b 05 rel32 48 85 c0 xx xx 48 8b 40 xx c3
    0x48, 0x8b, 0x05, 0, 0, 0, 0, 0x48, 0x85, 0xc0, 0x74, 0x05, 0x48, 0x8b, 0x40, 0x10, 0xc3,
    // Loading (offset 57): c6 05 rel32 imm8 | e8 rel32 84 c0 0f 94 c0 e9
    0xc6, 0x05, 0, 0, 0, 0, 0x00, 0xe8, 1, 2, 3, 4, 0x84, 0xc0, 0x0f, 0x94, 0xc0, 0xe9, 0xcc,
};

// A rip-relative operand: rel32 at code[at + relAt], relative to the end of the instruction (at + len).
static void SetRel(int at, const void* target, int relAt = 3, int len = 7) {
    int32_t rel = (int32_t)((intptr_t)target - (intptr_t)(g_code + at + len));
    memcpy(g_code + at + relAt, &rel, 4);
}

template <class T> static void Put(uint8_t* base, int off, T v) { memcpy(base + off, &v, sizeof(v)); }
template <class T> static T Get(uint8_t* base, int off) { T v; memcpy(&v, base + off, sizeof(v)); return v; }

static int32_t Fp() { return Get<int32_t>(g_data, 0xE4); }
static int32_t MaxFp() { return Get<int32_t>(g_data, 0xE8); }
static void SetFp(int32_t v) { Put<int32_t>(g_data, 0xE4, v); }

// The game's own rule: a spell needs FP >= its cost and spends it.
static bool Cast(int cost) {
    int32_t fp = Fp();
    if (fp < cost) return false;
    SetFp(fp - cost);
    return true;
}

// DS3 recomputes max FP from its own data: any max written by dscboot is put back. A second watcher counts FP above max.
static DWORD WINAPI GameMaxFp(LPVOID) {
    for (;;) {
        Put<int32_t>(g_data, 0xE8, g_realMax);
        if (Fp() > MaxFp()) InterlockedIncrement(&g_overMax);
        Sleep(1);
    }
}

static int g_failed = 0;
static void Check(bool ok, const char* what) {
    printf("%s %s\n", ok ? "PASS" : "FAIL", what);
    if (!ok) g_failed++;
}

static bool HasArg(int argc, char** argv, const char* a) {
    for (int i = 1; i < argc; i++)
        if (strcmp(argv[i], a) == 0) return true;
    return false;
}

// The self-test report (written once the self-test finishes), or "" before.
static std::string_view ReadReport(char* buf, size_t size) {
    buf[0] = 0;
    if (FILE* r = fopen("selftest\\casts-report.txt", "rb")) {
        size_t n = fread(buf, 1, size - 1, r);
        buf[n] = 0;
        fclose(r);
    }
    return buf;
}


// ---- "inputs": the self-test's real presses against a fake game window (casts-test6) --------------------------
// Attuned: Soul Arrow (sorcery), Heal (miracle), Fireball (pyromancy). Right-hand weapons: Sorcerer's Staff, Pyromancy
// Flame, Talisman (staff in hand). The window plays DS3's keyboard rules as DirectInput sees them: only an EXTENDED Up
// arrow switches spell (a plain one is numpad 8), an extended Right arrow switches the right-hand weapon, J (the
// right-hand attack in this fake) casts when the weapon fits the spell's school and FP >= cost, K (left hand: a
// shield) does nothing. "overwrite": the game keeps its own selected record and puts it back over any write.
static const int kB = 0x1240;
static volatile LONG g_sel = 0, g_weapon = 0, g_upExt = 0, g_upPlain = 0, g_rightExt = 0, g_castsDone = 0;
static const uint32_t kSpells[3] = {1300000, 3500000, 2400000};
static const int kCost[3] = {7, 45, 10}, kSchool[3] = {0, 1, 2};  // spell school: 0 sorcery, 1 miracle, 2 pyromancy
static const int kWeaponSchool[3] = {0, 2, 1};                    // Staff, Flame, Talisman
static bool g_overwrite = false, g_padOnly = false, g_noPad = false, g_weaponWrite = false, g_bySchool = false;
static const int kLeftSchool[3] = {-1, 2, 1};  // "weaponwrite": Shield, Flame, Talisman in the left hand
static const int kRightWepSlot = 0x2C0, kLeftWepSlot = 0x2BC;  // PlayerGameData ChrAsm active slots (TGA table)
// The right-hand weapon in hand: the fake's own switch state, or (weaponwrite) PlayerGameData's active slot.
static int RightWeapon() { return g_weaponWrite ? Get<int32_t>(g_pgd, kRightWepSlot) % 3 : g_weapon; }
static volatile LONG g_padRight = 0;
// The fake polls XInput pad 0 like DS3 (unless "nopad"): dscboot's fake pad (hooked XInputGetState) reaches it.
typedef DWORD(WINAPI* XGetStateFn)(DWORD, XINPUT_STATE*);
static XGetStateFn g_xget = nullptr;
static WORD g_lastPad = 0;
static void PollPad() {
    XINPUT_STATE s{};
    if (!g_xget || g_xget(0, &s) != ERROR_SUCCESS) return;
    WORD b = s.Gamepad.wButtons;
    if ((b & XINPUT_GAMEPAD_DPAD_RIGHT) && !(g_lastPad & XINPUT_GAMEPAD_DPAD_RIGHT)) {
        InterlockedIncrement(&g_padRight);
        if (!g_weaponWrite) g_weapon = (g_weapon + 1) % 3;
    }
    g_lastPad = b;
}

static LRESULT CALLBACK FakeWnd(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_KEYDOWN) {
        bool ext = (l & (1 << 24)) != 0;
        if (w == VK_UP) {
            if (ext) { InterlockedIncrement(&g_upExt); g_sel = (g_sel + 1) % 3; Put<int32_t>(g_pgd, kB + 14 * 8, g_sel); }
            else InterlockedIncrement(&g_upPlain);
        } else if (w == VK_RIGHT && ext && !g_padOnly) {
            InterlockedIncrement(&g_rightExt);
            if (!g_weaponWrite) g_weapon = (g_weapon + 1) % 3;
        } else if (w == 'J') {
            int s = Get<int32_t>(g_pgd, kB + 14 * 8);
            if (s >= 0 && s < 3 && kWeaponSchool[RightWeapon()] == kSchool[s] && Cast(kCost[s])) InterlockedIncrement(&g_castsDone);
        } else if (w == 'K' && g_weaponWrite) {
            int s = Get<int32_t>(g_pgd, kB + 14 * 8), l = Get<int32_t>(g_pgd, kLeftWepSlot) % 3;
            if (s >= 0 && s < 3 && kLeftSchool[l] == kSchool[s] && Cast(kCost[s])) InterlockedIncrement(&g_castsDone);
        }
        return 0;
    }
    if (m == WM_CLOSE) { DestroyWindow(h); return 0; }
    return DefWindowProcW(h, m, w, l);
}

static DWORD WINAPI KeepSelection(LPVOID) {  // "overwrite": the game's own selected record wins over any write
    for (;;) { Put<int32_t>(g_pgd, kB + 14 * 8, g_sel); Sleep(1); }
}

static int RunInputs() {
    for (int k = 0; k < 14; k++) { Put<uint32_t>(g_pgd, kB + 8 * k, 0xFFFFFFFF); Put<uint32_t>(g_pgd, kB + 8 * k + 4, 0); }
    for (int k = 0; k < 3; k++) Put<uint32_t>(g_pgd, kB + 8 * k, kSpells[k]);
    Put<int32_t>(g_pgd, kB + 14 * 8, 0);
    FILE* t = fopen("dscboot-casts.tsv", "wb");
    if (g_bySchool)  // the 5th column: Magic ezStateBehaviorType
        fprintf(t, "# id\tcasts\tfp\tname\tschool\n1300000\t30\t7\tSoul Arrow\t0\n3500000\t5\t45\tHeal\t1\n2400000\t8\t10\tFireball\t2\n");
    else fprintf(t, "# id\tcasts\tfp\tname\n1300000\t30\t7\tSoul Arrow\n3500000\t5\t45\tHeal\n2400000\t8\t10\tFireball\n");
    fclose(t);
    FILE* ini = fopen("dscboot.ini", "wb");
    // byschool: the fake's left hand is Shield / Flame / Talisman (slots 0-2)
    fprintf(ini, "[selftest]\nfake_game=ds3\n[autoboot]\nenabled=0\n[casts]\nenabled=1\nself_test=1\nself_test_cast=j\nself_test_cast_left=k\n%s%s",
            g_weaponWrite && !g_bySchool ? "self_test_weapon_write=1\n" : "",
            g_bySchool ? "self_test_by_school=1\nself_test_left_talisman=2\nself_test_left_flame=1\n" : "");
    fclose(ini);
    Put<int32_t>(g_pgd, kRightWepSlot, 0);
    Put<int32_t>(g_pgd, kLeftWepSlot, 0);
    DeleteFileW(L"selftest\\casts-report.txt");
    WNDCLASSW wc{};
    wc.lpfnWndProc = FakeWnd;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"FakeDs3Casts";
    RegisterClassW(&wc);
    HWND w = CreateWindowExW(0, wc.lpszClassName, L"FAKE DARK SOULS III", WS_OVERLAPPEDWINDOW | WS_VISIBLE, 100, 100, 320, 200,
                             nullptr, nullptr, wc.hInstance, nullptr);
    if (g_overwrite) CloseHandle(CreateThread(nullptr, 0, KeepSelection, nullptr, 0, nullptr));
    if (!g_noPad)  // loaded before dscboot, so its self-test can hook it
        if (HMODULE x = LoadLibraryW(L"xinput1_4.dll")) g_xget = reinterpret_cast<XGetStateFn>(GetProcAddress(x, "XInputGetState"));
    if (!LoadLibraryW(L"dscboot.dll")) { printf("FAKE LoadLibrary failed %lu\n", GetLastError()); return 2; }
    char report[8192];
    ULONGLONG start = GetTickCount64();
    MSG msg;
    while (GetTickCount64() - start < 300000 && ReadReport(report, sizeof(report)).empty()) {
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&msg); DispatchMessageW(&msg); }
        PollPad();
        Sleep(10);
    }
    printf("%s", report);
    if (strstr(report, "foreground no")) {
        printf("FAKE the window did not get the foreground (run from a desktop session); the input checks need it\n");
        Check(strstr(report, "NOTHING TESTED") != nullptr, "inputs: no window in front -> nothing pressed");
    } else if (g_bySchool) {
        char prog[2048] = "";
        if (FILE* p = fopen("selftest\\casts-progress.txt", "rb")) { prog[fread(prog, 1, sizeof(prog) - 1, p)] = 0; fclose(p); }
        int lines = 0;
        for (const char* c = prog; *c; c++) lines += *c == '\n';
        Check(strstr(report, "self_test_by_school on: sorcery right hand, miracle left slot 2, pyromancy left slot 1") != nullptr, "byschool: the option and the slots are reported");
        Check(strstr(report, "slot 0: right hand (sorcery, staff) -> cast") != nullptr, "byschool: Soul Arrow (school 0) cast with the right hand, first try");
        Check(strstr(report, "slot 1: left weapon slot 0 -> 2, holds yes") != nullptr && strstr(report, "slot 1: left hand after setting the left slot to the Talisman -> cast") != nullptr,
              "byschool: Heal (school 1): left slot set to the Talisman (2), cast first try");
        Check(strstr(report, "slot 2: left weapon slot 2 -> 1, holds yes") != nullptr && strstr(report, "slot 2: left hand after setting the left slot to the Flame -> cast") != nullptr,
              "byschool: Fireball (school 2): left slot set to the Flame (1), cast first try");
        Check(g_padRight == 0 && g_rightExt == 0 && strstr(report, "fallback") == nullptr, "byschool: no pad or key switch, no fallback needed");
        Check(g_castsDone == 3, "byschool: 3 casts in the game");
        Check(lines == 3 && strstr(prog, "| 2400000 | Fireball | school 2 | CAST |") != nullptr, "byschool: casts-progress.txt has one line per spell");
        Check(strstr(report, "summary: 3 slots tested, 3 cast and counted -> PASS") != nullptr, "byschool: summary PASS");
    } else if (g_weaponWrite) {
        Check(strstr(report, "self_test_weapon_write on") != nullptr, "weaponwrite: the option is reported");
        Check(strstr(report, "Soul Arrow): casts 30 -> 29") != nullptr, "weaponwrite: Soul Arrow cast with the staff in the right hand");
        Check(strstr(report, "slot 1: left weapon slot 0 -> 1, holds yes") != nullptr && strstr(report, "slot 1: left weapon slot 1 -> 2, holds yes") != nullptr,
              "weaponwrite: Heal: the left slot written twice (Shield -> Flame -> Talisman)");
        Check(strstr(report, "slot 1: left hand after writing the left weapon slot again -> cast") != nullptr, "weaponwrite: Heal cast with the Talisman");
        Check(strstr(report, "slot 2: left hand after writing the left weapon slot again -> cast") != nullptr, "weaponwrite: Fireball cast with the Flame (Talisman -> Shield -> Flame)");
        Check(strstr(report, "right weapon slot") == nullptr && Get<int32_t>(g_pgd, kRightWepSlot) == 0, "weaponwrite: the right slot is never written");
        Check(g_castsDone == 3, "weaponwrite: 3 casts in the game");
        Check(strstr(report, "summary: 3 slots tested, 3 cast and counted -> PASS") != nullptr, "weaponwrite: summary PASS");
    } else {
        Check(strstr(report, g_overwrite ? "selected by the spell-switch key" : "selected by writing the selected record") != nullptr,
              g_overwrite ? "inputs: the game puts the selected record back, so the (extended) spell-switch key selects"
                          : "inputs: a slot is selected by writing the selected record");
        Check(g_upPlain == 0, "inputs: no plain (non-extended) Up arrow was sent");
        Check(!g_overwrite || g_upExt > 0, "inputs: the spell switch was an extended Up arrow");
        Check(strstr(report, "Soul Arrow): casts 30 -> 29") != nullptr, "inputs: Soul Arrow cast with the staff in the right hand");
        const char* second = g_noPad ? "after a second key weapon switch -> cast" : "after a second pad weapon switch -> cast";
        char want[96];
        snprintf(want, sizeof(want), "slot 1: right hand %s", second);
        Check(strstr(report, want) != nullptr, g_noPad ? "inputs: Heal after two keyboard switches (no pad)" : "inputs: Heal needed two pad switches (Staff -> Flame -> Talisman)");
        snprintf(want, sizeof(want), "slot 2: right hand %s", second);
        Check(strstr(report, want) != nullptr, "inputs: Fireball after two more switches (Talisman -> Staff -> Flame)");
        Check(g_noPad ? g_rightExt == 4 && g_padRight == 0 : g_padRight == 4 && g_rightExt == 0, g_noPad ? "inputs: 4 extended Right arrows (the fallback), no pad" : "inputs: 4 pad D-pad Right presses, no keyboard switch needed");
        Check(g_castsDone == 3, "inputs: 3 casts in the game");
        Check(strstr(report, "summary: 3 slots tested, 3 cast and counted -> PASS") != nullptr, "inputs: summary PASS");
    }
    Check(g_overMax == 0, "FP never above the game's max FP");
    printf("FAKE done, %d failed\n", g_failed);
    return g_failed ? 1 : 0;
}

int main(int argc, char** argv) {
    const bool selftest = HasArg(argc, argv, "selftest"), two = HasArg(argc, argv, "twocopies"), stuck = HasArg(argc, argv, "stuck");
    const bool inputs = HasArg(argc, argv, "inputs");
    g_overwrite = HasArg(argc, argv, "overwrite");
    g_padOnly = HasArg(argc, argv, "padonly");
    g_noPad = HasArg(argc, argv, "nopad");
    g_weaponWrite = HasArg(argc, argv, "weaponwrite");
    g_bySchool = HasArg(argc, argv, "byschool");
    if (g_bySchool) g_weaponWrite = true;  // the same game: no switch reaches it, the left hand follows +0x2BC
    // the self-test's key records (header-only helpers): arrows carry the extended flag, letters and F-keys do not
    Check((autoboot::selftest::KeyInput(VK_UP, true).ki.dwFlags & KEYEVENTF_EXTENDEDKEY) != 0 &&
              (autoboot::selftest::KeyInput(VK_RIGHT, false).ki.dwFlags & (KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP)) == (KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP),
          "keys: Up and Right arrows are sent extended");
    Check((autoboot::selftest::KeyInput('W', true).ki.dwFlags & KEYEVENTF_EXTENDEDKEY) == 0 && (autoboot::selftest::KeyInput(VK_F3, true).ki.dwFlags & KEYEVENTF_EXTENDEDKEY) == 0,
          "keys: W and F3 (the overlay's) are not");
    Check(autoboot::selftest::ScanInput(0x48, true, true).ki.dwFlags == (KEYEVENTF_SCANCODE | KEYEVENTF_EXTENDEDKEY), "keys: E0 scan-code record");
    // pointer chain [[[WorldChrMan]+0x80]+0x1F90]+0x18 -> data; [[GameDataMan]+0x10] -> PlayerGameData
    g_worldChrMan = (uintptr_t)g_wcm;
    Put<uintptr_t>(g_wcm, 0x80, (uintptr_t)g_playerIns);
    Put<uintptr_t>(g_playerIns, 0x1F90, (uintptr_t)g_bag);
    Put<uintptr_t>(g_bag, 0x18, (uintptr_t)g_data);
    g_gameDataMan = (uintptr_t)g_gdm;
    Put<uintptr_t>(g_gdm, 0x10, (uintptr_t)g_pgd);
    SetRel(0, &g_worldChrMan);
    SetRel(40, &g_gameDataMan);
    SetRel(57, g_loading + 1, 2, 7);
    Put<int32_t>(g_loading, 0, selftest ? 1 : 0);  // the self-test runs start on DS3's loading card
    memset(g_pgd, 0, sizeof(g_pgd));
    // HP 500/500, FP 93/93 (ATN 10), attributes VGR 10, ATN 10
    Put<int32_t>(g_data, 0xD8, 500); Put<int32_t>(g_data, 0xDC, 500);
    Put<int32_t>(g_data, 0xE4, 93); Put<int32_t>(g_data, 0xE8, 93); Put<int32_t>(g_data, 0xEC, 93);
    Put<int32_t>(g_pgd, 0x44, 10); Put<int32_t>(g_pgd, 0x48, 30);
    // attunement block at PlayerGameData+0x1240: Soul Arrow, Heal, 12 empty; selected 0
    const int B = 0x1240, S = 0x2400;  // S: the stale copy (twocopies)
    for (int k = 0; k < 14; k++) { Put<uint32_t>(g_pgd, B + 8 * k, 0xFFFFFFFF); Put<uint32_t>(g_pgd, B + 8 * k + 4, 0); }
    Put<uint32_t>(g_pgd, B, 1300000);
    Put<uint32_t>(g_pgd, B + 8, 3500000);
    Put<int32_t>(g_pgd, B + 14 * 8, 0);
    if (two) memcpy(g_pgd + S, g_pgd + B, 14 * 8 + 4);
    if (two) SetFp(60);  // the game's own FP, left alone while the block is ambiguous
    if (inputs) { CloseHandle(CreateThread(nullptr, 0, GameMaxFp, nullptr, 0, nullptr)); return RunInputs(); }

    FILE* t = fopen("dscboot-casts.tsv", "wb");
    fprintf(t, "# id\tcasts\tfp\tname\n1300000\t30\t7\tSoul Arrow\n3500000\t5\t45\tHeal\n");
    fclose(t);
    FILE* ini = fopen("dscboot.ini", "wb");
    fprintf(ini, "[selftest]\nfake_game=ds3\n[autoboot]\nenabled=0\n[casts]\nenabled=1\n%s", selftest ? "self_test=1\n" : "");
    fclose(ini);
    DeleteFileW(L"selftest\\casts-report.txt");
    CloseHandle(CreateThread(nullptr, 0, GameMaxFp, nullptr, 0, nullptr));
    ULONGLONG start = GetTickCount64();
    if (!LoadLibraryW(L"dscboot.dll")) { printf("FAKE LoadLibrary failed %lu\n", GetLastError()); return 2; }

    auto settle = [] { Sleep(60); };
    Sleep(1500);  // scans
    // Display-only bar (casts-test5): max FP stays the game's 93; FP = round(93 x left / max casts), one below max,
    // at least one cast's cost while a cast is left.
    if (two) {
        Check(Fp() == 60 && MaxFp() == 93, "two copies: FP left alone while both look like the block");
        if (!selftest) {
            Put<int32_t>(g_pgd, B + 14 * 8, 1);  // the player switches: only the live copy changes
            settle(); settle(); settle();
            Check(Fp() == 92 && MaxFp() == 93, "two copies: the copy whose selected record changed is adopted (Heal 5/5)");
            Cast(45); settle(); settle();
            Check(Fp() == 74, "two copies: a Heal cast is counted on the live copy (4/5)");
            Put<int32_t>(g_pgd, B + 14 * 8, 0);
            settle(); settle();
            Check(Fp() == 92, "two copies: back to Soul Arrow on the live copy");
            Put<int32_t>(g_pgd, S + 14 * 8, 1);  // the stale copy changing later is not followed
            settle(); settle();
            Check(Fp() == 92, "two copies: a later change of the stale copy is ignored");
        }
    } else {
        // ATN 30: Soul Arrow 30/30 shows one below the game's max
        Check(Fp() == 92 && MaxFp() == 93, "Soul Arrow: full casts show one below DS3's own max FP, which stays");
        int casts = 0;
        // one cast per press: presses at least kCastGapMs (500 ms) apart, as cast animations are
        auto press = [] { Sleep(560); };
        while (casts < 40 && Cast(7)) { casts++; press(); }
        Check(casts == 30, "Soul Arrow casts exactly 30 times");
        // switch to Heal: its own 5 casts
        Put<int32_t>(g_pgd, B + 14 * 8, 1);
        settle(); settle();
        Check(Fp() == 92 && MaxFp() == 93, "Heal: 5/5 shows full");
        int heals = 0;
        while (heals < 10 && Cast(45)) { heals++; press(); }
        Check(heals == 5, "Heal casts exactly 5 times");
        // back to Soul Arrow: still empty
        Put<int32_t>(g_pgd, B + 14 * 8, 0);
        settle(); settle();
        Check(Fp() == 0 && !Cast(7), "Soul Arrow stays empty after switching back");
        // rest: the game refills HP and FP to its max
        SetFp(g_realMax);
        settle(); settle();
        Check(Fp() == 92, "rest refills Soul Arrow");
        Put<int32_t>(g_pgd, B + 14 * 8, 1);
        settle(); settle();
        Check(Fp() == 92, "rest refilled Heal too");
        // death: the player goes away, comes back with full HP and FP
        Cast(45); settle();
        Put<uintptr_t>(g_wcm, 0x80, 0); Sleep(200);
        SetFp(g_realMax);
        Put<uintptr_t>(g_wcm, 0x80, (uintptr_t)g_playerIns);
        settle(); settle();
        Check(Fp() == 92, "respawn refills");
        // ATN 50: Soul Arrow max = 30 x 1.25 = 38 (rounded); casts gained, not refilled: 37/38 of 93
        Put<int32_t>(g_pgd, B + 14 * 8, 0);
        settle();
        Cast(7); settle();  // 29 left
        Put<int32_t>(g_pgd, 0x48, 50);
        settle(); settle();
        Check(Fp() == 91, "ATN 50: max 38 casts, the 8 gained are added (37/38)");
        // a held or multi-hit spell drains FP several times from one press (Chaos Fire Whip, Dance of Fire): 6 drops 50 ms
        // apart count one cast (36/38 of 93 = 88), and a press 0.6 s later is a second cast (35/38 = 86)
        press();  // a new press: the Soul Arrow cast above was 0.18 s ago
        for (int k = 0; k < 6; k++) { Cast(3); Sleep(50); }
        Sleep(600);
        Check(Fp() == 88, "a held drain (6 FP drops 50 ms apart) counts one cast");
        Cast(7); Sleep(600);
        Check(Fp() == 86, "the next press, 0.6 s later, counts one more");
    }
    Check(g_overMax == 0, "FP never above the game's max FP");
    if (selftest) {
        char report[4096];
        // still on the loading card 14 s in (the old self-test started 8 s after the player check): no report yet
        while (GetTickCount64() - start < 14000) Sleep(250);
        Check(ReadReport(report, sizeof(report)).empty(), "self_test waits while the loading flag is on");
        Put<int32_t>(g_loading, 0, 0);
        if (two && !stuck) {
            Sleep(7000);  // world ready after 5 s of steady HP; the self-test now waits for one copy to change
            Put<int32_t>(g_pgd, B + 14 * 8, 1);
        }
        for (int i = 0; i < (stuck ? 180 : 80) && ReadReport(report, sizeof(report)).empty(); i++) Sleep(500);
        printf("%s", report);
        Check(strstr(report, "world ready: loading flag off") != nullptr, "self_test starts once the loading flag is off and HP/FP are steady");
        if (stuck) {
            Check(strstr(report, "NOTHING TESTED: block not resolved (2 candidate(s)") != nullptr, "self_test gives up when neither copy changes");
        } else {
            if (two) Check(strstr(report, "2 places look like the attunement block") != nullptr, "self_test reports the two copies");
            Check(strstr(report, "attunement block found: 2 attuned spells") != nullptr,
                  "self_test finds the 2 attuned spells");
            Check(strstr(report, "no inputs sent") != nullptr, "self_test sends no input without the game in the foreground");
        }
    }
    printf("FAKE done, %d failed\n", g_failed);
    return g_failed ? 1 : 0;
}
