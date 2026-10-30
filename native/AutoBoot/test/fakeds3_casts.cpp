// Offline test for dscboot's DS3 casts per spell, built as DarkSoulsIII.exe and run under Wine.
// It plants the WorldChrMan and GameDataMan patterns, a player data module (HP/FP), a
// PlayerGameData with attributes and an attunement block, then plays a script: cast until the
// spell is out, switch spells, rest, die. Exit code 0 = every check passed.
#include <windows.h>
#include <cstdint>
#include <cstdio>
#include <cstring>

static uintptr_t g_worldChrMan = 0, g_gameDataMan = 0;
static uint8_t g_wcm[0x100], g_playerIns[0x2000], g_bag[0x40], g_data[0x200];
static uint8_t g_gdm[0x40], g_pgd[0x3000];

static uint8_t g_code[] = {
    // WorldChrMan: 48 8b 0d rel32 | 45 33 c0 48 8d 55 e7 e8 rel32 0f 2f 73 70 72 0d f3 x8 0f 11 43 70
    0x48, 0x8b, 0x0d, 0, 0, 0, 0, 0x45, 0x33, 0xc0, 0x48, 0x8d, 0x55, 0xe7, 0xe8, 1, 2, 3, 4,
    0x0f, 0x2f, 0x73, 0x70, 0x72, 0x0d, 0xf3, 9, 9, 9, 9, 9, 9, 9, 9, 0x0f, 0x11, 0x43, 0x70,
    0xcc, 0xcc,
    // GameDataMan (offset 40): 48 8b 05 rel32 48 85 c0 xx xx 48 8b 40 xx c3
    0x48, 0x8b, 0x05, 0, 0, 0, 0, 0x48, 0x85, 0xc0, 0x74, 0x05, 0x48, 0x8b, 0x40, 0x10, 0xc3,
};

