//
// KeyKeyCoreTests.cpp
// Automated end-to-end verification of the 2026 pure-Rust KeyKeyCore engine,
// zero-copy KeyKeyLexicon.klm mmap, Windows 11 inbox winsqlite3.dll WAL persistence,
// all 5 Bopomofo layouts, OpenCC tw2s, Cangjie/Simplex/custom .cin, and DEF-002 epoch coherency.
//

#include "../WindowsModern/Core/KeyKeyEngine.h"
#include "../WindowsModern/Core/PhraseBridge.h"

#include <winsqlite/winsqlite3.h>
#include <aclapi.h>
#include <sddl.h>

#include <atomic>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

using namespace KeyKeyWin;

namespace {

int g_failures = 0;

void Expect(bool cond, const std::string& label) {
    if (!cond) {
        std::cerr << "[FAIL] " << label << std::endl;
        ++g_failures;
    } else {
        std::cout << "[PASS] " << label << std::endl;
    }
}

void TypeKeys(KeyKeyEngineSession& session, const std::string& seq, std::wstring& committedAccum, KeyKeyStepResult& lastRes) {
    for (char ch : seq) {
        unsigned int code = static_cast<unsigned int>(static_cast<unsigned char>(ch));
        unsigned int mods = 0;
        if (ch == '<' || ch == '>' || ch == '?' || ch == '!' || (ch >= 'A' && ch <= 'Z')) {
            mods |= OVKeyMask::Shift;
        }
        lastRes = session.handleOVKey(code, mods);
        if (!lastRes.committedText.empty()) {
            committedAccum += lastRes.committedText;
        }
    }
}

bool ExecSqlite(sqlite3* db, const char* sql) {
    char* err = nullptr;
    int rc = sqlite3_exec(db, sql, nullptr, nullptr, &err);
    if (err) {
        sqlite3_free(err);
    }
    return rc == SQLITE_OK;
}

} // namespace