static void SetRel(int at, const void* target) {
    int32_t rel = (int32_t)((intptr_t)target - (intptr_t)(g_code + at + 7));
    memcpy(g_code + at + 3, &rel, 4);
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

static int g_failed = 0;
static void Check(bool ok, const char* what) {
    printf("%s %s\n", ok ? "PASS" : "FAIL", what);
    if (!ok) g_failed++;
}

int main(int argc, char** argv) {
    // "selftest": also turn on [casts] self_test. The fake has no window, so it must report and send no input.
    const bool selftest = argc > 1 && strcmp(argv[1], "selftest") == 0;
    // pointer chain [[[WorldChrMan]+0x80]+0x1F90]+0x18 -> data; [[GameDataMan]+0x10] -> PlayerGameData
    g_worldChrMan = (uintptr_t)g_wcm;
    Put<uintptr_t>(g_wcm, 0x80, (uintptr_t)g_playerIns);
    Put<uintptr_t>(g_playerIns, 0x1F90, (uintptr_t)g_bag);
    Put<uintptr_t>(g_bag, 0x18, (uintptr_t)g_data);
    g_gameDataMan = (uintptr_t)g_gdm;
    Put<uintptr_t>(g_gdm, 0x10, (uintptr_t)g_pgd);
    SetRel(0, &g_worldChrMan);
    SetRel(40, &g_gameDataMan);
    memset(g_pgd, 0, sizeof(g_pgd));
    // HP 500/500, FP 93/93 (ATN 10), attributes VGR 10, ATN 10
    Put<int32_t>(g_data, 0xD8, 500); Put<int32_t>(g_data, 0xDC, 500);
    Put<int32_t>(g_data, 0xE4, 93); Put<int32_t>(g_data, 0xE8, 93); Put<int32_t>(g_data, 0xEC, 93);
    Put<int32_t>(g_pgd, 0x44, 10); Put<int32_t>(g_pgd, 0x48, 30);
    // attunement block at PlayerGameData+0x1240: Soul Arrow, Heal, 12 empty; selected 0
    const int B = 0x1240;
    for (int k = 0; k < 14; k++) { Put<uint32_t>(g_pgd, B + 8 * k, 0xFFFFFFFF); Put<uint32_t>(g_pgd, B + 8 * k + 4, 0); }
    Put<uint32_t>(g_pgd, B, 1300000);
    Put<uint32_t>(g_pgd, B + 8, 3500000);
    Put<int32_t>(g_pgd, B + 14 * 8, 0);

    FILE* t = fopen("dscboot-casts.tsv", "wb");
    fprintf(t, "# id\tcasts\tfp\tname\n1300000\t30\t7\tSoul Arrow\n3500000\t5\t45\tHeal\n");
    fclose(t);
    FILE* ini = fopen("dscboot.ini", "wb");
    fprintf(ini, "[autoboot]\nenabled=0\n[casts]\nenabled=1\n%s", selftest ? "self_test=1\n" : "");
    fclose(ini);
    DeleteFileW(L"selftest\\casts-report.txt");
    if (!LoadLibraryW(L"dscboot.dll")) { printf("FAKE LoadLibrary failed %lu\n", GetLastError()); return 2; }

    auto settle = [] { Sleep(60); };
    Sleep(1500);  // scans
    // ATN 30: Soul Arrow 30 casts x 7 FP = 210, max 211
    Check(Fp() == 210 && MaxFp() == 211, "Soul Arrow: FP = 30 casts x 7, max one above");
    int casts = 0;
    while (casts < 40 && Cast(7)) { casts++; settle(); }
    Check(casts == 30, "Soul Arrow casts exactly 30 times");
    // switch to Heal: its own 5 casts
    Put<int32_t>(g_pgd, B + 14 * 8, 1);
    settle(); settle();
    Check(Fp() == 225 && MaxFp() == 226, "Heal: FP = 5 casts x 45");
    int heals = 0;
    while (heals < 10 && Cast(45)) { heals++; settle(); }
    Check(heals == 5, "Heal casts exactly 5 times");
    // back to Soul Arrow: still empty
    Put<int32_t>(g_pgd, B + 14 * 8, 0);
    settle(); settle();
    Check(Fp() == 0 && !Cast(7), "Soul Arrow stays empty after switching back");
    // rest: the game refills HP and FP to the real max
    Put<int32_t>(g_data, 0xE8, 200); SetFp(200);
    settle(); settle();
    Check(Fp() == 210, "rest refills Soul Arrow");
    Put<int32_t>(g_pgd, B + 14 * 8, 1);
    settle(); settle();
    Check(Fp() == 225, "rest refilled Heal too");
    // death: the player goes away, comes back with full HP and FP
    Cast(45); settle();
    Put<uintptr_t>(g_wcm, 0x80, 0); Sleep(200);
    Put<int32_t>(g_data, 0xE8, 200); SetFp(200);
    Put<uintptr_t>(g_wcm, 0x80, (uintptr_t)g_playerIns);
    settle(); settle();
    Check(Fp() == 225, "respawn refills");
    // ATN 50: Soul Arrow max = 30 x 1.25 = 38 (rounded); casts gained, not refilled
    Put<int32_t>(g_pgd, B + 14 * 8, 0);
    settle();
    Cast(7); settle();  // 29 left
    Put<int32_t>(g_pgd, 0x48, 50);
    settle(); settle();
    Check(Fp() == (29 + 8) * 7, "ATN 50: max 38 casts, the 8 gained are added");
    if (selftest) {
        // 8 s after the player is there, the report: it must find the block and press nothing
        char report[4096] = {};
        for (int i = 0; i < 40 && !report[0]; i++) {
            Sleep(500);
            if (FILE* r = fopen("selftest\\casts-report.txt", "rb")) {
                fread(report, 1, sizeof(report) - 1, r);
                fclose(r);
            }
        }
        printf("%s", report);
        Check(strstr(report, "attunement block found: 2 attuned spells") != nullptr, "self_test finds the 2 attuned spells");
        Check(strstr(report, "no inputs sent") != nullptr, "self_test sends no input without the game in the foreground");
    }
    printf("FAKE done, %d failed\n", g_failed);
    return g_failed ? 1 : 0;
}