int main(int argc, char* argv[]) {
    if (argc < 2) {
        std::cerr << "Usage: KeyKeyCoreTests <cooked_data_dir>" << std::endl;
        return 1;
    }

    std::wstring dataDir = KeyKeyEngineRuntime::Utf8ToWide(argv[1]);
    std::filesystem::path tempUser = std::filesystem::temp_directory_path() /
        ("KeyKeyCoreTests_" + std::to_string(GetCurrentProcessId()));
    std::error_code ec;
    std::filesystem::remove_all(tempUser, ec);
    std::filesystem::create_directories(tempUser, ec);
    std::wstring userDir = tempUser.wstring();

    // 1. Verify Bopomofo Standard layout & shifted ASCII contract (docs/SYSTEM_KNOWLEDGE.md #1)
    {
        std::wstring composed = KeyKeyEngineRuntime::ComposeBopomofoKeysForTest("Standard", "su3");
        Expect(composed == L"\u310B\u3127\u02C7", "Rust Standard layout composes su3 -> ㄋㄧˇ");

        char outComma = 0, outShiftComma = 0;
        Expect(KeyKeyEngineRuntime::PrintableAsciiFromVirtualKey(VK_OEM_COMMA, false, false, outComma) && outComma == ',',
               "Unshifted VK_OEM_COMMA -> ','");
        Expect(KeyKeyEngineRuntime::PrintableAsciiFromVirtualKey(VK_OEM_COMMA, true, false, outShiftComma) && outShiftComma == '<',
               "Shifted VK_OEM_COMMA -> '<' (shifted ASCII contract)");
    }

    // 2. Boot runtime against cooked KeyKeyLexicon.klm + KeyKey.db in isolated user directory
    KeyKeyEngineRuntime runtime(dataDir, userDir, "zh_TW", false);
    Expect(runtime.isInitialized(), "KeyKeyEngineRuntime initialized: " + runtime.lastError());
    Expect(!runtime.databaseVersion().empty(), "Cooked database version present: " + runtime.databaseVersion());

    auto ims = runtime.availableInputMethods();
    Expect(ims.size() >= 4, "At least 4 input methods registered (SmartMandarin, TraditionalMandarin, Cangjie, Simplex)");

    // 3. Smart Mandarin typing flow: su3cl3 -> 你好, Enter commits 你好
    {
        Expect(runtime.setPrimaryInputMethod("SmartMandarin"), "Select SmartMandarin");
        auto session = runtime.createSession();
        session->activate();

        std::wstring committed;
        KeyKeyStepResult res;
        TypeKeys(*session, "su3cl3", committed, res);
        Expect(res.composingText == L"\u4F60\u597D", "SmartMandarin su3cl3 composes 你好");

        // Open candidates with Down arrow
        res = session->handleOVKey(OVKeyCode::Down, 0);
        Expect(res.candidateVisible && !res.candidates.empty(), "SmartMandarin Down opens candidate list");

        // Cancel candidates with Esc, then commit with Return
        res = session->cancelCandidates();
        Expect(!res.candidateVisible, "Esc closes candidate list");
        res = session->handleOVKey(OVKeyCode::Return, 0);
        Expect(res.committedText == L"\u4F60\u597D", "Enter commits 你好");

        // Shifted comma (<) must produce full-width Chinese comma ， (NOT ㄝ!)
        res = session->handleOVKey('<', OVKeyMask::Shift);
        if (res.committedText.empty() && !res.composingText.empty()) {
            res = session->handleOVKey(OVKeyCode::Return, 0);
        }
        Expect(res.committedText == L"\uFF0C", "Shifted comma '<' produces full-width ，");

        // Unshifted comma (,) must start Bopomofo ㄝ reading
        res = session->handleOVKey(',', 0);
        Expect(res.composingText == L"\u311D", "Unshifted comma ',' starts Bopomofo reading ㄝ");
        session->clearComposition();

        // Simplified Chinese output filter (TC2SC): 台灣國語輸入法 -> 台湾国语输入法
        Expect(runtime.setSimplifiedChineseEnabled(true), "Enable TC2SC output filter");
        std::wstring simp = runtime.convertOutputFilters(L"\u53F0\u7063\u570B\u8A9E\u8F38\u5165\u6CD5");
        Expect(simp == L"\u53F0\u6E7E\u56FD\u8BED\u8F93\u5165\u6CD5", "TC2SC converts 台灣國語輸入法 -> 台湾国语输入法");
        Expect(!runtime.setSimplifiedChineseEnabled(false), "Disable TC2SC output filter");

        // Deactivate flushes learned caches without error
        session->deactivate();
    }

    // 4. Traditional Mandarin (傳統注音)
    {
        Expect(runtime.setPrimaryInputMethod("TraditionalMandarin"), "Select TraditionalMandarin");
        auto session = runtime.createSession();
        session->activate();
        std::wstring committed;
        KeyKeyStepResult res;
        TypeKeys(*session, "su3", committed, res);
        Expect(res.candidateVisible || !committed.empty(), "TraditionalMandarin su3 presents candidates or commits");
        session->deactivate();
    }

    // 5. Cangjie (Generic-cj-cin) & Simplex (Generic-simplex-cin)
    {
        Expect(runtime.setPrimaryInputMethod("Generic-cj-cin"), "Select Cangjie (Generic-cj-cin)");
        auto session = runtime.createSession();
        session->activate();
        KeyKeyStepResult res = session->handleOVKey('a', 0);
        Expect(res.handled, "Cangjie handles radical key 'a' (日)");
        res = session->handleOVKey(OVKeyCode::Space, 0);
        Expect(res.committedText == L"\u65E5" || res.candidateVisible, "Cangjie 'a' + Space resolves 日");
        session->deactivate();

        Expect(runtime.setPrimaryInputMethod("Generic-simplex-cin"), "Select Simplex (Generic-simplex-cin)");
        auto simSession = runtime.createSession();
        simSession->activate();
        res = simSession->handleOVKey('a', 0);
        Expect(res.handled, "Simplex handles radical key 'a'");
        simSession->deactivate();
    }

    // 6. Verify PhraseBridge C-ABI persistence (add, read, lookup, export, delete, import)
    {
        std::wstring userDb = (tempUser / "OVIMMandarinPackage" / "SmartMandarinUserData.db").wstring();
        std::wstring sysDb = (std::filesystem::path(dataDir) / "Databases" / "KeyKey.db").wstring();

        Expect(KeyKeyPhrase_AddOrUpdate(userDb.c_str(), L"\u6E2C\u8A66\u8A5E", L"\u3118\u311C\u02CB,\u3115\u02CB,\u3118\u02CA") == 1,
               "PhraseBridge AddOrUpdate succeeds");
        Expect(KeyKeyPhrase_GetCount(userDb.c_str()) == 1, "PhraseBridge GetCount == 1");

        wchar_t phraseBuf[128] = {}, readingBuf[256] = {};
        Expect(KeyKeyPhrase_GetRow(userDb.c_str(), 0, phraseBuf, 128, readingBuf, 256) == 1 &&
               std::wstring(phraseBuf) == L"\u6E2C\u8A66\u8A5E",
               "PhraseBridge GetRow matches inserted phrase");

        wchar_t lookupBuf[256] = {};
        Expect(KeyKeyPhrase_GetReadingsForChar(sysDb.c_str(), L"\u597D", lookupBuf, 256) == 1 &&
               std::wstring(lookupBuf).find(L"\u310F\u3120\u02C7") != std::wstring::npos,
               "PhraseBridge GetReadingsForChar finds ㄏㄠˇ for 好");

        std::wstring expPath = (tempUser / "phrases_export.txt").wstring();
        Expect(KeyKeyPhrase_ExportFile(userDb.c_str(), expPath.c_str()) == 1, "PhraseBridge ExportFile succeeds");
        Expect(KeyKeyPhrase_DeleteRow(userDb.c_str(), 0) == 1, "PhraseBridge DeleteRow succeeds");
        Expect(KeyKeyPhrase_GetCount(userDb.c_str()) == 0, "PhraseBridge count is 0 after delete");
        Expect(KeyKeyPhrase_ImportFile(userDb.c_str(), expPath.c_str()) == 1, "PhraseBridge ImportFile succeeds");
        Expect(KeyKeyPhrase_GetCount(userDb.c_str()) == 1, "PhraseBridge count restored to 1 after import");
    }

    // 7. Verify symbol/canned message categories loaded from cooked lexicon
    {
        auto cats = runtime.symbolCategories();
        Expect(cats.size() >= 2, "Loaded symbol & canned message categories from prepopulated_service_data");
    }

    // 8. Verify custom user .cin installation under DataTables\Generic\ is discovered and typeable
    {
        std::filesystem::path customUserDir = tempUser / "CustomCinUser";
        std::filesystem::path genericDir = customUserDir / "DataTables" / "Generic";
        std::filesystem::create_directories(genericDir, ec);
        std::filesystem::path customCin = genericDir / "customtest.cin";
        {
            std::ofstream ofs(customCin, std::ios::binary);
            ofs << "%gen_inp\n"
                << "%ename CustomTest\n"
                << "%cname \xE8\x87\xAA\xE8\xA8\x82\xE6\xB8\xAC\xE8\xA9\xA6\n"
                << "%selkey 123456789\n"
                << "%keyname begin\n"
                << "z \xE6\xB8\xAC\n"
                << "%keyname end\n"
                << "%chardef begin\n"
                << "z \xE6\xB8\xAC\xE8\xA9\xA6\xE6\x88\x90\xE5\x8A\x9F\n"
                << "%chardef end\n";
        }

        KeyKeyEngineRuntime customRt(dataDir, customUserDir.wstring(), "zh_TW", false);
        Expect(customRt.isInitialized(), "Custom .cin runtime initialized");
        auto customIms = customRt.availableInputMethods();
        bool foundCustom = false;
        for (const auto& im : customIms) {
            if (im.identifier == "Generic-customtest-cin") {
                foundCustom = true;
                break;
            }
        }
        Expect(foundCustom, "Engine discovers user DataTables\\Generic\\customtest.cin as Generic-customtest-cin");
        if (foundCustom) {
            Expect(customRt.setPrimaryInputMethod("Generic-customtest-cin"), "Select Generic-customtest-cin");
            auto s = customRt.createSession();
            s->activate();
            KeyKeyStepResult r = s->handleOVKey('z', 0);
            r = s->handleOVKey(OVKeyCode::Space, 0);
            Expect(r.committedText == L"\u6E2C\u8A66\u6210\u529F", "Custom .cin table 'z' + Space commits 測試成功");
            s->deactivate();
        }
    }

    // 9. Verify same-second multi-process / AppContainer hot-reload for BOTH loader and module plists
    {
        for (int spin = 0; spin < 20; ++spin) {
            FILETIME ft = {};
            GetSystemTimeAsFileTime(&ft);
            ULARGE_INTEGER ui = {};
            ui.LowPart = ft.dwLowDateTime;
            ui.HighPart = ft.dwHighDateTime;
            if ((ui.QuadPart % 10000000ULL) < 4000000ULL) {
                break;
            }
            Sleep(50);
        }

        std::filesystem::path reloadUserDir = tempUser / "HotReloadUser";
        std::filesystem::create_directories(reloadUserDir, ec);
        KeyKeyEngineRuntime rtReload(dataDir, reloadUserDir.wstring(), "zh_TW", false);
        Expect(rtReload.isInitialized(), "Hot-reload runtime initialized");
        Expect(rtReload.setPrimaryInputMethod("Generic-cj-cin"), "Select Generic-cj-cin for hot-reload check");
        Expect(!rtReload.appearanceSettings().horizontalCandidatePanel, "Initial loader candidate panel style is vertical");

        auto s = rtReload.createSession();
        s->activate();
        KeyKeyStepResult rBefore = s->handleOVKey('a', 0);
        Expect(!rBefore.candidateVisible, "Cangjie default ComposeWhileTyping=false does not auto-open candidate panel on 'a'");
        s->clearComposition();

        Sleep(30);
        std::filesystem::path loaderPlist = reloadUserDir / "com.keykeywin.KeyKey.plist";
        {
            std::ofstream ofs(loaderPlist, std::ios::binary);
            ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\">\n<dict>\n"
                << "  <key>PrimaryInputMethod</key><string>Generic-cj-cin</string>\n"
                << "  <key>OneDimensionalCandidatePanelStyle</key><string>horizontal</string>\n"
                << "</dict>\n</plist>\n";
        }
        std::filesystem::path cjPlist = reloadUserDir / "com.keykeywin.KeyKey.Generic-cj-cin.plist";
        {
            std::ofstream ofs(cjPlist, std::ios::binary);
            ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\">\n<dict>\n"
                << "  <key>ComposeWhileTyping</key><string>true</string>\n"
                << "  <key>MatchOneChar</key><string>?</string>\n"
                << "  <key>MatchZeroOrMoreChar</key><string>*</string>\n"
                << "</dict>\n</plist>\n";
        }

        Sleep(1050);
        rtReload.checkAndReloadConfigIfNeeded(false);
        Expect(rtReload.appearanceSettings().horizontalCandidatePanel,
               "Same-second loader plist hot-reload updates OneDimensionalCandidatePanelStyle=horizontal");
        KeyKeyStepResult rAfter = s->handleOVKey('a', 0);
        Expect(rAfter.candidateVisible && !rAfter.candidates.empty(),
               "Same-second module plist hot-reload applies ComposeWhileTyping=true and auto-opens candidate panel");
        s->deactivate();
    }

    // 10. Verify read-only single-file KeyKey.db fallback (without .klm) under Program Files permissions
    {
        std::filesystem::path roDataDir = tempUser / "ReadOnlyData";
        std::filesystem::path roUserDir = tempUser / "ReadOnlyUser";
        std::filesystem::create_directories(roDataDir / "Databases", ec);
        std::filesystem::create_directories(roDataDir / "DataTables", ec);
        std::filesystem::create_directories(roUserDir, ec);
        std::filesystem::path srcDb = std::filesystem::path(dataDir) / "Databases" / "KeyKey.db";
        std::filesystem::path dstDb = roDataDir / "Databases" / "KeyKey.db";
        std::filesystem::copy_file(srcDb, dstDb, std::filesystem::copy_options::overwrite_existing, ec);
        SetFileAttributesW(dstDb.c_str(), FILE_ATTRIBUTE_READONLY);

        {
            KeyKeyEngineRuntime roRt(roDataDir.wstring(), roUserDir.wstring(), "zh_TW", false);
            Expect(roRt.isInitialized(), "Runtime initializes cleanly against FILE_ATTRIBUTE_READONLY KeyKey.db");
            Expect(roRt.setPrimaryInputMethod("SmartMandarin"), "Select SmartMandarin on read-only KeyKey.db");
            auto s = roRt.createSession();
            s->activate();
            std::wstring committed;
            KeyKeyStepResult res;
            TypeKeys(*s, "su3cl3", committed, res);
            Expect(res.composingText == L"\u4F60\u597D", "Read-only KeyKey.db composes su3cl3 -> 你好");
            res = s->handleOVKey(OVKeyCode::Return, 0);
            Expect(res.committedText == L"\u4F60\u597D", "Read-only KeyKey.db commits 你好");
            s->deactivate();
        }

        SetFileAttributesW(dstDb.c_str(), FILE_ATTRIBUTE_NORMAL);
    }

    {
        Expect(std::string(PVLOADERPOLICY_LOADER_IDENTIFIER) == "com.keykeywin.KeyKey",
               "Loader identifier macro uses com.keykeywin.KeyKey");
        Expect(std::string(PVLOADERPOLICY_LOADER_NAME) == "KeyKey",
               "Loader name macro uses KeyKey");
        auto s = runtime.createSession();
        s->activate();
        KeyKeyStepResult toggleRes = s->toggleAlphanumericModeWithToast();
        Expect(toggleRes.statusToastTitle.empty() && toggleRes.statusToastBody.empty(),
               "ShouldUseNotifyWindow defaults to false (quiet mode switches out of the box)");
        s->deactivate();
    }

    // 11. (C1) Verify narrowed AppContainer (S-1-15-2-1) ACL
    {
        std::filesystem::path aclUserDir = tempUser / "AclNarrowedUser";
        std::filesystem::create_directories(aclUserDir / "DataTables" / "Generic", ec);
        std::filesystem::path rootPlist = aclUserDir / "com.keykeywin.KeyKey.plist";
        std::filesystem::path existingCin = aclUserDir / "DataTables" / "Generic" / "existing.cin";
        {
            std::ofstream ofs(rootPlist, std::ios::binary);
            ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict/></plist>\n";
        }
        {
            std::ofstream ofs(existingCin, std::ios::binary);
            ofs << "%gen_inp\n%ename Existing\n";
        }

        PSID appPkgSid = nullptr;
        Expect(ConvertStringSidToSidW(L"S-1-15-2-1", &appPkgSid) != FALSE, "Resolved S-1-15-2-1 SID");
        if (appPkgSid) {
            auto stampLegacyBroadModify = [&](const std::wstring& targetPath) {
                PACL oldDacl = nullptr;
                PSECURITY_DESCRIPTOR sd = nullptr;
                if (GetNamedSecurityInfoW(targetPath.c_str(), SE_FILE_OBJECT, DACL_SECURITY_INFORMATION,
                                          nullptr, nullptr, &oldDacl, nullptr, &sd) == ERROR_SUCCESS) {
                    EXPLICIT_ACCESSW ea = {};
                    ea.grfAccessPermissions = FILE_GENERIC_READ | FILE_GENERIC_WRITE | FILE_GENERIC_EXECUTE | DELETE;
                    ea.grfAccessMode = GRANT_ACCESS;
                    ea.grfInheritance = SUB_CONTAINERS_AND_OBJECTS_INHERIT;
                    ea.Trustee.TrusteeForm = TRUSTEE_IS_SID;
                    ea.Trustee.TrusteeType = TRUSTEE_IS_WELL_KNOWN_GROUP;
                    ea.Trustee.ptstrName = reinterpret_cast<LPWSTR>(appPkgSid);
                    PACL legacyDacl = nullptr;
                    if (SetEntriesInAclW(1, &ea, oldDacl, &legacyDacl) == ERROR_SUCCESS) {
                        SetNamedSecurityInfoW(const_cast<LPWSTR>(targetPath.c_str()), SE_FILE_OBJECT,
                                              DACL_SECURITY_INFORMATION, nullptr, nullptr, legacyDacl, nullptr);
                        LocalFree(legacyDacl);
                    }
                    LocalFree(sd);
                }
            };
            stampLegacyBroadModify(aclUserDir.wstring());
            stampLegacyBroadModify(existingCin.wstring());

            Expect(KeyKeyEngineRuntime::ConfigureUserDirectoryAppContainerAccess(aclUserDir.wstring()),
                   "ConfigureUserDirectoryAppContainerAccess applies narrowed AppContainer ACL");

            struct SidAclSummary {
                DWORD effectiveAllowMask = 0;
                DWORD allAllowMask = 0;
                bool hasRootFileOnlyModifyAce = false;
            };
            auto inspectSidOnPath = [&](const std::filesystem::path& p) -> SidAclSummary {
                SidAclSummary sum;
                PACL dacl = nullptr;
                PSECURITY_DESCRIPTOR sd = nullptr;
                if (GetNamedSecurityInfoW(p.c_str(), SE_FILE_OBJECT, DACL_SECURITY_INFORMATION,
                                          nullptr, nullptr, &dacl, nullptr, &sd) == ERROR_SUCCESS) {
                    if (dacl) {
                        ACL_SIZE_INFORMATION info = {};
                        if (GetAclInformation(dacl, &info, sizeof(info), AclSizeInformation)) {
                            for (DWORD i = 0; i < info.AceCount; ++i) {
                                void* pAce = nullptr;
                                if (!GetAce(dacl, i, &pAce) || !pAce) continue;
                                auto* hdr = reinterpret_cast<ACE_HEADER*>(pAce);
                                if (hdr->AceType == ACCESS_ALLOWED_ACE_TYPE) {
                                    auto* allow = reinterpret_cast<ACCESS_ALLOWED_ACE*>(pAce);
                                    PSID sid = reinterpret_cast<PSID>(&allow->SidStart);
                                    if (IsValidSid(sid) && EqualSid(sid, appPkgSid)) {
                                        sum.allAllowMask |= allow->Mask;
                                        if ((hdr->AceFlags & INHERIT_ONLY_ACE) == 0) {
                                            sum.effectiveAllowMask |= allow->Mask;
                                        }
                                        const BYTE fileOnlyFlags =
                                            OBJECT_INHERIT_ACE | NO_PROPAGATE_INHERIT_ACE | INHERIT_ONLY_ACE;
                                        if ((hdr->AceFlags & fileOnlyFlags) == fileOnlyFlags &&
                                            (hdr->AceFlags & CONTAINER_INHERIT_ACE) == 0 &&
                                            (allow->Mask & (FILE_WRITE_DATA | DELETE)) == (FILE_WRITE_DATA | DELETE)) {
                                            sum.hasRootFileOnlyModifyAce = true;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    LocalFree(sd);
                }
                return sum;
            };

            constexpr DWORD kWriteOrCreateBits =
                FILE_WRITE_DATA | FILE_ADD_FILE | FILE_APPEND_DATA | FILE_ADD_SUBDIRECTORY |
                FILE_WRITE_EA | FILE_WRITE_ATTRIBUTES | DELETE | FILE_DELETE_CHILD | WRITE_DAC | WRITE_OWNER;

            SidAclSummary rootSum = inspectSidOnPath(aclUserDir);
            SidAclSummary rootFileSum = inspectSidOnPath(rootPlist);
            SidAclSummary dtSum = inspectSidOnPath(aclUserDir / "DataTables");
            SidAclSummary genSum = inspectSidOnPath(aclUserDir / "DataTables" / "Generic");
            SidAclSummary cinFileSum = inspectSidOnPath(existingCin);
            SidAclSummary mandarinSum = inspectSidOnPath(aclUserDir / "OVIMMandarinPackage");

            Expect((rootSum.effectiveAllowMask & (FILE_ADD_FILE | FILE_DELETE_CHILD)) == (FILE_ADD_FILE | FILE_DELETE_CHILD) &&
                   (rootSum.effectiveAllowMask & FILE_ADD_SUBDIRECTORY) == 0 &&
                   rootSum.hasRootFileOnlyModifyAce,
                   "C1: userDir root grants non-inheriting FILE_ADD_FILE|FILE_DELETE_CHILD + (OI)(NP)(IO) file Modify without FILE_ADD_SUBDIRECTORY");
            Expect((rootFileSum.effectiveAllowMask & (FILE_WRITE_DATA | DELETE)) == (FILE_WRITE_DATA | DELETE),
                   "C1: root-level plist file inherits Modify access for atomic AppContainer save");
            Expect((dtSum.allAllowMask & kWriteOrCreateBits) == 0 &&
                   (dtSum.effectiveAllowMask & (FILE_READ_DATA | FILE_EXECUTE)) == (FILE_READ_DATA | FILE_EXECUTE),
                   "C1: DataTables denies all S-1-15-2-1 write/create/delete bits while allowing read/traverse");
            Expect((genSum.allAllowMask & kWriteOrCreateBits) == 0 &&
                   (genSum.effectiveAllowMask & (FILE_READ_DATA | FILE_EXECUTE)) == (FILE_READ_DATA | FILE_EXECUTE),
                   "C1: DataTables\\Generic denies all S-1-15-2-1 write/create/delete bits");
            Expect((cinFileSum.allAllowMask & kWriteOrCreateBits) == 0 &&
                   (cinFileSum.effectiveAllowMask & FILE_READ_DATA) == FILE_READ_DATA,
                   "C1: existing DataTables\\Generic\\existing.cin has legacy S-1-15-2-1 write grant stripped");
            Expect((mandarinSum.effectiveAllowMask & (FILE_WRITE_DATA | FILE_APPEND_DATA | DELETE)) ==
                   (FILE_WRITE_DATA | FILE_APPEND_DATA | DELETE),
                   "C1: OVIMMandarinPackage grants S-1-15-2-1 Modify access for SmartMandarinUserData.db");

            LocalFree(appPkgSid);
        }
    }

    // 12. (C4) PhraseBridge error count, 1-syllable-per-codepoint validation, atomic replace rollback, and key-based delete
    {
        std::filesystem::path c4Dir = tempUser / "PhraseBridgeC4";
        std::filesystem::create_directories(c4Dir, ec);
        std::wstring freshDb = (c4Dir / "PhraseC4.db").wstring();
        std::filesystem::path badDbPath = c4Dir / "NotASqliteDb.db";
        {
            std::ofstream badOfs(badDbPath, std::ios::binary);
            badOfs << "NOT A VALID SQLITE DATABASE HEADER!!";
        }

        Expect(KeyKeyPhrase_GetCount(nullptr) == -1 && KeyKeyPhrase_GetCount(L"") == -1,
               "C4d: KeyKeyPhrase_GetCount returns -1 on null/empty path");
        Expect(KeyKeyPhrase_GetCount(c4Dir.wstring().c_str()) == -1,
               "C4d: KeyKeyPhrase_GetCount returns -1 when path is a directory");
        Expect(KeyKeyPhrase_GetCount(badDbPath.wstring().c_str()) == -1,
               "C4d/C4e: KeyKeyPhrase_GetCount returns -1 on corrupt database where schema init fails");
        Expect(KeyKeyPhrase_GetCount(freshDb.c_str()) == 0,
               "C4d: KeyKeyPhrase_GetCount returns 0 on empty initialized database");

        Expect(KeyKeyPhrase_AddOrUpdate(freshDb.c_str(), L"\u4F60\u597D", L"\u310B\u3127\u02C7") == 0,
               "C4f: Rejects 2-char phrase 你好 with 1-syllable reading ㄋㄧˇ");
        Expect(KeyKeyPhrase_AddOrUpdate(freshDb.c_str(), L"\u4F60\u597D", L"\u310B\u3127\u02C7,invalid") == 0,
               "C4f: Rejects invalid Bopomofo token in comma-separated reading");
        Expect(KeyKeyPhrase_AddOrUpdate(freshDb.c_str(), L"\u4F60\u597D", L"\u310B\u3127\u02C7 \u310F\u3120\u02C7") == 1,
               "C4f: Accepts 2-char phrase 你好 with 2-syllable reading ㄋㄧˇ ㄏㄠˇ");
        Expect(KeyKeyPhrase_AddOrUpdate(freshDb.c_str(), L"\u4F60\u597D", L"\u310B\u3127\u02C7,\u310F\u3120\u02C7") == 1 &&
               KeyKeyPhrase_GetCount(freshDb.c_str()) == 1,
               "C4b: Atomic AddOrUpdate replaces matching (qstring, current) without duplicate rows");

        // C4b: Verify failed INSERT rolls back DELETE so existing phrase is preserved
        {
            sqlite3* rawDb = nullptr;
            int openRc = sqlite3_open_v2(KeyKeyEngineRuntime::WideToUtf8(freshDb).c_str(), &rawDb,
                                         SQLITE_OPEN_READWRITE, nullptr);
            Expect(openRc == SQLITE_OK && rawDb != nullptr, "Opened raw PhraseC4.db via winsqlite3 for atomic rollback trigger test");
            if (rawDb) {
                Expect(ExecSqlite(rawDb,
                                  "CREATE TRIGGER fail_insert BEFORE INSERT ON user_unigrams "
                                  "BEGIN SELECT RAISE(ABORT, 'simulated insert failure'); END;"),
                       "Installed simulated INSERT failure trigger");
                Expect(KeyKeyPhrase_AddOrUpdate(freshDb.c_str(), L"\u4F60\u597D", L"\u310B\u3127\u02C7,\u310F\u3120\u02C7") == 0,
                       "C4b: AddOrUpdate returns 0 when INSERT fails inside transaction");
                Expect(ExecSqlite(rawDb, "DROP TRIGGER fail_insert;"), "Removed simulated trigger");
                sqlite3_close(rawDb);
            }
            Expect(KeyKeyPhrase_GetCount(freshDb.c_str()) == 1,
                   "C4b: Pre-existing phrase 你好 preserved via ROLLBACK after failed AddOrUpdate");
        }

        Expect(KeyKeyPhrase_AddOrUpdate(freshDb.c_str(), L"\u53F0\u7063", L"\u310A\u311E\u02CA,\u3128\u3122") == 1 &&
               KeyKeyPhrase_AddOrUpdate(freshDb.c_str(), L"\u8F38\u5165", L"\u3115\u3128,\u3116\u3128\u02CB") == 1 &&
               KeyKeyPhrase_GetCount(freshDb.c_str()) == 3,
               "Seeded 3 phrases (你好, 台灣, 輸入) for key-based delete test");
        Expect(KeyKeyPhrase_DeleteRow(freshDb.c_str(), 0) == 1, "Deleted row 0 (你好), shifting offsets of 台灣 and 輸入");
        Expect(KeyKeyPhrase_DeletePhrase(freshDb.c_str(), L"\u8F38\u5165", L"\u3115\u3128,\u3116\u3128\u02CB") == 1,
               "C4a: KeyKeyPhrase_DeletePhrase deletes targeted 輸入 despite shifted row offsets");
        Expect(KeyKeyPhrase_DeletePhrase(freshDb.c_str(), L"\u8F38\u5165", L"\u3115\u3128,\u3116\u3128\u02CB") == 0,
               "C4a: KeyKeyPhrase_DeletePhrase returns 0 when target phrase is already absent");
        wchar_t remPhrase[64] = {}, remReading[128] = {};
        Expect(KeyKeyPhrase_GetCount(freshDb.c_str()) == 1 &&
               KeyKeyPhrase_GetRow(freshDb.c_str(), 0, remPhrase, 64, remReading, 128) == 1 &&
               std::wstring(remPhrase) == L"\u53F0\u7063",
               "C4a: Sibling phrase 台灣 remains untouched after key-based deletion");
    }

    // 13. (C5 & C4c & A-08) Pure read-only GetCount + FILE_ATTRIBUTE_READONLY queries;
    //     Transactional ImportFile rollback on corrupt/keyed <database> cache; ExportFile error handling
    {
        std::filesystem::path c5Dir = tempUser / "PhraseHelperC5";
        std::filesystem::create_directories(c5Dir, ec);
        std::wstring c5DbPath = (c5Dir / "SmartMandarinUserData.db").wstring();
        Expect(KeyKeyPhrase_GetCount(c5DbPath.c_str()) == 0 && !std::filesystem::exists(c5DbPath),
               "A-08: KeyKeyPhrase_GetCount returns 0 on missing DB without creating a file on disk");
        // Initialize schema via write API before direct SQLite seeding
        Expect(KeyKeyPhrase_AddOrUpdate(c5DbPath.c_str(), L"\u4F60\u597D", L"\u310B\u3127\u02C7,\u310F\u3120\u02C7") == 1 &&
               KeyKeyPhrase_DeletePhrase(c5DbPath.c_str(), L"\u4F60\u597D", L"\u310B\u3127\u02C7,\u310F\u3120\u02C7") == 1 &&
               KeyKeyPhrase_GetCount(c5DbPath.c_str()) == 0,
               "Initialized C5 test database via write API");

        // A-08: Verify read-only PhraseBridge APIs (GetCount/GetRow/GetExclusionCount/GetExclusionRow/ExportFile)
        // succeed on a FILE_ATTRIBUTE_READONLY SQLite database without attempting DDL or writes.
        {
            std::wstring roDb = (c5Dir / "ReadOnlyPhrase.db").wstring();
            Expect(KeyKeyPhrase_AddOrUpdate(roDb.c_str(), L"\u9999\u6E2F", L"\u7CB5:hoeng,gong") == 1 &&
                   KeyKeyPhrase_AddExclusion(roDb.c_str(), L"\u6E2C\u8A66", L"\u3118\u311C\u02CB,\u3115\u02CB") == 1,
                   "A-08: Seeded ReadOnlyPhrase.db with 1 phrase + 1 exclusion");
            DWORD origAttr = GetFileAttributesW(roDb.c_str());
            Expect(origAttr != INVALID_FILE_ATTRIBUTES && SetFileAttributesW(roDb.c_str(), origAttr | FILE_ATTRIBUTE_READONLY) != 0,
                   "A-08: Marked ReadOnlyPhrase.db FILE_ATTRIBUTE_READONLY");
            wchar_t pBuf[64] = {}, rBuf[128] = {};
            std::wstring roExport = (c5Dir / "ro_export.txt").wstring();
            Expect(KeyKeyPhrase_GetCount(roDb.c_str()) == 1 &&
                   KeyKeyPhrase_GetRow(roDb.c_str(), 0, pBuf, 64, rBuf, 128) == 1 &&
                   std::wstring(pBuf) == L"\u9999\u6E2F" &&
                   KeyKeyPhrase_GetExclusionCount(roDb.c_str()) == 1 &&
                   KeyKeyPhrase_GetExclusionRow(roDb.c_str(), 0, pBuf, 64, rBuf, 128) == 1 &&
                   KeyKeyPhrase_ExportFile(roDb.c_str(), roExport.c_str()) == 1,
                   "A-08: All read-only PhraseBridge queries and ExportFile succeed on FILE_ATTRIBUTE_READONLY DB");
            SetFileAttributesW(roDb.c_str(), origAttr & ~FILE_ATTRIBUTE_READONLY);
        }

        sqlite3* db = nullptr;
        Expect(sqlite3_open_v2(KeyKeyEngineRuntime::WideToUtf8(c5DbPath).c_str(), &db, SQLITE_OPEN_READWRITE, nullptr) == SQLITE_OK && db != nullptr,
               "Opened C5 test database");
        if (db) {
            Expect(ExecSqlite(db, "INSERT INTO user_bigram_cache VALUES('q_keep', 'prev_keep', 'curr_keep', -0.25)"),
                   "Seeded pre-existing user_bigram_cache row");

            auto verifyBigramPreserved = [&]() -> bool {
                sqlite3_stmt* st = nullptr;
                if (sqlite3_prepare_v2(db, "SELECT current FROM user_bigram_cache WHERE qstring = 'q_keep'", -1, &st, nullptr) != SQLITE_OK) {
                    return false;
                }
                bool ok = (sqlite3_step(st) == SQLITE_ROW &&
                           sqlite3_column_text(st, 0) != nullptr &&
                           std::string(reinterpret_cast<const char*>(sqlite3_column_text(st, 0))) == "curr_keep");
                sqlite3_finalize(st);
                return ok;
            };

            std::filesystem::path keyedBackup = c5Dir / "keyed_cache_backup.txt";
            {
                std::ofstream ofs(keyedBackup, std::ios::binary);
                ofs << "MJSR version 1.0.0\n"
                    << "\xE4\xBD\xA0\xE5\xA5\xBD\t\xE3\x84\x8B\xE3\x84\xA7\xCB\x87,\xE3\x84\x8F\xE3\x84\xA0\xCB\x87\t-0.001\t0\n"
                    << "<database>\n"
                    << "deadbeefcafebabe0123456789abcdef00112233445566778899aabbccddeeff\n"
                    << "</database>\n";
            }
            Expect(KeyKeyPhrase_ImportFile(c5DbPath.c_str(), keyedBackup.wstring().c_str()) == 0,
                   "C5: Import returns 0 on encrypted/corrupt <database> payload");
            Expect(verifyBigramPreserved(),
                   "C5: Pre-existing user_bigram_cache row preserved after encrypted/corrupt <database> import failure");

            std::filesystem::path missingTableDbPath = c5Dir / "missing_cache_table.db";
            {
                sqlite3* badExportDb = nullptr;
                if (sqlite3_open_v2(KeyKeyEngineRuntime::WideToUtf8(missingTableDbPath.wstring()).c_str(),
                                    &badExportDb, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, nullptr) == SQLITE_OK && badExportDb) {
                    ExecSqlite(badExportDb, "CREATE TABLE unrelated_table (id INTEGER)");
                    sqlite3_close(badExportDb);
                }
            }
            std::ifstream binIn(missingTableDbPath, std::ios::binary);
            std::ostringstream hexStream;
            char byteCh = 0;
            while (binIn.get(byteCh)) {
                hexStream << std::hex << std::setw(2) << std::setfill('0')
                          << static_cast<unsigned int>(static_cast<unsigned char>(byteCh));
            }
            binIn.close();

            std::filesystem::path schemaMismatchBackup = c5Dir / "schema_mismatch_backup.txt";
            {
                std::ofstream ofs(schemaMismatchBackup, std::ios::binary);
                ofs << "MJSR version 1.0.0\n"
                    << "<database>\n"
                    << hexStream.str() << "\n"
                    << "</database>\n";
            }
            Expect(KeyKeyPhrase_ImportFile(c5DbPath.c_str(), schemaMismatchBackup.wstring().c_str()) == 0,
                   "C5: Import returns 0 when attached <database> lacks user_bigram_cache table");
            Expect(verifyBigramPreserved(),
                   "C5: Pre-existing user_bigram_cache row rolled back and preserved on <database> schema mismatch");

            std::filesystem::path textOnlyBackup = c5Dir / "text_only_backup.txt";
            {
                std::ofstream ofs(textOnlyBackup, std::ios::binary);
                ofs << "MJSR version 1.0.0\n"
                    << "\xE4\xBD\xA0\xE5\xA5\xBD\t\xE3\x84\x8B\xE3\x84\xA7\xCB\x87,\xE3\x84\x8F\xE3\x84\xA0\xCB\x87\t-0.001\t0\n";
            }
            Expect(KeyKeyPhrase_ImportFile(c5DbPath.c_str(), textOnlyBackup.wstring().c_str()) == 1 &&
                   verifyBigramPreserved(),
                   "C5: Text-only phrase backup (no <database> section) succeeds and preserves local cache");

            Expect(KeyKeyPhrase_ExportFile(c5DbPath.c_str(), c5Dir.wstring().c_str()) == 0,
                   "C4c: Export returns 0 when destination cannot be written");

            sqlite3_close(db);
        }
    }

    // 14. (C6) Installing a new .cin table AFTER KeyKeyEngineRuntime construction is discovered on reload
    {
        std::filesystem::path liveCinUserDir = tempUser / "LiveCinReloadUser";
        std::filesystem::create_directories(liveCinUserDir, ec);
        KeyKeyEngineRuntime liveRt(dataDir, liveCinUserDir.wstring(), "zh_TW", false);
        Expect(liveRt.isInitialized(), "C6: Live .cin runtime initialized prior to .cin installation");

        auto hasLiveCin = [&]() -> bool {
            for (const auto& im : liveRt.availableInputMethods()) {
                if (im.identifier == "Generic-liveadded-cin") return true;
            }
            return false;
        };
        Expect(!hasLiveCin(), "C6: Generic-liveadded-cin absent before .cin file is installed");

        auto existingSession = liveRt.createSession();
        existingSession->activate();

        std::filesystem::path genericDir = liveCinUserDir / "DataTables" / "Generic";
        std::filesystem::create_directories(genericDir, ec);
        {
            std::ofstream ofs(genericDir / "liveadded.cin", std::ios::binary);
            ofs << "%gen_inp\n"
                << "%ename LiveAdded\n"
                << "%cname \xE5\x8D\xB3\xE6\x99\x82\xE5\xAD\x97\xE8\xA1\xA8\n"
                << "%selkey 123456789\n"
                << "%keyname begin\n"
                << "z \xE5\x8D\xB3\n"
                << "%keyname end\n"
                << "%chardef begin\n"
                << "z \xE5\x8D\xB3\xE6\x99\x82\xE7\x94\x9F\xE6\x95\x88\n"
                << "%chardef end\n";
        }

        liveRt.checkAndReloadConfigIfNeeded(true);
        Expect(hasLiveCin(), "C6: Generic-liveadded-cin discovered by running runtime after checkAndReloadConfigIfNeeded");
        Expect(liveRt.setPrimaryInputMethod("Generic-liveadded-cin"),
               "C6: Running runtime selects newly installed Generic-liveadded-cin and persists plist");

        existingSession->handleOVKey('z', 0);
        KeyKeyStepResult liveCommit = existingSession->handleOVKey(OVKeyCode::Space, 0);
        Expect(liveCommit.committedText == L"\u5373\u6642\u751F\u6548",
               "C6: Pre-existing session types with newly installed Generic-liveadded-cin without restart");
        existingSession->deactivate();
    }

    // 15. (C7 & mid-composition snapshot) Atomic Rust plist write retry/dirty state + mid-composition mode toggles
    {
        std::filesystem::path c7Dir = tempUser / "PlistRetryC7";
        std::filesystem::create_directories(c7Dir, ec);
        std::filesystem::path testPlistPath = c7Dir / "retry.plist";
        std::string testPlistUtf8 = KeyKeyEngineRuntime::WideToUtf8(testPlistPath.wstring());

        KeyKeyPlistWriter plist(testPlistUtf8, false);
        plist.setString("Stage", "Initial");
        Expect(plist.write(), "C7: Initial KeyKeyPlistWriter::write() succeeds");

        HANDLE hShortLock = CreateFileW(testPlistPath.c_str(), GENERIC_READ, 0, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        Expect(hShortLock != INVALID_HANDLE_VALUE, "Acquired short exclusive reader lock on plist");
        std::thread releaseThread([hShortLock]() {
            Sleep(30);
            if (hShortLock != INVALID_HANDLE_VALUE) {
                CloseHandle(hShortLock);
            }
        });
        plist.setString("Stage", "AfterTransientLock");
        bool transientWriteOk = plist.write();
        releaseThread.join();
        Expect(transientWriteOk, "C7: KeyKeyPlistWriter::write() succeeds across transient sharing violation");

        HANDLE hLongLock = CreateFileW(testPlistPath.c_str(), GENERIC_READ, 0, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        Expect(hLongLock != INVALID_HANDLE_VALUE, "Acquired persistent exclusive lock on plist");
        plist.setString("Stage", "AfterPersistentLock");
        Expect(!plist.write(), "C7: KeyKeyPlistWriter::write() returns false when target stays locked past retry window");
        if (hLongLock != INVALID_HANDLE_VALUE) {
            CloseHandle(hLongLock);
        }
        Expect(plist.write(), "C7: Failed KeyKeyPlistWriter::write() kept mirror dirty so subsequent write() succeeds");

        KeyKeyPlistWriter verifyPlist(testPlistUtf8, true);
        Expect(verifyPlist.getString("Stage") == "AfterPersistentLock",
               "C7: Retried KeyKeyPlistWriter::write() persisted updated dictionary value");

        Expect(runtime.setPrimaryInputMethod("SmartMandarin"), "Select SmartMandarin for mid-composition snapshot check");
        auto s = runtime.createSession();
        s->activate();
        std::wstring committed;
        KeyKeyStepResult compRes;
        TypeKeys(*s, "su3cl3", committed, compRes);
        Expect(compRes.composingText == L"\u4F60\u597D", "Active composition 你好 established");

        KeyKeyStepResult fwMid = s->toggleFullWidthModeWithToast();
        Expect(fwMid.composingText == L"\u4F60\u597D", "toggleFullWidthModeWithToast preserves composingText mid-composition");
        s->toggleFullWidthModeWithToast();

        KeyKeyStepResult scMid = s->toggleSimplifiedChineseWithToast();
        Expect(scMid.composingText == L"\u4F60\u597D", "toggleSimplifiedChineseWithToast preserves composingText mid-composition");
        s->toggleSimplifiedChineseWithToast();

        BYTE ctrlAltKeys[256] = {};
        ctrlAltKeys[VK_CONTROL] = 0x80;
        ctrlAltKeys[VK_MENU] = 0x80;
        KeyKeyStepResult punctMid = s->handleVirtualKey(VK_OEM_COMMA, 0, ctrlAltKeys, false, false);
        Expect(punctMid.openPunctuationKeyboard && punctMid.composingText == L"\u4F60\u597D",
               "Ctrl+Alt+, (openPunctuationKeyboard) preserves composingText mid-composition");
        KeyKeyStepResult symMid = s->handleVirtualKey(VK_OEM_PERIOD, 0, ctrlAltKeys, false, false);
        Expect(symMid.openSymbolWindow && symMid.composingText == L"\u4F60\u597D",
               "Ctrl+Alt+. (openSymbolWindow) preserves composingText mid-composition");
        s->clearComposition();
        s->deactivate();
    }

    // 16. Verify 2026 architecture: Windows 11 inbox winsqlite3 >= 3.40, zero-copy KLM mmap, and modern corpus size
    {
        std::string sqliteVer = KeyKeyEngineRuntime::SqliteRuntimeVersion();
        int major = 0, minor = 0;
        if (std::sscanf(sqliteVer.c_str(), "%d.%d", &major, &minor) != 2) {
            major = 0;
            minor = 0;
        }
        Expect(major > 3 || (major == 3 && minor >= 40),
               "2026 winsqlite3.dll runtime >= 3.40 (actual: " + sqliteVer + ")");
        Expect(runtime.isMemoryMappedLexiconActive(),
               "2026 zero-copy KeyKeyLexicon.klm MapViewOfFile is active");
        Expect(runtime.unigramCount() >= 100000,
               "2026 corpus unigram count >= 100,000 (actual: " + std::to_string(runtime.unigramCount()) + ")");
        Expect(runtime.bigramCount() >= 2000,
               "2026 corpus bigram count >= 2,000 (actual: " + std::to_string(runtime.bigramCount()) + ")");
    }

    // 17. Verify all 5 Bopomofo keyboard layouts + OpenCC tw2s phrase conversion
    {
        const std::wstring kNi3 = L"\u310B\u3127\u02C7"; // ㄋㄧˇ
        Expect(KeyKeyEngineRuntime::ComposeBopomofoKeysForTest("Standard", "su3") == kNi3, "Layout Standard: su3 -> ㄋㄧˇ");
        Expect(KeyKeyEngineRuntime::ComposeBopomofoKeysForTest("ETen", "ne3") == kNi3, "Layout ETen: ne3 -> ㄋㄧˇ");
        Expect(KeyKeyEngineRuntime::ComposeBopomofoKeysForTest("Hsu", "nef") == kNi3, "Layout Hsu: nef -> ㄋㄧˇ");
        Expect(KeyKeyEngineRuntime::ComposeBopomofoKeysForTest("ETen26", "nej") == kNi3, "Layout ETen26: nej -> ㄋㄧˇ");
        Expect(KeyKeyEngineRuntime::ComposeBopomofoKeysForTest("HanyuPinyin", "ni3") == kNi3, "Layout HanyuPinyin: ni3 -> ㄋㄧˇ");

        Expect(runtime.setSimplifiedChineseEnabled(true), "Enable OpenCC tw2s filter");
        std::wstring openccPhrase = runtime.convertOutputFilters(L"\u4E00\u76EE\u77AD\u7136"); // 一目瞭然
        Expect(openccPhrase == L"\u4E00\u76EE\u4E86\u7136", "OpenCC tw2s converts 一目瞭然 -> 一目了然");
        std::wstring openccIdentity = runtime.convertOutputFilters(L"\u4E7E\u5366"); // 乾卦
        Expect(openccIdentity == L"\u4E7E\u5366", "OpenCC tw2s preserves multi-char identity phrase exception 乾卦 -> 乾卦");
        Expect(!runtime.setSimplifiedChineseEnabled(false), "Disable OpenCC tw2s filter");
    }

    // 18. (DEF-002) Multi-runtime WAL + user_db_meta.data_version cross-process epoch coherency
    {
        std::filesystem::path epochUserDir = tempUser / "EpochCoherencyUser";
        std::filesystem::create_directories(epochUserDir, ec);
        std::wstring epochDbPath = (epochUserDir / "OVIMMandarinPackage" / "SmartMandarinUserData.db").wstring();

        KeyKeyEngineRuntime rtA(dataDir, epochUserDir.wstring(), "zh_TW", false);
        Expect(rtA.isInitialized(), "DEF-002: Runtime A initialized");
        Expect(rtA.setPrimaryInputMethod("SmartMandarin"), "DEF-002: Runtime A selects SmartMandarin");

        auto sessA = rtA.createSession();
        sessA->activate();

        // Create an unflushed dirty override in Runtime A's in-memory cache by picking candidate #1 for su3cl3.
        std::wstring committed;
        KeyKeyStepResult step;
        TypeKeys(*sessA, "su3cl3", committed, step);
        step = sessA->handleOVKey(OVKeyCode::Down, 0);
        if (step.candidateVisible && !step.candidates.empty()) {
            sessA->selectCandidateAtPageIndex(0);
        }

        // Concurrently, external Preferences / PhraseBridge imports a brand-new user phrase ("擬好" for ㄋㄧˇ,ㄏㄠˇ),
        // bumping user_db_meta.data_version in SQLite WAL.
        Expect(KeyKeyPhrase_AddOrUpdate(epochDbPath.c_str(), L"\u64EC\u597D", L"\u310B\u3127\u02C7,\u310F\u3120\u02C7") == 1,
               "DEF-002: External PhraseBridge inserts custom phrase 擬好 (bumping data_version epoch)");

        // Runtime A deactivates (flush_or_reload_user_cache): sees stale epoch, preserves imported DB, reloads fresh cache!
        sessA->deactivate();
        Expect(KeyKeyPhrase_GetCount(epochDbPath.c_str()) == 1,
               "DEF-002: Runtime A deactivate does not clobber externally imported phrase");

        // Next session in Runtime A immediately composes the externally added phrase 擬好 without restart!
        sessA->activate();
        committed.clear();
        TypeKeys(*sessA, "su3cl3", committed, step);
        Expect(step.composingText == L"\u64EC\u597D",
               "DEF-002: Running Runtime A immediately adopts externally imported phrase 擬好 via epoch reload");
        sessA->deactivate();
    }

    // 19. Regression coverage: 79x79 '_'-leading syllables (在/新/話), Hanyu Pinyin reverse lookup, and mixed-case multi-dot .cin IDs
    {
        Expect(runtime.setPrimaryInputMethod("SmartMandarin"), "Section 19: Select SmartMandarin");
        auto s = runtime.createSession();
        s->activate();

        std::wstring committed;
        KeyKeyStepResult res;
        // 現在: ㄒㄧㄢˋ (vu04) + ㄗㄞˋ (y94, abs="_d")
        TypeKeys(*s, "vu04y94", committed, res);
        Expect(res.composingText == L"\u73FE\u5728", "79x79 '_'-leading syllable: vu04y94 composes 現在");
        s->clearComposition();

        // 電話: ㄉㄧㄢˋ (2u04) + ㄏㄨㄚˋ (cj84, abs="_`")
        TypeKeys(*s, "2u04cj84", committed, res);
        Expect(res.composingText == L"\u96FB\u8A71", "79x79 '_'-leading syllable: 2u04cj84 composes 電話");
        s->clearComposition();

        // 新聞: ㄒㄧㄣ (vup + Space, abs="_;") + ㄨㄣˊ (jp6)
        TypeKeys(*s, "vup jp6", committed, res);
        Expect(res.composingText == L"\u65B0\u805E", "79x79 '_'-leading syllable: vup jp6 composes 新聞");
        s->clearComposition();
        s->deactivate();

        // Auto BPMF lookup for '_'-leading syllables: 在 (ㄗㄞˋ), 新 (ㄒㄧㄣ), 話 (ㄏㄨㄚˋ)
        std::wstring sysDb = (std::filesystem::path(dataDir) / "Databases" / "KeyKey.db").wstring();
        wchar_t rBuf[256] = {};
        Expect(KeyKeyPhrase_GetReadingsForChar(sysDb.c_str(), L"\u5728", rBuf, 256) == 1 &&
               std::wstring(rBuf).find(L"\u3117\u311E\u02CB") != std::wstring::npos,
               "Auto BPMF finds ㄗㄞˋ for 在 (abs='_d')");
        Expect(KeyKeyPhrase_GetReadingsForChar(sysDb.c_str(), L"\u65B0", rBuf, 256) == 1 &&
               std::wstring(rBuf).find(L"\u3112\u3127\u3123") != std::wstring::npos,
               "Auto BPMF finds ㄒㄧㄣ for 新 (abs='_;')");
        Expect(KeyKeyPhrase_GetReadingsForChar(sysDb.c_str(), L"\u8A71", rBuf, 256) == 1 &&
               std::wstring(rBuf).find(L"\u310F\u3128\u311A\u02CB") != std::wstring::npos,
               "Auto BPMF finds ㄏㄨㄚˋ for 話 (abs='_`')");

        // Hanyu Pinyin reverse lookup (exposed in PreferencesForm.cs)
        Expect(runtime.setReverseLookup("ReverseLookup-Mandarin-bpmf-cin-HanyuPinyin"),
               "Enable ReverseLookup-Mandarin-bpmf-cin-HanyuPinyin");
        Expect(runtime.setPrimaryInputMethod("Generic-cj-cin"), "Select Cangjie for Hanyu Pinyin reverse lookup");
        auto pySess = runtime.createSession();
        pySess->activate();
        pySess->handleOVKey('a', 0);
        KeyKeyStepResult pyRes = pySess->handleOVKey(OVKeyCode::Space, 0);
        if (pyRes.candidateVisible) {
            pyRes = pySess->handleOVKey('1', 0);
        }
        Expect(pyRes.committedText == L"\u65E5" && pyRes.toolTipText.find(L"ri4") != std::wstring::npos,
               "ReverseLookup-Mandarin-bpmf-cin-HanyuPinyin emits ri4 tooltip for 日");
        pySess->deactivate();
        Expect(runtime.setReverseLookup(""), "Reset reverse lookup to disabled");

        // Mixed-case & multi-dot custom .cin ID alignment with PreferencesForm.cs
        std::filesystem::path mixedUserDir = tempUser / "MixedCaseCinUser";
        std::filesystem::path mixedGenDir = mixedUserDir / "DataTables" / "Generic";
        std::filesystem::create_directories(mixedGenDir, ec);
        {
            std::ofstream ofs(mixedGenDir / "Boshiamy.v2.cin", std::ios::binary);
            ofs << "%gen_inp\n"
                << "%ename BoshiamyV2\n"
                << "%cname \xE5\x98\xB8\xE8\x9D\xA6\xE7\xB1\xB3\n"
                << "%selkey 123456789\n"
                << "%keyname begin\n"
                << "q \xE6\xB8\xAC\n"
                << "%keyname end\n"
                << "%chardef begin\n"
                << "q \xE5\xA4\x9A\xE9\xBB\x9E\xE6\xB8\xAC\xE8\xA9\xA6\n"
                << "%chardef end\n";
        }
        KeyKeyEngineRuntime mixedRt(dataDir, mixedUserDir.wstring(), "zh_TW", false);
        Expect(mixedRt.isInitialized(), "Mixed-case multi-dot .cin runtime initialized");
        Expect(mixedRt.setPrimaryInputMethod("Generic-Boshiamy-v2-cin"),
               "Discovers and selects Generic-Boshiamy-v2-cin matching PreferencesForm.cs ID derivation");
        auto ms = mixedRt.createSession();
        ms->activate();
        ms->handleOVKey('q', 0);
        KeyKeyStepResult mr = ms->handleOVKey(OVKeyCode::Space, 0);
        Expect(mr.committedText == L"\u591A\u9EDE\u6E2C\u8A66",
               "Mixed-case multi-dot Generic-Boshiamy-v2-cin commits 多點測試");
        ms->deactivate();
    }

    // 20. Generic module management (Screenshot 1), authentic .cin import (UTF-8 spaces + CP950 Big5),
    //     and UseDynamicFrequency MRU candidate ordering with cross-process persistence (Screenshot 2)
    {
        std::filesystem::path genUser = tempUser / "GenericMgmtAndMru";
        std::filesystem::path genDir = genUser / "DataTables" / "Generic";
        std::filesystem::create_directories(genDir, ec);

        // 20a. Custom UTF-8 HK.cin with multi-word space value, 6-char code, and multi-candidate key
        {
            std::ofstream ofs(genDir / "HK.cin", std::ios::binary);
            ofs << "%gen_inp\n"
                << "%ename HK\n"
                << "%cname HK\n"
                << "%selkey 123456789\n"
                << "%keyname begin\n"
                << "a A\n"
                << "b B\n"
                << "c C\n"
                << "d D\n"
                << "e E\n"
                << "f F\n"
                << "h H\n"
                << "k K\n"
                << "%keyname end\n"
                << "%chardef begin\n"
                << "a \xE9\xA6\x99\n"
                << "a \xE6\xB8\xAF\n"
                << "a \xE4\xB9\x9D\n"
                << "a \xE9\xBE\x8D\n"
                << "hk Hong Kong\n"
                << "abcdef \xE9\x95\xB7\xE7\xA2\xBC\n"
                << "%chardef end\n";
        }
        // 20b. Legacy CP950/Big5 encoded .cin ("\xAD\xBB\xB4\xE4" == "香港")
        {
            std::ofstream ofs(genDir / "Big5Test.cin", std::ios::binary);
            ofs << "%gen_inp\n"
                << "%ename Big5Test\n"
                << "%cname \xAD\xBB\xB4\xE4\n"
                << "%selkey 123456789\n"
                << "%keyname begin\n"
                << "a A\n"
                << "%keyname end\n"
                << "%chardef begin\n"
                << "a \xAD\xBB\xB4\xE4\n"
                << "%chardef end\n";
        }

        // Screenshot 1 plist: suppress all 4 built-in modules & disable Ctrl+\ toggle
        {
            std::ofstream ofs(genUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
            ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\"><dict>\n"
                << "  <key>PrimaryInputMethod</key><string>SmartMandarin</string>\n"
                << "  <key>ToggleInputMethodWithControlBackslash</key><string>false</string>\n"
                << "  <key>ModulesSuppressedFromUI</key><array>\n"
                << "    <string>SmartCantonese</string>\n"
                << "    <string>Generic-Relaxhk-cin</string>\n"
                << "    <string>SmartMandarin</string>\n"
                << "    <string>TraditionalMandarin</string>\n"
                << "    <string>Generic-cj5-hk-cin</string>\n"
                << "    <string>Generic-simplex5-hk-cin</string>\n"
                << "    <string>Generic-cj-cin</string>\n"
                << "    <string>Generic-simplex-cin</string>\n"
                << "    <string>Generic-stroke5-cin</string>\n"
                << "    <string>Generic-Big5Test-cin</string>\n"
                << "  </array>\n"
                << "</dict></plist>\n";
        }
        // Screenshot 2 plist for HK.cin
        {
            std::ofstream ofs(genUser / "com.keykeywin.KeyKey.Generic-HK-cin.plist", std::ios::binary);
            ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\"><dict>\n"
                << "  <key>MaximumRadicalLength</key><string>20</string>\n"
                << "  <key>ShouldCommitAtMaximumRadicalLength</key><string>false</string>\n"
                << "  <key>UseDynamicFrequency</key><string>true</string>\n"
                << "  <key>ClearReadingBufferAtCompositionError</key><string>false</string>\n"
                << "  <key>ComposeWhileTyping</key><string>true</string>\n"
                << "  <key>UseSpaceAsFirstCandidateSelectionKey</key><string>false</string>\n"
                << "</dict></plist>\n";
        }

        KeyKeyEngineRuntime rtA(dataDir, genUser.wstring(), "zh_TW", false);
        KeyKeyEngineRuntime rtB(dataDir, genUser.wstring(), "zh_TW", false);
        Expect(rtA.isInitialized() && rtB.isInitialized(), "Section 20: Generic/MRU runtimes initialized");
        Expect(rtA.primaryInputMethod() == "Generic-HK-cin",
               "Section 20: Suppressed SmartMandarin auto-reconciles primary IM to Generic-HK-cin");
        Expect(!rtA.appearanceSettings().toggleInputMethodWithCtrlBackslash,
               "Section 20: ToggleInputMethodWithControlBackslash=false propagates through Rust FFI");

        auto sA = rtA.createSession();
        sA->activate();

        // Ctrl+\ must pass through when ToggleInputMethodWithControlBackslash=false
        BYTE ctrlState[256] = {};
        ctrlState[VK_CONTROL] = 0x80;
        KeyKeyStepResult ctrlBs = sA->handleVirtualKey(VK_OEM_5, 0, ctrlState, false, false);
        Expect(!ctrlBs.handled && rtA.primaryInputMethod() == "Generic-HK-cin",
               "Section 20: Ctrl+\\ passes through when disabled in preferences");

        // Auto compose on typing + MRU dynamic candidate ordering (pick #3 九)
        KeyKeyStepResult rA = sA->handleOVKey('a', 0);
        Expect(rA.candidateVisible && rA.candidates.size() == 4 &&
               rA.candidates[0] == L"\u9999" && rA.candidates[2] == L"\u4E5D",
               "Section 20: HK.cin auto-composes [香, 港, 九, 龍]");
        KeyKeyStepResult pick3 = sA->handleOVKey('3', 0);
        Expect(pick3.committedText == L"\u4E5D", "Section 20: Picking candidate 3 commits 九");

        // Immediately typing 'a' again puts 九 in front!
        KeyKeyStepResult rA2 = sA->handleOVKey('a', 0);
        Expect(rA2.candidateVisible && !rA2.candidates.empty() && rA2.candidates[0] == L"\u4E5D",
               "Section 20: Recently chosen candidate 九 moves to front immediately");
        sA->handleOVKey(OVKeyCode::Esc, 0);

        // Multi-word value with spaces ("Hong Kong") and 6-char radical length ("abcdef" -> 長碼)
        sA->handleOVKey('h', 0);
        sA->handleOVKey('k', 0);
        KeyKeyStepResult spVal = sA->handleOVKey(OVKeyCode::Space, 0);
        Expect(spVal.committedText == L"Hong Kong",
               "Section 20: Authentic .cin preserves multi-word values containing spaces (Hong Kong)");

        for (char ch : std::string("abcdef")) {
            sA->handleOVKey(static_cast<uint32_t>(ch), 0);
        }
        KeyKeyStepResult longCode = sA->handleOVKey(OVKeyCode::Space, 0);
        Expect(longCode.committedText == L"\u9577\u78BC",
               "Section 20: MaximumRadicalLength=20 accepts 6-char radical codes (長碼)");
        sA->deactivate();

        // Cross-process MRU persistence: rtB reloads SQLite data_version epoch and sees 九 in front!
        rtB.checkAndReloadConfigIfNeeded(true);
        auto sB = rtB.createSession();
        sB->activate();
        KeyKeyStepResult rB = sB->handleOVKey('a', 0);
        Expect(rB.candidateVisible && !rB.candidates.empty() && rB.candidates[0] == L"\u4E5D",
               "Section 20: Cross-process Runtime B loads MRU candidate 九 in front via SmartMandarinUserData.db");
        sB->handleOVKey(OVKeyCode::Esc, 0);

        // CP950 Big5 .cin end-to-end check
        Expect(rtB.setPrimaryInputMethod("Generic-Big5Test-cin"), "Section 20: Select CP950 Big5Test.cin");
        sB->handleOVKey('a', 0);
        KeyKeyStepResult big5Res = sB->handleOVKey(OVKeyCode::Space, 0);
        Expect(big5Res.committedText == L"\u9999\u6E2F",
               "Section 20: CP950 Big5 .cin decodes and commits 香港 cleanly");
        sB->deactivate();
    }

    // 21. 4-Phase Lovable Modernization: Golden Traditional Chinese Mandarin corpus accuracy, bilingual/numpad passthrough,
    //     Tab 斷詞, Ctrl+2 quick save, inline exclusion + PhraseBridge restore, McBopomofo import,
    //     UserCannedMessages hot-reload, Ctrl+Alt+G repeat commit, and offline OneKey palette.
    {
        std::filesystem::path modUser = tempUser / "ModernizationPhase1to4";
        std::filesystem::create_directories(modUser, ec);
        KeyKeyEngineRuntime modRt(dataDir, modUser.wstring(), "zh_TW", false);
        Expect(modRt.isInitialized(), "Section 21: Modernization runtime initialized");
        Expect(modRt.setPrimaryInputMethod("SmartMandarin"), "Section 21: Select SmartMandarin");

        auto s = modRt.createSession();
        s->activate();

        auto checkCompose = [&](const std::string& keys, const std::wstring& expected, const std::string& desc) {
            s->clearComposition();
            std::wstring comm;
            KeyKeyStepResult r;
            TypeKeys(*s, keys, comm, r);
            Expect(r.composingText == expected, "Section 21 Golden TC: " + desc);
            s->clearComposition();
        };

        // 21a. Region-neutral archaic/Simplified-leakage guard (吃>喫, 個>个, 為>爲) without Taiwan-MOE
        //      orthographic demotion of Hong Kong Traditional Chinese standard forms (裏, 着, 羣, 啓, 污).
        checkCompose("t ", L"\u5403", "ㄔ -> 吃 (not 喫)");
        checkCompose("5k4xu3", L"\u9019\u88E1", "ㄓㄜˋ ㄌㄧˇ -> 這裡");
        checkCompose("ek4", L"\u500B", "ㄍㄜˋ -> 個 (not 个)");
        checkCompose("jo6", L"\u70BA", "ㄨㄟˊ -> 為 (not 爲)");
        {
            // Verify Hong Kong standard glyphs 裏/着/羣 remain available as valid candidates (not deleted/MOE-purged).
            s->clearComposition();
            std::wstring comm;
            KeyKeyStepResult r;
            TypeKeys(*s, "xu3", comm, r);
            KeyKeyStepResult cands = s->handleOVKey(OVKeyCode::Down, 0);
            bool hasLiHk = false;
            for (const auto& c : cands.allCandidates) {
                if (c == L"\u88CF") { hasLiHk = true; break; }
            }
            Expect(hasLiHk, "Section 21a: ㄌㄧˇ retains Hong Kong Traditional form 裏");
            s->clearComposition();
        }

        // 21b. Homophone disambiguation & multi-syllable Traditional Chinese Mandarin sentences
        checkCompose("yji4rm,62u/4", L"\u505A\u6C7A\u5B9A", "ㄗㄨㄛˋ ㄐㄩㄝˊ ㄉㄧㄥˋ -> 做決定");
        checkCompose("yji41u4", L"\u4F5C\u5F0A", "ㄗㄨㄛˋ ㄅㄧˋ -> 作弊");
        checkCompose("y94ru, y94xu4", L"\u518D\u63A5\u518D\u53B2", "ㄗㄞˋ ㄐㄧㄝ ㄗㄞˋ ㄌㄧˋ -> 再接再厲");
        checkCompose("y9456rup4vu. ", L"\u5728\u8077\u9032\u4FEE", "ㄗㄞˋ ㄓˊ ㄐㄧㄣˋ ㄒㄧㄡ -> 在職進修");
        checkCompose("fu/3y94gji ", L"\u8ACB\u518D\u8AAA", "ㄑㄧㄥˇ ㄗㄞˋ ㄕㄨㄛ -> 請再說");
        checkCompose("y94ru8 ", L"\u5728\u5BB6", "ㄗㄞˋ ㄐㄧㄚ -> 在家");
        checkCompose("t/6g4gk4ru4", L"\u7A0B\u5F0F\u8A2D\u8A08", "ㄔㄥˊ ㄕˋ ㄕㄜˋ ㄐㄧˋ -> 程式設計");
        checkCompose("vmp6bp6fu3g4", L"\u5C0B\u4EBA\u555F\u4E8B", "ㄒㄩㄣˊ ㄖㄣˊ ㄑㄧˇ ㄕˋ -> 尋人啟事");
        checkCompose("1j62jo4", L"\u4E0D\u5C0D", "ㄅㄨˊ ㄉㄨㄟˋ -> 不對 (McBopomofo MIT corpus)");
        checkCompose("1j4gj4", L"\u90E8\u7F72", "ㄅㄨˋ ㄕㄨˋ -> 部署 (protected McBopomofo phrase)");
        checkCompose("w03196", L"\u5766\u767D", "ㄊㄢˇ ㄅㄞˊ -> 坦白 (curated MIT Mandarin phrase)");
        checkCompose("5. t;6", L"\u5468\u9577", "ㄓㄡ ㄔㄤˊ -> 周長 (curated MIT Mandarin phrase)");
        checkCompose("rup bj/6c93vul4", L"\u91D1\u878D\u6D77\u562F", "ㄐㄧㄣ ㄖㄨㄥˊ ㄏㄞˇ ㄒㄧㄠˋ -> 金融海嘯");
        checkCompose("rup bj/6z/ 1l4", L"\u91D1\u878D\u98A8\u66B4", "ㄐㄧㄣ ㄖㄨㄥˊ ㄈㄥ ㄅㄠˋ -> 金融風暴");
        {
            s->clearComposition();
            std::wstring comm;
            KeyKeyStepResult r;
            TypeKeys(*s, "w96j0 bp6", comm, r);
            KeyKeyStepResult cands = s->handleOVKey(OVKeyCode::Down, 0);
            bool hasTwRen = false;
            for (const auto& c : cands.allCandidates) {
                if (c == L"\u81FA\u7063\u4EBA") {
                    hasTwRen = true;
                    break;
                }
            }
            Expect(hasTwRen, "Section 21 Golden TC: ㄊㄞˊ ㄨㄢ ㄖㄣˊ retains 臺灣人 in candidate list");
            s->clearComposition();
        }

        // 21c. Mid-sentence bilingual + Numpad passthrough: 我用mac2026寫程式
        {
            std::wstring comm;
            KeyKeyStepResult r;
            TypeKeys(*s, "ji3m/4", comm, r);
            s->handleOVKey('M', OVKeyMask::Shift);
            s->handleOVKey('A', OVKeyMask::Shift);
            s->handleOVKey('C', OVKeyMask::Shift);
            s->handleOVKey('2', OVKeyMask::NumLock);
            s->handleOVKey('0', OVKeyMask::NumLock);
            s->handleOVKey('2', OVKeyMask::NumLock);
            s->handleOVKey('6', OVKeyMask::NumLock);
            TypeKeys(*s, "vu,3t/6g4", comm, r);
            KeyKeyStepResult fin = s->handleOVKey(OVKeyCode::Return, 0);
            Expect(fin.committedText == L"\u6211\u7528mac2026\u5BEB\u7A0B\u5F0F",
                   "Section 21c: Mid-sentence bilingual + Numpad passthrough commits 我用mac2026寫程式");
        }

        // 21d. RepeatLastCommitTextKey (`Ctrl+Alt+G` via handleVirtualKey)
        {
            BYTE caKeys[256] = {};
            caKeys[VK_CONTROL] = 0x80;
            caKeys[VK_MENU] = 0x80;
            KeyKeyStepResult rep = s->handleVirtualKey('G', 0, caKeys, false, false);
            Expect(rep.handled && rep.committedText == L"\u6211\u7528mac2026\u5BEB\u7A0B\u5F0F",
                   "Section 21d: Ctrl+Alt+G repeats last committed text 我用mac2026寫程式");
        }

        // 21e. Tab 斷詞, Ctrl+2 quick save, inline Delete exclusion + PhraseBridge restoration
        {
            std::wstring comm;
            KeyKeyStepResult r;
            TypeKeys(*s, "su3cl3", comm, r);
            Expect(r.composingText == L"\u4F60\u597D", "Section 21e: su3cl3 composes 你好");

            // Ctrl+2 quick-saves 你好
            KeyKeyStepResult qsave = s->handleOVKey('2', OVKeyMask::Ctrl);
            Expect(qsave.toolTipText.find(L"\u4F60\u597D") != std::wstring::npos,
                   "Section 21e: Ctrl+2 saves 2-char phrase before cursor");

            // Open candidate window and press Delete to exclude 你好
            KeyKeyStepResult cand = s->handleOVKey(OVKeyCode::Down, 0);
            Expect(cand.candidateVisible && !cand.candidates.empty() && cand.candidates[0] == L"\u4F60\u597D",
                   "Section 21e: Candidate window highlights 你好");
            KeyKeyStepResult delRes = s->handleOVKey(OVKeyCode::Delete, 0);
            Expect(delRes.handled && delRes.toolTipText.find(L"\u4F60\u597D") != std::wstring::npos,
                   "Section 21e: Inline Delete excludes highlighted candidate 你好");
            s->clearComposition();

            std::wstring modDb = (modUser / "OVIMMandarinPackage" / "SmartMandarinUserData.db").wstring();
            Expect(KeyKeyPhrase_GetExclusionCount(modDb.c_str()) == 1,
                   "Section 21e: Exclusion persisted to SmartMandarinUserData.db");
            Expect(KeyKeyPhrase_RemoveExclusion(modDb.c_str(), L"\u4F60\u597D", L"\u310B\u3127\u02C7,\u310F\u3120\u02C7") == 1,
                   "Section 21e: PhraseBridge RemoveExclusion restores 你好");
            Expect(KeyKeyPhrase_GetExclusionCount(modDb.c_str()) == 0,
                   "Section 21e: Exclusion count returns to 0 after restore");

            // Tab 斷詞 splits multi-syllable 測試 silently (no unsolicited floating tooltip)
            TypeKeys(*s, "hk4g4", comm, r);
            Expect(r.composingText == L"\u6E2C\u8A66", "Section 21e: hk4g4 composes 測試");
            s->handleOVKey(OVKeyCode::Left, 0);
            KeyKeyStepResult tabBreak = s->handleOVKey(OVKeyCode::Tab, 0);
            Expect(tabBreak.handled && tabBreak.toolTipText.empty(),
                   "Section 21e: Tab inserts forced word boundary silently without floating tooltip");
            s->clearComposition();
        }

        // 21f. Universal McBopomofo/vChewing phrase import via PhraseBridge
        {
            std::wstring modDb = (modUser / "OVIMMandarinPackage" / "SmartMandarinUserData.db").wstring();
            std::filesystem::path mcPath = modUser / "mcbopomofo.txt";
            {
                std::ofstream ofs(mcPath, std::ios::binary);
                ofs << "# format org.openvanilla.mcbopomofo.sorted\n"
                    << "\xE5\xB0\x8F\xE9\xBA\xA5\xE6\xB3\xA8\xE9\x9F\xB3 "
                    << "\xE3\x84\x92\xE3\x84\xA7\xE3\x84\xA0\xCB\x87-\xE3\x84\x87\xE3\x84\x9E\xCB\x8B-\xE3\x84\x93\xE3\x84\xA8\xCB\x8B-\xE3\x84\xA7\xE3\x84\xA3\n";
            }
            Expect(KeyKeyPhrase_ImportFile(modDb.c_str(), mcPath.wstring().c_str()) == 1 &&
                   KeyKeyPhrase_GetCount(modDb.c_str()) >= 1,
                   "Section 21f: PhraseBridge imports McBopomofo hyphenated data.txt cleanly");
        }

        // 21g. UserCannedMessages.plist live hot-reload into runtime.symbolCategories()
        {
            std::filesystem::path cannedPath = modUser / "UserCannedMessages.plist";
            {
                std::ofstream ofs(cannedPath, std::ios::binary);
                ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                    << "<plist version=\"1.0\"><dict><key>CannedMessages</key><array>\n"
                    << "<dict><key>Name</key><string>\xE6\x88\x91\xE7\x9A\x84\xE7\xBD\x90\xE9\xA0\xAD</string>"
                    << "<key>IsSymbolButtonList</key><string>false</string>"
                    << "<key>Messages</key><array><string>hello@keykeywin.dev</string></array></dict>\n"
                    << "</array></dict></plist>\n";
            }
            modRt.checkAndReloadConfigIfNeeded(true);
            auto cats = modRt.symbolCategories();
            bool foundUserCat = false;
            for (const auto& c : cats) {
                if (c.name == L"\u6211\u7684\u7F50\u982D" && !c.items.empty() && c.items[0] == L"hello@keykeywin.dev") {
                    foundUserCat = true;
                    break;
                }
            }
            Expect(foundUserCat, "Section 21g: UserCannedMessages.plist hot-reloads into symbolCategories()");

            // Signaled live hot-reload (no force=true, no intervening key): edit RepeatLastCommitTextKey='r'
            // and UserCannedMessages.plist, signal event, and immediately press Ctrl+Alt+R, Ctrl+Alt+, and Ctrl+Alt+..
            {
                std::ofstream pfs(modUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
                pfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                    << "<plist version=\"1.0\"><dict>\n"
                    << "<key>PrimaryInputMethod</key><string>SmartMandarin</string>\n"
                    << "<key>RepeatLastCommitTextKey</key><string>r</string>\n"
                    << "<key>OneKeyTriggerKey</key><string>&#96;</string>\n"
                    << "</dict></plist>\n";
            }
            {
                std::ofstream cfs(cannedPath, std::ios::binary);
                cfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                    << "<plist version=\"1.0\"><dict><key>CannedMessages</key><array>\n"
                    << "<dict><key>Name</key><string>\xE6\x88\x91\xE7\x9A\x84\xE7\xBD\x90\xE9\xA0\xAD</string>"
                    << "<key>IsSymbolButtonList</key><string>false</string>"
                    << "<key>Messages</key><array><string>live-signal@keykeywin.dev</string></array></dict>\n"
                    << "</array></dict></plist>\n";
            }
            KeyKeyEngineRuntime::SignalConfigReloadEvent();

            BYTE caKeys[256] = {};
            caKeys[VK_CONTROL] = 0x80;
            caKeys[VK_MENU] = 0x80;
            KeyKeyStepResult repNew = s->handleVirtualKey('R', 0, caKeys, false, false);
            Expect(repNew.handled && repNew.committedText == L"\u6211\u7528mac2026\u5BEB\u7A0B\u5F0F",
                   "Section 21g: Signaled reload activates new RepeatLastCommitTextKey (Ctrl+Alt+R) on first press");

            // Update UserCannedMessages.plist again and verify Ctrl+Alt+, triggers signaled reload directly.
            {
                std::ofstream cfs(cannedPath, std::ios::binary);
                cfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                    << "<plist version=\"1.0\"><dict><key>CannedMessages</key><array>\n"
                    << "<dict><key>Name</key><string>\xE6\x88\x91\xE7\x9A\x84\xE7\xBD\x90\xE9\xA0\xAD</string>"
                    << "<key>IsSymbolButtonList</key><string>false</string>"
                    << "<key>Messages</key><array><string>symbol-hotkey@keykeywin.dev</string></array></dict>\n"
                    << "</array></dict></plist>\n";
            }
            KeyKeyEngineRuntime::SignalConfigReloadEvent();
            KeyKeyStepResult punctKey = s->handleVirtualKey(VK_OEM_COMMA, 0, caKeys, false, false);
            Expect(punctKey.handled && punctKey.openPunctuationKeyboard && !punctKey.openSymbolWindow,
                   "Section 21g: Ctrl+Alt+, opens PunctuationKeyboardWindow");
            KeyKeyStepResult symKey = s->handleVirtualKey(VK_OEM_PERIOD, 0, caKeys, false, false);
            Expect(symKey.handled && symKey.openSymbolWindow,
                   "Section 21g: Ctrl+Alt+. handles and opens SymbolWindow after signaled reload");
            bool foundSignaledSym = false;
            for (const auto& c : modRt.symbolCategories()) {
                if (c.name == L"\u6211\u7684\u7F50\u982D" && !c.items.empty() && c.items[0] == L"symbol-hotkey@keykeywin.dev") {
                    foundSignaledSym = true;
                    break;
                }
            }
            Expect(foundSignaledSym,
                   "Section 21g: Ctrl+Alt+, refreshes UserCannedMessages.plist live before opening SymbolWindow");
        }

        // 21h. Offline OneKey (`) command palette: `` -> `, `12345 -> financial numerals, `=25*4 -> 100, `u3007 -> 〇
        {
            KeyKeyStepResult o1 = s->handleOVKey('`', 0);
            Expect(o1.candidateVisible && o1.composingText == L"`", "Section 21h: Idle ` opens OneKey palette");
            KeyKeyStepResult o2 = s->handleOVKey('`', 0);
            Expect(o2.committedText == L"`" && !o2.candidateVisible, "Section 21h: Double-backtick commits literal `");

            s->handleOVKey('`', 0);
            for (char ch : std::string("12345")) s->handleOVKey(static_cast<uint32_t>(ch), 0);
            KeyKeyStepResult numRes = s->handleOVKey(OVKeyCode::Return, 0);
            Expect(numRes.committedText == L"\u58F9\u842C\u8CB3\u4EDF\u53C3\u4F70\u8086\u62FE\u4F0D",
                   "Section 21h: OneKey `12345 commits 壹萬貳仟參佰肆拾伍");

            s->handleOVKey('`', 0);
            for (char ch : std::string("=25*4")) s->handleOVKey(static_cast<uint32_t>(ch), 0);
            KeyKeyStepResult calcRes = s->handleOVKey(OVKeyCode::Return, 0);
            Expect(calcRes.committedText == L"100", "Section 21h: OneKey `=25*4 commits 100");

            s->handleOVKey('`', 0);
            for (char ch : std::string("u3007")) s->handleOVKey(static_cast<uint32_t>(ch), 0);
            KeyKeyStepResult uniRes = s->handleOVKey(OVKeyCode::Return, 0);
            Expect(uniRes.committedText == L"\u3007", "Section 21h: OneKey `u3007 commits 〇");

            s->handleOVKey('`', 0);
            for (char ch : std::string("u+3007")) s->handleOVKey(static_cast<uint32_t>(ch), 0);
            KeyKeyStepResult uniPlusRes = s->handleOVKey(OVKeyCode::Return, 0);
            Expect(uniPlusRes.committedText == L"\u3007", "Section 21h: OneKey `u+3007 commits 〇 (not hijacked by calculator)");

            s->handleOVKey('`', 0);
            KeyKeyStepResult bSlashRes;
            for (char ch : std::string("b2/3")) bSlashRes = s->handleOVKey(static_cast<uint32_t>(ch), 0);
            bool hasDeng = false;
            for (const auto& c : bSlashRes.allCandidates) {
                if (c.find(L"\u7B49") == 0) { hasDeng = true; break; }
            }
            Expect(bSlashRes.candidateVisible && hasDeng,
                   "Section 21h: OneKey `b2/3 reverse-looks up ㄉㄥˇ (等) without calculator hijack");
            s->clearComposition();

            s->handleOVKey('`', 0);
            KeyKeyStepResult bDashRes;
            for (char ch : std::string("b-4")) bDashRes = s->handleOVKey(static_cast<uint32_t>(ch), 0);
            bool hasEr = false;
            for (const auto& c : bDashRes.allCandidates) {
                if (c.find(L"\u4E8C") == 0) { hasEr = true; break; }
            }
            Expect(bDashRes.candidateVisible && hasEr,
                   "Section 21h: OneKey `b-4 reverse-looks up ㄦˋ (二) without calculator hijack");
            s->clearComposition();
        }

        s->deactivate();
    }

    // 22. Hong Kong Focus, Zero-ROC Audit & First-Class Cantonese / Customized .cin Workflow
    {
        std::filesystem::path hkUser = tempUser / "HongKongCantoneseCin";
        std::filesystem::path hkGenDir = hkUser / "DataTables" / "Generic";
        std::filesystem::create_directories(hkGenDir, ec);

        // Install custom Cantonese .cin (multi-char phrases + HKSCS Plane-2 SIP 𨋢 U+282E2, NO custom plist!)
        {
            std::ofstream ofs(hkGenDir / "Cantonese.cin", std::ios::binary);
            ofs << "%gen_inp\n"
                << "%ename Cantonese\n"
                << "%tcname \xE5\xBB\xA3\xE6\x9D\xB1\xE8\xA9\xB1\n"
                << "%selkey 123456789\n"
                << "%keyname begin\n"
                << "m m\ng g\no o\ni i\nh h\ne e\nl l\np p\n"
                << "%keyname end\n"
                << "%chardef begin\n"
                << "m \xE5\x94\x94\n"
                << "mg \xE4\xBA\x94\n"
                << "mgoi \xE5\x94\x94\xE8\xA9\xB2\n"
                << "heoi \xE5\x8E\xBB\n"
                << "heoi \xE5\xA2\x9F\n"
                << "lip \xF0\xA8\x8B\xA2\n"
                << "%chardef end\n";
        }

        // Opt in to OneKey (`) explicitly for Section 22a zero-ROC & HKSCS OneKey verification
        {
            std::ofstream pfs(hkUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
            pfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\"><dict>\n"
                << "  <key>OneKeyTriggerKey</key><string>&#96;</string>\n"
                << "</dict></plist>\n";
        }
        KeyKeyEngineRuntime hkRt(dataDir, hkUser.wstring(), "zh_HK", false);
        Expect(hkRt.isInitialized(), "Section 22: zh_HK runtime initialized cleanly");
        bool hasCannedSymZh = false;
        for (const auto& c : hkRt.symbolCategories()) {
            if (c.name == L"\u5E38\u7528\u7B26\u865F") { hasCannedSymZh = true; break; }
        }
        Expect(hasCannedSymZh,
               "Section 22: zh_HK resolves Traditional Chinese CannedMessages symbol categories");
        Expect(hkRt.setPrimaryInputMethod("Generic-Cantonese-cin"),
               "Section 22: Select customized Cantonese.cin");
        Expect(hkRt.primaryInputMethodLocalizedName() == L"\u5EE3\u6771\u8A71",
               "Section 22: zh_HK displays %tcname 廣東話 for Cantonese.cin");

        auto hs = hkRt.createSession();
        hs->activate();

        // 22a. OneKey root, `d`, and `12345`: ZERO ROC (民國/中華民國), ZERO NTD (新台幣), HK DD/MM/YYYY + 港幣
        KeyKeyStepResult okRoot = hs->handleOVKey('`', 0);
        bool hasRoc = false;
        bool hasHkDate = false;
        for (const auto& c : okRoot.allCandidates) {
            if (c.find(L"\u6C11\u570B") != std::wstring::npos) hasRoc = true;
            if (c.find(L"DD/MM/YYYY") != std::wstring::npos) hasHkDate = true;
        }
        Expect(okRoot.candidateVisible && !hasRoc && hasHkDate,
               "Section 22a: OneKey root offers Hong Kong DD/MM/YYYY date and zero ROC dates");
        KeyKeyStepResult okD = hs->handleOVKey('d', 0);
        for (const auto& c : okD.allCandidates) {
            if (c.find(L"\u6C11\u570B") != std::wstring::npos) hasRoc = true;
        }
        Expect(okD.candidateVisible && !hasRoc,
               "Section 22a: OneKey `d` contains zero ROC dates");
        hs->handleOVKey(OVKeyCode::Esc, 0);

        hs->handleOVKey('`', 0);
        KeyKeyStepResult okNum;
        for (char ch : std::string("12345")) okNum = hs->handleOVKey(static_cast<uint32_t>(ch), 0);
        bool hasHkd = false;
        bool hasNtd = false;
        for (const auto& c : okNum.allCandidates) {
            if (c == L"\u6E2F\u5E63\u58F9\u842C\u8CB3\u4EDF\u53C3\u4F70\u8086\u62FE\u4F0D\u5713\u6B63") hasHkd = true;
            if (c.find(L"\u65B0\u53F0\u5E63") != std::wstring::npos) hasNtd = true;
        }
        Expect(hasHkd && !hasNtd,
               "Section 22a: OneKey `12345` outputs Hong Kong Dollar 港幣壹萬貳仟參佰肆拾伍圓正 and zero NTD");
        hs->handleOVKey(OVKeyCode::Esc, 0);

        // 22b. Cantonese .cin default ComposeWhileTyping + dynamic frequency promotion (no custom plist), single-key Backspace, Shift+A passthrough, HKSCS 𨋢
        KeyKeyStepResult hCand;
        for (char ch : std::string("heoi")) hCand = hs->handleOVKey(static_cast<uint32_t>(ch), 0);
        Expect(hCand.candidateVisible && hCand.candidates.size() == 2 && hCand.candidates[0] == L"\u53BB",
               "Section 22b: Cantonese.cin auto-composes live and lists [去, 墟]");
        KeyKeyStepResult bsOpen = hs->handleOVKey(OVKeyCode::Backspace, 0);
        Expect(bsOpen.composingText == L"heo",
               "Section 22b: Single Backspace inside Generic candidate popup pops last key to heo");
        hs->handleOVKey('i', 0);
        hs->handleOVKey(OVKeyCode::Space, 0);
        KeyKeyStepResult pick2 = hs->handleOVKey('2', 0);
        Expect(pick2.committedText == L"\u589F", "Section 22b: Picking #2 commits 墟");

        KeyKeyStepResult hCand2;
        for (char ch : std::string("heoi")) hCand2 = hs->handleOVKey(static_cast<uint32_t>(ch), 0);
        Expect(hCand2.candidateVisible && hCand2.candidates[0] == L"\u589F",
               "Section 22b: Default-on dynamic frequency moves 墟 to front without manual plist setup");

        KeyKeyStepResult shiftA = hs->handleOVKey('A', OVKeyMask::Shift);
        Expect(shiftA.committedText == L"a" && !shiftA.candidateVisible,
               "Section 22b: Shift+A inside open Cantonese .cin candidate panel commits 'a' directly");

        for (char ch : std::string("lip")) hs->handleOVKey(static_cast<uint32_t>(ch), 0);
        KeyKeyStepResult hkscsCommit = hs->handleOVKey(OVKeyCode::Space, 0);
        Expect(hkscsCommit.committedText == L"\U000282E2",
               "Section 22b: Cantonese .cin commits HKSCS Plane-2 SIP character 𨋢 (U+282E2)");

        hs->handleOVKey('`', 0);
        for (char ch : std::string("u282E2")) hs->handleOVKey(static_cast<uint32_t>(ch), 0);
        KeyKeyStepResult uSip = hs->handleOVKey(OVKeyCode::Return, 0);
        Expect(uSip.committedText == L"\U000282E2",
               "Section 22b: OneKey `u282E2` commits HKSCS Plane-2 SIP character 𨋢");

        hs->handleOVKey('`', 0);
        KeyKeyStepResult wcCant;
        for (char ch : std::string("cmg*")) wcCant = hs->handleOVKey(static_cast<uint32_t>(ch), 0);
        bool foundMgoi = false;
        for (const auto& c : wcCant.allCandidates) {
            if (c.find(L"\u5514\u8A72") == 0 && c.find(L"mgoi") != std::wstring::npos) {
                foundMgoi = true;
                break;
            }
        }
        Expect(wcCant.candidateVisible && foundMgoi,
               "Section 22b: OneKey `cmg*` searches active Cantonese .cin with wildcard and custom code label");
        hs->handleOVKey(OVKeyCode::Esc, 0);

        hs->deactivate();
    }

    // 23. First-Class SmartCantonese (Yale Default, Jyutping, SidneyLau, EduHK) & Complete HK Suite
    {
        std::filesystem::path cantoUser = tempUser / "CantoneseSuite";
        std::filesystem::create_directories(cantoUser, ec);

        KeyKeyEngineRuntime cRt(dataDir, cantoUser.wstring(), "zh_HK", false);
        Expect(cRt.isInitialized(), "Section 23: Cantonese/HK runtime initialized");
        Expect(cRt.primaryInputMethod() == "SmartCantonese",
               "Section 23: Fresh runtime defaults PrimaryInputMethod to SmartCantonese");
        {
            std::wstring sysKlm = (std::filesystem::path(dataDir) / "Databases" / "KeyKeyLexicon.klm").wstring();
            wchar_t cantoLookup[256] = {};
            Expect(KeyKeyPhrase_GetReadingsForChar(sysKlm.c_str(), L"@CANTO:\u5514", cantoLookup, 256) == 1 &&
                   std::wstring(cantoLookup).find(L"\u7CB5:m") != std::wstring::npos,
                   "Section 23: PhraseBridge GetReadingsForChar(@CANTO:唔) reads KeyKeyLexicon.klm directly -> 粵:m");
            wchar_t bpmfLookup[256] = {};
            Expect(KeyKeyPhrase_GetReadingsForChar(sysKlm.c_str(), L"\u597D", bpmfLookup, 256) == 1 &&
                   std::wstring(bpmfLookup).find(L"\u310F\u3120\u02C7") != std::wstring::npos,
                   "Section 23: PhraseBridge GetReadingsForChar(好) reads KeyKeyLexicon.klm directly -> ㄏㄠˇ");
        }
        auto ims = cRt.availableInputMethods();
        Expect(ims.size() >= 9, "Section 23: At least 9 built-in HK/Traditional Chinese input methods registered");

        auto hasIm = [&](const std::string& id) {
            for (const auto& m : ims) {
                if (m.identifier == id) return true;
            }
            return false;
        };
        Expect(hasIm("SmartCantonese") && hasIm("Generic-Relaxhk-cin") && hasIm("Generic-cj5-hk-cin") &&
               hasIm("Generic-simplex5-hk-cin") && hasIm("Generic-stroke5-cin"),
               "Section 23: SmartCantonese, RelaxHK, Cangjie5 HK, Quick5 HK, and 5-Stroke are all present");

        // 23a. SmartCantonese default Yale: continuous sentence, low-register -h, fuzzy, abbreviations, HK slang
        Expect(cRt.setPrimaryInputMethod("SmartCantonese"), "Section 23a: Switch to SmartCantonese");
        auto cs = cRt.createSession();
        cs->activate();

        auto typeAndCommit = [&](const std::string& seq) -> std::wstring {
            for (char ch : seq) cs->handleOVKey(static_cast<uint32_t>(ch), 0);
            KeyKeyStepResult ret = cs->handleOVKey(OVKeyCode::Return, 0);
            return ret.committedText;
        };

        Expect(typeAndCommit("ngohaiheunggongyan") == L"\u6211\u4FC2\u9999\u6E2F\u4EBA",
               "Section 23a: Yale continuous sentence ngohaiheunggongyan -> 我係香港人");
        Expect(typeAndCommit("yaht") == L"\u65E5",
               "Section 23a: Yale low-register yaht -> 日 (not 一)");
        Expect(typeAndCommit("yatv") == L"\u4E00",
               "Section 23a: Rime/TypeDuck non-numeric tone letter yatv -> 一");
        Expect(typeAndCommit("yatqq") == L"\u65E5",
               "Section 23a: Rime/TypeDuck non-numeric tone letter yatqq -> 日");
        Expect(typeAndCommit("mhgoisaai") == L"\u5514\u8A72\u6652",
               "Section 23a: Yale low-register mhgoisaai -> 唔該晒");

        // 23a-live: Authentic HK Cantonese live candidates on every keystroke, 1..9 & Space selection,
        //           progressive left-to-right multi-syllable selection, and durable SQLite WAL usage-frequency ranking.
        {
            KeyKeyStepResult sH = cs->handleOVKey('h', 0);
            Expect(sH.candidateVisible && !sH.candidates.empty(),
                   "Section 23a: Incomplete prefix 'h' opens live Cantonese completion candidates (zero flicker)");
            KeyKeyStepResult sEsc = cs->handleOVKey(OVKeyCode::Esc, 0);
            Expect(!sEsc.candidateVisible && sEsc.composingText.empty(),
                   "Section 23a: Single-press Esc cancels live Cantonese composition immediately");

            // Type `sik` -> live candidate panel must appear immediately with multiple homophones
            KeyKeyStepResult sSik;
            for (char ch : std::string("sik")) sSik = cs->handleOVKey(static_cast<uint32_t>(ch), 0);
            const bool sikHasPage = sSik.candidateVisible && sSik.candidates.size() >= 3 &&
                                    sSik.allCandidates.size() >= 10 && sSik.pageCount >= 2;
            Expect(sikHasPage,
                   "Section 23a: Typing 'sik' opens live multi-page Cantonese homophone list immediately");
            if (sikHasPage) {
                std::wstring target3 = L"\u8B58"; // 識
                std::wstring target2 = L"\u60DC"; // 惜
                if (std::find(sSik.allCandidates.begin(), sSik.allCandidates.end(), target3) == sSik.allCandidates.end()) {
                    target3 = sSik.candidates[1];
                }
                if (std::find(sSik.allCandidates.begin(), sSik.allCandidates.end(), target2) == sSik.allCandidates.end() ||
                    target2 == target3) {
                    target2 = (sSik.candidates[2] != target3) ? sSik.candidates[2] : sSik.candidates[0];
                }
                cs->handleOVKey(OVKeyCode::Esc, 0);

                auto pickCantoneseWord = [&](KeyKeyEngineSession* sess, const std::string& keys, const std::wstring& want) -> bool {
                    KeyKeyStepResult cur;
                    for (char ch : keys) cur = sess->handleOVKey(static_cast<uint32_t>(ch), 0);
                    for (size_t guard = 0; guard < cur.pageCount + 1; ++guard) {
                        for (size_t i = 0; i < cur.candidates.size(); ++i) {
                            if (cur.candidates[i] == want) {
                                KeyKeyStepResult cm = sess->handleOVKey(static_cast<uint32_t>('1' + i), 0);
                                return cm.committedText == want && !cm.candidateVisible;
                            }
                        }
                        cur = sess->handleOVKey('=', 0);
                    }
                    sess->clearComposition();
                    return false;
                };

                bool freqPicksOk = true;
                for (int k = 0; k < 3; ++k) freqPicksOk = freqPicksOk && pickCantoneseWord(cs.get(), "sik", target3);
                for (int k = 0; k < 2; ++k) freqPicksOk = freqPicksOk && pickCantoneseWord(cs.get(), "sik", target2);
                Expect(freqPicksOk, "Section 23a: Direct 1..9 & '=' paging picks Cantonese homophones cleanly");

                // Re-open fresh KeyKeyEngineRuntime from disk to verify durable WAL usage-frequency ranking
                KeyKeyEngineRuntime freqReloadRt(dataDir, cantoUser.wstring(), "zh_HK", false);
                auto fs = freqReloadRt.createSession();
                fs->activate();
                KeyKeyStepResult sReload;
                for (char ch : std::string("sik")) sReload = fs->handleOVKey(static_cast<uint32_t>(ch), 0);
                Expect(sReload.candidateVisible && sReload.candidates.size() >= 2 &&
                       sReload.candidates[0] == target3 && sReload.candidates[1] == target2,
                       "Section 23a: Cantonese usage-frequency ranking persists across runtime restarts (3x > 2x)");
                // Default Space behavior (`UseSpaceAsFirstCandidateSelectionKey = false`):
                // Space advances pages (0 -> 1 -> ... -> 0) without committing; Enter commits #1 (`target3`).
                KeyKeyStepResult spNext = fs->handleOVKey(OVKeyCode::Space, 0);
                Expect(spNext.candidateVisible && spNext.currentPage == 1 && spNext.committedText.empty(),
                       "Section 23a: Default SmartCantonese Space flips to candidate page 2 without committing");
                KeyKeyStepResult spWrap = spNext;
                for (size_t step = 1; step < sReload.pageCount; ++step) {
                    spWrap = fs->handleOVKey(OVKeyCode::Space, 0);
                }
                Expect(spWrap.candidateVisible && spWrap.currentPage == 0 && !spWrap.candidates.empty() &&
                       spWrap.candidates[0] == target3 && spWrap.committedText.empty(),
                       "Section 23a: Repeated Space cycles through all pages and wraps back to candidate page 1");
                KeyKeyStepResult entCommit = fs->handleOVKey(OVKeyCode::Return, 0);
                Expect(entCommit.committedText == target3 && !entCommit.candidateVisible,
                       "Section 23a: Enter commits highlighted #1 Cantonese candidate after Space paging");

                // Opt-in Space-sends-first-candidate (`UseSpaceAsFirstCandidateSelectionKey = true`)
                {
                    std::ofstream spfs(cantoUser / "com.keykeywin.KeyKey.SmartCantonese.plist", std::ios::binary);
                    spfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                         << "<plist version=\"1.0\"><dict>\n"
                         << "  <key>UseSpaceAsFirstCandidateSelectionKey</key><string>true</string>\n"
                         << "</dict></plist>\n";
                }
                freqReloadRt.checkAndReloadConfigIfNeeded(true);
                KeyKeyStepResult sSendReload;
                for (char ch : std::string("sik")) sSendReload = fs->handleOVKey(static_cast<uint32_t>(ch), 0);
                Expect(sSendReload.candidateVisible && !sSendReload.candidates.empty() && sSendReload.candidates[0] == target3,
                       "Section 23a: Opt-in Space-send mode still highlights top candidate");
                KeyKeyStepResult spCommit = fs->handleOVKey(OVKeyCode::Space, 0);
                Expect(spCommit.committedText == target3 && !spCommit.candidateVisible,
                       "Section 23a: Opt-in UseSpaceAsFirstCandidateSelectionKey=true commits highlighted #1 candidate on Space");
                std::filesystem::remove(cantoUser / "com.keykeywin.KeyKey.SmartCantonese.plist", ec);
                freqReloadRt.checkAndReloadConfigIfNeeded(true);

                // Progressive left-to-right selection: `sikfaan` -> pick single char `target3` -> advances to `faan` -> pick #1 -> auto-commits
                KeyKeyStepResult sSf;
                for (char ch : std::string("sikfaan")) sSf = fs->handleOVKey(static_cast<uint32_t>(ch), 0);
                Expect(sSf.candidateVisible && sSf.candidates.size() >= 2 && sSf.candidates[0] == L"\u98DF\u98EF",
                       "Section 23a: Multi-char phrase 食飯 still leads 'sikfaan' despite single-char frequency boost");
                size_t t3Idx = sSf.candidates.size();
                for (size_t i = 0; i < sSf.candidates.size(); ++i) {
                    if (sSf.candidates[i] == target3) {
                        t3Idx = i;
                        break;
                    }
                }
                Expect(t3Idx < sSf.candidates.size(), "Section 23a: High-frequency single char appears in 'sikfaan' candidates");
                if (t3Idx < sSf.candidates.size()) {
                    KeyKeyStepResult afterP1 = fs->handleOVKey(static_cast<uint32_t>('1' + t3Idx), 0);
                    const bool hasSecondSyl = afterP1.committedText.empty() &&
                                              afterP1.candidateVisible && !afterP1.candidates.empty();
                    Expect(hasSecondSyl,
                           "Section 23a: Selecting first syllable in 'sikfaan' advances live candidates to 'faan'");
                    if (hasSecondSyl) {
                        std::wstring secondSyl = afterP1.candidates[0];
                        KeyKeyStepResult afterP2 = fs->handleOVKey('1', 0);
                        Expect(afterP2.committedText == target3 + secondSyl && !afterP2.candidateVisible,
                               "Section 23a: Selecting final syllable auto-commits full progressive Cantonese word");
                    } else {
                        fs->clearComposition();
                    }
                } else {
                    fs->clearComposition();
                }

                // Verify inline punctuation clause (`sik,faan` + `1`) auto-commits cleanly without looping
                for (char ch : std::string("sik")) fs->handleOVKey(static_cast<uint32_t>(ch), 0);
                fs->handleOVKey(',', 0);
                KeyKeyStepResult sComma;
                for (char ch : std::string("faan")) sComma = fs->handleOVKey(static_cast<uint32_t>(ch), 0);
                if (sComma.candidateVisible && !sComma.candidates.empty()) {
                    std::wstring pickedFaan = sComma.candidates[0];
                    KeyKeyStepResult cComma = fs->handleOVKey('1', 0);
                    Expect(!cComma.candidateVisible && cComma.composingText.empty() &&
                           cComma.committedText.find(L"\uFF0C" + pickedFaan) != std::wstring::npos,
                           "Section 23a: Inline punctuation clause 'sik,faan' + '1' auto-commits cleanly without looping");
                } else {
                    Expect(false, "Section 23a: Inline punctuation clause 'sik,faan' must show live candidates");
                    fs->clearComposition();
                }
                fs->deactivate();
                cRt.checkAndReloadConfigIfNeeded(true);
            } else {
                cs->clearComposition();
            }
        }
        Expect(typeAndCommit("leuhnggo") == L"\u5169\u500B",
               "Section 23a: Yale low-register leuhnggo -> 兩個");
        // v1.0.6 defaults: FuzzyLazySounds & EnableInitialAbbreviations are OFF until opted in
        Expect(typeAndCommit("lei") != L"\u4F60",
               "Section 23a: Default FuzzyLazySounds=false does not map lei -> 你");
        Expect(typeAndCommit("mgs") != L"\u5514\u8A72\u6652",
               "Section 23a: Default EnableInitialAbbreviations=false does not map mgs -> 唔該晒");
        Expect(typeAndCommit("gdw") != L"\u5EE3\u6771\u8A71",
               "Section 23a: Default EnableInitialAbbreviations=false does not map gdw -> 廣東話");
        Expect(typeAndCommit("jhy") != L"\u5F35\u5B78\u53CB",
               "Section 23a: Default EnableInitialAbbreviations=false does not map jhy -> 張學友");
        // Opt-in FuzzyLazySounds=true & EnableInitialAbbreviations=true re-enables fuzzy & abbreviations
        {
            std::ofstream optfs(cantoUser / "com.keykeywin.KeyKey.SmartCantonese.plist", std::ios::binary);
            optfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                  << "<plist version=\"1.0\"><dict>\n"
                  << "  <key>FuzzyLazySounds</key><string>true</string>\n"
                  << "  <key>EnableInitialAbbreviations</key><string>true</string>\n"
                  << "</dict></plist>\n";
        }
        cRt.checkAndReloadConfigIfNeeded(true);
        Expect(typeAndCommit("lei") == L"\u4F60",
               "Section 23a: Opt-in HK lazy-sound fuzzy merger lei -> 你");
        Expect(typeAndCommit("mgs") == L"\u5514\u8A72\u6652",
               "Section 23a: Opt-in Cantonese initial abbreviation mgs -> 唔該晒");
        Expect(typeAndCommit("gdw") == L"\u5EE3\u6771\u8A71",
               "Section 23a: Opt-in Cantonese initial abbreviation gdw -> 廣東話");
        Expect(typeAndCommit("jhy") == L"\u5F35\u5B78\u53CB",
               "Section 23a: Opt-in Yale initial abbreviation jhy -> 張學友");
        Expect(typeAndCommit("daaplip") == L"\u642D\U000282E2",
               "Section 23a: HK colloquial lexicon daaplip -> 搭𨋢");
        Expect(typeAndCommit("gaaudim") == L"\u641E\u6382",
               "Section 23a: HK colloquial lexicon gaaudim -> 搞掂");
        Expect(typeAndCommit("gungheifaatchoi") == L"\u606D\u559C\u767C\u8CA1",
               "Section 23a: 4-syllable Cantonese idiom gungheifaatchoi -> 恭喜發財 (unpruned span==4)");
        Expect(typeAndCommit("abaah") == L"\u963F\u7238",
               "Section 23a: Yale low-register pinjam phrase abaah -> 阿爸 (@CP: phrase tone)");

        // Inline Ctrl+3 / Ctrl+4 Cantonese phrase save + Tab word break + @CA: exclusion restore + PhraseBridge CRUD
        for (char ch : std::string("ngohaiheunggongyan")) cs->handleOVKey(static_cast<uint32_t>(ch), 0);
        KeyKeyStepResult cQuick = cs->handleOVKey('3', OVKeyMask::Ctrl);
        Expect(cQuick.handled && cQuick.toolTipText.find(L"\u9999\u6E2F\u4EBA") != std::wstring::npos,
               "Section 23a: Ctrl+3 saves Cantonese phrase 香港人 inline");
        KeyKeyStepResult cQuick4 = cs->handleOVKey('4', OVKeyMask::Ctrl);
        Expect(cQuick4.handled && cQuick4.toolTipText.find(L"\u4FC2\u9999\u6E2F\u4EBA") != std::wstring::npos,
               "Section 23a: Ctrl+4 saves 4-char Cantonese phrase 係香港人 inline");
        KeyKeyStepResult cTab = cs->handleOVKey(OVKeyCode::Tab, 0);
        Expect(cTab.handled && cTab.toolTipText.empty(),
               "Section 23a: Tab inserts forced Cantonese word break silently without floating tooltip");
        cs->clearComposition();

        std::wstring cUserDb = (cantoUser / "OVIMMandarinPackage" / "SmartMandarinUserData.db").wstring();
        Expect(KeyKeyPhrase_GetCount(cUserDb.c_str()) >= 2,
               "Section 23a: Inline Cantonese phrases saved in SmartMandarinUserData.db");
        Expect(KeyKeyPhrase_AddOrUpdate(cUserDb.c_str(), L"\u5514\u8A72\u6652", L"\u7CB5:m,goi,saai") == 1,
               "Section 23a: PhraseBridge accepts Cantonese reading 粵:m,goi,saai");
        Expect(KeyKeyPhrase_DeletePhrase(cUserDb.c_str(), L"\u5514\u8A72\u6652", L"\u7CB5:m,goi,saai") == 1,
               "Section 23a: PhraseBridge deletes Cantonese phrase cleanly");

        // Inline exclusion of @CA: abbreviation candidate (`mgs -> 唔該晒`) round-trips cleanly via `粵簡:mgs`
        KeyKeyStepResult mgsCand;
        for (char ch : std::string("mgs")) mgsCand = cs->handleOVKey(static_cast<uint32_t>(ch), 0);
        Expect(mgsCand.candidateVisible && !mgsCand.candidates.empty() && mgsCand.candidates[0] == L"\u5514\u8A72\u6652",
               "Section 23a: mgs live candidate panel highlights 唔該晒");
        KeyKeyStepResult mgsExcl = cs->handleOVKey(OVKeyCode::Delete, 0);
        Expect(mgsExcl.handled && KeyKeyPhrase_GetExclusionCount(cUserDb.c_str()) == 1,
               "Section 23a: Inline Delete excludes @CA:mgs candidate 唔該晒");
        cs->clearComposition();
        {
            wchar_t exP[64] = {}, exR[64] = {};
            Expect(KeyKeyPhrase_GetExclusionRow(cUserDb.c_str(), 0, exP, 64, exR, 64) == 1 &&
                   std::wstring(exP) == L"\u5514\u8A72\u6652" && std::wstring(exR) == L"\u7CB5\u7C21:mgs",
                   "Section 23a: PhraseBridge formats @CA:mgs exclusion cleanly as 粵簡:mgs");
            Expect(KeyKeyPhrase_RemoveExclusion(cUserDb.c_str(), exP, exR) == 1 &&
                   KeyKeyPhrase_GetExclusionCount(cUserDb.c_str()) == 0,
                   "Section 23a: PhraseBridge restores @CA:mgs exclusion via 粵簡:mgs");
        }

        // Opt in to OneKey (`) explicitly for Section 23a `y lookup check
        {
            std::ofstream pfs(cantoUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
            pfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\"><dict>\n"
                << "  <key>OneKeyTriggerKey</key><string>&#96;</string>\n"
                << "</dict></plist>\n";
        }
        cRt.checkAndReloadConfigIfNeeded(true);
        // OneKey `y offline Cantonese lookup
        cs->handleOVKey('`', 0);
        KeyKeyStepResult okY;
        for (char ch : std::string("yheunggong")) okY = cs->handleOVKey(static_cast<uint32_t>(ch), 0);
        Expect(okY.candidateVisible && !okY.candidates.empty() && okY.candidates[0].find(L"\u9999\u6E2F") == 0,
               "Section 23a: OneKey `yheunggong lists 香港 with Yale/Jyutping metadata");
        KeyKeyStepResult okYCommit = cs->handleOVKey(OVKeyCode::Return, 0);
        Expect(okYCommit.committedText == L"\u9999\u6E2F", "Section 23a: OneKey `y commits 香港");

        // 23b. Scheme switching: Jyutping (with opt-in AllowNumericToneInput=true), SidneyLau, EduHK
        auto writeCantoScheme = [&](const std::string& scheme, bool allowNumericTones = false) {
            {
                std::ofstream ofs(cantoUser / "com.keykeywin.KeyKey.SmartCantonese.plist", std::ios::binary);
                ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                    << "<plist version=\"1.0\"><dict>\n"
                    << "  <key>RomanizationScheme</key><string>" << scheme << "</string>\n"
                    << "  <key>FuzzyLazySounds</key><string>true</string>\n"
                    << "  <key>EnableInitialAbbreviations</key><string>true</string>\n"
                    << "  <key>AllowNumericToneInput</key><string>" << (allowNumericTones ? "true" : "false") << "</string>\n"
                    << "</dict></plist>\n";
            }
            cRt.checkAndReloadConfigIfNeeded(true);
        };
        writeCantoScheme("Jyutping", true);
        Expect(typeAndCommit("hoeng1gong2") == L"\u9999\u6E2F", "Section 23b: Jyutping hoeng1gong2 -> 香港 (opt-in numeric tones)");
        Expect(typeAndCommit("zhj") == L"\u5F35\u5B78\u53CB", "Section 23b: Jyutping abbrev zhj -> 張學友");
        Expect(typeAndCommit("aa3baa4") == L"\u963F\u7238",
               "Section 23b: Jyutping pinjam phrase aa3baa4 -> 阿爸 (@CP: phrase tone)");

        // User-saved @CA: initial abbreviation (`粵簡:mh -> 唔好`) + exact-tone @CT: (`粵調:jat6`)
        Expect(KeyKeyPhrase_AddOrUpdate(cUserDb.c_str(), L"\u5514\u597D", L"\u7CB5\u7C21:mh") == 1,
               "Section 23b: PhraseBridge saves Cantonese abbreviation 粵簡:mh -> 唔好");
        Expect(KeyKeyPhrase_AddOrUpdate(cUserDb.c_str(), L"\u6675", L"\u7CB5\u8ABF:jat6") == 1,
               "Section 23b: PhraseBridge saves exact-tone Cantonese char 粵調:jat6 -> 晵");
        Expect(KeyKeyPhrase_AddExclusion(cUserDb.c_str(), L"\u65E5", L"\u7CB5\u8ABF:jat6") == 1,
               "Section 23b: PhraseBridge adds exact-tone exclusion 粵調:jat6 -> 日");
        cRt.checkAndReloadConfigIfNeeded(true);
        Expect(typeAndCommit("mh") == L"\u5514\u597D",
               "Section 23b: User-saved @CA:mh decodes mh -> 唔好 in Jyutping");
        Expect(typeAndCommit("jat6") == L"\u6675",
               "Section 23b: User-saved @CT:jat6 decodes 晵 while excluding 日");
        // Inline Delete on `@CT:jat6` user candidate `晵` must delete the exact `@CT:jat6` row so it does not return.
        KeyKeyStepResult ctCand;
        for (char ch : std::string("jat6")) ctCand = cs->handleOVKey(static_cast<uint32_t>(ch), 0);
        Expect(ctCand.candidateVisible && !ctCand.candidates.empty() && ctCand.candidates[0] == L"\u6675",
               "Section 23b: jat6 live candidate panel highlights user @CT:jat6 entry 晵");
        KeyKeyStepResult ctDel = cs->handleOVKey(OVKeyCode::Delete, 0);
        Expect(ctDel.handled && ctDel.composingText != L"\u6675",
               "Section 23b: Inline Delete removes user @CT:jat6 entry 晵 from cache and DB");
        cs->clearComposition();
        Expect(KeyKeyPhrase_DeletePhrase(cUserDb.c_str(), L"\u5514\u597D", L"\u7CB5\u7C21:mh") == 1 &&
               KeyKeyPhrase_DeletePhrase(cUserDb.c_str(), L"\u6675", L"\u7CB5\u8ABF:jat6") == 0 &&
               KeyKeyPhrase_RemoveExclusion(cUserDb.c_str(), L"\u65E5", L"\u7CB5\u8ABF:jat6") == 1,
               "Section 23b: Confirmed @CT:jat6 deleted inline and cleaned up @CA:mh + exclusion");
        cRt.checkAndReloadConfigIfNeeded(true);

        writeCantoScheme("SidneyLau");
        Expect(typeAndCommit("ngoh") == L"\u6211", "Section 23b: SidneyLau ngoh -> 我");
        Expect(typeAndCommit("heunggong") == L"\u9999\u6E2F", "Section 23b: SidneyLau heunggong -> 香港");

        writeCantoScheme("EduHK");
        Expect(typeAndCommit("koey") == L"\u4F62", "Section 23b: EduHK koey -> 佢");

        // 23c. Built-in Cangjie 5 HK, Quick 5 HK (default MRU), 5-Stroke dual keymaps, and Reverse Lookups
        Expect(cRt.setReverseLookup("ReverseLookup-Cantonese-Yale"), "Section 23c: Enable ReverseLookup-Cantonese-Yale");
        Expect(cRt.setPrimaryInputMethod("Generic-cj5-hk-cin"), "Section 23c: Switch to Generic-cj5-hk-cin");
        for (char ch : std::string("hda")) cs->handleOVKey(static_cast<uint32_t>(ch), 0);
        KeyKeyStepResult cj5Commit = cs->handleOVKey(OVKeyCode::Space, 0);
        if (cj5Commit.candidateVisible) {
            cj5Commit = cs->handleOVKey('1', 0);
        }
        Expect(cj5Commit.committedText == L"\u9999", "Section 23c: Cangjie 5 HK hda commits 香");
        Expect(cj5Commit.toolTipText.find(L"\u8036\u9B6F\u53CD\u67E5") != std::wstring::npos &&
               cj5Commit.toolTipText.find(L"heung1") != std::wstring::npos,
               "Section 23c: ReverseLookup-Cantonese-Yale reports 耶魯反查 香 (heung1)");

        Expect(cRt.setReverseLookup("ReverseLookup-Cantonese-Jyutping"), "Section 23c: Enable ReverseLookup-Cantonese-Jyutping");
        Expect(cRt.setPrimaryInputMethod("Generic-simplex5-hk-cin"), "Section 23c: Switch to Generic-simplex5-hk-cin");
        cs->handleOVKey('h', 0);
        KeyKeyStepResult q5Open = cs->handleOVKey('a', 0);
        Expect(q5Open.candidateVisible && q5Open.candidates.size() >= 2,
               "Section 23c: Quick 5 HK ha opens multi-candidate page");
        std::wstring q5Second = q5Open.candidates[1];
        KeyKeyStepResult q5Pick2 = cs->handleOVKey('2', 0);
        Expect(q5Pick2.committedText == q5Second, "Section 23c: Quick 5 HK picks #2 candidate");
        Expect(q5Pick2.toolTipText.find(L"\u7CB5\u62FC\u53CD\u67E5") != std::wstring::npos,
               "Section 23c: ReverseLookup-Cantonese-Jyutping reports 粵拼反查");
        cs->handleOVKey('h', 0);
        KeyKeyStepResult q5Mru = cs->handleOVKey('a', 0);
        Expect(q5Mru.candidateVisible && !q5Mru.candidates.empty() && q5Mru.candidates[0] == q5Second,
               "Section 23c: Quick 5 HK default MRU puts recently chosen candidate in front");
        cs->handleOVKey(OVKeyCode::Esc, 0);

        Expect(cRt.setReverseLookup("ReverseLookup-Generic-cj5-hk-cin"), "Section 23c: Enable ReverseLookup-Generic-cj5-hk-cin");
        Expect(cRt.setPrimaryInputMethod("Generic-stroke5-cin"), "Section 23c: Switch to Generic-stroke5-cin");
        cs->handleOVKey('p', 0);
        cs->handleOVKey('n', 0);
        KeyKeyStepResult stHspnz = cs->handleOVKey(OVKeyCode::Space, 0);
        if (stHspnz.candidateVisible) stHspnz = cs->handleOVKey('1', 0);
        Expect(stHspnz.committedText == L"\u4EBA", "Section 23c: 5-Stroke hspnz pn commits 人");

        cs->handleOVKey('a', 0);
        cs->handleOVKey('d', 0);
        KeyKeyStepResult stWsadz = cs->handleOVKey(OVKeyCode::Space, 0);
        if (stWsadz.candidateVisible) stWsadz = cs->handleOVKey('1', 0);
        Expect(stWsadz.committedText == L"\u4EBA", "Section 23c: 5-Stroke Cantonese wsadz ad commits 人");
        Expect(stWsadz.toolTipText.find(L"\u5009\u9821\u4E94\u4EE3") != std::wstring::npos,
               "Section 23c: ReverseLookup-Generic-cj5-hk-cin reports 倉頡五代（香港）反查");

        // 23c-gen3. Authentic Classic KeyKey Cangjie 3 (倉頡三代) & Quick 3 (速成三代):
        //           localized names, 3rd-gen decompositions, curated-base NFC deduplication,
        //           zero PUA tofu, `<head>*<tail>` paired Quick wildcard & commonness, and fixed Quick 3 order.
        {
            auto checkHasNoPua = [](const std::vector<std::wstring>& list) -> bool {
                for (const auto& s : list) {
                    for (size_t i = 0; i < s.size(); ++i) {
                        uint32_t cp = static_cast<uint32_t>(s[i]);
                        if (cp >= 0xD800 && cp <= 0xDBFF && i + 1 < s.size()) {
                            uint32_t lo = static_cast<uint32_t>(s[i + 1]);
                            if (lo >= 0xDC00 && lo <= 0xDFFF) {
                                cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00);
                                ++i;
                            }
                        }
                        if ((cp >= 0xE000 && cp <= 0xF8FF) || (cp >= 0xF0000 && cp <= 0x10FFFF)) {
                            return false;
                        }
                    }
                }
                return true;
            };

            std::wstring cj3NameHk, q3NameHk;
            for (const auto& m : cRt.availableInputMethods()) {
                if (m.identifier == "Generic-cj-cin") cj3NameHk = m.localizedName;
                if (m.identifier == "Generic-simplex-cin") q3NameHk = m.localizedName;
            }
            Expect(cj3NameHk == L"\u5009\u9821\u4E09\u4EE3" && q3NameHk == L"\u901F\u6210\u4E09\u4EE3",
                   "Section 23c-gen3: zh_HK localized names are 倉頡三代 and 速成三代");
            {
                KeyKeyEngineRuntime enGen3Rt(dataDir, (tempUser / "Gen3EnCheck").wstring(), "en", false);
                std::wstring cj3NameEn, q3NameEn;
                for (const auto& m : enGen3Rt.availableInputMethods()) {
                    if (m.identifier == "Generic-cj-cin") cj3NameEn = m.localizedName;
                    if (m.identifier == "Generic-simplex-cin") q3NameEn = m.localizedName;
                }
                Expect(cj3NameEn == L"Cangjie 3" && q3NameEn == L"Quick 3",
                       "Section 23c-gen3: en localized names are Cangjie 3 and Quick 3");
            }

            Expect(cRt.setReverseLookup(""), "Section 23c-gen3: Clear reverse lookup before Gen 3 checks");
            Expect(cRt.setPrimaryInputMethod("Generic-cj-cin"), "Section 23c-gen3: Switch to Cangjie 3 (Generic-cj-cin)");
            auto cj3Query = [&](const std::string& code) -> KeyKeyStepResult {
                cs->clearComposition();
                for (char ch : code) cs->handleOVKey(static_cast<uint32_t>(ch), 0);
                return cs->handleOVKey(OVKeyCode::Space, 0);
            };
            auto cj3Commit = [&](const std::string& code) -> std::wstring {
                KeyKeyStepResult r = cj3Query(code);
                if (r.candidateVisible) r = cs->handleOVKey('1', 0);
                return r.committedText;
            };

            Expect(cj3Commit("mwyl") == L"\u9762", "Section 23c-gen3: Cangjie 3 mwyl -> 面");
            {
                KeyKeyStepResult hiRes = cj3Query("hi");
                Expect(hiRes.candidateVisible && hiRes.candidates.size() >= 2 &&
                       hiRes.candidates[0] == L"\u4E48" && hiRes.candidates[1] == L"\u9B3C",
                       "Section 23c-gen3: Cangjie 3 hi -> [么, 鬼, ...] (classic 3rd-gen 鬼=hi)");
                KeyKeyStepResult hiPick2 = cs->handleOVKey('2', 0);
                Expect(hiPick2.committedText == L"\u9B3C", "Section 23c-gen3: Cangjie 3 hi #2 commits 鬼");
            }
            Expect(cj3Commit("igp") == L"\u61C9", "Section 23c-gen3: Cangjie 3 igp -> 應");
            Expect(cj3Commit("hqi") == L"\u6211", "Section 23c-gen3: Cangjie 3 hqi #1 -> 我");
            Expect(cj3Commit("zxcd") == L"\u300C", "Section 23c-gen3: Cangjie 3 zxcd -> 「");
            Expect(cj3Commit("oinr") == L"\u542B", "Section 23c-gen3: Cangjie 3 curated base oinr -> 含");

            // Single-char punctuation keys (`?`, `*`, `#`) in Cangjie 3 must commit/list punctuation, never wildcard-expand!
            cs->clearComposition();
            KeyKeyStepResult cj3Qmark = cs->handleOVKey('?', 0);
            Expect(cj3Qmark.committedText == L"\uFF1F" && !cj3Qmark.candidateVisible,
                   "Section 23c-gen3: Cangjie 3 '?' commits full-width ？ instead of wildcard expansion");
            KeyKeyStepResult cj3Star = cs->handleOVKey('*', 0);
            Expect(cj3Star.candidateVisible && !cj3Star.candidates.empty() && cj3Star.candidates[0] == L"\uFF0A",
                   "Section 23c-gen3: Cangjie 3 '*' lists punctuation [＊, †, ‡, §] instead of full-table wildcard scan");
            cs->clearComposition();
            KeyKeyStepResult cj3Hash = cs->handleOVKey('#', 0);
            Expect(cj3Hash.committedText == L"\uFF03" && !cj3Hash.candidateVisible,
                   "Section 23c-gen3: Cangjie 3 '#' commits full-width ＃ (preserved in cooker)");

            // Curated-base NFC deduplication + zero PUA tofu (`omnr` has 何 and NOT 含; `rvhqo` has no 跌; `ywgv` single 裏)
            KeyKeyStepResult omnrRes = cj3Query("omnr");
            bool omnrHasHe = (omnrRes.committedText == L"\u4F55");
            bool omnrHasHan = (omnrRes.committedText == L"\u542B");
            for (const auto& c : omnrRes.allCandidates) {
                if (c == L"\u4F55") omnrHasHe = true;
                if (c == L"\u542B") omnrHasHan = true;
            }
            Expect(omnrHasHe && !omnrHasHan && checkHasNoPua(omnrRes.allCandidates),
                   "Section 23c-gen3: Cangjie 3 omnr contains 何, excludes duplicate 含, and contains zero PUA tofu");
            cs->clearComposition();

            KeyKeyStepResult rvhqoRes = cj3Query("rvhqo");
            bool rvhqoHasDie = (rvhqoRes.committedText == L"\u8DCC");
            for (const auto& c : rvhqoRes.allCandidates) {
                if (c == L"\u8DCC") rvhqoHasDie = true;
            }
            Expect(!rvhqoHasDie, "Section 23c-gen3: Cangjie 3 rvhqo excludes CNS duplicate 跌 (curated base rmhqo wins)");
            cs->clearComposition();

            KeyKeyStepResult ywgvRes = cj3Query("ywgv");
            int liCount = (ywgvRes.committedText == L"\u88CF") ? 1 : 0;
            for (const auto& c : ywgvRes.allCandidates) {
                if (c == L"\u88CF") ++liCount;
            }
            Expect(liCount == 1, "Section 23c-gen3: Cangjie 3 ywgv contains 裏 exactly once (zero duplicate)");
            cs->clearComposition();

            // `<head>*<tail>` paired Quick wildcard (`o*f` -> 伙, 你, 係; `t*d` -> 茶 on page 1, 藥 in top 20)
            KeyKeyStepResult ofWc = cj3Query("o*f");
            Expect(ofWc.candidateVisible && ofWc.allCandidates.size() >= 3 &&
                   ofWc.allCandidates[0] == L"\u4F19" &&
                   ofWc.allCandidates[1] == L"\u4F60" &&
                   ofWc.allCandidates[2] == L"\u4FC2" &&
                   checkHasNoPua(ofWc.allCandidates),
                   "Section 23c-gen3: Cangjie 3 o*f wildcard prioritizes paired Quick 3 [伙, 你, 係]");
            cs->clearComposition();

            KeyKeyStepResult tdWc = cj3Query("t*d");
            bool tdHasChaPage1 = false;
            bool tdHasYaoTop20 = false;
            for (size_t i = 0; i < tdWc.allCandidates.size() && i < 20; ++i) {
                if (i < 9 && tdWc.allCandidates[i] == L"\u8336") tdHasChaPage1 = true;
                if (tdWc.allCandidates[i] == L"\u85E5") tdHasYaoTop20 = true;
            }
            Expect(tdWc.candidateVisible && tdHasChaPage1 && tdHasYaoTop20 && checkHasNoPua(tdWc.allCandidates),
                   "Section 23c-gen3: Cangjie 3 t*d wildcard surfaces 茶 on page 1 and 藥 within top 20 (zero truncation)");
            cs->clearComposition();

            // Quick 3 (Generic-simplex-cin): zero PUA tofu in `aa`, classic `hi` #1 == 凡, fixed order by default (`UseDynamicFrequency == false`)
            Expect(cRt.setPrimaryInputMethod("Generic-simplex-cin"), "Section 23c-gen3: Switch to Quick 3 (Generic-simplex-cin)");
            cs->handleOVKey('a', 0);
            KeyKeyStepResult q3Aa = cs->handleOVKey('a', 0);
            Expect(q3Aa.candidateVisible && !q3Aa.allCandidates.empty() && checkHasNoPua(q3Aa.allCandidates),
                   "Section 23c-gen3: Quick 3 aa contains zero Private Use Area tofu glyphs");
            cs->clearComposition();

            cs->handleOVKey('h', 0);
            KeyKeyStepResult q3Hi = cs->handleOVKey('i', 0);
            Expect(q3Hi.candidateVisible && q3Hi.candidates.size() >= 2 && q3Hi.candidates[0] == L"\u51E1",
                   "Section 23c-gen3: Quick 3 hi opens with classic OpenVanilla #1 candidate 凡");
            std::wstring q3HiSecond = q3Hi.candidates[1];
            KeyKeyStepResult q3Pick2 = cs->handleOVKey('2', 0);
            Expect(q3Pick2.committedText == q3HiSecond, "Section 23c-gen3: Quick 3 selects #2 candidate");
            cs->handleOVKey('h', 0);
            KeyKeyStepResult q3HiAgain = cs->handleOVKey('i', 0);
            Expect(q3HiAgain.candidateVisible && !q3HiAgain.candidates.empty() && q3HiAgain.candidates[0] == L"\u51E1",
                   "Section 23c-gen3: Quick 3 preserves classic fixed order by default (UseDynamicFrequency=false)");
            cs->clearComposition();
        }

        // 23c-relaxhk. Bundled Keith Li personal RelaxHK Cantonese (鬆馳粵拼, Generic-Relaxhk-cin):
        //              trilingual localized names, idle digit 1..6 passthrough, exact candidate order,
        //              Space paging, MRU promotion, lazy-sound variants, and reverse lookup.
        {
            std::wstring rhkHk, rhkCn, rhkEn;
            for (const auto& m : cRt.availableInputMethods()) {
                if (m.identifier == "Generic-Relaxhk-cin") rhkHk = m.localizedName;
            }
            {
                KeyKeyEngineRuntime cnRhkRt(dataDir, cantoUser.wstring(), "zh_CN", false);
                for (const auto& m : cnRhkRt.availableInputMethods()) {
                    if (m.identifier == "Generic-Relaxhk-cin") rhkCn = m.localizedName;
                }
                KeyKeyEngineRuntime enRhkRt(dataDir, cantoUser.wstring(), "en", false);
                for (const auto& m : enRhkRt.availableInputMethods()) {
                    if (m.identifier == "Generic-Relaxhk-cin") rhkEn = m.localizedName;
                }
            }
            Expect(rhkHk == L"\u9B06\u99B3\u7CB5\u62FC" &&
                   rhkCn == L"\u677E\u9A70\u7CA4\u62FC" &&
                   rhkEn == L"RelaxHK",
                   "Section 23c-relaxhk: Localized names resolve cleanly (鬆馳粵拼 / 松驰粤拼 / RelaxHK)");

            Expect(cRt.setReverseLookup("ReverseLookup-Generic-Relaxhk-cin"),
                   "Section 23c-relaxhk: Enable ReverseLookup-Generic-Relaxhk-cin");
            Expect(cRt.setPrimaryInputMethod("Generic-Relaxhk-cin"),
                   "Section 23c-relaxhk: Switch to Generic-Relaxhk-cin");

            // Idle digits 1..6 must pass through untouched despite legacy `%keyname`/`%endkey` digits
            bool idleDigitsClean = true;
            for (char d = '1'; d <= '6'; ++d) {
                KeyKeyStepResult st = cs->handleOVKey(static_cast<uint32_t>(d), 0);
                if (st.handled || st.beep || !st.composingText.empty() || !st.committedText.empty()) {
                    idleDigitsClean = false;
                }
            }
            Expect(idleDigitsClean,
                   "Section 23c-relaxhk: Idle digits 1..6 pass through untouched in RelaxHK");

            auto typeRelaxAndPick1 = [&](const std::string& keys) -> std::wstring {
                cs->clearComposition();
                for (char ch : keys) cs->handleOVKey(static_cast<uint32_t>(ch), 0);
                KeyKeyStepResult pick = cs->handleOVKey('1', 0);
                return pick.committedText;
            };
            Expect(typeRelaxAndPick1("ngo") == L"\u6211",
                   "Section 23c-relaxhk: RelaxHK ngo + 1 commits 我 (#1 order preserved)");
            Expect(typeRelaxAndPick1("an") == L"\u9280" &&
                   typeRelaxAndPick1("oi") == L"\u5916" &&
                   typeRelaxAndPick1("booi") == L"\u80CC" &&
                   typeRelaxAndPick1("bui") == L"\u80CC" &&
                   typeRelaxAndPick1("chui") == L"\u53D6" &&
                   typeRelaxAndPick1("tsui") == L"\u53D6",
                   "Section 23c-relaxhk: Relaxed Cantonese lazy-sound variants (an/oi/booi/bui/chui/tsui) resolve cleanly");

            // Multi-page Space paging & MRU promotion on `sung` (送, 餸, 鬆, ...)
            KeyKeyStepResult sungP0;
            for (char ch : std::string("sung")) sungP0 = cs->handleOVKey(static_cast<uint32_t>(ch), 0);
            Expect(sungP0.candidateVisible && sungP0.pageCount >= 2 &&
                   sungP0.candidates.size() >= 3 && sungP0.candidates[2] == L"\u9B06",
                   "Section 23c-relaxhk: RelaxHK sung opens multi-page candidates with 鬆 at #3");
            KeyKeyStepResult sungP1 = cs->handleOVKey(OVKeyCode::Space, 0);
            Expect(sungP1.candidateVisible && sungP1.currentPage == 1 && sungP1.committedText.empty(),
                   "Section 23c-relaxhk: Space advances RelaxHK candidate page");
            KeyKeyStepResult sungBack = cs->handleOVKey(OVKeyCode::PageUp, 0);
            Expect(sungBack.candidateVisible && sungBack.currentPage == 0,
                   "Section 23c-relaxhk: PageUp returns to page 0");
            KeyKeyStepResult sungPick3 = cs->handleOVKey('3', 0);
            Expect(sungPick3.committedText == L"\u9B06",
                   "Section 23c-relaxhk: Picking 3 commits 鬆");
            KeyKeyStepResult sungMru;
            for (char ch : std::string("sung")) sungMru = cs->handleOVKey(static_cast<uint32_t>(ch), 0);
            Expect(sungMru.candidateVisible && !sungMru.candidates.empty() && sungMru.candidates[0] == L"\u9B06",
                   "Section 23c-relaxhk: Dynamic MRU promotes 鬆 to #1 for sung");
            cs->clearComposition();
            cRt.setReverseLookup("");
        }

        Expect(cRt.appearanceSettings().playSoundOnTypingError,
               "Section 23d: Default ShouldPlaySoundOnTypingError is true");
        Expect(!cRt.appearanceSettings().showNotifyWindow,
               "Section 23d: Default ShouldUseNotifyWindow is false");
        Expect(cRt.appearanceSettings().showFloatingBar &&
               !cRt.appearanceSettings().floatingBarMiniMode &&
               cRt.appearanceSettings().floatingBarPosX == -1 &&
               cRt.appearanceSettings().floatingBarPosY == -1,
               "Section 23d: Default FloatingBar appearance settings (show=true, mini=false, pos=-1,-1)");
        {
            std::filesystem::path muteUser = tempUser / "MuteBeepUser";
            std::filesystem::create_directories(muteUser, ec);
            {
                std::ofstream f(muteUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
                f << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                  << "<plist version=\"1.0\"><dict>"
                  << "<key>ShouldPlaySoundOnTypingError</key><string>false</string>"
                  << "<key>ChineseConverterToggleKey</key><string></string>"
                  << "<key>ShouldUseNotifyWindow</key><string>true</string>"
                  << "<key>ShouldShowFloatingBar</key><string>false</string>"
                  << "<key>FloatingBarMiniMode</key><string>true</string>"
                  << "<key>FloatingBarPosX</key><string>420</string>"
                  << "<key>FloatingBarPosY</key><string>310</string>"
                  << "<key>UiLanguage</key><string>en</string>"
                  << "</dict></plist>\n";
            }
            KeyKeyEngineRuntime muteRt(dataDir, muteUser.wstring(), "en", false);
            Expect(muteRt.isInitialized() &&
                   !muteRt.appearanceSettings().playSoundOnTypingError &&
                   muteRt.appearanceSettings().chineseConverterToggleKey.empty() &&
                   muteRt.appearanceSettings().showNotifyWindow &&
                   !muteRt.appearanceSettings().showFloatingBar &&
                   muteRt.appearanceSettings().floatingBarMiniMode &&
                   muteRt.appearanceSettings().floatingBarPosX == 420 &&
                   muteRt.appearanceSettings().floatingBarPosY == 310,
                   "Section 23d: ShouldPlaySoundOnTypingError, disabled ChineseConverterToggleKey, NotifyWindow, and FloatingBar appearance fields round-trip cleanly");
            auto enSess = muteRt.createSession();
            enSess->activate();
            KeyKeyStepResult alphaEn = enSess->toggleAlphanumericModeWithToast();
            Expect(alphaEn.statusToastTitle.empty() && alphaEn.statusToastBody == L"English",
                   "Section 23d: Opt-in English mode toast is concise single-line pill with empty title");
            KeyKeyStepResult widthEn = enSess->toggleFullWidthModeWithToast();
            Expect(widthEn.statusToastTitle.empty() && widthEn.statusToastBody == L"Full-Width",
                   "Section 23d: Opt-in Full-Width toast is concise single-line pill with empty title");
            KeyKeyStepResult simpEn = enSess->toggleSimplifiedChineseWithToast();
            Expect(simpEn.statusToastTitle.empty() && simpEn.statusToastBody == L"Simplified Chinese",
                   "Section 23d: Opt-in Simplified toggle toast is concise single-line pill with empty title");
            enSess->deactivate();
        }

        cs->deactivate();
    }

    // 24. KeyKey Soul & Hong Kong Fidelity (CB-2..9, HNG-1..10, VFR-4) against cooked KeyKeyLexicon.klm
    {
        std::filesystem::path soulUser = tempUser / "SoulFidelityUser";
        std::filesystem::create_directories(soulUser / "DataTables" / "Generic", ec);
        // Custom .cin without %keyname + %max_keystroke + %auto_compose + %keep_key_case
        {
            std::ofstream cinF(soulUser / "DataTables" / "Generic" / "NoKeynameCase.cin", std::ios::binary);
            cinF << "%gen_inp\n%ename NoKeynameCase\n%max_keystroke 3\n%auto_compose\n%keep_key_case\n"
                 << "%chardef begin\n"
                 << "Ab \xE9\xA6\x99\xE6\xB8\xAF\n"
                 << "ab \xE5\xB0\x8F\xE5\xAF\xAB\n"
                 << "%chardef end\n";
        }
        {
            std::ofstream plist(soulUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
            plist << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                  << "<plist version=\"1.0\"><dict>\n"
                  << "  <key>PrimaryInputMethod</key><string>SmartCantonese</string>\n"
                  << "  <key>UiLanguage</key><string>zh-HK</string>\n"
                  << "  <key>OneKeyTriggerKey</key><string>&#96;</string>\n"
                  << "  <key>ActivatedAroundFilters</key><array>\n"
                  << "    <string>AssociatedPhrase</string>\n"
                  << "    <string>ReverseLookup-Cantonese-Yale</string>\n"
                  << "  </array>\n"
                  << "</dict></plist>\n";
        }

        KeyKeyEngineRuntime sRt(dataDir, soulUser.wstring(), "zh_HK", false);
        Expect(sRt.isInitialized(), "Section 24: Soul/HK fidelity runtime initialized");
        auto ss = sRt.createSession();
        ss->activate();

        auto typeAndCommitSoul = [&](const std::string& keys) -> std::wstring {
            ss->clearComposition();
            for (char ch : keys) {
                ss->handleOVKey(static_cast<uint32_t>(ch), 0);
            }
            KeyKeyStepResult res = ss->handleOVKey(OVKeyCode::Return, 0);
            // Dismiss any Associated Phrases panel that popped up after commit
            if (res.candidateVisible) {
                ss->handleOVKey(OVKeyCode::Esc, 0);
            }
            return res.committedText;
        };

        // 24a. CB-6a/b/c/d: HK modern 為 > 爲, YuetYam benzi normalization, BMP 嚟/俾 ahead of Ext-A
        Expect(typeAndCommitSoul("wai") == L"\u70BA", "Section 24a: Cantonese Yale wai -> modern HK 為 (not archaic 爲)");
        Expect(typeAndCommitSoul("yanwai") == L"\u56E0\u70BA", "Section 24a: Cantonese Yale yanwai -> 因為 (not 因爲)");
        Expect(typeAndCommitSoul("yiwai") == L"\u4EE5\u70BA", "Section 24a: Cantonese Yale yiwai -> 以為 (not 以爲)");
        Expect(typeAndCommitSoul("sailou") == L"\u7D30\u8DEF", "Section 24a: YuetYam benzi normalized sailou -> 細路");
        Expect(typeAndCommitSoul("yiga") == L"\u4F9D\u5BB6", "Section 24a: YuetYam benzi normalized yiga -> 依家");
        Expect(typeAndCommitSoul("ukkei") == L"\u5C4B\u4F01", "Section 24a: YuetYam benzi normalized ukkei -> 屋企");
        Expect(typeAndCommitSoul("faanukkei") == L"\u8FD4\u5C4B\u4F01", "Section 24a: YuetYam benzi normalized faanukkei -> 返屋企");
        Expect(typeAndCommitSoul("ngaak") == L"\u5443", "Section 24a: YuetYam benzi normalized ngaak -> 呃");
        Expect(typeAndCommitSoul("dim") == L"\u6382" || typeAndCommitSoul("dimqq") == L"\u6382", "Section 24a: HK colloquial dimqq -> 掂");
        Expect(typeAndCommitSoul("lai") == L"\u569F", "Section 24a: Everyday HK BMP lai -> 嚟 (ahead of Ext-A)");
        Expect(typeAndCommitSoul("bei") == L"\u4FFE", "Section 24a: Everyday HK BMP bei -> 俾 (ahead of Ext-A)");
        Expect(typeAndCommitSoul("lei") != L"\u4F60", "Section 24a: Default FuzzyLazySounds=false keeps lei distinct from 你");
        {
            std::ofstream fz(soulUser / "com.keykeywin.KeyKey.SmartCantonese.plist", std::ios::binary);
            fz << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
               << "<plist version=\"1.0\"><dict><key>FuzzyLazySounds</key><string>true</string></dict></plist>\n";
        }
        sRt.checkAndReloadConfigIfNeeded(true);
        Expect(typeAndCommitSoul("lei") == L"\u4F60", "Section 24a: Opt-in HK lazy-sound lei -> 你 still ranks #1");
        Expect(typeAndCommitSoul("ngak") == L"\u5443", "Section 24a: Opt-in HK lazy-sound ngak -> 呃 still resolves cleanly");
        std::filesystem::remove(soulUser / "com.keykeywin.KeyKey.SmartCantonese.plist", ec);
        sRt.checkAndReloadConfigIfNeeded(true);

        // 24b. CB-5 + HNG-1 + HNG-10: Shift+Letter uppercase default, Shift+Enter raw ASCII, cursor-back Space,
        //      < / > -> 《 / 》 + punctuation Down, 4-char Reverse Lookup
        KeyKeyStepResult upH = ss->handleOVKey('H', OVKeyMask::Shift);
        Expect(upH.committedText == L"H", "Section 24b: SmartCantonese default Shift+Letter commits uppercase 'H'");
        for (char ch : std::string("heunggong")) ss->handleOVKey(static_cast<uint32_t>(ch), 0);
        KeyKeyStepResult rawEnter = ss->handleOVKey(OVKeyCode::Return, OVKeyMask::Shift);
        Expect(rawEnter.committedText == L"heunggong", "Section 24b: SmartCantonese Shift+Enter commits raw ASCII heunggong");

        for (char ch : std::string("heunggong")) ss->handleOVKey(static_cast<uint32_t>(ch), 0);
        ss->handleOVKey(OVKeyCode::Left, 0);
        KeyKeyStepResult cbSpace = ss->handleOVKey(OVKeyCode::Space, 0);
        Expect(cbSpace.candidateVisible && !cbSpace.candidates.empty(),
               "Section 24b: SmartCantonese Left + Space opens candidate list when cursor is before end");
        ss->handleOVKey(OVKeyCode::Esc, 0);
        ss->handleOVKey(OVKeyCode::End, 0);
        KeyKeyStepResult bookOpen = ss->handleOVKey('<', OVKeyMask::Shift);
        Expect(bookOpen.composingText == L"\u9999\u6E2F\u300A", "Section 24b: SmartCantonese '<' inserts 《");
        KeyKeyStepResult punctDown = ss->handleOVKey(OVKeyCode::Down, 0);
        Expect(punctDown.candidateVisible && !punctDown.candidates.empty(),
               "Section 24b: SmartCantonese Down over punctuation literal opens alternatives");
        ss->handleOVKey(OVKeyCode::Esc, 0);
        KeyKeyStepResult bookClose = ss->handleOVKey('>', OVKeyMask::Shift);
        Expect(bookClose.composingText == L"\u9999\u6E2F\u300A\u300B", "Section 24b: SmartCantonese '>' inserts 》");
        ss->clearComposition();

        // 4-char Reverse Lookup tooltip (`恭喜發財` committed in Cangjie/Cantonese)
        // Enable Cangjie5 reverse lookup while in SmartCantonese to test 4-char idiom lookup
        Expect(sRt.setReverseLookup("ReverseLookup-Generic-cj5-hk-cin"), "Section 24b: Enable Cangjie5 reverse lookup");
        for (char ch : std::string("gungheifaatchoi")) ss->handleOVKey(static_cast<uint32_t>(ch), 0);
        KeyKeyStepResult idiomCommit = ss->handleOVKey(OVKeyCode::Return, 0);
        if (idiomCommit.candidateVisible) ss->handleOVKey(OVKeyCode::Esc, 0);
        Expect(idiomCommit.committedText == L"\u606D\u559C\u767C\u8CA1" &&
               idiomCommit.toolTipText.find(L"\u606D\u559C\u767C\u8CA1") != std::wstring::npos,
               "Section 24b: 4-char idiom Reverse Lookup reports all 4 characters");

        // 24c. CB-4: Associated Phrases `!@#$%^&*(` keys + PageDown/PageUp paging
        ss->clearComposition();
        for (char ch : std::string("heunggong")) ss->handleOVKey(static_cast<uint32_t>(ch), 0);
        KeyKeyStepResult assocOpen = ss->handleOVKey(OVKeyCode::Return, 0);
        Expect(assocOpen.committedText == L"\u9999\u6E2F" && assocOpen.candidateVisible &&
               !assocOpen.selectionKeys.empty() && assocOpen.selectionKeys[0] == L'!',
               "Section 24c: Associated Phrases publishes Shift+1..9 ('!@#$%^&*(') selection keys");
        if (assocOpen.pageCount >= 2) {
            KeyKeyStepResult assocP2 = ss->handleOVKey(OVKeyCode::PageDown, 0);
            Expect(assocP2.candidateVisible && assocP2.currentPage == 1,
                   "Section 24c: Associated Phrases PageDown flips to page 2 without dismissing panel");
            KeyKeyStepResult assocP1 = ss->handleOVKey(OVKeyCode::PageUp, 0);
            Expect(assocP1.candidateVisible && assocP1.currentPage == 0,
                   "Section 24c: Associated Phrases PageUp flips back to page 1");
        }
        ss->handleOVKey(OVKeyCode::Esc, 0);

        // 24d. CB-9: One-Key unlocked `·` bullets, Down lock (`1..`), Space commits root highlight
        KeyKeyStepResult okRoot = ss->handleOVKey('`', 0);
        Expect(okRoot.candidateVisible && !okRoot.selectionKeys.empty() && okRoot.selectionKeys[0] == L'\u00B7',
               "Section 24d: One-Key root uses '·' bullets before lock");
        KeyKeyStepResult okLock = ss->handleOVKey(OVKeyCode::Down, 0);
        Expect(okLock.candidateVisible && !okLock.selectionKeys.empty() && okLock.selectionKeys[0] == L'1',
               "Section 24d: One-Key Down locks menu and reveals 1..6 keys");
        ss->handleOVKey(OVKeyCode::Esc, 0);
        ss->handleOVKey('`', 0);
        KeyKeyStepResult okCommit = ss->handleOVKey(OVKeyCode::Space, 0);
        Expect(okCommit.handled && !okCommit.candidateVisible && !okCommit.committedText.empty(),
               "Section 24d: One-Key Space at root commits highlighted item directly");

        // 24e. HNG-2: SidneyLau `sh`/`ts` & EduHK `z`/bare `y`/`yut`
        auto setSoulScheme = [&](const std::string& scheme) {
            {
                std::ofstream ofs(soulUser / "com.keykeywin.KeyKey.SmartCantonese.plist", std::ios::binary);
                ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                    << "<plist version=\"1.0\"><dict>\n"
                    << "  <key>RomanizationScheme</key><string>" << scheme << "</string>\n"
                    << "  <key>FuzzyLazySounds</key><string>true</string>\n"
                    << "  <key>EnableInitialAbbreviations</key><string>true</string>\n"
                    << "</dict></plist>\n";
            }
            sRt.checkAndReloadConfigIfNeeded(true);
        };
        auto hasCjkGlyph = [](const std::wstring& s) -> bool {
            for (wchar_t ch : s) {
                if (ch >= 0x4E00) return true;
            }
            return false;
        };
        setSoulScheme("SidneyLau");
        std::wstring slShing = typeAndCommitSoul("shing");
        std::wstring slTsin = typeAndCommitSoul("tsin");
        Expect(hasCjkGlyph(slShing) && hasCjkGlyph(slTsin),
               "Section 24e: SidneyLau sh/ts initials decode to Chinese characters (not ASCII echo)");
        setSoulScheme("EduHK");
        std::wstring eduZan = typeAndCommitSoul("zan");
        std::wstring eduYut = typeAndCommitSoul("yut");
        Expect(hasCjkGlyph(eduZan) && hasCjkGlyph(eduYut),
               "Section 24e: EduHK z alias and bare yut decode to Chinese characters");
        setSoulScheme("Yale");

        // 24f. CB-6a & VFR-4: Cangjie5 HK & Quick5 HK modern 為 > 爲 + 5-Stroke `'z'` -> `乛`
        Expect(sRt.setPrimaryInputMethod("Generic-cj5-hk-cin"), "Section 24f: Switch to Generic-cj5-hk-cin");
        for (char ch : std::string("iknf")) ss->handleOVKey(static_cast<uint32_t>(ch), 0);
        KeyKeyStepResult cjWai = ss->handleOVKey(OVKeyCode::Space, 0);
        if (cjWai.committedText.empty() && cjWai.candidateVisible) {
            Expect(!cjWai.candidates.empty() && cjWai.candidates[0] == L"\u70BA",
                   "Section 24f: Cangjie 5 HK iknf ranks modern 為 #1 ahead of archaic 爲");
            ss->handleOVKey(OVKeyCode::Esc, 0);
        } else {
            Expect(cjWai.committedText == L"\u70BA", "Section 24f: Cangjie 5 HK iknf commits modern 為");
            if (cjWai.candidateVisible) ss->handleOVKey(OVKeyCode::Esc, 0);
        }

        // CB-2 & CB-3: Generic Chinese-mode full-width punctuation + idle `?` -> `？` + open-panel punctuation auto-commit
        KeyKeyStepResult cjQmark = ss->handleOVKey('?', OVKeyMask::Shift);
        Expect(cjQmark.committedText == L"\uFF1F", "Section 24f: Cangjie 5 HK idle '?' commits full-width ？");
        KeyKeyStepResult cjBang = ss->handleOVKey('!', OVKeyMask::Shift);
        Expect(cjBang.committedText == L"\uFF01", "Section 24f: Cangjie 5 HK '!' commits full-width ！");
        KeyKeyStepResult cjLbr = ss->handleOVKey('[', 0);
        Expect(cjLbr.committedText == L"\u300C", "Section 24f: Cangjie 5 HK '[' commits 「");

        Expect(sRt.setPrimaryInputMethod("Generic-simplex5-hk-cin"), "Section 24f: Switch to Generic-simplex5-hk-cin");
        ss->handleOVKey('i', 0);
        KeyKeyStepResult q5If = ss->handleOVKey('f', 0);
        Expect(q5If.candidateVisible && !q5If.candidates.empty(), "Section 24f: Quick 5 HK 'if' opens candidates");
        auto itModern = std::find(q5If.allCandidates.begin(), q5If.allCandidates.end(), L"\u70BA");
        auto itArchaic = std::find(q5If.allCandidates.begin(), q5If.allCandidates.end(), L"\u7232");
        Expect(itModern != q5If.allCandidates.end() && (itArchaic == q5If.allCandidates.end() || itModern < itArchaic),
               "Section 24f: Quick 5 HK 'if' ranks modern 為 ahead of archaic 爲");
        if (!q5If.candidates.empty()) {
            std::wstring q5First = q5If.candidates[0];
            KeyKeyStepResult q5AutoPunct = ss->handleOVKey(',', 0);
            Expect(q5AutoPunct.committedText == q5First + L"\uFF0C" && !q5AutoPunct.candidateVisible,
                   "Section 24f: Quick 5 HK open-panel ',' auto-commits highlighted candidate + ，");
        }

        Expect(sRt.setPrimaryInputMethod("Generic-stroke5-cin"), "Section 24f: Switch to Generic-stroke5-cin");
        KeyKeyStepResult stZ = ss->handleOVKey('z', 0);
        Expect(stZ.composingText.find(L"\u4E5B") != std::wstring::npos &&
               stZ.composingText.find(L"\u30D5") == std::wstring::npos,
               "Section 24f: 5-Stroke turning stroke 'z' displays 乛 (never Katakana フ)");
        ss->clearComposition();

        // 24g. CB-7, CB-8, HNG-5, HNG-6, HNG-3: Idle Ctrl punctuation, Shift+MouseDown guard,
        //      CapsLock mid-Generic clean discard, Multi-char Full-Width, Custom .cin without %keyname
        BYTE ks[256] = {};
        ks[VK_CONTROL] = 0x80;
        Expect(ss->handleVirtualKey(VK_OEM_COMMA, 0, ks, false, true).handled,
               "Section 24g: Idle Ctrl+, is NOT passed through in Chinese mode (CB-7)");
        KeyKeyStepResult ctrlComma = ss->handleVirtualKey(VK_OEM_COMMA, 0, ks, false, false);
        Expect(ctrlComma.handled && ctrlComma.committedText == L"\uFF0C",
               "Section 24g: Idle Ctrl+, commits full-width ， (CB-7)");

        // CB-8: Shift + MouseDown must NOT toggle Chinese/English mode
        std::memset(ks, 0, sizeof(ks));
        ks[VK_SHIFT] = 0x80;
        ss->handleVirtualKey(VK_SHIFT, 0, ks, false, false);
        ks[VK_LBUTTON] = 0x80;
        ks[VK_SHIFT] = 0;
        ss->handleVirtualKey(VK_SHIFT, 0, ks, true, false);
        Expect(!ss->isAlphanumericMode(),
               "Section 24g: Shift + VK_LBUTTON mouse click does NOT toggle Chinese/English mode (CB-8)");

        // HNG-6: CapsLock toggle while Generic radical buffered discards cleanly (never dumps raw radicals)
        std::memset(ks, 0, sizeof(ks));
        Expect(sRt.setPrimaryInputMethod("Generic-cj5-hk-cin"), "Section 24g: Switch to Cangjie5 for CapsLock check");
        ss->handleOVKey('h', 0);
        ss->handleOVKey('d', 0);
        // Enable CapsLock alphanumeric mode and press VK_CAPITAL
        {
            std::ofstream plist(soulUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
            plist << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                  << "<plist version=\"1.0\"><dict>\n"
                  << "  <key>PrimaryInputMethod</key><string>Generic-cj5-hk-cin</string>\n"
                  << "  <key>EnablesCapsLockAsAlphanumericModeToggle</key><string>true</string>\n"
                  << "</dict></plist>\n";
        }
        sRt.checkAndReloadConfigIfNeeded(true);
        ks[VK_CAPITAL] = 0x81;
        KeyKeyStepResult capRes = ss->handleVirtualKey(VK_CAPITAL, 0, ks, false, false);
        Expect(capRes.committedText.empty() && capRes.composingText.empty() && !ss->isComposing(),
               "Section 24g: CapsLock mid-Generic discards buffered radicals cleanly without dumping 竹木");

        // HNG-5: Multi-char Full-Width commit converts ALL ASCII characters in handleVirtualKey,
        //        and Shift+Space mid-composition preserves active composition snapshot without clearing.
        Expect(sRt.setPrimaryInputMethod("SmartCantonese"), "Section 24g: Switch to SmartCantonese for multi-char Full-Width check");
        ss->setFullWidthMode(true);
        std::memset(ks, 0, sizeof(ks));
        ss->handleVirtualKey('H', 0, ks, false, false);
        ss->handleVirtualKey('K', 0, ks, false, false);
        ks[VK_SHIFT] = 0x80;
        KeyKeyStepResult shiftSpaceMid = ss->handleVirtualKey(VK_SPACE, 0, ks, false, false);
        Expect(shiftSpaceMid.handled && !shiftSpaceMid.stateChanged && !shiftSpaceMid.composingText.empty() && ss->isFullWidthMode(),
               "Section 24g: Shift+Space mid-composition is ignored while preserving non-empty composition snapshot");
        KeyKeyStepResult fwMulti = ss->handleVirtualKey(VK_RETURN, 0, ks, false, false);
        Expect(fwMulti.committedText == L"\uFF48\uFF4B",
               "Section 24g: Full-Width mode converts multi-character ASCII Shift+Enter commit hk -> ｈｋ");
        ss->setFullWidthMode(false);

        // HNG-3: Custom .cin without %keyname + %max_keystroke + %auto_compose + %keep_key_case
        Expect(sRt.setPrimaryInputMethod("Generic-NoKeynameCase-cin"),
               "Section 24g: Select custom .cin lacking %keyname");
        ss->handleOVKey('A', OVKeyMask::Shift);
        KeyKeyStepResult nkRes = ss->handleOVKey('b', 0);
        Expect(nkRes.candidateVisible && !nkRes.candidates.empty() && nkRes.candidates[0] == L"\u9999\u6E2F",
               "Section 24g: Custom .cin without %keyname synthesizes keys and honors %keep_key_case + %auto_compose");
        ss->clearComposition();

        // 24h. Tier 1 fidelity: zh-CN hyphen locale, authentic Sidney Lau `kui`/`gui`/`gooi`,
        //      SmartCantonese Shift+Enter edge cases, and punctuation candidate Delete/re-open
        {
            std::ofstream plist(soulUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
            plist << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                  << "<plist version=\"1.0\"><dict>\n"
                  << "  <key>PrimaryInputMethod</key><string>SmartCantonese</string>\n"
                  << "  <key>UiLanguage</key><string>zh-CN</string>\n"
                  << "</dict></plist>\n";
        }
        {
            std::ofstream cantoPl(soulUser / "com.keykeywin.KeyKey.SmartCantonese.plist", std::ios::binary);
            cantoPl << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                    << "<plist version=\"1.0\"><dict>\n"
                    << "  <key>RomanizationScheme</key><string>SidneyLau</string>\n"
                    << "  <key>ShiftKeyAlwaysCommitUppercaseCharacters</key><string>false</string>\n"
                    << "</dict></plist>\n";
        }
        sRt.checkAndReloadConfigIfNeeded(true);
        ss->deactivate();
        ss->activate();
        auto imsCn = sRt.availableInputMethods();
        bool foundCantoSc = false, foundTradSc = false;
        for (const auto& im : imsCn) {
            if (im.identifier == "SmartCantonese" && im.localizedName == L"\u667A\u6167\u7CA4\u8BED") foundCantoSc = true;
            if (im.identifier == "TraditionalMandarin" && im.localizedName == L"\u4F20\u7EDF\u6CE8\u97F3") foundTradSc = true;
        }
        Expect(foundCantoSc && foundTradSc,
               "Section 24h: UiLanguage='zh-CN' (hyphen) localizes SmartCantonese (智慧粤语) and TraditionalMandarin (传统注音)");

        // Authentic Sidney Lau typing: `kui` -> 佢, `gui` -> 句/居
        ss->handleOVKey('k', 0);
        ss->handleOVKey('u', 0);
        KeyKeyStepResult slKui = ss->handleOVKey('i', 0);
        Expect(slKui.composingText == L"\u4F62",
               "Section 24h: Authentic Sidney Lau `kui` decodes 佢");
        ss->clearComposition();
        ss->handleOVKey('g', 0);
        ss->handleOVKey('u', 0);
        ss->handleOVKey('i', 0);
        KeyKeyStepResult slGuiDown = ss->handleOVKey(OVKeyCode::Down, 0);
        bool hasGeoiChar = false;
        for (const auto& c : slGuiDown.candidates) {
            if (c == L"\u53E5" || c == L"\u5C45" || c == L"\u64DA") { hasGeoiChar = true; break; }
        }
        Expect(hasGeoiChar, "Section 24h: Authentic Sidney Lau `gui` surfaces geoi candidates (句/居/據)");
        ss->clearComposition();

        // Sidney Lau PhraseBridge reading auto-fill & round-trip for 句 (gui), 佢 (kui), 攰 (gooi)
        std::wstring slKlm = sRt.dataDirectory() + L"\\Databases\\KeyKeyLexicon.klm";
        wchar_t slBuf[256] = {};
        Expect(KeyKeyPhrase_GetReadingsForChar(slKlm.c_str(), L"@CANTO_SCHEME:SidneyLau:\u53E5", slBuf, 256) == 1 &&
               std::wstring(slBuf).find(L"gui") != std::wstring::npos,
               "Section 24h: Sidney Lau reading for 句 includes authentic `gui`");
        slBuf[0] = L'\0';
        Expect(KeyKeyPhrase_GetReadingsForChar(slKlm.c_str(), L"@CANTO_SCHEME:SidneyLau:\u4F62", slBuf, 256) == 1 &&
               std::wstring(slBuf).find(L"kui") != std::wstring::npos,
               "Section 24h: Sidney Lau reading for 佢 includes authentic `kui`");
        slBuf[0] = L'\0';
        Expect(KeyKeyPhrase_GetReadingsForChar(slKlm.c_str(), L"@CANTO_SCHEME:SidneyLau:\u6530", slBuf, 256) == 1 &&
               std::wstring(slBuf).find(L"gooi") != std::wstring::npos,
               "Section 24h: Sidney Lau reading for 攰 includes authentic `gooi`");

        // Shift+Letter preserves uppercase in Shift+Enter raw ASCII when ShiftKeyAlwaysCommitUppercaseCharacters=false
        ss->handleOVKey('k', 0);
        ss->handleOVKey('u', 0);
        ss->handleOVKey('i', 0);
        ss->handleOVKey('H', OVKeyMask::Shift);
        ss->handleOVKey('k', 0);
        KeyKeyStepResult slRawShiftEnter = ss->handleOVKey(OVKeyCode::Return, OVKeyMask::Shift);
        Expect(slRawShiftEnter.committedText == L"kuiHk",
               "Section 24h: SmartCantonese Shift+Enter preserves shifted uppercase H even when ShiftKeyAlwaysCommitUppercaseCharacters=false");

        // Shift+Enter while marking a phrase commits raw ASCII instead of saving phrase
        for (char c : std::string("heunggong")) ss->handleOVKey(static_cast<uint32_t>(c), 0);
        ss->handleOVKey(OVKeyCode::Left, OVKeyMask::Shift);
        KeyKeyStepResult markShiftEnter = ss->handleOVKey(OVKeyCode::Return, OVKeyMask::Shift);
        Expect(markShiftEnter.committedText == L"heunggong",
               "Section 24h: SmartCantonese Shift+Enter during Shift+Left mark commits raw ASCII");

        // Punctuation candidate Delete beeps with zero fake exclusion toast, and re-opening …… retains sibling 。
        for (char c : std::string("heung")) ss->handleOVKey(static_cast<uint32_t>(c), 0);
        ss->handleOVKey('.', 0);
        KeyKeyStepResult dotOpen = ss->handleOVKey(OVKeyCode::Down, 0);
        Expect(dotOpen.candidateVisible, "Section 24h: Down opens period punctuation alternatives");
        KeyKeyStepResult dotDel = ss->handleOVKey(OVKeyCode::Delete, 0);
        Expect(dotDel.beep && dotDel.toolTipText.empty(),
               "Section 24h: Delete on Cantonese punctuation candidate beeps without false exclusion tooltip");
        int ellipsisIdx = -1;
        for (size_t i = 0; i < dotOpen.candidates.size(); ++i) {
            if (dotOpen.candidates[i] == L"\u2026\u2026") { ellipsisIdx = static_cast<int>(i); break; }
        }
        Expect(ellipsisIdx >= 0, "Section 24h: Period candidate list includes ……");
        if (ellipsisIdx >= 0) {
            ss->handleOVKey(static_cast<uint32_t>('1' + ellipsisIdx), 0);
            KeyKeyStepResult reOpenEllipsis = ss->handleOVKey(OVKeyCode::Down, 0);
            bool hasFullStop = false;
            for (const auto& c : reOpenEllipsis.candidates) {
                if (c == L"\u3002") { hasFullStop = true; break; }
            }
            Expect(reOpenEllipsis.candidateVisible && hasFullStop,
                   "Section 24h: Re-opening Down after selecting …… retains sibling 。");
        }
        ss->clearComposition();

        ss->deactivate();
    }

    // 25. Pre-install gap closure regression tests:
    //     - Unified C++ locale predicates (en-HK/en-GB/zh-Hans/zh-SG)
    //     - Canonical ProfileList Roaming AppData under overridden USERPROFILE
    //     - Retroactive Low-IL (LW) on pre-existing root plist while DataTables remains Medium-IL (ME)
    //     - Unsignaled cross-instance module_plist hot-reload
    {
        Expect(KeyKeyEngineRuntime::IsEnglishUiLocaleTag("en") &&
               KeyKeyEngineRuntime::IsEnglishUiLocaleTag("en-HK") &&
               KeyKeyEngineRuntime::IsEnglishUiLocaleTag("en_GB") &&
               !KeyKeyEngineRuntime::IsEnglishUiLocaleTag("zh-HK"),
               "Section 25: IsEnglishUiLocaleTag normalizes en/en-HK/en_GB");
        Expect(KeyKeyEngineRuntime::IsSimplifiedChineseUiLocaleTag("zh-CN") &&
               KeyKeyEngineRuntime::IsSimplifiedChineseUiLocaleTag("zh_SG") &&
               KeyKeyEngineRuntime::IsSimplifiedChineseUiLocaleTag("zh-Hans-CN") &&
               !KeyKeyEngineRuntime::IsSimplifiedChineseUiLocaleTag("zh-HK"),
               "Section 25: IsSimplifiedChineseUiLocaleTag normalizes zh-CN/zh_SG/zh-Hans");

        // Canonical Roaming AppData remains stable even when USERPROFILE points to an isolated dir
        wchar_t prevUserProf[32768] = {};
        DWORD prevUserProfLen = GetEnvironmentVariableW(L"USERPROFILE", prevUserProf, ARRAYSIZE(prevUserProf));
        std::filesystem::path fakeProf = tempUser / "fake_userprofile_override";
        std::filesystem::create_directories(fakeProf, ec);
        SetEnvironmentVariableW(L"USERPROFILE", fakeProf.wstring().c_str());
        std::wstring canonicalRoaming = KeyKeyEngineRuntime::ResolveCanonicalRoamingAppData();
        if (prevUserProfLen > 0) {
            SetEnvironmentVariableW(L"USERPROFILE", prevUserProf);
        } else {
            SetEnvironmentVariableW(L"USERPROFILE", nullptr);
        }
        DWORD roamingAttrs = GetFileAttributesW(canonicalRoaming.c_str());
        Expect(!canonicalRoaming.empty() &&
               roamingAttrs != INVALID_FILE_ATTRIBUTES &&
               (roamingAttrs & FILE_ATTRIBUTE_DIRECTORY) != 0 &&
               canonicalRoaming.find(L"fake_userprofile_override") == std::wstring::npos,
               "Section 25: ResolveCanonicalRoamingAppData ignores overridden USERPROFILE and resolves canonical ProfileList Roaming dir");

        // Retroactive Low-IL on pre-existing root plist & OVIMMandarinPackage files vs Medium-IL on DataTables\Generic\*.cin
        std::filesystem::path ilDir = tempUser / "RetroactiveLowIlUser";
        std::filesystem::create_directories(ilDir / "DataTables" / "Generic", ec);
        std::filesystem::create_directories(ilDir / "OVIMMandarinPackage", ec);
        std::filesystem::path preRootPlist = ilDir / "com.keykeywin.KeyKey.plist";
        std::filesystem::path preCin = ilDir / "DataTables" / "Generic" / "pre.cin";
        std::filesystem::path preMandDb = ilDir / "OVIMMandarinPackage" / "SmartMandarinUserData.db";
        {
            std::ofstream ofs1(preRootPlist, std::ios::binary);
            ofs1 << "<plist version=\"1.0\"><dict/></plist>\n";
            std::ofstream ofs2(preCin, std::ios::binary);
            ofs2 << "%gen_inp\n%ename Pre\n";
            std::ofstream ofs3(preMandDb, std::ios::binary);
            ofs3 << "stub-db";
        }
        Expect(KeyKeyEngineRuntime::ConfigureUserDirectoryAppContainerAccess(ilDir.wstring()),
               "Section 25: ConfigureUserDirectoryAppContainerAccess succeeds on pre-existing root plist, mandarin db & cin");
        auto readIntegritySddl = [](const std::filesystem::path& p) -> std::wstring {
            PSECURITY_DESCRIPTOR sd = nullptr;
            std::wstring out;
            if (GetNamedSecurityInfoW(p.c_str(), SE_FILE_OBJECT, LABEL_SECURITY_INFORMATION,
                                      nullptr, nullptr, nullptr, nullptr, &sd) == ERROR_SUCCESS && sd) {
                LPWSTR sddl = nullptr;
                if (ConvertSecurityDescriptorToStringSecurityDescriptorW(
                        sd, SDDL_REVISION_1, LABEL_SECURITY_INFORMATION, &sddl, nullptr) && sddl) {
                    out.assign(sddl);
                    LocalFree(sddl);
                }
                LocalFree(sd);
            }
            return out;
        };
        std::wstring rootIl = readIntegritySddl(preRootPlist);
        std::wstring cinIl = readIntegritySddl(preCin);
        std::wstring mandIl = readIntegritySddl(preMandDb);
        Expect(rootIl.find(L"LW") != std::wstring::npos || rootIl.find(L"S-1-16-4096") != std::wstring::npos,
               "Section 25: Pre-existing root plist retroactively receives Low Mandatory Integrity Level (LW)");
        Expect(mandIl.find(L"LW") != std::wstring::npos || mandIl.find(L"S-1-16-4096") != std::wstring::npos,
               "Section 25: Pre-existing OVIMMandarinPackage\\SmartMandarinUserData.db retroactively receives Low-IL (LW)");
        Expect(cinIl.find(L"ME") != std::wstring::npos || cinIl.find(L"S-1-16-8192") != std::wstring::npos,
               "Section 25: Pre-existing DataTables\\Generic\\pre.cin remains Medium Mandatory Integrity Level (ME)");

        // Unsignaled cross-instance module_plist hot-reload (simulating Process B after Process A reset named event)
        std::filesystem::path reloadUser = tempUser / "UnsignaledReloadUser";
        std::filesystem::create_directories(reloadUser, ec);
        std::filesystem::path cantoPlist = reloadUser / "com.keykeywin.KeyKey.SmartCantonese.plist";
        {
            std::ofstream ofs(cantoPlist, std::ios::binary);
            ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\"><dict><key>RomanizationScheme</key><string>Yale</string></dict></plist>\n";
        }
        KeyKeyEngineRuntime rtB(dataDir, reloadUser.wstring(), "zh-HK", false);
        Expect(rtB.isInitialized(), "Section 25: Runtime B initialized for unsignaled reload check");
        auto sessB = rtB.createSession();
        sessB->activate();
        // Verify Yale 'heunggong' -> 香港 initially
        for (char ch : std::string("heunggong")) sessB->handleOVKey(static_cast<uint32_t>(ch), 0);
        Expect(sessB->handleOVKey(OVKeyCode::Return, 0).committedText == L"\u9999\u6E2F",
               "Section 25: Runtime B initially types Yale heunggong -> 香港");
        // Externally switch SmartCantonese plist to Jyutping WITHOUT signaling Local\KeyKeyWinConfigReloadEvent
        {
            std::ofstream ofs(cantoPlist, std::ios::binary);
            ofs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\"><dict><key>RomanizationScheme</key><string>Jyutping</string></dict></plist>\n";
        }
        Sleep(300); // > CONFIG_POLL_INTERVAL_MS (250ms)
        rtB.checkAndReloadConfigIfNeeded(false);
        for (char ch : std::string("hoenggong")) sessB->handleOVKey(static_cast<uint32_t>(ch), 0);
        Expect(sessB->handleOVKey(OVKeyCode::Return, 0).committedText == L"\u9999\u6E2F",
               "Section 25: Runtime B picks up SmartCantonese Jyutping change via unsignaled 250ms idle poll");
        sessB->deactivate();
    }

    // 26. Core KeyKey Parity (CoreKeyKeyParityV210):
    //     - OneKey disabled by default (` types literal backtick)
    //     - 10-key selection ("1234567890", '0' picks 10th candidate) & accumulated use_count frequency ranking
    //     - Caps Lock Chinese/English mode A..Z case-inversion (lowercase when Shift up, uppercase when Shift down)
    //     - Cangjie UseOverrideTable (mixedwidth / halfwidth) & CP950 BIG-5 filtering
    //     - Deduplicated 18 symbol categories + UserCannedMessages.txt (Label\tValue)
    {
        auto dir = tempUser / "MicrosoftPunctuation";
        std::filesystem::create_directories(dir);
        std::ofstream(dir / "com.keykeywin.KeyKey.plist")
            << R"(<plist version="1.0"><dict><key>PrimaryInputMethod</key><string>SmartMandarin</string><key>OneKeyTriggerKey</key><string>msctrl</string></dict></plist>)";
        KeyKeyEngineRuntime rtMS(dataDir, dir.wstring(), "zh_TW", false);
        auto session = rtMS.createSession();
        session->activate();
        BYTE ks[256] = {};
        auto key = [&](UINT vk) { return session->handleVirtualKey(vk, 0, ks, false, false); };
        Expect(key(VK_OEM_3).composingText == L"`", "MS prefix");
        Expect(key(VK_OEM_COMMA).committedText == L"\uFF0C", "MS comma");
        key(VK_OEM_3);
        ks[VK_SHIFT] = 128;
        Expect(key(VK_OEM_2).committedText == L"\uFF1F", "MS shifted question mark");
        ks[VK_SHIFT] = 0;
        key(VK_OEM_3);
        key(VK_DOWN);
        Expect(key(VK_OEM_4).committedText == L"\u300C", "MS opening quote");
        ks[VK_CONTROL] = 128;
        Expect(key(VK_OEM_PERIOD).committedText == L"\u3002", "MS Ctrl period");
        Expect(!session->handleVirtualKey(VK_OEM_2, 0, ks, false, true).handled, "Pass Ctrl+/ through");
        ks[VK_SHIFT] = 128;
        Expect(session->handleVirtualKey(VK_OEM_2, 0, ks, false, true).handled, "Claim MS Ctrl+?");
        Expect(key(VK_OEM_2).committedText == L"\uFF1F", "MS Ctrl question mark");
    }
    {
        std::filesystem::path parityUser = tempUser / "CoreKeyKeyParity";
        std::filesystem::path parityGen = parityUser / "DataTables" / "Generic";
        std::filesystem::create_directories(parityGen, ec);
        {
            std::ofstream ofs(parityGen / "HK10.cin", std::ios::binary);
            ofs << "%gen_inp\n%ename HK10\n%cname HK10\n"
                << "%keyname begin\ng g\no o\n%keyname end\n"
                << "%chardef begin\n"
                << "go \xE5\x80\x8B\ngo \xE5\x91\xA2\ngo \xE9\xAB\x98\ngo \xE6\xAD\x8C\ngo \xE5\x93\xA5\n"
                << "go \xE5\x91\x8A\ngo \xE5\xAE\xB6\ngo \xE9\x81\x8E\ngo \xE6\x9E\x9C\ngo \xE9\x8E\xAC\ngo \xE7\xB3\x95\n"
                << "%chardef end\n";
        }
        {
            std::ofstream ucm(parityUser / "UserCannedMessages.txt", std::ios::binary);
            ucm << "Office Email\tteam@keykeywin.hk\n"
                << "Plain Line\n";
        }

        KeyKeyEngineRuntime pRt(dataDir, parityUser.wstring(), "zh_HK", false);
        Expect(pRt.isInitialized(), "Section 26: CoreKeyKeyParity runtime initialized");
        Expect(pRt.appearanceSettings().oneKeyTrigger.empty(),
               "Section 26: OneKeyTriggerKey defaults to empty string (disabled)");

        auto ps = pRt.createSession();
        ps->activate();

        // Backtick must NOT trigger OneKey popup by default
        KeyKeyStepResult bt = ps->handleOVKey('`', 0);
        Expect(!bt.candidateVisible && bt.composingText.empty(),
               "Section 26: Idle backtick does not trigger OneKey popup when disabled by default");

        // Switch to HK10.cin (omits %selkey and plist): auto-compose live + 10-key 1..9,0 + '0' commits 10th item (鎬)
        Expect(pRt.setPrimaryInputMethod("Generic-HK10-cin"), "Section 26: Select HK10.cin");
        ps->handleOVKey('g', 0);
        KeyKeyStepResult goRes = ps->handleOVKey('o', 0);
        Expect(goRes.candidateVisible && goRes.candidates.size() == 10 &&
               goRes.selectionKeys.size() == 10 && goRes.selectionKeys[9] == L'0' &&
               goRes.candidates[9] == L"\u93AC" && !goRes.candidateInControl,
               "Section 26: Custom .cin defaults to auto-compose + 10 keys 1..9,0 with 10th item 鎬");
        KeyKeyStepResult pickZero = ps->handleOVKey('0', 0);
        Expect(pickZero.committedText == L"\u93AC", "Section 26: Pressing '0' directly commits 10th candidate 鎬");

        // Accumulated frequency (use_count): pick 哥 2x, then 高 1x -> 哥 must stay ahead of 高!
        for (int n = 0; n < 2; ++n) {
            ps->handleOVKey('g', 0);
            KeyKeyStepResult r = ps->handleOVKey('o', 0);
            wchar_t keyForGe = 0;
            for (size_t i = 0; i < r.candidates.size(); ++i) {
                if (r.candidates[i] == L"\u54E5") { keyForGe = r.selectionKeys[i]; break; }
            }
            Expect(keyForGe != 0, "Section 26: Found selection key for 哥");
            ps->handleOVKey(static_cast<uint32_t>(keyForGe), 0);
        }
        {
            ps->handleOVKey('g', 0);
            KeyKeyStepResult r = ps->handleOVKey('o', 0);
            wchar_t keyForGao = 0;
            for (size_t i = 0; i < r.candidates.size(); ++i) {
                if (r.candidates[i] == L"\u9AD8") { keyForGao = r.selectionKeys[i]; break; }
            }
            Expect(keyForGao != 0, "Section 26: Found selection key for 高");
            ps->handleOVKey(static_cast<uint32_t>(keyForGao), 0);
        }
        ps->handleOVKey('g', 0);
        KeyKeyStepResult ranked = ps->handleOVKey('o', 0);
        Expect(ranked.candidates.size() >= 2 && ranked.candidates[0] == L"\u54E5" && ranked.candidates[1] == L"\u9AD8",
               "Section 26: Accumulated use_count ranks 哥 (2x) ahead of more-recent 高 (1x)");
        ps->clearComposition();

        // Caps Lock mode A..Z case-inversion: CapsLock ON + no Shift -> lowercase 'a'; CapsLock ON + Shift -> uppercase 'A'
        {
            std::ofstream pfs(parityUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
            pfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\"><dict>\n"
                << "  <key>PrimaryInputMethod</key><string>Generic-cj5-hk-cin</string>\n"
                << "  <key>EnablesCapsLockAsAlphanumericModeToggle</key><string>true</string>\n"
                << "</dict></plist>\n";
        }
        pRt.checkAndReloadConfigIfNeeded(true);
        BYTE ksCap[256] = {};
        ksCap[VK_CAPITAL] = 0x01; // Caps Lock toggled ON
        KeyKeyStepResult capLower = ps->handleVirtualKey('A', 0, ksCap, false, false);
        Expect(capLower.handled && capLower.committedText == L"a",
               "Section 26: CapsLock mode A..Z case-inversion emits lowercase 'a' when Shift is up");
        ksCap[VK_SHIFT] = 0x80;
        KeyKeyStepResult capUpper = ps->handleVirtualKey('A', 0, ksCap, false, false);
        Expect(capUpper.handled && capUpper.committedText == L"A",
               "Section 26: CapsLock mode A..Z case-inversion emits uppercase 'A' when Shift is down");
        ksCap[VK_SHIFT] = 0;
        KeyKeyStepResult capSync = ps->handleVirtualKey(VK_CAPITAL, 0, ksCap, false, false);
        Expect(!capSync.handled && capSync.stateChanged,
               "Section 26: VK_CAPITAL returns handled=false (OS LED) + stateChanged=true (live bar/tray sync)");

        // Cangjie UseOverrideTable (halfwidth vs fullwidth) & CP950 BIG-5 filtering
        {
            std::ofstream pfs(parityUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
            pfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\"><dict>\n"
                << "  <key>PrimaryInputMethod</key><string>Generic-cj5-hk-cin</string>\n"
                << "</dict></plist>\n";
            std::ofstream cjP(parityUser / "com.keykeywin.KeyKey.Generic-cj5-hk-cin.plist", std::ios::binary);
            cjP << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                << "<plist version=\"1.0\"><dict>\n"
                << "  <key>UseOverrideTable</key><string>Punctuations-cj-halfwidth-cin</string>\n"
                << "  <key>UseCharactersSupportedByEncoding</key><string>BIG-5</string>\n"
                << "</dict></plist>\n";
        }
        pRt.checkAndReloadConfigIfNeeded(true);
        KeyKeyStepResult cjHalfComma = ps->handleOVKey(',', 0);
        Expect(cjHalfComma.committedText == L",",
               "Section 26: Cangjie UseOverrideTable=Punctuations-cj-halfwidth-cin commits half-width ','");

        // Deduplicated 18 symbol categories + UserCannedMessages.txt (Label\tValue)
        auto symCats = pRt.symbolCategories();
        Expect(symCats.size() == 18, "Section 26: Deduplicated symbol categories equal 18 (17 built-in + User Defined)");
        bool foundUserTxt = false;
        for (const auto& c : symCats) {
            for (size_t i = 0; i < c.items.size(); ++i) {
                if (c.items[i] == L"team@keykeywin.hk" &&
                    i < c.itemLabels.size() && c.itemLabels[i] == L"Office Email") {
                    foundUserTxt = true;
                }
            }
        }
        Expect(foundUserTxt, "Section 26: UserCannedMessages.txt Label\\tValue loaded into User Defined symbol category");

        ps->deactivate();
    }

    // 27. Non-Standard Mandarin Layout Punctuation (HanyuPinyin / Hsu / ETen26), Zero-PUA BPMF & SmartCantonese `;`
    {
        std::filesystem::path punctUser = tempUser / "MandarinPunctAndBpmfHygiene";
        std::filesystem::create_directories(punctUser, ec);

        auto writeLayoutPlists = [&](const std::string& im, const std::string& layout) {
            {
                std::ofstream pfs(punctUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
                pfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                    << "<plist version=\"1.0\"><dict>\n"
                    << "  <key>PrimaryInputMethod</key><string>" << im << "</string>\n"
                    << "</dict></plist>\n";
            }
            if (im == "SmartMandarin" || im == "TraditionalMandarin") {
                std::ofstream mfs(punctUser / ("com.keykeywin.KeyKey." + im + ".plist"), std::ios::binary);
                mfs << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                    << "<plist version=\"1.0\"><dict>\n"
                    << "  <key>KeyboardLayout</key><string>" << layout << "</string>\n"
                    << "</dict></plist>\n";
            }
        };

        auto hasNoPuaTofu = [](const std::vector<std::wstring>& cands) -> bool {
            for (const auto& s : cands) {
                for (size_t i = 0; i < s.size(); ++i) {
                    uint32_t cp = s[i];
                    if (cp >= 0xD800 && cp <= 0xDBFF && i + 1 < s.size()) {
                        uint32_t lo = s[++i];
                        cp = 0x10000 + (((cp - 0xD800) << 10) | (lo - 0xDC00));
                    }
                    if ((cp >= 0xE000 && cp <= 0xF8FF) || (cp >= 0xF0000 && cp <= 0x10FFFF)) {
                        return false;
                    }
                }
            }
            return true;
        };

        writeLayoutPlists("SmartMandarin", "HanyuPinyin");
        KeyKeyEngineRuntime puncRt(dataDir, punctUser.wstring(), "zh_HK", false);
        Expect(puncRt.isInitialized(), "Section 27: MandarinPunctAndBpmfHygiene runtime initialized");
        auto s = puncRt.createSession();
        s->activate();

        for (const std::string& layout : std::vector<std::string>{"HanyuPinyin", "Hsu", "ETen26"}) {
            writeLayoutPlists("SmartMandarin", layout);
            puncRt.checkAndReloadConfigIfNeeded(true);
            s->clearComposition();
            KeyKeyStepResult r1 = s->handleOVKey(',', 0);
            KeyKeyStepResult r2 = s->handleOVKey('.', 0);
            KeyKeyStepResult r3 = s->handleOVKey(';', 0);
            Expect(r1.handled && r2.handled && r3.handled && r3.composingText == L"\uFF0C\u3002\uFF1B",
                   "Section 27: SmartMandarin (" + layout + ") unshifted , . ; produce Chinese ，。；");
            s->clearComposition();
        }

        // Standard layout must keep unshifted , . ; as Bopomofo phonetic keys (ㄝ ㄡ ㄤ)
        writeLayoutPlists("SmartMandarin", "Standard");
        puncRt.checkAndReloadConfigIfNeeded(true);
        s->clearComposition();
        KeyKeyStepResult stdComma = s->handleOVKey(',', 0);
        Expect(stdComma.handled && stdComma.composingText == L"\u311D",
               "Section 27: SmartMandarin (Standard) unshifted ',' stays Bopomofo ㄝ");
        s->clearComposition();
        KeyKeyStepResult stdDot = s->handleOVKey('.', 0);
        Expect(stdDot.handled && stdDot.composingText == L"\u3121",
               "Section 27: SmartMandarin (Standard) unshifted '.' stays Bopomofo ㄡ");
        s->clearComposition();
        KeyKeyStepResult stdSemi = s->handleOVKey(';', 0);
        Expect(stdSemi.handled && stdSemi.composingText == L"\u3124",
               "Section 27: SmartMandarin (Standard) unshifted ';' stays Bopomofo ㄤ");
        s->clearComposition();

        // TraditionalMandarin with HanyuPinyin / Hsu commits Chinese ，。； on unshifted , . ;
        for (const std::string& layout : std::vector<std::string>{"HanyuPinyin", "Hsu"}) {
            writeLayoutPlists("TraditionalMandarin", layout);
            puncRt.checkAndReloadConfigIfNeeded(true);
            s->clearComposition();
            KeyKeyStepResult t1 = s->handleOVKey(',', 0);
            KeyKeyStepResult t2 = s->handleOVKey('.', 0);
            KeyKeyStepResult t3 = s->handleOVKey(';', 0);
            Expect(t1.handled && t1.committedText == L"\uFF0C" &&
                   t2.handled && t2.committedText == L"\u3002" &&
                   t3.handled && t3.committedText == L"\uFF1B",
                   "Section 27: TraditionalMandarin (" + layout + ") commits Chinese ，。； on unshifted , . ;");
        }

        // TraditionalMandarin (Standard) Mandarin-bpmf-cin strips Plane-15 PUA tofu glyphs (`-` -> ㄦ)
        writeLayoutPlists("TraditionalMandarin", "Standard");
        puncRt.checkAndReloadConfigIfNeeded(true);
        s->clearComposition();
        s->handleOVKey('-', 0);
        KeyKeyStepResult erCands = s->handleOVKey(' ', 0);
        Expect(erCands.candidateVisible && !erCands.allCandidates.empty() && hasNoPuaTofu(erCands.allCandidates),
               "Section 27: TraditionalMandarin Mandarin-bpmf-cin contains zero PUA tofu glyphs for ㄦ");
        s->clearComposition();

        // SmartCantonese unshifted ';' commits Chinese ； cleanly (backing key `_punctuation_;`)
        writeLayoutPlists("SmartCantonese", "Standard");
        puncRt.checkAndReloadConfigIfNeeded(true);
        s->clearComposition();
        KeyKeyStepResult cantoSemi = s->handleOVKey(';', 0);
        Expect(cantoSemi.handled && cantoSemi.committedText == L"\uFF1B",
               "Section 27: SmartCantonese idle unshifted ';' commits Chinese ；");

        s->deactivate();
    }

    // 28. WinSpaceFastSwitchArchitecture: warm SharedInstance reuse, EvictSharedInstance KLM unmap,
    //     lazy symbolCategories, and read-only idle user DB startup
    {
        std::filesystem::path isoData = tempUser / "warm_evict_data";
        std::filesystem::path isoUser = tempUser / "warm_evict_user";
        std::filesystem::create_directories(isoData / "Databases", ec);
        std::filesystem::create_directories(isoUser, ec);

        std::filesystem::path srcKlm = std::filesystem::path(dataDir) / "Databases" / "KeyKeyLexicon.klm";
        std::filesystem::path dstKlm = isoData / "Databases" / "KeyKeyLexicon.klm";
        std::filesystem::copy_file(srcKlm, dstKlm, std::filesystem::copy_options::overwrite_existing, ec);
        Expect(!ec && std::filesystem::exists(dstKlm),
               "Section 28: Isolated KeyKeyLexicon.klm copied for warm cache and eviction verification");

        SetEnvironmentVariableW(L"KEYKEYWIN_DATA_DIR", isoData.wstring().c_str());
        SetEnvironmentVariableW(L"KEYKEYWIN_USER_DIR", isoUser.wstring().c_str());
        KeyKeyEngineRuntime::EvictSharedInstance();

        auto rt1 = KeyKeyEngineRuntime::SharedInstance();
        Expect(rt1 && rt1->isInitialized() && rt1->isMemoryMappedLexiconActive(),
               "Section 28: SharedInstance initializes isolated mmap lexicon cleanly");
        Expect(!std::filesystem::exists(isoUser / "OVIMMandarinPackage" / "SmartMandarinUserData.db") &&
               !std::filesystem::exists(isoUser / "UserData.db"),
               "Section 28: Idle runtime startup creates neither SmartMandarinUserData.db nor UserData.db");

        auto rawPtr1 = rt1.get();
        rt1.reset(); // Release caller strong ref; process warm cache must retain runtime across idle gap.

        auto rt2 = KeyKeyEngineRuntime::SharedInstance();
        Expect(rt2 && rt2.get() == rawPtr1,
               "Section 28: Subsequent SharedInstance reuses warm cached runtime instead of cold-booting");
        auto lazyCats = rt2->symbolCategories();
        Expect(lazyCats.size() == 18,
               "Section 28: Lazy symbolCategories() loads all 18 symbol categories on demand");
        rt2.reset();

        // EvictSharedInstance must drop the warm cache and unmap dstKlm immediately for live upgrade/uninstall.
        KeyKeyEngineRuntime::EvictSharedInstance();
        std::error_code delEc;
        bool deleted = std::filesystem::remove(dstKlm, delEc);
        Expect(deleted && !delEc && !std::filesystem::exists(dstKlm),
               "Section 28: EvictSharedInstance immediately unmaps KeyKeyLexicon.klm so deletion succeeds with zero sharing violation");

        SetEnvironmentVariableW(L"KEYKEYWIN_DATA_DIR", nullptr);
        SetEnvironmentVariableW(L"KEYKEYWIN_USER_DIR", nullptr);

        // 28b. IsUserDirectoryAppContainerConfigured detects partial subdir drift and un-labeled root files
        std::filesystem::path aclDir = tempUser / "acl_fastcheck_user";
        std::filesystem::create_directories(aclDir, ec);
        auto setLabelSddl = [](const std::wstring& path, const wchar_t* sddl) -> bool {
            PSECURITY_DESCRIPTOR sd = nullptr;
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, &sd, nullptr)) {
                return false;
            }
            BOOL present = FALSE;
            BOOL defaulted = FALSE;
            PACL sacl = nullptr;
            bool ok = false;
            if (GetSecurityDescriptorSacl(sd, &present, &sacl, &defaulted) && present) {
                ok = (SetNamedSecurityInfoW(const_cast<LPWSTR>(path.c_str()), SE_FILE_OBJECT,
                                            LABEL_SECURITY_INFORMATION, nullptr, nullptr, nullptr, sacl) == ERROR_SUCCESS);
            }
            LocalFree(sd);
            return ok;
        };

        Expect(!KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(aclDir.wstring()),
               "Section 28b: Unconfigured user directory fails IsUserDirectoryAppContainerConfigured");
        Expect(KeyKeyEngineRuntime::ConfigureUserDirectoryAppContainerAccess(aclDir.wstring()),
               "Section 28b: ConfigureUserDirectoryAppContainerAccess succeeds on fresh user directory");
        Expect(KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(aclDir.wstring()),
               "Section 28b: Fully configured user directory passes IsUserDirectoryAppContainerConfigured");

        // Drop a direct root file with Medium-IL label: fast check must detect it and repair back to Low-IL.
        std::filesystem::path restoredPlist = aclDir / "restored.plist";
        {
            std::ofstream ofs(restoredPlist, std::ios::binary);
            ofs << "<plist></plist>";
        }
        Expect(setLabelSddl(restoredPlist.wstring(), L"S:(ML;;NW;;;ME)"),
               "Section 28b: Applied Medium-IL label to newly dropped root file");
        Expect(!KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(aclDir.wstring()),
               "Section 28b: IsUserDirectoryAppContainerConfigured detects Medium-IL direct root file");
        Expect(KeyKeyEngineRuntime::ConfigureUserDirectoryAppContainerAccess(aclDir.wstring()) &&
               KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(aclDir.wstring()),
               "Section 28b: Repair re-labels direct root file to Low-IL and restores configured state");

        // Corrupt OVIMMandarinPackage mandatory label to Medium-IL: fast check must detect partial/stale state.
        std::filesystem::path mandDir = aclDir / "OVIMMandarinPackage";
        Expect(setLabelSddl(mandDir.wstring(), L"S:(ML;OICI;NW;;;ME)"),
               "Section 28b: Applied stale Medium-IL label to OVIMMandarinPackage");
        Expect(!KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(aclDir.wstring()),
               "Section 28b: IsUserDirectoryAppContainerConfigured detects stale OVIMMandarinPackage label");
        Expect(KeyKeyEngineRuntime::ConfigureUserDirectoryAppContainerAccess(aclDir.wstring()) &&
               KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(aclDir.wstring()),
               "Section 28b: Repair restores OVIMMandarinPackage Low-IL and passes configured check");
    }

    // 29. Wave 1 Safety Regressions: SharedInstance no-cache-on-failure (B-04),
    //     multi-threaded probe/cache stress (B-05 + B-06#1), and CapsLock idle pass-through (B-09)
    {
        // 29a. B-04: Cold SharedInstance failure with missing KEYKEYWIN_DATA_DIR must NOT poison warm cache
        std::filesystem::path badData = tempUser / "nonexistent_data_dir_b04";
        std::filesystem::path okUser = tempUser / "b04_user";
        std::filesystem::create_directories(okUser, ec);
        SetEnvironmentVariableW(L"KEYKEYWIN_DATA_DIR", badData.wstring().c_str());
        SetEnvironmentVariableW(L"KEYKEYWIN_USER_DIR", okUser.wstring().c_str());
        KeyKeyEngineRuntime::EvictSharedInstance();

        auto failedRt = KeyKeyEngineRuntime::SharedInstance();
        Expect(!failedRt || !failedRt->isInitialized(),
               "Section 29a: SharedInstance fails cleanly when KEYKEYWIN_DATA_DIR is missing");
        failedRt.reset();

        SetEnvironmentVariableW(L"KEYKEYWIN_DATA_DIR", dataDir.c_str());
        auto recoveredRt = KeyKeyEngineRuntime::SharedInstance();
        Expect(recoveredRt && recoveredRt->isInitialized(),
               "Section 29a: Failed cold SharedInstance did not poison cache; restoring KEYKEYWIN_DATA_DIR succeeds immediately");
        recoveredRt.reset();
        KeyKeyEngineRuntime::EvictSharedInstance();

        // 29b. B-05 + B-06#1: 8-thread concurrent DirectoryIsWritable / SharedInstance / EvictSharedInstance
        std::filesystem::path stressUser = tempUser / "b05_stress_user";
        std::filesystem::create_directories(stressUser, ec);
        SetEnvironmentVariableW(L"KEYKEYWIN_DATA_DIR", dataDir.c_str());
        SetEnvironmentVariableW(L"KEYKEYWIN_USER_DIR", stressUser.wstring().c_str());

        std::atomic<int> badShared{0};
        std::atomic<int> probeFailures{0};
        std::vector<std::thread> workers;
        workers.reserve(8);
        for (int t = 0; t < 8; ++t) {
            workers.emplace_back([&, t]() {
                for (int i = 0; i < 25; ++i) {
                    if (!KeyKeyEngineRuntime::IsDirectoryWritableForTest(stressUser.wstring())) {
                        ++probeFailures;
                    }
                    auto rt = KeyKeyEngineRuntime::SharedInstance();
                    if (!rt || !rt->isInitialized()) {
                        ++badShared;
                    }
                    rt.reset();
                    if (((t + i) % 7) == 0) {
                        KeyKeyEngineRuntime::EvictSharedInstance();
                    }
                }
            });
        }
        for (auto& th : workers) {
            th.join();
        }
        KeyKeyEngineRuntime::EvictSharedInstance();
        bool leftoverProbe = false;
        for (const auto& entry : std::filesystem::directory_iterator(stressUser, ec)) {
            std::wstring name = entry.path().filename().wstring();
            if (name.rfind(L".keykey_probe_", 0) == 0) {
                leftoverProbe = true;
            }
        }
        Expect(badShared.load() == 0 && probeFailures.load() == 0 && !leftoverProbe,
               "Section 29b: 8-thread DirectoryIsWritable / SharedInstance / EvictSharedInstance stress passes with zero .keykey_probe_ leaks");

        // 29c. B-09: EnablesCapsLockAsAlphanumericModeToggle + InitialInputMode=English must derive
        //      shouldPassThroughWhenIdle() from effective isAlphanumericMode() (CapsLock LED), not stale m_alphanumericMode.
        std::filesystem::path capsUser = tempUser / "b09_caps_user";
        std::filesystem::create_directories(capsUser, ec);
        {
            std::ofstream plist(capsUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
            plist << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                  << "<plist version=\"1.0\"><dict>\n"
                  << "  <key>PrimaryInputMethod</key><string>SmartCantonese</string>\n"
                  << "  <key>InitialInputMode</key><string>English</string>\n"
                  << "  <key>EnablesCapsLockAsAlphanumericModeToggle</key><string>true</string>\n"
                  << "</dict></plist>\n";
        }
        KeyKeyEngineRuntime capsRt(dataDir, capsUser.wstring());
        const auto capsApp = capsRt.appearanceSettings();
        Expect(capsRt.isInitialized() &&
               capsApp.capsLockAlphanumeric &&
               capsApp.initialInputMode == "English",
               "Section 29c: CapsLock-toggle + InitialInputMode=English plist loaded cleanly (not ignored)");
        auto capsSess = capsRt.createSession();
        Expect(capsSess != nullptr, "Section 29c: CapsLock session created");
        if (capsSess) {
            capsSess->activate();
            const bool hostCapsOn = (GetKeyState(VK_CAPITAL) & 1) != 0;
            Expect(capsSess->isAlphanumericMode() == hostCapsOn,
                   "Section 29c: isAlphanumericMode() strictly tracks CapsLock toggle state");
            BYTE ctrlKeyState[256] = {};
            ctrlKeyState[VK_CONTROL] = 0x80;
            ctrlKeyState[VK_LCONTROL] = 0x80;
            if (hostCapsOn) {
                ctrlKeyState[VK_CAPITAL] = 0x01;
            }
            KeyKeyStepResult probeComma = capsSess->handleVirtualKey(VK_OEM_COMMA, 0, ctrlKeyState, false, true);
            Expect(probeComma.handled == !hostCapsOn,
                   "Section 29c: handleVirtualKey(Ctrl+,) pass-through matches CapsLock LED state, not stale m_alphanumericMode");
            if (!hostCapsOn) {
                KeyKeyStepResult comma = capsSess->handleVirtualKey(VK_OEM_COMMA, 0, ctrlKeyState, false, false);
                Expect(comma.handled && comma.committedText == L"\uFF0C",
                       "Section 29c: With CapsLock OFF and InitialInputMode=English, Ctrl+, emits full-width comma instead of passing through");
            }
            capsSess->deactivate();
        }

        // 29d. B-06#1: SharedInstance while Local\KeyKeyWin_EvictRuntimeEvent is signaled evicts previous
        //      warm instance outside cache.mutex without re-pinning the warm cache while signaled.
        {
            SetEnvironmentVariableW(L"KEYKEYWIN_DATA_DIR", dataDir.c_str());
            SetEnvironmentVariableW(L"KEYKEYWIN_USER_DIR", okUser.wstring().c_str());
            KeyKeyEngineRuntime::EvictSharedInstance();
            auto warm1 = KeyKeyEngineRuntime::SharedInstance();
            const KeyKeyEngineRuntime* warm1Ptr = warm1.get();
            Expect(warm1 && warm1->isInitialized(), "Section 29d: Warm SharedInstance populated prior to signaled eviction");
            warm1.reset();

            std::wstring evictName29d = L"Local\\KeyKeyWin_CoreTestEvict_" + std::to_wstring(GetCurrentProcessId());
            SetEnvironmentVariableW(L"KEYKEYWIN_EVICT_EVENT_NAME", evictName29d.c_str());
            HANDLE hEvict = CreateEventW(nullptr, TRUE, TRUE, evictName29d.c_str());
            if (hEvict) {
                SetEvent(hEvict);
            }
            Expect(hEvict != nullptr, "Section 29d: Created signaled isolated eviction event");
            auto freshDuringEvict = KeyKeyEngineRuntime::SharedInstance();
            const KeyKeyEngineRuntime* freshPtr = freshDuringEvict.get();
            Expect(freshDuringEvict && freshDuringEvict->isInitialized() && freshPtr != warm1Ptr,
                   "Section 29d: SharedInstance during signaled eviction replaces warm instance outside cache.mutex");

            auto secondDuringEvict = KeyKeyEngineRuntime::SharedInstance();
            Expect(secondDuringEvict && secondDuringEvict->isInitialized() &&
                       freshDuringEvict.use_count() == 1 && secondDuringEvict.get() != freshDuringEvict.get(),
                   "Section 29d: SharedInstance refuses to pin warm cache while eviction event remains signaled");
            freshDuringEvict.reset();
            secondDuringEvict.reset();

            if (hEvict) {
                ResetEvent(hEvict);
                CloseHandle(hEvict);
            }
            SetEnvironmentVariableW(L"KEYKEYWIN_EVICT_EVENT_NAME", nullptr);
            KeyKeyEngineRuntime::EvictSharedInstance();
        }

        // 29e. Wave 2B B-01: AppContainer filesystem reload (.keykey_reload_gen) & eviction (.keykey_evict_active)
        //      markers work with ZERO Local\ named-event signaling (simulating \AppContainerNamedObjects\ isolation),
        //      and stale (>30s) .keykey_evict_active markers are ignored so eviction cannot wedge permanently.
        {
            std::filesystem::path acUser = tempUser / "wave2b_ac_markers";
            std::filesystem::create_directories(acUser, ec);
            {
                std::ofstream plist(acUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
                plist << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                      << "<plist version=\"1.0\"><dict>\n"
                      << "  <key>PrimaryInputMethod</key><string>SmartCantonese</string>\n"
                      << "  <key>Win11ThemeMode</key><string>Auto</string>\n"
                      << "</dict></plist>\n";
            }
            SetEnvironmentVariableW(L"KEYKEYWIN_DATA_DIR", dataDir.c_str());
            SetEnvironmentVariableW(L"KEYKEYWIN_USER_DIR", acUser.wstring().c_str());
            KeyKeyEngineRuntime::EvictSharedInstance();

            auto rt = std::make_shared<KeyKeyEngineRuntime>(dataDir, acUser.wstring(), "", false);
            Expect(rt->isInitialized() && rt->appearanceSettings().themeMode == "Auto",
                   "Section 29e: Initialized runtime with Auto theme for .keykey_reload_gen test");
            // Prime throttle tick so a non-signaled checkAndReloadConfigIfNeeded(false) within <250ms would skip
            rt->checkAndReloadConfigIfNeeded(false);

            // Rewrite plist AND touch .keykey_reload_gen WITHOUT setting Local\KeyKeyWinConfigReloadEvent
            {
                std::ofstream plist(acUser / "com.keykeywin.KeyKey.plist", std::ios::binary);
                plist << "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                      << "<plist version=\"1.0\"><dict>\n"
                      << "  <key>PrimaryInputMethod</key><string>SmartCantonese</string>\n"
                      << "  <key>Win11ThemeMode</key><string>Classic</string>\n"
                      << "</dict></plist>\n";
            }
            {
                std::ofstream gen(acUser / ".keykey_reload_gen", std::ios::binary);
                gen << "999999:wave2b-ac-token-1";
            }
            rt->checkAndReloadConfigIfNeeded(false);
            Expect(rt->appearanceSettings().themeMode == "Classic",
                   "Section 29e: .keykey_reload_gen immediately reloads plist within <250ms without Local\\ event");
            rt.reset();

            // Fresh .keykey_evict_active triggers IsEvictionSignaled() & evicts SharedInstance without Local\ event
            KeyKeyEngineRuntime::EvictSharedInstance();
            auto warmAc = KeyKeyEngineRuntime::SharedInstance();
            const KeyKeyEngineRuntime* warmAcPtr = warmAc.get();
            Expect(warmAc && warmAc->isInitialized() && !KeyKeyEngineRuntime::IsEvictionSignaled(),
                   "Section 29e: Warm SharedInstance active with no eviction marker present");
            warmAc.reset();

            std::filesystem::path evictMarker = acUser / ".keykey_evict_active";
            {
                std::ofstream ev(evictMarker, std::ios::binary);
                ev << "1";
            }
            Expect(KeyKeyEngineRuntime::IsEvictionSignaled(),
                   "Section 29e: Fresh .keykey_evict_active triggers IsEvictionSignaled() without Local\\ event");
            auto afterMarker = KeyKeyEngineRuntime::SharedInstance();
            Expect(afterMarker && afterMarker->isInitialized() && afterMarker.get() != warmAcPtr,
                   "Section 29e: SharedInstance evicts warm instance on fresh .keykey_evict_active marker");
            afterMarker.reset();

            // Backdate .keykey_evict_active by 60 seconds -> must be treated as stale and ignored
            HANDLE hStale = CreateFileW(evictMarker.c_str(), FILE_WRITE_ATTRIBUTES,
                                        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                        nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (hStale != INVALID_HANDLE_VALUE) {
                FILETIME ftNow = {};
                GetSystemTimeAsFileTime(&ftNow);
                ULARGE_INTEGER uli = {};
                uli.LowPart = ftNow.dwLowDateTime;
                uli.HighPart = ftNow.dwHighDateTime;
                uli.QuadPart -= 60ULL * 10000000ULL;
                FILETIME ftOld = {uli.LowPart, uli.HighPart};
                SetFileTime(hStale, nullptr, nullptr, &ftOld);
                CloseHandle(hStale);
            }
            Expect(!KeyKeyEngineRuntime::IsEvictionSignaled(),
                   "Section 29e: Stale (>30s) .keykey_evict_active marker is ignored so warm cache never wedges");
            std::filesystem::remove(evictMarker, ec);

            // Per-runtime permanent retirement marker (<moduleDir>\.keykey_evicted):
            // requires passing HMODULE (g_hInstance) and works with zero Local\ event or .keykey_evict_active.
            wchar_t selfExeBuf[MAX_PATH] = {};
            DWORD selfExeLen = GetModuleFileNameW(nullptr, selfExeBuf, MAX_PATH);
            std::filesystem::path helperSrc = (selfExeLen > 0)
                ? (std::filesystem::path(selfExeBuf).parent_path() / "KeyKeyPhraseHelper.dll")
                : std::filesystem::path();
            Expect(!helperSrc.empty() && std::filesystem::exists(helperSrc, ec),
                   "Section 29e: Located adjacent KeyKeyPhraseHelper.dll for <moduleDir>\\.keykey_evicted test");
            std::filesystem::path retiredDir = tempUser / "wave2b_retired_runtime";
            std::filesystem::create_directories(retiredDir, ec);
            std::filesystem::path retiredDll = retiredDir / "KeyKeyPhraseHelper.dll";
            std::filesystem::copy_file(helperSrc, retiredDll, std::filesystem::copy_options::overwrite_existing, ec);
            HMODULE hRetiredMod = LoadLibraryW(retiredDll.c_str());
            Expect(hRetiredMod != nullptr,
                   "Section 29e: Loaded isolated runtime DLL copy for <moduleDir>\\.keykey_evicted verification");
            if (hRetiredMod) {
                Expect(!KeyKeyEngineRuntime::IsEvictionSignaled(hRetiredMod),
                       "Section 29e: IsEvictionSignaled(hModule) is false before <moduleDir>\\.keykey_evicted exists");
                auto warmBeforeRetire = KeyKeyEngineRuntime::SharedInstance(hRetiredMod);
                Expect(warmBeforeRetire && warmBeforeRetire->isInitialized(),
                       "Section 29e: Warm SharedInstance populated prior to <moduleDir>\\.keykey_evicted");
                {
                    std::ofstream retiredMarker(retiredDir / ".keykey_evicted", std::ios::binary);
                    retiredMarker << "retired";
                }
                Expect(!KeyKeyEngineRuntime::IsEvictionSignaled(nullptr),
                       "Section 29e: IsEvictionSignaled(nullptr) ignores <moduleDir>\\.keykey_evicted (proving g_hInstance is required)");
                Expect(KeyKeyEngineRuntime::IsEvictionSignaled(hRetiredMod),
                       "Section 29e: IsEvictionSignaled(hModule) detects <moduleDir>\\.keykey_evicted without Local\\ event");
                auto afterRetiredMarker = KeyKeyEngineRuntime::SharedInstance(hRetiredMod);
                Expect(afterRetiredMarker && afterRetiredMarker->isInitialized() &&
                           warmBeforeRetire.use_count() == 1 && afterRetiredMarker.get() != warmBeforeRetire.get(),
                       "Section 29e: SharedInstance(hModule) evicts warm cache on <moduleDir>\\.keykey_evicted");
                auto secondAfterRetired = KeyKeyEngineRuntime::SharedInstance(hRetiredMod);
                Expect(secondAfterRetired && secondAfterRetired->isInitialized() &&
                           afterRetiredMarker.use_count() == 1 && secondAfterRetired.get() != afterRetiredMarker.get(),
                       "Section 29e: SharedInstance(hModule) refuses to re-pin warm cache once <moduleDir>\\.keykey_evicted is present");
                secondAfterRetired.reset();
                afterRetiredMarker.reset();
                warmBeforeRetire.reset();
                FreeLibrary(hRetiredMod);
            }
            KeyKeyEngineRuntime::EvictSharedInstance();
        }

        // 29f. Wave 3 B-20 & B-22: AppContainer subfile ACL self-healing in DataTables\Generic &
        //      OVIMMandarinPackage, plus UTF-16 surrogate-safe PhraseBridge CopyWideString truncation.
        {
            std::filesystem::path b20User = tempUser / "wave3_b20_subfile";
            Expect(KeyKeyEngineRuntime::EnsureDirectoryAppContainerAccessible(b20User.wstring()),
                   "Section 29f: Initialized AppContainer ACLs on b20User");
            Expect(KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(b20User.wstring()),
                   "Section 29f: Freshly configured b20User reports configured=true");

            auto stripAppContainerDacl = [](const std::filesystem::path& filePath) -> bool {
                PSECURITY_DESCRIPTOR sd = nullptr;
                // Protected DACL granting Everyone FullControl while explicitly omitting S-1-15-2-1.
                if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
                        L"D:P(A;;FA;;;WD)", SDDL_REVISION_1, &sd, nullptr) || !sd) {
                    return false;
                }
                BOOL daclPresent = FALSE;
                BOOL daclDefaulted = FALSE;
                PACL pDacl = nullptr;
                bool ok = false;
                if (GetSecurityDescriptorDacl(sd, &daclPresent, &pDacl, &daclDefaulted) && daclPresent) {
                    std::wstring p = filePath.wstring();
                    DWORD rc = SetNamedSecurityInfoW(
                        &p[0], SE_FILE_OBJECT,
                        DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION,
                        nullptr, nullptr, pDacl, nullptr);
                    ok = (rc == ERROR_SUCCESS);
                }
                LocalFree(sd);
                return ok;
            };

            std::filesystem::path droppedCin = b20User / "DataTables" / "Generic" / "manual_drop.cin";
            {
                std::ofstream f(droppedCin, std::ios::binary);
                f << "%gen_inp\n";
            }
            Expect(stripAppContainerDacl(droppedCin),
                   "Section 29f: Stripped S-1-15-2-1 from manually dropped DataTables\\Generic\\.cin");
            Expect(!KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(b20User.wstring()),
                   "Section 29f: IsUserDirectoryAppContainerConfigured detects unconfigured subfile in DataTables\\Generic (B-20)");
            Expect(KeyKeyEngineRuntime::EnsureDirectoryAppContainerAccessible(b20User.wstring()) &&
                       KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(b20User.wstring()),
                   "Section 29f: EnsureDirectoryAppContainerAccessible heals DataTables\\Generic subfile cleanly");

            std::filesystem::path droppedMand = b20User / "OVIMMandarinPackage" / "legacy.db";
            {
                std::ofstream f(droppedMand, std::ios::binary);
                f << "legacy";
            }
            Expect(stripAppContainerDacl(droppedMand),
                   "Section 29f: Stripped S-1-15-2-1 from manually dropped OVIMMandarinPackage subfile");
            Expect(!KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(b20User.wstring()),
                   "Section 29f: IsUserDirectoryAppContainerConfigured detects unconfigured subfile in OVIMMandarinPackage (B-20)");
            Expect(KeyKeyEngineRuntime::EnsureDirectoryAppContainerAccessible(b20User.wstring()) &&
                       KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(b20User.wstring()),
                   "Section 29f: EnsureDirectoryAppContainerAccessible heals OVIMMandarinPackage subfile cleanly");

            // B-22: Surrogate-safe CopyWideString on HKSCS Plane-2 glyph 𨋢 (U+282E2 = \uD860\uDEE2)
            std::filesystem::path b22Db = tempUser / "wave3_b22_surrogate.db";
            const std::wstring plane2Phrase = L"\u642D\U000282E2"; // 搭𨋢 (3 UTF-16 code units)
            Expect(KeyKeyPhrase_AddOrUpdate(b22Db.c_str(), plane2Phrase.c_str(), L"\u7CB5:daap,lip") != 0,
                   "Section 29f: Inserted HKSCS Plane-2 phrase 搭𨋢 into user phrase DB");
            wchar_t truncBuf[3] = {L'X', L'X', L'X'};
            wchar_t readBuf[64] = {};
            Expect(KeyKeyPhrase_GetRow(b22Db.c_str(), 0, truncBuf, 3, readBuf, 64) != 0 &&
                       std::wstring(truncBuf) == L"\u642D",
                   "Section 29f: CopyWideString(cap=3) backs off before high surrogate 0xD860 instead of splitting 𨋢 (B-22)");
            wchar_t fullBuf[4] = {};
            Expect(KeyKeyPhrase_GetRow(b22Db.c_str(), 0, fullBuf, 4, readBuf, 64) != 0 &&
                       std::wstring(fullBuf) == plane2Phrase,
                   "Section 29f: CopyWideString(cap=4) preserves complete Plane-2 surrogate pair 搭𨋢");

            // Section 29g: Bulk O(N) KeyKeyPhrase_GetAll / KeyKeyPhrase_FreeBuffer parity & error handling
            unsigned char* bulkPtr = nullptr;
            int bulkLen = 0;
            Expect(KeyKeyPhrase_GetAll(nullptr, &bulkPtr, &bulkLen) == -1 && bulkPtr == nullptr && bulkLen == 0,
                   "Section 29g: KeyKeyPhrase_GetAll rejects null path with -1");
            Expect(KeyKeyPhrase_GetAll(L"", &bulkPtr, &bulkLen) == -1 && bulkPtr == nullptr && bulkLen == 0,
                   "Section 29g: KeyKeyPhrase_GetAll rejects empty path with -1");

            std::filesystem::path missingBulkDb = tempUser / "bulk_missing.db";
            Expect(KeyKeyPhrase_GetAll(missingBulkDb.c_str(), &bulkPtr, &bulkLen) == 0 && bulkPtr == nullptr && bulkLen == 0,
                   "Section 29g: KeyKeyPhrase_GetAll returns 0 for missing DB");

            std::filesystem::path emptyBulkDb = tempUser / "bulk_empty.db";
            {
                sqlite3* rawDb = nullptr;
                int rc = sqlite3_open_v2(KeyKeyEngineRuntime::WideToUtf8(emptyBulkDb.wstring()).c_str(),
                                         &rawDb, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, nullptr);
                Expect(rc == SQLITE_OK && rawDb != nullptr, "Section 29g: Created empty SQLite DB fixture");
                if (rawDb) sqlite3_close(rawDb);
            }
            Expect(KeyKeyPhrase_GetAll(emptyBulkDb.c_str(), &bulkPtr, &bulkLen) == 0 && bulkPtr == nullptr && bulkLen == 0,
                   "Section 29g: KeyKeyPhrase_GetAll returns 0 for empty DB without user_unigrams table");

            std::filesystem::path bulkDb = tempUser / "bulk_multi.db";
            Expect(KeyKeyPhrase_AddOrUpdate(bulkDb.c_str(), L"\u771F\u4FC2", L"\u7CB5:zan,hai") != 0 &&
                       KeyKeyPhrase_AddOrUpdate(bulkDb.c_str(), L"\u4F60\u597D", L"\u310B\u3127\u02C7,\u310F\u3120\u02C7") != 0 &&
                       KeyKeyPhrase_AddOrUpdate(bulkDb.c_str(), plane2Phrase.c_str(), L"\u7CB5:daap,lip") != 0,
                   "Section 29g: Seeded Cantonese, Bopomofo, and Plane-2 HKSCS rows");
            int expectedCount = KeyKeyPhrase_GetCount(bulkDb.c_str());
            int bulkCount = KeyKeyPhrase_GetAll(bulkDb.c_str(), &bulkPtr, &bulkLen);
            bool bulkMatched = (bulkCount == expectedCount && bulkCount == 3 && bulkPtr != nullptr && bulkLen > 0);
            if (bulkMatched) {
                size_t pos = 0;
                const size_t totalBytes = static_cast<size_t>(bulkLen);
                for (int i = 0; i < bulkCount; ++i) {
                    if (totalBytes - pos < 4) { bulkMatched = false; break; }
                    uint32_t pLen = 0;
                    std::memcpy(&pLen, bulkPtr + pos, 4);
                    pos += 4;
                    if (pLen > totalBytes - pos) { bulkMatched = false; break; }
                    std::wstring gotPhrase = KeyKeyEngineRuntime::Utf8ToWide(
                        std::string(reinterpret_cast<const char*>(bulkPtr + pos), pLen));
                    pos += pLen;
                    if (totalBytes - pos < 4) { bulkMatched = false; break; }
                    uint32_t rLen = 0;
                    std::memcpy(&rLen, bulkPtr + pos, 4);
                    pos += 4;
                    if (rLen > totalBytes - pos) { bulkMatched = false; break; }
                    std::wstring gotReading = KeyKeyEngineRuntime::Utf8ToWide(
                        std::string(reinterpret_cast<const char*>(bulkPtr + pos), rLen));
                    pos += rLen;

                    wchar_t expP[64] = {};
                    wchar_t expR[128] = {};
                    if (KeyKeyPhrase_GetRow(bulkDb.c_str(), i, expP, 64, expR, 128) != 1 ||
                        gotPhrase != expP || gotReading != expR) {
                        bulkMatched = false;
                        break;
                    }
                }
                if (pos != totalBytes) bulkMatched = false;
            }
            KeyKeyPhrase_FreeBuffer(bulkPtr);
            bulkPtr = nullptr;
            Expect(bulkMatched,
                   "Section 29g: KeyKeyPhrase_GetAll matches KeyKeyPhrase_GetCount/GetRow 1-to-1 including Plane-2 surrogate pair");

            std::filesystem::path corruptBulkDb = tempUser / "bulk_corrupt.db";
            {
                std::ofstream cf(corruptBulkDb, std::ios::binary);
                cf << "not a sqlite file at all";
            }
            Expect(KeyKeyPhrase_GetAll(corruptBulkDb.c_str(), &bulkPtr, &bulkLen) == -1 && bulkPtr == nullptr && bulkLen == 0,
                   "Section 29g: KeyKeyPhrase_GetAll returns -1 for corrupt DB");
        }

        SetEnvironmentVariableW(L"KEYKEYWIN_DATA_DIR", nullptr);
        SetEnvironmentVariableW(L"KEYKEYWIN_USER_DIR", nullptr);
    }

    std::filesystem::remove_all(tempUser, ec);

    if (g_failures > 0) {
        std::cerr << "KeyKeyCoreTests FAILED with " << g_failures << " failure(s)." << std::endl;
        return 1;
    }
    std::cout << "All KeyKeyCoreTests PASSED." << std::endl;
    return 0;
}
