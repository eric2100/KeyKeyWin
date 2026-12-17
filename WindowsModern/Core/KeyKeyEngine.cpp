//
// KeyKeyEngine.cpp
// Modernized Windows 11 in-process KeyKey runtime & session facade backed by
// the 2026 pure-Rust engine (`EngineRust`), zero-copy `KeyKeyLexicon.klm`,
// and Windows 11 inbox `winsqlite3.dll`.
// KeyKeyWin created by Keith Li. MIT License.
//

#include "KeyKeyEngine.h"
#include "KeyKeyRustFfi.h"

#include <aclapi.h>
#include <sddl.h>
#include <shlobj.h>

#include <algorithm>
#include <atomic>
#include <cctype>
#include <cstring>
#include <filesystem>
#include <fstream>

namespace KeyKeyWin {

namespace {

constexpr const wchar_t* kConfigReloadEventName = L"Local\\KeyKeyWinConfigReloadEvent";
constexpr const wchar_t* kReloadGenMarkerFileName = L".keykey_reload_gen";
constexpr const wchar_t* kEvictActiveMarkerFileName = L".keykey_evict_active";
constexpr const wchar_t* kRuntimeEvictedMarkerFileName = L".keykey_evicted";
constexpr ULONGLONG kShiftTapTimeoutMs = 300;

std::string ConsumeBytesToString(KkBytes b) {
    std::string out;
    if (b.ptr && b.len > 0) {
        out.assign(reinterpret_cast<const char*>(b.ptr), b.len);
    }
    kk_bytes_free(b);
    return out;
}

class WireReader {
public:
    explicit WireReader(KkBytes b) : m_bytes(b) {}
    ~WireReader() { kk_bytes_free(m_bytes); }

    WireReader(const WireReader&) = delete;
    WireReader& operator=(const WireReader&) = delete;

    bool readU8(uint8_t& out) {
        if (!m_bytes.ptr || m_pos >= m_bytes.len) return false;
        out = m_bytes.ptr[m_pos++];
        return true;
    }

    bool readBool(bool& out) {
        uint8_t v = 0;
        if (!readU8(v)) return false;
        out = (v != 0);
        return true;
    }

    bool readU32(uint32_t& out) {
        if (!m_bytes.ptr || m_pos > m_bytes.len || 4 > m_bytes.len - m_pos) return false;
        std::memcpy(&out, m_bytes.ptr + m_pos, 4);
        m_pos += 4;
        return true;
    }

    bool readI32(int32_t& out) {
        if (!m_bytes.ptr || m_pos > m_bytes.len || 4 > m_bytes.len - m_pos) return false;
        std::memcpy(&out, m_bytes.ptr + m_pos, 4);
        m_pos += 4;
        return true;
    }

    bool readString(std::string& out) {
        uint32_t len = 0;
        if (!readU32(len)) return false;
        if (!m_bytes.ptr || m_pos > m_bytes.len || len > m_bytes.len - m_pos) return false;
        out.assign(reinterpret_cast<const char*>(m_bytes.ptr + m_pos), len);
        m_pos += len;
        return true;
    }

    bool readWide(std::wstring& out) {
        std::string utf8;
        if (!readString(utf8)) return false;
        out = KeyKeyEngineRuntime::Utf8ToWide(utf8);
        return true;
    }

private:
    KkBytes m_bytes;
    size_t m_pos = 0;
};

KeyKeyStepResult DecodeStepSnapshot(KkBytes raw) {
    KeyKeyStepResult res;
    WireReader r(raw);
    uint32_t cursorU32 = 0;
    uint32_t hlCount = 0;
    uint32_t hlIdx = 0, curPage = 0, pageCnt = 0, perPage = 0;
    uint32_t candCount = 0, allCandCount = 0;
    std::string selKeysUtf8;

    if (!r.readBool(res.handled) || !r.readBool(res.stateChanged) || !r.readBool(res.beep)) {
        return res;
    }
    if (!r.readWide(res.committedText) || !r.readWide(res.composingText) || !r.readU32(cursorU32)) {
        return res;
    }
    res.cursorIndex = cursorU32;

    if (!r.readU32(hlCount)) return res;
    res.solidHighlightRanges.reserve(hlCount);
    for (uint32_t i = 0; i < hlCount; ++i) {
        uint32_t st = 0, len = 0;
        if (!r.readU32(st) || !r.readU32(len)) return res;
        res.solidHighlightRanges.emplace_back(st, len);
    }

    if (!r.readBool(res.candidateVisible) || !r.readBool(res.candidateHorizontal) ||
        !r.readU32(hlIdx) || !r.readU32(curPage) || !r.readU32(pageCnt) || !r.readU32(perPage)) {
        return res;
    }
    res.highlightedCandidateIndex = hlIdx;
    res.currentPage = curPage;
    res.pageCount = pageCnt;
    res.candidatesPerPage = (perPage > 0) ? perPage : 10;

    if (!r.readU32(candCount)) return res;
    res.candidates.reserve(candCount);
    for (uint32_t i = 0; i < candCount; ++i) {
        std::wstring item;
        if (!r.readWide(item)) return res;
        res.candidates.push_back(std::move(item));
    }

    if (!r.readU32(allCandCount)) return res;
    res.allCandidates.reserve(allCandCount);
    for (uint32_t i = 0; i < allCandCount; ++i) {
        std::wstring item;
        if (!r.readWide(item)) return res;
        res.allCandidates.push_back(std::move(item));
    }

    if (r.readString(selKeysUtf8)) {
        std::wstring selWide = KeyKeyEngineRuntime::Utf8ToWide(selKeysUtf8);
        res.selectionKeys.assign(selWide.begin(), selWide.end());
    }
    r.readWide(res.toolTipText);
    uint32_t readStart = 0, readLen = 0;
    if (r.readU32(readStart) && r.readU32(readLen)) {
        res.readingRangeUtf16 = {readStart, readLen};
    }
    bool inCtrl = true;
    if (r.readBool(inCtrl)) {
        res.candidateInControl = inCtrl;
    }
    return res;
}

std::string TrimAscii(const std::string& s) {
    size_t start = 0;
    while (start < s.size() && (s[start] == ' ' || s[start] == '\t' || s[start] == '\r' || s[start] == '\n')) {
        ++start;
    }
    size_t end = s.size();
    while (end > start && (s[end - 1] == ' ' || s[end - 1] == '\t' || s[end - 1] == '\r' || s[end - 1] == '\n')) {
        --end;
    }
    return s.substr(start, end - start);
}

bool AsciiEqualsIgnoreCase(const std::string& a, const char* b) {
    size_t bLen = std::strlen(b);
    if (a.size() != bLen) return false;
    for (size_t i = 0; i < bLen; ++i) {
        if (std::tolower(static_cast<unsigned char>(a[i])) != std::tolower(static_cast<unsigned char>(b[i]))) {
            return false;
        }
    }
    return true;
}

bool AsciiStartsWithIgnoreCase(const std::string& a, const char* prefix) {
    size_t pLen = std::strlen(prefix);
    if (a.size() < pLen) return false;
    for (size_t i = 0; i < pLen; ++i) {
        if (std::tolower(static_cast<unsigned char>(a[i])) != std::tolower(static_cast<unsigned char>(prefix[i]))) {
            return false;
        }
    }
    return true;
}

bool WideEqualsIgnoreCase(const std::wstring& a, const wchar_t* b) {
    return _wcsicmp(a.c_str(), b) == 0;
}

std::string DetectSystemLocale() {
    wchar_t localeName[LOCALE_NAME_MAX_LENGTH] = {};
    if (GetUserDefaultLocaleName(localeName, LOCALE_NAME_MAX_LENGTH) > 0) {
        std::string loc = KeyKeyEngineRuntime::WideToUtf8(localeName);
        if (KeyKeyEngineRuntime::IsSimplifiedChineseUiLocaleTag(loc)) {
            return "zh_CN";
        }
    }
    return "zh_HK";
}

bool DirectoryIsWritable(const std::wstring& dirPath) {
    if (dirPath.empty()) return false;
    CreateDirectoryW(dirPath.c_str(), nullptr);
    DWORD attrs = GetFileAttributesW(dirPath.c_str());
    if (attrs == INVALID_FILE_ATTRIBUTES || !(attrs & FILE_ATTRIBUTE_DIRECTORY)) return false;
    static std::atomic<uint32_t> s_probeSeq{0};
    uint32_t seq = s_probeSeq.fetch_add(1, std::memory_order_relaxed);
    std::wstring probe = dirPath + L"\\.keykey_probe_" +
                         std::to_wstring(GetCurrentProcessId()) + L"_" +
                         std::to_wstring(GetCurrentThreadId()) + L"_" +
                         std::to_wstring(seq) + L".tmp";
    HANDLE h = CreateFileW(probe.c_str(), GENERIC_WRITE,
                           FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                           nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_TEMPORARY | FILE_FLAG_DELETE_ON_CLOSE, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    CloseHandle(h);
    return true;
}

bool FileExistsW(const std::wstring& path) {
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && !(attrs & FILE_ATTRIBUTE_DIRECTORY);
}

bool DirectoryExistsW(const std::wstring& path) {
    if (path.empty()) return false;
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
}

bool IsAbsoluteDriveOrUncPathW(const std::wstring& p) {
    if (p.size() >= 3 &&
        ((p[0] >= L'A' && p[0] <= L'Z') || (p[0] >= L'a' && p[0] <= L'z')) &&
        p[1] == L':' && (p[2] == L'\\' || p[2] == L'/')) {
        return true;
    }
    if (p.size() >= 5 &&
        (p[0] == L'\\' || p[0] == L'/') &&
        (p[1] == L'\\' || p[1] == L'/') &&
        p[2] != L'\\' && p[2] != L'/') {
        return true;
    }
    return false;
}

std::wstring GetModuleFilePathDynamic(HMODULE moduleHandle) {
    size_t cap = MAX_PATH;
    constexpr size_t kMaxCap = 32768;
    while (cap <= kMaxCap) {
        std::wstring buf(cap, L'\0');
        SetLastError(ERROR_SUCCESS);
        DWORD len = GetModuleFileNameW(moduleHandle, &buf[0], static_cast<DWORD>(buf.size()));
        DWORD err = GetLastError();
        if (len == 0) {
            return L"";
        }
        if (len < buf.size() && err != ERROR_INSUFFICIENT_BUFFER) {
            buf.resize(len);
            return buf;
        }
        if (cap == kMaxCap) {
            return L"";
        }
        cap = (std::min)(kMaxCap, cap * 2);
    }
    return L"";
}

std::wstring GetTempPathDynamic() {
    DWORD needed = GetTempPathW(0, nullptr);
    if (needed == 0) return L"";
    std::wstring buf(static_cast<size_t>(needed) + 1, L'\0');
    DWORD got = GetTempPathW(static_cast<DWORD>(buf.size()), &buf[0]);
    if (got == 0 || got >= buf.size()) return L"";
    buf.resize(got);
    return buf;
}

bool ReadRegStringValueRaw(HKEY hKey, const wchar_t* valueName, std::wstring& outValue) {
    outValue.clear();
    DWORD type = 0;
    DWORD cbData = 0;
    LONG rc = RegQueryValueExW(hKey, valueName, nullptr, &type, nullptr, &cbData);
    if (rc != ERROR_SUCCESS || (type != REG_SZ && type != REG_EXPAND_SZ) || cbData == 0) {
        return false;
    }
    std::vector<wchar_t> buf((cbData / sizeof(wchar_t)) + 2, L'\0');
    DWORD cbRead = static_cast<DWORD>((buf.size() - 1) * sizeof(wchar_t));
    rc = RegQueryValueExW(hKey, valueName, nullptr, &type, reinterpret_cast<LPBYTE>(buf.data()), &cbRead);
    if (rc != ERROR_SUCCESS) {
        return false;
    }
    outValue.assign(buf.data());
    return !outValue.empty();
}

bool IsTransientUserScopedEnvVarW(const std::wstring& varName) {
    return WideEqualsIgnoreCase(varName, L"USERPROFILE") ||
           WideEqualsIgnoreCase(varName, L"APPDATA") ||
           WideEqualsIgnoreCase(varName, L"LOCALAPPDATA") ||
           WideEqualsIgnoreCase(varName, L"HOME") ||
           WideEqualsIgnoreCase(varName, L"TEMP") ||
           WideEqualsIgnoreCase(varName, L"TMP");
}

std::wstring ExpandCanonicalProfileVars(const std::wstring& raw, const std::wstring& canonicalProfilePath) {
    std::wstring out;
    out.reserve(raw.size() + 32);
    size_t i = 0;
    while (i < raw.size()) {
        if (raw[i] == L'%') {
            size_t end = raw.find(L'%', i + 1);
            if (end != std::wstring::npos && end > i + 1) {
                std::wstring varName = raw.substr(i + 1, end - i - 1);
                if (!canonicalProfilePath.empty() && WideEqualsIgnoreCase(varName, L"USERPROFILE")) {
                    out += canonicalProfilePath;
                    i = end + 1;
                    continue;
                }
                if (!IsTransientUserScopedEnvVarW(varName)) {
                    DWORD needed = GetEnvironmentVariableW(varName.c_str(), nullptr, 0);
                    if (needed > 0) {
                        std::wstring val(needed, L'\0');
                        DWORD got = GetEnvironmentVariableW(varName.c_str(), &val[0], needed);
                        val.resize(got);
                        if (!val.empty()) {
                            out += val;
                            i = end + 1;
                            continue;
                        }
                    }
                }
            }
        }
        out.push_back(raw[i]);
        ++i;
    }
    return out;
}

std::wstring GetCurrentProcessUserSidString() {
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
        return L"";
    }
    DWORD needed = 0;
    GetTokenInformation(token, TokenUser, nullptr, 0, &needed);
    std::wstring sidOut;
    if (needed > 0) {
        std::vector<BYTE> buf(needed, 0);
        if (GetTokenInformation(token, TokenUser, buf.data(), needed, &needed)) {
            const auto* user = reinterpret_cast<const TOKEN_USER*>(buf.data());
            LPWSTR sidStr = nullptr;
            if (user && user->User.Sid && ConvertSidToStringSidW(user->User.Sid, &sidStr) && sidStr) {
                sidOut.assign(sidStr);
                LocalFree(sidStr);
            }
        }
    }
    CloseHandle(token);
    return sidOut;
}

bool IsProcessAppContainer() {
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return false;
    DWORD isAppContainer = 0;
    DWORD returnLen = 0;
    BOOL ok = GetTokenInformation(token, TokenIsAppContainer, &isAppContainer, sizeof(isAppContainer), &returnLen);
    CloseHandle(token);
    return ok && isAppContainer != 0;
}

std::wstring GetEnvVarW(const wchar_t* name) {
    DWORD needed = GetEnvironmentVariableW(name, nullptr, 0);
    if (needed == 0) return L"";
    std::wstring buf(needed, L'\0');
    DWORD got = GetEnvironmentVariableW(name, &buf[0], needed);
    buf.resize(got);
    return buf;
}

std::wstring ParentDirW(const std::wstring& path) {
    size_t pos = path.find_last_of(L"\\/");
    if (pos == std::wstring::npos) return L"";
    return path.substr(0, pos);
}

std::wstring JoinPathW(const std::wstring& a, const std::wstring& b) {
    if (a.empty()) return b;
    if (a.back() == L'\\' || a.back() == L'/') return a + b;
    return a + L"\\" + b;
}

void EnsureDirectoryTreeW(const std::wstring& path) {
    if (path.empty()) return;
    std::wstring current;
    for (size_t i = 0; i < path.size(); ++i) {
        wchar_t ch = path[i];
        current.push_back(ch);
        if ((ch == L'\\' || ch == L'/') && current.size() > 3) {
            CreateDirectoryW(current.c_str(), nullptr);
        }
    }
    CreateDirectoryW(path.c_str(), nullptr);
}

PSID ExtractSidFromStandardAce(void* pAce, BYTE aceType) {
    if (!pAce) return nullptr;
    if (aceType == ACCESS_ALLOWED_ACE_TYPE ||
        aceType == ACCESS_DENIED_ACE_TYPE ||
        aceType == SYSTEM_AUDIT_ACE_TYPE) {
        return reinterpret_cast<PSID>(&reinterpret_cast<ACCESS_ALLOWED_ACE*>(pAce)->SidStart);
    }
    return nullptr;
}

bool ApplyAppContainerExplicitAces(const std::wstring& path,
                                   PSID appPackagesSid,
                                   const std::vector<std::pair<BYTE, DWORD>>& allowSpecs,
                                   bool forceUnprotect) {
    if (path.empty() || !appPackagesSid) return false;
    PACL oldDacl = nullptr;
    PSECURITY_DESCRIPTOR sd = nullptr;
    if (GetNamedSecurityInfoW(path.c_str(), SE_FILE_OBJECT, DACL_SECURITY_INFORMATION,
                              nullptr, nullptr, &oldDacl, nullptr, &sd) != ERROR_SUCCESS) {
        return false;
    }

    SECURITY_DESCRIPTOR_CONTROL control = 0;
    DWORD revision = 0;
    GetSecurityDescriptorControl(sd, &control, &revision);
    const bool keepProtected = !forceUnprotect && ((control & SE_DACL_PROTECTED) != 0);

    std::vector<ACE_HEADER*> keptDenyAces;
    std::vector<ACE_HEADER*> keptOtherAces;
    DWORD newAclBytes = sizeof(ACL);

    if (oldDacl) {
        ACL_SIZE_INFORMATION aclInfo = {};
        if (GetAclInformation(oldDacl, &aclInfo, sizeof(aclInfo), AclSizeInformation)) {
            for (DWORD i = 0; i < aclInfo.AceCount; ++i) {
                void* pAce = nullptr;
                if (!GetAce(oldDacl, i, &pAce) || !pAce) continue;
                auto* header = reinterpret_cast<ACE_HEADER*>(pAce);
                if (!keepProtected && (header->AceFlags & INHERITED_ACE) != 0) continue;
                PSID aceSid = ExtractSidFromStandardAce(pAce, header->AceType);
                if (aceSid && IsValidSid(aceSid) && EqualSid(aceSid, appPackagesSid)) continue;
                newAclBytes += header->AceSize;
                if (header->AceType == ACCESS_DENIED_ACE_TYPE ||
                    header->AceType == ACCESS_DENIED_OBJECT_ACE_TYPE) {
                    keptDenyAces.push_back(header);
                } else {
                    keptOtherAces.push_back(header);
                }
            }
        }
    }

    const DWORD sidLen = GetLengthSid(appPackagesSid);
    for (size_t i = 0; i < allowSpecs.size(); ++i) {
        newAclBytes += static_cast<DWORD>(sizeof(ACCESS_ALLOWED_ACE) - sizeof(DWORD) + sidLen);
    }
    newAclBytes = (newAclBytes + 3u) & ~3u;

    PACL newDacl = reinterpret_cast<PACL>(LocalAlloc(LPTR, newAclBytes));
    if (!newDacl) {
        LocalFree(sd);
        return false;
    }

    bool ok = InitializeAcl(newDacl, newAclBytes, ACL_REVISION) != FALSE;
    for (ACE_HEADER* ace : keptDenyAces) {
        if (ok && !AddAce(newDacl, ACL_REVISION, MAXDWORD, ace, ace->AceSize)) ok = false;
    }
    for (const auto& spec : allowSpecs) {
        if (ok && !AddAccessAllowedAceEx(newDacl, ACL_REVISION, spec.first, spec.second, appPackagesSid)) ok = false;
    }
    for (ACE_HEADER* ace : keptOtherAces) {
        if (ok && !AddAce(newDacl, ACL_REVISION, MAXDWORD, ace, ace->AceSize)) ok = false;
    }

    if (ok) {
        SECURITY_INFORMATION secInfo = DACL_SECURITY_INFORMATION |
            (keepProtected ? PROTECTED_DACL_SECURITY_INFORMATION : UNPROTECTED_DACL_SECURITY_INFORMATION);
        ok = (SetNamedSecurityInfoW(const_cast<LPWSTR>(path.c_str()), SE_FILE_OBJECT,
                                    secInfo, nullptr, nullptr, newDacl, nullptr) == ERROR_SUCCESS);
    }

    LocalFree(newDacl);
    LocalFree(sd);
    return ok;
}

bool ApplyMandatoryLabelSddl(const std::wstring& path, const wchar_t* sddl) {
    if (path.empty() || !sddl) return false;
    PSECURITY_DESCRIPTOR saclSd = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, &saclSd, nullptr)) {
        return false;
    }
    BOOL saclPresent = FALSE;
    BOOL saclDefaulted = FALSE;
    PACL sacl = nullptr;
    bool ok = false;
    if (GetSecurityDescriptorSacl(saclSd, &saclPresent, &sacl, &saclDefaulted) && saclPresent) {
        ok = (SetNamedSecurityInfoW(const_cast<LPWSTR>(path.c_str()), SE_FILE_OBJECT,
                                    LABEL_SECURITY_INFORMATION, nullptr, nullptr, nullptr, sacl) == ERROR_SUCCESS);
    }
    LocalFree(saclSd);
    return ok;
}

struct AppContainerSecuritySummary {
    bool queryOk = false;
    bool hasDeny = false;
    DWORD effectiveAllowMask = 0;
    DWORD oiNpAllowMask = 0;
    DWORD ciOiAllowMask = 0;
    bool hasEffectiveLowLabel = false;
    bool hasAnyLowLabel = false;
    BYTE lowLabelFlags = 0;
    bool hasMediumLabel = false;
    BYTE mediumLabelFlags = 0;
};

AppContainerSecuritySummary InspectPathAppContainerSecurity(const std::wstring& path,
                                                            PSID appPackagesSid,
                                                            PSID lowLabelSid,
                                                            PSID mediumLabelSid) {
    AppContainerSecuritySummary out = {};
    PACL dacl = nullptr;
    PACL sacl = nullptr;
    PSECURITY_DESCRIPTOR sd = nullptr;
    if (GetNamedSecurityInfoW(path.c_str(), SE_FILE_OBJECT,
                              DACL_SECURITY_INFORMATION | LABEL_SECURITY_INFORMATION,
                              nullptr, nullptr, &dacl, &sacl, &sd) != ERROR_SUCCESS) {
        return out;
    }
    out.queryOk = true;
    if (dacl) {
        ACL_SIZE_INFORMATION info = {};
        if (GetAclInformation(dacl, &info, sizeof(info), AclSizeInformation)) {
            for (DWORD i = 0; i < info.AceCount; ++i) {
                void* pAce = nullptr;
                if (!GetAce(dacl, i, &pAce) || !pAce) continue;
                auto* hdr = reinterpret_cast<ACE_HEADER*>(pAce);
                if (hdr->AceType == ACCESS_DENIED_ACE_TYPE) {
                    auto* deny = reinterpret_cast<ACCESS_DENIED_ACE*>(pAce);
                    PSID sid = reinterpret_cast<PSID>(&deny->SidStart);
                    if (sid && IsValidSid(sid) && EqualSid(sid, appPackagesSid)) {
                        out.hasDeny = true;
                    }
                } else if (hdr->AceType == ACCESS_ALLOWED_ACE_TYPE) {
                    auto* allow = reinterpret_cast<ACCESS_ALLOWED_ACE*>(pAce);
                    PSID sid = reinterpret_cast<PSID>(&allow->SidStart);
                    if (sid && IsValidSid(sid) && EqualSid(sid, appPackagesSid)) {
                        const BYTE flags = hdr->AceFlags;
                        if ((flags & INHERIT_ONLY_ACE) == 0) {
                            out.effectiveAllowMask |= allow->Mask;
                        }
                        if ((flags & (OBJECT_INHERIT_ACE | NO_PROPAGATE_INHERIT_ACE)) ==
                            (OBJECT_INHERIT_ACE | NO_PROPAGATE_INHERIT_ACE)) {
                            out.oiNpAllowMask |= allow->Mask;
                        }
                        if ((flags & (CONTAINER_INHERIT_ACE | OBJECT_INHERIT_ACE)) ==
                                (CONTAINER_INHERIT_ACE | OBJECT_INHERIT_ACE) &&
                            (flags & NO_PROPAGATE_INHERIT_ACE) == 0) {
                            out.ciOiAllowMask |= allow->Mask;
                        }
                    }
                }
            }
        }
    }
    if (sacl) {
        ACL_SIZE_INFORMATION info = {};
        if (GetAclInformation(sacl, &info, sizeof(info), AclSizeInformation)) {
            for (DWORD i = 0; i < info.AceCount; ++i) {
                void* pAce = nullptr;
                if (!GetAce(sacl, i, &pAce) || !pAce) continue;
                auto* hdr = reinterpret_cast<ACE_HEADER*>(pAce);
                if (hdr->AceType == SYSTEM_MANDATORY_LABEL_ACE_TYPE) {
                    auto* lbl = reinterpret_cast<SYSTEM_MANDATORY_LABEL_ACE*>(pAce);
                    PSID sid = reinterpret_cast<PSID>(&lbl->SidStart);
                    if (sid && IsValidSid(sid)) {
                        if (EqualSid(sid, lowLabelSid)) {
                            out.hasAnyLowLabel = true;
                            out.lowLabelFlags |= hdr->AceFlags;
                            if ((hdr->AceFlags & INHERIT_ONLY_ACE) == 0) {
                                out.hasEffectiveLowLabel = true;
                            }
                        } else if (EqualSid(sid, mediumLabelSid)) {
                            out.hasMediumLabel = true;
                            out.mediumLabelFlags |= hdr->AceFlags;
                        }
                    }
                }
            }
        }
    }
    if (sd) LocalFree(sd);
    return out;
}

struct SharedRuntimeCache {
    std::mutex mutex;
    std::shared_ptr<KeyKeyEngineRuntime> warmInstance;
    HMODULE cachedModule = nullptr;
    std::wstring cachedDataDir;
    std::wstring cachedUserDir;
};

SharedRuntimeCache& GetSharedRuntimeCache() {
    // Immortal heap singleton (mirroring SharedDirect2DFactories): prevents DLL_PROCESS_DETACH
    // CRT atexit destructors from acquiring mutexes or calling kk_runtime_destroy under OS loader lock
    // during ExitProcess after sibling threads are terminated. Explicit eviction occurs outside
    // loader lock in DllCanUnloadNow() via EvictSharedInstance().
    static SharedRuntimeCache* const cache = new SharedRuntimeCache();
    return *cache;
}

bool IsEmergencyTempFallbackUserDir(const std::wstring& dir) {
    constexpr const wchar_t kSuffix[] = L"KeyKeyAppContainer";
    constexpr size_t kSuffixLen = (sizeof(kSuffix) / sizeof(wchar_t)) - 1;
    if (dir.size() < kSuffixLen) return false;
    size_t pos = dir.size() - kSuffixLen;
    if (pos > 0 && dir[pos - 1] != L'\\' && dir[pos - 1] != L'/') return false;
    return _wcsicmp(dir.c_str() + pos, kSuffix) == 0;
}

bool HasValidKlmMagic(const std::wstring& klmPath) {
    std::ifstream ifs(std::filesystem::path(klmPath), std::ios::binary);
    if (!ifs) return false;
    char hdr[8] = {};
    ifs.read(hdr, sizeof(hdr));
    return ifs.gcount() == sizeof(hdr) && std::memcmp(hdr, "KKLM2026", 8) == 0;
}

bool HasLexiconAtDir(const std::wstring& dir) {
    const std::wstring dbDir = JoinPathW(dir, L"Databases");
    const std::wstring klmPath = JoinPathW(dbDir, L"KeyKeyLexicon.klm");
    if (FileExistsW(klmPath) && HasValidKlmMagic(klmPath)) {
        return true;
    }
    return FileExistsW(JoinPathW(dbDir, L"KeyKey.db"));
}

HANDLE CreateOrOpenConfigReloadEvent(bool allowCreate) {
    // Explicit DACL granting Admins & SYSTEM FullControl, Authenticated Users (S-1-5-11, covering
    // both standard desktop users and Over-the-Shoulder UAC admin sessions) SYNCHRONIZE |
    // EVENT_MODIFY_STATE (0x00100002), and ALL APPLICATION PACKAGES (S-1-15-2-1) SYNCHRONIZE.
    if (allowCreate) {
        PSECURITY_DESCRIPTOR sd = nullptr;
        SECURITY_ATTRIBUTES sa = {};
        SECURITY_ATTRIBUTES* psa = nullptr;
        if (ConvertStringSecurityDescriptorToSecurityDescriptorW(
                L"D:(A;;GA;;;BA)(A;;GA;;;SY)(A;;0x00100002;;;AU)(A;;0x00100000;;;S-1-15-2-1)",
                SDDL_REVISION_1, &sd, nullptr) && sd) {
            sa.nLength = sizeof(sa);
            sa.lpSecurityDescriptor = sd;
            sa.bInheritHandle = FALSE;
            psa = &sa;
        }
        HANDLE ev = CreateEventW(psa, TRUE, FALSE, kConfigReloadEventName);
        if (sd) {
            LocalFree(sd);
        }
        if (ev) {
            return ev;
        }
    }
    HANDLE hOpen = OpenEventW(EVENT_MODIFY_STATE | SYNCHRONIZE, FALSE, kConfigReloadEventName);
    if (hOpen) {
        return hOpen;
    }
    return OpenEventW(SYNCHRONIZE, FALSE, kConfigReloadEventName);
}

std::string ReadReloadGenToken(const std::wstring& userDir) {
    if (userDir.empty()) return "";
    const std::wstring markerPath = JoinPathW(userDir, kReloadGenMarkerFileName);
    HANDLE hFile = CreateFileW(
        markerPath.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) {
        return "";
    }
    char buf[64] = {};
    DWORD bytesRead = 0;
    const BOOL ok = ReadFile(hFile, buf, sizeof(buf) - 1, &bytesRead, nullptr);
    CloseHandle(hFile);
    if (!ok || bytesRead == 0) {
        return "";
    }
    return TrimAscii(std::string(buf, bytesRead));
}

void WriteReloadGenToken(const std::wstring& userDir) {
    if (userDir.empty() || !DirectoryExistsW(userDir)) {
        return;
    }
    static std::atomic<uint64_t> s_reloadSeq{1};
    const uint64_t seq = s_reloadSeq.fetch_add(1, std::memory_order_relaxed);
    const std::string token = std::to_string(GetTickCount64()) + ":" +
                              std::to_string(GetCurrentProcessId()) + ":" +
                              std::to_string(seq);
    const std::wstring markerPath = JoinPathW(userDir, kReloadGenMarkerFileName);
    HANDLE hFile = CreateFileW(
        markerPath.c_str(),
        GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr,
        CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile != INVALID_HANDLE_VALUE) {
        DWORD written = 0;
        WriteFile(hFile, token.data(), static_cast<DWORD>(token.size()), &written, nullptr);
        CloseHandle(hFile);
    }
}

bool IsFreshEvictMarkerFile(const std::wstring& markerPath) {
    WIN32_FILE_ATTRIBUTE_DATA fad = {};
    if (!GetFileAttributesExW(markerPath.c_str(), GetFileExInfoStandard, &fad)) {
        return false;
    }
    if ((fad.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
        return false;
    }
    FILETIME nowFt = {};
    GetSystemTimeAsFileTime(&nowFt);
    const uint64_t writeTicks =
        (static_cast<uint64_t>(fad.ftLastWriteTime.dwHighDateTime) << 32) |
        static_cast<uint64_t>(fad.ftLastWriteTime.dwLowDateTime);
    const uint64_t nowTicks =
        (static_cast<uint64_t>(nowFt.dwHighDateTime) << 32) |
        static_cast<uint64_t>(nowFt.dwLowDateTime);
    constexpr uint64_t kMaxEvictAgeTicks = 30ULL * 10000000ULL;
    constexpr uint64_t kMaxFutureSkewTicks = 5ULL * 10000000ULL;
    if (nowTicks >= writeTicks) {
        return (nowTicks - writeTicks) <= kMaxEvictAgeTicks;
    }
    return (writeTicks - nowTicks) <= kMaxFutureSkewTicks;
}

std::wstring ResolveExistingUserDirReadOnly() {
    std::wstring envDir = GetEnvVarW(L"KEYKEYWIN_USER_DIR");
    if (!envDir.empty()) {
        return envDir;
    }
    std::wstring canonicalRoaming = KeyKeyEngineRuntime::ResolveCanonicalRoamingAppData();
    if (!canonicalRoaming.empty()) {
        return JoinPathW(canonicalRoaming, L"KeyKey");
    }
    return L"";
}

} // namespace

// ---------------------------------------------------------------------------
// KeyKeyPlistWriter
// ---------------------------------------------------------------------------

KeyKeyPlistWriter::KeyKeyPlistWriter(const std::string& pathUtf8, bool readIfExists) {
    m_plist = kk_plist_open(reinterpret_cast<const uint8_t*>(pathUtf8.data()),
                            pathUtf8.size(),
                            readIfExists ? 1 : 0);
}

KeyKeyPlistWriter::~KeyKeyPlistWriter() {
    kk_plist_destroy(m_plist);
    m_plist = nullptr;
}

void KeyKeyPlistWriter::setString(const std::string& key, const std::string& value) {
    if (!m_plist) return;
    kk_plist_set_string(m_plist,
                        reinterpret_cast<const uint8_t*>(key.data()), key.size(),
                        reinterpret_cast<const uint8_t*>(value.data()), value.size());
}

std::string KeyKeyPlistWriter::getString(const std::string& key) const {
    if (!m_plist) return "";
    return ConsumeBytesToString(kk_plist_get_string(m_plist,
                                                    reinterpret_cast<const uint8_t*>(key.data()),
                                                    key.size()));
}

bool KeyKeyPlistWriter::write() {
    return m_plist && kk_plist_write(m_plist) != 0;
}

// ---------------------------------------------------------------------------
// KeyKeyEngineRuntime Static Utilities
// ---------------------------------------------------------------------------

std::string KeyKeyEngineRuntime::SqliteRuntimeVersion() {
    return ConsumeBytesToString(kk_sqlite_runtime_version());
}

std::wstring KeyKeyEngineRuntime::ComposeBopomofoKeysForTest(const std::string& layoutName, const std::string& keys) {
    std::string utf8 = ConsumeBytesToString(kk_compose_bopomofo_keys(
        reinterpret_cast<const uint8_t*>(layoutName.data()), layoutName.size(),
        reinterpret_cast<const uint8_t*>(keys.data()), keys.size()));
    return Utf8ToWide(utf8);
}

std::wstring KeyKeyEngineRuntime::Utf8ToWide(const std::string& utf8) {
    if (utf8.empty()) return L"";
    int needed = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), nullptr, 0);
    if (needed <= 0) return L"";
    std::wstring wide(static_cast<size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), &wide[0], needed);
    return wide;
}

std::string KeyKeyEngineRuntime::WideToUtf8(const std::wstring& wide) {
    if (wide.empty()) return "";
    int needed = WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), nullptr, 0, nullptr, nullptr);
    if (needed <= 0) return "";
    std::string utf8(static_cast<size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide.data(), static_cast<int>(wide.size()), &utf8[0], needed, nullptr, nullptr);
    return utf8;
}

bool KeyKeyEngineRuntime::IsEnglishUiLocaleTag(const std::string& tag) {
    return IsEnglishUiLocaleTagInline(tag);
}

bool KeyKeyEngineRuntime::IsSimplifiedChineseUiLocaleTag(const std::string& tag) {
    return IsSimplifiedChineseUiLocaleTagInline(tag);
}

std::wstring KeyKeyEngineRuntime::ResolveCanonicalRoamingAppData() {
    const std::wstring sid = GetCurrentProcessUserSidString();
    if (sid.empty()) {
        return L"";
    }

    const std::wstring profKeyPath = L"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\ProfileList\\" + sid;
    HKEY hProf = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, profKeyPath.c_str(), 0, KEY_READ | KEY_WOW64_64KEY, &hProf) != ERROR_SUCCESS) {
        return L"";
    }
    std::wstring rawProfile;
    const bool hasProfile = ReadRegStringValueRaw(hProf, L"ProfileImagePath", rawProfile);
    RegCloseKey(hProf);
    if (!hasProfile) {
        return L"";
    }

    std::wstring expandedProfile = ExpandCanonicalProfileVars(rawProfile, L"");
    if (expandedProfile.empty() ||
        expandedProfile.find(L'%') != std::wstring::npos ||
        !IsAbsoluteDriveOrUncPathW(expandedProfile)) {
        return L"";
    }

    const bool isAppContainer = IsProcessAppContainer();
    if (!isAppContainer && !DirectoryExistsW(expandedProfile)) {
        return L"";
    }

    // Honor enterprise User Shell Folders\AppData redirection (e.g. D:\Roaming\%USERNAME%) for both
    // desktop and AppContainer hosts; inside AppContainers skip parent DirectoryExistsW checks because
    // SeChangeNotifyPrivilege traverses directly to <Roaming>\KeyKey where S-1-15-2-1 is granted.
    HKEY hUsf = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER,
                      L"Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\User Shell Folders",
                      0, KEY_READ, &hUsf) == ERROR_SUCCESS) {
        std::wstring rawAppData;
        const bool hasAppData = ReadRegStringValueRaw(hUsf, L"AppData", rawAppData);
        RegCloseKey(hUsf);
        if (hasAppData) {
            std::wstring expandedAppData = ExpandCanonicalProfileVars(rawAppData, expandedProfile);
            if (!expandedAppData.empty() &&
                expandedAppData.find(L'%') == std::wstring::npos &&
                IsAbsoluteDriveOrUncPathW(expandedAppData) &&
                (isAppContainer || DirectoryExistsW(expandedAppData))) {
                return expandedAppData;
            }
        }
    }

    std::wstring fallbackRoaming = JoinPathW(expandedProfile, L"AppData\\Roaming");
    if (isAppContainer || DirectoryExistsW(fallbackRoaming)) {
        return fallbackRoaming;
    }
    return L"";
}

bool KeyKeyEngineRuntime::ConfigureUserDirectoryAppContainerAccess(const std::wstring& userDir) {
    if (userDir.empty() || IsProcessAppContainer()) return false;

    const std::wstring dataTablesDir = JoinPathW(userDir, L"DataTables");
    const std::wstring genericDir = JoinPathW(dataTablesDir, L"Generic");
    const std::wstring mandarinDir = JoinPathW(userDir, L"OVIMMandarinPackage");

    EnsureDirectoryTreeW(userDir);
    EnsureDirectoryTreeW(dataTablesDir);
    EnsureDirectoryTreeW(genericDir);
    EnsureDirectoryTreeW(mandarinDir);

    PSID appPackagesSid = nullptr;
    if (!ConvertStringSidToSidW(L"S-1-15-2-1", &appPackagesSid)) return false;

    const std::vector<std::pair<BYTE, DWORD>> rootAces = {
        {0, FILE_GENERIC_READ | FILE_GENERIC_EXECUTE | FILE_ADD_FILE | FILE_DELETE_CHILD},
        {static_cast<BYTE>(OBJECT_INHERIT_ACE | NO_PROPAGATE_INHERIT_ACE | INHERIT_ONLY_ACE),
         FILE_GENERIC_READ | FILE_GENERIC_WRITE | FILE_GENERIC_EXECUTE | DELETE},
        {static_cast<BYTE>(CONTAINER_INHERIT_ACE | OBJECT_INHERIT_ACE),
         FILE_GENERIC_READ | FILE_GENERIC_EXECUTE},
    };
    bool ok = ApplyAppContainerExplicitAces(userDir, appPackagesSid, rootAces, false);
    if (!ApplyMandatoryLabelSddl(userDir, L"S:(ML;OINP;NW;;;LW)")) ok = false;

    std::error_code rootDirEc;
    for (std::filesystem::directory_iterator it(std::filesystem::path(userDir), rootDirEc), end;
         !rootDirEc && it != end; it.increment(rootDirEc)) {
        const auto& entry = *it;
        std::error_code entryEc;
        const bool isDir = entry.is_directory(entryEc);
        if (entryEc) {
            ok = false;
            continue;
        }
        if (!isDir) {
            std::wstring rootFilePath = entry.path().wstring();
            if (!ApplyAppContainerExplicitAces(rootFilePath, appPackagesSid, {}, true)) ok = false;
            if (!ApplyMandatoryLabelSddl(rootFilePath, L"S:(ML;;NW;;;LW)")) ok = false;
        }
    }
    if (rootDirEc) ok = false;

    if (!ApplyAppContainerExplicitAces(dataTablesDir, appPackagesSid, {}, true)) ok = false;
    if (!ApplyMandatoryLabelSddl(dataTablesDir, L"S:(ML;OICI;NW;;;ME)")) ok = false;
    std::error_code dtEc;
    for (std::filesystem::recursive_directory_iterator it(std::filesystem::path(dataTablesDir), dtEc), end;
         !dtEc && it != end; it.increment(dtEc)) {
        std::wstring p = it->path().wstring();
        if (!ApplyAppContainerExplicitAces(p, appPackagesSid, {}, true)) ok = false;
        if (!ApplyMandatoryLabelSddl(p, L"S:(ML;OICI;NW;;;ME)")) ok = false;
    }
    if (dtEc) ok = false;

    const std::vector<std::pair<BYTE, DWORD>> mandarinAces = {
        {static_cast<BYTE>(CONTAINER_INHERIT_ACE | OBJECT_INHERIT_ACE),
         FILE_GENERIC_READ | FILE_GENERIC_WRITE | FILE_GENERIC_EXECUTE | DELETE},
    };
    if (!ApplyAppContainerExplicitAces(mandarinDir, appPackagesSid, mandarinAces, true)) ok = false;
    if (!ApplyMandatoryLabelSddl(mandarinDir, L"S:(ML;OICI;NW;;;LW)")) ok = false;
    std::error_code mandEc;
    for (std::filesystem::recursive_directory_iterator it(std::filesystem::path(mandarinDir), mandEc), end;
         !mandEc && it != end; it.increment(mandEc)) {
        const auto& entry = *it;
        std::error_code entryEc;
        const bool isSubDir = entry.is_directory(entryEc);
        if (entryEc) {
            ok = false;
            continue;
        }
        std::wstring p = entry.path().wstring();
        if (!ApplyAppContainerExplicitAces(p, appPackagesSid, {}, true)) ok = false;
        if (!ApplyMandatoryLabelSddl(p, isSubDir ? L"S:(ML;OICI;NW;;;LW)" : L"S:(ML;;NW;;;LW)")) ok = false;
    }
    if (mandEc) ok = false;

    LocalFree(appPackagesSid);
    return ok;
}

bool KeyKeyEngineRuntime::IsUserDirectoryAppContainerConfigured(const std::wstring& userDir) {
    if (userDir.empty()) return false;
    const std::wstring dataTablesDir = JoinPathW(userDir, L"DataTables");
    const std::wstring genericDir = JoinPathW(dataTablesDir, L"Generic");
    const std::wstring mandarinDir = JoinPathW(userDir, L"OVIMMandarinPackage");
    if (!DirectoryExistsW(userDir) ||
        !DirectoryExistsW(dataTablesDir) ||
        !DirectoryExistsW(genericDir) ||
        !DirectoryExistsW(mandarinDir)) {
        return false;
    }

    PSID appPackagesSid = nullptr;
    PSID lowLabelSid = nullptr;
    PSID mediumLabelSid = nullptr;
    if (!ConvertStringSidToSidW(L"S-1-15-2-1", &appPackagesSid)) {
        return false;
    }
    if (!ConvertStringSidToSidW(L"S-1-16-4096", &lowLabelSid)) {
        LocalFree(appPackagesSid);
        return false;
    }
    if (!ConvertStringSidToSidW(L"S-1-16-8192", &mediumLabelSid)) {
        LocalFree(lowLabelSid);
        LocalFree(appPackagesSid);
        return false;
    }

    auto hasBits = [](DWORD mask, DWORD req) { return (mask & req) == req; };
    bool configured = true;

    // 1. Root userDir: effective read/exec/add-file/delete-child, (OI)(NP) root-file RW+Delete,
    //    (CI)(OI) read/exec for subdirs, and (OI)(NP) Low-IL mandatory label.
    const AppContainerSecuritySummary rootSec =
        InspectPathAppContainerSecurity(userDir, appPackagesSid, lowLabelSid, mediumLabelSid);
    const DWORD kRootEffReq = FILE_READ_DATA | FILE_EXECUTE | FILE_ADD_FILE | FILE_DELETE_CHILD;
    const DWORD kFileRwReq = FILE_READ_DATA | FILE_WRITE_DATA | DELETE;
    const DWORD kDirRoReq = FILE_READ_DATA | FILE_EXECUTE;
    const BYTE kOiNpFlags = OBJECT_INHERIT_ACE | NO_PROPAGATE_INHERIT_ACE;
    const BYTE kCiOiFlags = CONTAINER_INHERIT_ACE | OBJECT_INHERIT_ACE;
    if (!rootSec.queryOk || rootSec.hasDeny ||
        !hasBits(rootSec.effectiveAllowMask, kRootEffReq) ||
        !hasBits(rootSec.oiNpAllowMask, kFileRwReq) ||
        !hasBits(rootSec.ciOiAllowMask, kDirRoReq) ||
        !rootSec.hasEffectiveLowLabel ||
        (rootSec.lowLabelFlags & kOiNpFlags) != kOiNpFlags) {
        configured = false;
    }

    // 2. DataTables and DataTables\Generic: read/execute only (never Low-IL or AppContainer writable).
    if (configured) {
        for (const std::wstring& dtPath : {dataTablesDir, genericDir}) {
            const AppContainerSecuritySummary dtSec =
                InspectPathAppContainerSecurity(dtPath, appPackagesSid, lowLabelSid, mediumLabelSid);
            if (!dtSec.queryOk || dtSec.hasDeny ||
                !hasBits(dtSec.effectiveAllowMask, kDirRoReq) ||
                (dtSec.effectiveAllowMask & (FILE_WRITE_DATA | DELETE)) != 0 ||
                dtSec.hasAnyLowLabel ||
                !dtSec.hasMediumLabel ||
                (dtSec.mediumLabelFlags & kCiOiFlags) != kCiOiFlags) {
                configured = false;
                break;
            }
        }
    }

    // 3. OVIMMandarinPackage: effective + (CI)(OI) RW+Exec+Delete and (CI)(OI) Low-IL label.
    if (configured) {
        const AppContainerSecuritySummary mandSec =
            InspectPathAppContainerSecurity(mandarinDir, appPackagesSid, lowLabelSid, mediumLabelSid);
        const DWORD kMandReq = FILE_READ_DATA | FILE_WRITE_DATA | FILE_EXECUTE | DELETE;
        if (!mandSec.queryOk || mandSec.hasDeny ||
            !hasBits(mandSec.effectiveAllowMask, kMandReq) ||
            !hasBits(mandSec.ciOiAllowMask, kMandReq) ||
            !mandSec.hasEffectiveLowLabel ||
            (mandSec.lowLabelFlags & kCiOiFlags) != kCiOiFlags) {
            configured = false;
        }
    }

    // 4. Every direct non-directory root file (e.g. com.keykeywin.KeyKey.plist, UserData.db):
    //    effective AppContainer RW+Delete and effective Low-IL label (non-recursive).
    if (configured) {
        std::error_code rootEc;
        for (std::filesystem::directory_iterator it(std::filesystem::path(userDir), rootEc), end;
             !rootEc && it != end; it.increment(rootEc)) {
            const auto& entry = *it;
            std::error_code entryEc;
            const bool isDir = entry.is_directory(entryEc);
            if (entryEc) {
                configured = false;
                break;
            }
            if (!isDir) {
                const AppContainerSecuritySummary fileSec = InspectPathAppContainerSecurity(
                    entry.path().wstring(), appPackagesSid, lowLabelSid, mediumLabelSid);
                if (!fileSec.queryOk || fileSec.hasDeny ||
                    !hasBits(fileSec.effectiveAllowMask, kFileRwReq) ||
                    !fileSec.hasEffectiveLowLabel) {
                    configured = false;
                    break;
                }
            }
        }
        if (rootEc) {
            configured = false;
        }
    }

    // 5. Wave 3 B-20: Inspect existing subfiles inside DataTables\Generic (must remain AppContainer RX + Medium-IL)
    //    and OVIMMandarinPackage (must remain AppContainer RW+Delete + Low-IL) so manually dropped files self-heal.
    if (configured) {
        std::error_code genEc;
        for (std::filesystem::recursive_directory_iterator it(std::filesystem::path(genericDir), genEc), end;
             !genEc && it != end; it.increment(genEc)) {
            const AppContainerSecuritySummary entrySec = InspectPathAppContainerSecurity(
                it->path().wstring(), appPackagesSid, lowLabelSid, mediumLabelSid);
            if (!entrySec.queryOk || entrySec.hasDeny ||
                !hasBits(entrySec.effectiveAllowMask, kDirRoReq) ||
                (entrySec.effectiveAllowMask & (FILE_WRITE_DATA | DELETE)) != 0 ||
                entrySec.hasAnyLowLabel ||
                !entrySec.hasMediumLabel) {
                configured = false;
                break;
            }
        }
        if (genEc) {
            configured = false;
        }
    }
    if (configured) {
        const DWORD kMandSubDirReq = FILE_READ_DATA | FILE_WRITE_DATA | FILE_EXECUTE | DELETE;
        std::error_code mandSubEc;
        for (std::filesystem::recursive_directory_iterator it(std::filesystem::path(mandarinDir), mandSubEc), end;
             !mandSubEc && it != end; it.increment(mandSubEc)) {
            std::error_code entryEc;
            const bool isSubDir = it->is_directory(entryEc);
            if (entryEc) {
                configured = false;
                break;
            }
            const AppContainerSecuritySummary entrySec = InspectPathAppContainerSecurity(
                it->path().wstring(), appPackagesSid, lowLabelSid, mediumLabelSid);
            const DWORD reqMask = isSubDir ? kMandSubDirReq : kFileRwReq;
            if (!entrySec.queryOk || entrySec.hasDeny ||
                !hasBits(entrySec.effectiveAllowMask, reqMask) ||
                !entrySec.hasEffectiveLowLabel) {
                configured = false;
                break;
            }
        }
        if (mandSubEc) {
            configured = false;
        }
    }

    LocalFree(mediumLabelSid);
    LocalFree(lowLabelSid);
    LocalFree(appPackagesSid);
    return configured;
}

bool KeyKeyEngineRuntime::EnsureDirectoryAppContainerAccessible(const std::wstring& dirPath) {
    return ConfigureUserDirectoryAppContainerAccess(dirPath);
}

bool IsRuntimeDirEvicted(const std::wstring& dirPath) {
    if (dirPath.empty()) {
        return true;
    }
    std::wstring trimmed = dirPath;
    while (trimmed.size() > 3 && (trimmed.back() == L'\\' || trimmed.back() == L'/')) {
        trimmed.pop_back();
    }
    if (FileExistsW(JoinPathW(trimmed, kRuntimeEvictedMarkerFileName))) {
        return true;
    }
    size_t slash = trimmed.find_last_of(L"\\/");
    std::wstring leaf = (slash != std::wstring::npos) ? trimmed.substr(slash + 1) : trimmed;
    for (wchar_t& ch : leaf) {
        if (ch >= L'A' && ch <= L'Z') {
            ch = static_cast<wchar_t>(ch - L'A' + L'a');
        }
    }
    return leaf.rfind(L"keykeywin-pendingdelete-", 0) == 0;
}

std::wstring TrimTrailingSlashesW(std::wstring p) {
    while (p.size() > 3 && (p.back() == L'\\' || p.back() == L'/')) {
        p.pop_back();
    }
    return p;
}

std::wstring FindNewestNonEvictedRuntimeWithLexicon(const std::wstring& baseDir) {
    if (baseDir.empty() || IsRuntimeDirEvicted(baseDir)) {
        return L"";
    }
    std::wstring pattern = JoinPathW(baseDir, L"runtime-*");
    WIN32_FIND_DATAW fd = {};
    HANDLE hFind = FindFirstFileW(pattern.c_str(), &fd);
    if (hFind == INVALID_HANDLE_VALUE) {
        return L"";
    }
    std::wstring bestName;
    std::wstring bestDir;
    do {
        if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0) continue;
        if ((fd.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) continue;
        std::wstring name(fd.cFileName);
        std::wstring cand = JoinPathW(baseDir, name);
        if (IsRuntimeDirEvicted(cand) || !HasLexiconAtDir(cand)) continue;
        if (bestName.empty() || name > bestName) {
            bestName = name;
            bestDir = cand;
        }
    } while (FindNextFileW(hFind, &fd));
    FindClose(hFind);
    return bestDir;
}

std::wstring ReadHklmStringW(const wchar_t* subKey, const wchar_t* valueName, REGSAM sam) {
    HKEY hKey = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, sam, &hKey) != ERROR_SUCCESS || !hKey) {
        return L"";
    }
    std::wstring val;
    ReadRegStringValueRaw(hKey, valueName, val);
    RegCloseKey(hKey);
    return val;
}

std::wstring ResolveInstalledActiveRuntimeDirWithLexicon() {
    std::wstring activeRt = TrimTrailingSlashesW(ReadHklmStringW(
        L"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\KeyKeyWin",
        L"ActiveRuntimeDir",
        KEY_READ | KEY_WOW64_64KEY));
    if (!activeRt.empty() && !IsRuntimeDirEvicted(activeRt) && HasLexiconAtDir(activeRt)) {
        return activeRt;
    }

    // HKLM\SOFTWARE\Classes\CLSID\{CLSID}\InprocServer32 is guaranteed readable even inside LPAC.
    std::wstring inprocDll = ReadHklmStringW(
        L"SOFTWARE\\Classes\\CLSID\\{B87C6A12-3D49-4B7E-9A51-7F2B4E91C101}\\InprocServer32",
        L"",
        KEY_READ | KEY_WOW64_64KEY);
    if (inprocDll.empty()) {
        inprocDll = ReadHklmStringW(
            L"SOFTWARE\\Classes\\CLSID\\{B87C6A12-3D49-4B7E-9A51-7F2B4E91C101}\\InprocServer32",
            L"",
            KEY_READ);
    }
    if (!inprocDll.empty()) {
        std::wstring inprocDir = TrimTrailingSlashesW(ParentDirW(inprocDll));
        if (!inprocDir.empty() && !IsRuntimeDirEvicted(inprocDir) && HasLexiconAtDir(inprocDir)) {
            return inprocDir;
        }
    }

    std::wstring installLoc = TrimTrailingSlashesW(ReadHklmStringW(
        L"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\KeyKeyWin",
        L"InstallLocation",
        KEY_READ | KEY_WOW64_64KEY));
    if (!installLoc.empty() && !IsRuntimeDirEvicted(installLoc)) {
        if (HasLexiconAtDir(installLoc)) {
            return installLoc;
        }
        std::wstring newest = FindNewestNonEvictedRuntimeWithLexicon(installLoc);
        if (!newest.empty()) {
            return newest;
        }
    }
    return L"";
}

std::wstring KeyKeyEngineRuntime::ResolveDefaultDataDirectory(HMODULE moduleHandle) {
    std::wstring envDir = GetEnvVarW(L"KEYKEYWIN_DATA_DIR");
    if (!envDir.empty()) return envDir;

    std::wstring modPath = GetModuleFilePathDynamic(moduleHandle);
    std::wstring dir;
    std::wstring parent;
    if (!modPath.empty()) {
        dir = ParentDirW(modPath);
        if (!IsRuntimeDirEvicted(dir) && HasLexiconAtDir(dir)) return dir;
        parent = ParentDirW(dir);
        if (!parent.empty() && !IsRuntimeDirEvicted(parent) && HasLexiconAtDir(parent)) return parent;
    }

    std::wstring overrideRt = TrimTrailingSlashesW(GetEnvVarW(L"KEYKEYWIN_ACTIVE_RUNTIME_OVERRIDE"));
    if (!overrideRt.empty() && !IsRuntimeDirEvicted(overrideRt) && HasLexiconAtDir(overrideRt)) {
        return overrideRt;
    }

    const bool isolatedTestEnv = overrideRt.empty() && !GetEnvVarW(L"KEYKEYWIN_USER_DIR").empty();
    if (!isolatedTestEnv) {
        std::wstring installedRt = ResolveInstalledActiveRuntimeDirWithLexicon();
        if (!installedRt.empty()) {
            return installedRt;
        }
    }

    if (!parent.empty()) {
        std::wstring newestSibling = FindNewestNonEvictedRuntimeWithLexicon(parent);
        if (!newestSibling.empty()) {
            return newestSibling;
        }
    }

    if (!dir.empty()) {
        return dir;
    }
    return L"C:\\Program Files\\KeyKeyWin";
}

std::wstring KeyKeyEngineRuntime::ResolveDefaultUserDirectory(bool applyAcl) {
    std::wstring envDir = GetEnvVarW(L"KEYKEYWIN_USER_DIR");
    if (!envDir.empty()) {
        EnsureDirectoryTreeW(envDir);
        return envDir;
    }

    const bool isAppContainer = IsProcessAppContainer();
    std::wstring canonicalRoaming = ResolveCanonicalRoamingAppData();
    if (!canonicalRoaming.empty()) {
        std::wstring canonicalCandidate = JoinPathW(canonicalRoaming, L"KeyKey");
        if (!isAppContainer) {
            if (!DirectoryExistsW(canonicalCandidate)) {
                EnsureDirectoryTreeW(canonicalCandidate);
            }
            if (applyAcl && !IsUserDirectoryAppContainerConfigured(canonicalCandidate)) {
                ConfigureUserDirectoryAppContainerAccess(canonicalCandidate);
            }
            if (DirectoryIsWritable(canonicalCandidate)) return canonicalCandidate;
        } else if (DirectoryIsWritable(canonicalCandidate)) {
            return canonicalCandidate;
        }
    }

    PWSTR roaming = nullptr;
    std::wstring candidate;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_RoamingAppData, 0, nullptr, &roaming)) && roaming) {
        candidate = JoinPathW(roaming, L"KeyKey");
        CoTaskMemFree(roaming);
    }

    if (!candidate.empty()) {
        if (!isAppContainer) {
            if (!DirectoryExistsW(candidate)) {
                EnsureDirectoryTreeW(candidate);
            }
            if (applyAcl && !IsUserDirectoryAppContainerConfigured(candidate)) {
                ConfigureUserDirectoryAppContainerAccess(candidate);
            }
            if (DirectoryIsWritable(candidate)) return candidate;
        } else if (DirectoryIsWritable(candidate)) {
            return candidate;
        }
    }

    std::wstring tempDir = GetTempPathDynamic();
    std::wstring fallback = !tempDir.empty() ? JoinPathW(tempDir, L"KeyKeyAppContainer")
                                             : L"C:\\Windows\\Temp\\KeyKeyAppContainer";
    EnsureDirectoryTreeW(fallback);
    return fallback;
}

bool KeyKeyEngineRuntime::IsDirectoryWritableForTest(const std::wstring& dirPath) {
    return DirectoryIsWritable(dirPath);
}

bool KeyKeyEngineRuntime::PrintableAsciiFromVirtualKey(UINT vk, bool shiftDown, bool capsLockOn, char& outChar) {
    if (vk >= 'A' && vk <= 'Z') {
        bool upper = shiftDown ^ capsLockOn;
        outChar = static_cast<char>(upper ? vk : (vk - 'A' + 'a'));
        return true;
    }
    if (vk >= '0' && vk <= '9') {
        static const char kShiftedDigits[10] = {')', '!', '@', '#', '$', '%', '^', '&', '*', '('};
        outChar = shiftDown ? kShiftedDigits[vk - '0'] : static_cast<char>(vk);
        return true;
    }
    if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9) {
        outChar = static_cast<char>('0' + (vk - VK_NUMPAD0));
        return true;
    }
    switch (vk) {
        case VK_OEM_1:      outChar = shiftDown ? ':' : ';'; return true;
        case VK_OEM_PLUS:   outChar = shiftDown ? '+' : '='; return true;
        case VK_OEM_COMMA:  outChar = shiftDown ? '<' : ','; return true;
        case VK_OEM_MINUS:  outChar = shiftDown ? '_' : '-'; return true;
        case VK_OEM_PERIOD: outChar = shiftDown ? '>' : '.'; return true;
        case VK_OEM_2:      outChar = shiftDown ? '?' : '/'; return true;
        case VK_OEM_3:      outChar = shiftDown ? '~' : '`'; return true;
        case VK_OEM_4:      outChar = shiftDown ? '{' : '['; return true;
        case VK_OEM_5:      outChar = shiftDown ? '|' : '\\'; return true;
        case VK_OEM_6:      outChar = shiftDown ? '}' : ']'; return true;
        case VK_OEM_7:      outChar = shiftDown ? '"' : '\''; return true;
        case VK_MULTIPLY:   outChar = '*'; return true;
        case VK_ADD:        outChar = '+'; return true;
        case VK_SUBTRACT:   outChar = '-'; return true;
        case VK_DECIMAL:    outChar = '.'; return true;
        case VK_DIVIDE:     outChar = '/'; return true;
        default:            return false;
    }
}

void KeyKeyEngineRuntime::SignalConfigReloadForUserDir(const std::wstring& userDir) {
    HANDLE ev = CreateOrOpenConfigReloadEvent(true);
    if (ev) {
        SetEvent(ev);
        CloseHandle(ev);
    }
    WriteReloadGenToken(userDir);
}

void KeyKeyEngineRuntime::SignalConfigReloadEvent() {
    SignalConfigReloadForUserDir(ResolveExistingUserDirReadOnly());
}

bool KeyKeyEngineRuntime::IsEvictionSignaled(HMODULE moduleHandle) {
    // 1. Fast in-session desktop & OTS named event check (strictly lock-free wrt SharedRuntimeCache::mutex).
    std::wstring overrideEvict = GetEnvVarW(L"KEYKEYWIN_EVICT_EVENT_NAME");
    const wchar_t* evictEventName = overrideEvict.empty() ? kRuntimeEvictEventName : overrideEvict.c_str();
    HANDLE hEv = OpenEventW(SYNCHRONIZE, FALSE, evictEventName);
    if (hEv) {
        const bool signaled = (WaitForSingleObject(hEv, 0) == WAIT_OBJECT_0);
        CloseHandle(hEv);
        if (signaled) {
            return true;
        }
    }

    // 2. Per-runtime permanent retirement checks (readable from AppContainers where Local\ maps
    //    to \AppContainerNamedObjects\<PackageSid>\ and never sees desktop events):
    //    (a) <moduleDir>\.keykey_evicted marker written on retirement;
    //    (b) module leaf directory itself is a KeyKeyWin-PendingDelete-* quarantine folder.
    if (moduleHandle != nullptr) {
        std::wstring modPath = GetModuleFilePathDynamic(moduleHandle);
        if (!modPath.empty()) {
            std::wstring modDir = ParentDirW(modPath);
            if (!modDir.empty()) {
                if (FileExistsW(JoinPathW(modDir, kRuntimeEvictedMarkerFileName))) {
                    return true;
                }
                size_t slash = modDir.find_last_of(L"\\/");
                std::wstring leafDir = (slash != std::wstring::npos) ? modDir.substr(slash + 1) : modDir;
                for (wchar_t& ch : leafDir) {
                    if (ch >= L'A' && ch <= L'Z') {
                        ch = static_cast<wchar_t>(ch - L'A' + L'a');
                    }
                }
                if (leafDir.rfind(L"keykeywin-pendingdelete-", 0) == 0) {
                    return true;
                }
            }
        }
    }

    // 3. Transient active hot-swap/uninstall marker in %APPDATA%\KeyKey (bounded to 30s so a crashed
    //    installer can never wedge warm caching permanently).
    std::wstring probeUserDir = ResolveExistingUserDirReadOnly();
    if (!probeUserDir.empty() && IsFreshEvictMarkerFile(JoinPathW(probeUserDir, kEvictActiveMarkerFileName))) {
        return true;
    }

    return false;
}

bool KeyKeyEngineRuntime::IsDataDirectoryHealthy(const std::wstring& dirPath) {
    return !dirPath.empty() && !IsRuntimeDirEvicted(dirPath) && HasLexiconAtDir(dirPath);
}

void KeyKeyEngineRuntime::EvictSharedInstance() {
    auto& cache = GetSharedRuntimeCache();
    std::shared_ptr<KeyKeyEngineRuntime> evicted;
    {
        std::lock_guard<std::mutex> guard(cache.mutex);
        evicted = std::move(cache.warmInstance);
        cache.cachedModule = nullptr;
        cache.cachedDataDir.clear();
        cache.cachedUserDir.clear();
    }
    evicted.reset();
}

std::shared_ptr<KeyKeyEngineRuntime> KeyKeyEngineRuntime::SharedInstance(HMODULE moduleHandle) {
    auto& cache = GetSharedRuntimeCache();
    std::shared_ptr<KeyKeyEngineRuntime> evictedOnSignal;
    std::shared_ptr<KeyKeyEngineRuntime> evictedOnReplace;
    std::shared_ptr<KeyKeyEngineRuntime> result;
    {
        std::lock_guard<std::mutex> guard(cache.mutex);

        const bool evictSignaled = IsEvictionSignaled(moduleHandle);
        if (evictSignaled) {
            evictedOnSignal = std::move(cache.warmInstance);
            cache.cachedModule = nullptr;
            cache.cachedDataDir.clear();
            cache.cachedUserDir.clear();
        }

        const std::wstring envDataDir = GetEnvVarW(L"KEYKEYWIN_DATA_DIR");
        const std::wstring envUserDir = GetEnvVarW(L"KEYKEYWIN_USER_DIR");
        const bool useDefaultCache = envDataDir.empty() && envUserDir.empty();

        std::wstring dataDir;
        std::wstring userDir;
        if (useDefaultCache &&
            cache.cachedModule == moduleHandle &&
            !cache.cachedDataDir.empty() &&
            !cache.cachedUserDir.empty()) {
            dataDir = cache.cachedDataDir;
            userDir = cache.cachedUserDir;
        } else {
            dataDir = envDataDir.empty() ? ResolveDefaultDataDirectory(moduleHandle) : envDataDir;
            userDir = envUserDir.empty() ? ResolveDefaultUserDirectory(true) : ResolveDefaultUserDirectory(false);
        }

        if (cache.warmInstance &&
            cache.warmInstance->isInitialized() &&
            cache.warmInstance->dataDirectory() == dataDir &&
            cache.warmInstance->userDirectory() == userDir) {
            result = cache.warmInstance;
        } else {
            auto sp = std::make_shared<KeyKeyEngineRuntime>(dataDir, userDir, "", false);
            const bool isFallbackTempUserDir = envUserDir.empty() && IsEmergencyTempFallbackUserDir(userDir);
            if (sp && sp->isInitialized() && !evictSignaled && !isFallbackTempUserDir) {
                evictedOnReplace = std::move(cache.warmInstance);
                cache.warmInstance = sp;
                if (useDefaultCache && !dataDir.empty() && !userDir.empty()) {
                    cache.cachedModule = moduleHandle;
                    cache.cachedDataDir = dataDir;
                    cache.cachedUserDir = userDir;
                }
            } else {
                evictedOnReplace = std::move(cache.warmInstance);
                cache.cachedModule = nullptr;
                cache.cachedDataDir.clear();
                cache.cachedUserDir.clear();
            }
            result = std::move(sp);
        }
    }
    evictedOnReplace.reset();
    evictedOnSignal.reset();
    return result;
}

// ---------------------------------------------------------------------------
// KeyKeyEngineRuntime Instance
// ---------------------------------------------------------------------------

KeyKeyEngineRuntime::KeyKeyEngineRuntime(const std::wstring& dataDir,
                                         const std::wstring& userDir,
                                         const std::string& localeOverride,
                                         bool applyAppContainerAcl)
    : m_locale(localeOverride.empty() ? DetectSystemLocale() : localeOverride)
    , m_dataDir(dataDir)
    , m_userDir(userDir) {
    if (applyAppContainerAcl && !m_userDir.empty()) {
        ConfigureUserDirectoryAppContainerAccess(m_userDir);
    }
    m_reloadEvent = CreateOrOpenConfigReloadEvent(true);
    m_lastReloadGenToken = ReadReloadGenToken(m_userDir);
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    m_initialized = initializeLocked();
}

KeyKeyEngineRuntime::~KeyKeyEngineRuntime() {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (m_rustRuntime) {
        kk_runtime_destroy(m_rustRuntime);
        m_rustRuntime = nullptr;
    }
    if (m_reloadEvent) {
        CloseHandle(m_reloadEvent);
        m_reloadEvent = nullptr;
    }
}

bool KeyKeyEngineRuntime::initializeLocked() {
    std::string dataUtf8 = WideToUtf8(m_dataDir);
    std::string userUtf8 = WideToUtf8(m_userDir);
    KkBytes errBytes = {};
    m_rustRuntime = kk_runtime_create(
        reinterpret_cast<const uint8_t*>(dataUtf8.data()), dataUtf8.size(),
        reinterpret_cast<const uint8_t*>(userUtf8.data()), userUtf8.size(),
        reinterpret_cast<const uint8_t*>(m_locale.data()), m_locale.size(),
        &errBytes);
    if (!m_rustRuntime) {
        m_lastError = ConsumeBytesToString(errBytes);
        return false;
    }
    kk_bytes_free(errBytes);
    m_databaseVersion = ConsumeBytesToString(kk_runtime_database_version(m_rustRuntime));
    refreshAppearanceLocked();
    m_symbolCategoriesLoaded = false;
    m_symbolCategories.clear();
    return true;
}

void KeyKeyEngineRuntime::refreshAppearanceLocked() {
    if (!m_rustRuntime) return;
    WireReader r(kk_runtime_get_appearance(m_rustRuntime));
    KeyKeyAppearanceSettings app;
    uint32_t fontSize = 14;
    if (r.readBool(app.horizontalCandidatePanel) &&
        r.readString(app.themeMode) &&
        r.readU32(fontSize) &&
        r.readBool(app.showNotifyWindow) &&
        r.readBool(app.ignoreShiftToggle) &&
        r.readBool(app.capsLockAlphanumeric) &&
        r.readString(app.initialInputMode) &&
        r.readString(app.chineseConverterToggleKey) &&
        r.readString(app.uiLanguage)) {
        bool ctrlBs = true;
        if (r.readBool(ctrlBs)) {
            app.toggleInputMethodWithCtrlBackslash = ctrlBs;
        }
        std::string repKey;
        if (r.readString(repKey)) {
            app.repeatLastCommitTextKey = std::move(repKey);
        }
        std::string oneKey;
        if (r.readString(oneKey)) {
            app.oneKeyTrigger = std::move(oneKey);
        }
        bool playBeep = true;
        if (r.readBool(playBeep)) {
            app.playSoundOnTypingError = playBeep;
        }
        bool showBar = true;
        if (r.readBool(showBar)) {
            app.showFloatingBar = showBar;
        }
        bool miniBar = false;
        if (r.readBool(miniBar)) {
            app.floatingBarMiniMode = miniBar;
        }
        int32_t barX = -1;
        int32_t barY = -1;
        if (r.readI32(barX) && r.readI32(barY)) {
            app.floatingBarPosX = barX;
            app.floatingBarPosY = barY;
        }
        bool transpBar = false;
        if (r.readBool(transpBar)) {
            app.transparentStatusBar = transpBar;
        }
        bool floatBuf = false;
        if (r.readBool(floatBuf)) {
            app.useFloatingInputBuffer = floatBuf;
        }
        bool kbdFollow = true;
        if (r.readBool(kbdFollow)) {
            app.keyboardFollowCursor = kbdFollow;
        }
        std::string hlColor, bgColor, txtColor;
        if (r.readString(hlColor)) app.highlightColor = std::move(hlColor);
        if (r.readString(bgColor)) app.backgroundColor = std::move(bgColor);
        if (r.readString(txtColor)) app.textColor = std::move(txtColor);
        int32_t lastSymPage = 0;
        if (r.readI32(lastSymPage)) {
            app.lastSymbolTablePage = (lastSymPage > 0) ? lastSymPage : 0;
        }
        app.candidateFontSize = static_cast<int>(fontSize);
        if (!app.uiLanguage.empty()) {
            m_locale = app.uiLanguage;
        }
        m_appearance = std::move(app);
    }
}

void KeyKeyEngineRuntime::loadSymbolCategoriesLocked() {
    if (!m_rustRuntime) return;
    WireReader r(kk_runtime_symbol_categories(m_rustRuntime));
    uint32_t catCount = 0;
    if (r.readU32(catCount)) {
        std::vector<KeyKeySymbolCategory> cats;
        cats.reserve(catCount);
        for (uint32_t i = 0; i < catCount; ++i) {
            KeyKeySymbolCategory cat;
            uint32_t itemCount = 0;
            if (!r.readWide(cat.name) || !r.readBool(cat.isButtonList) || !r.readU32(itemCount)) {
                break;
            }
            cat.items.reserve(itemCount);
            cat.itemLabels.reserve(itemCount);
            for (uint32_t j = 0; j < itemCount; ++j) {
                std::wstring item;
                std::wstring label;
                if (!r.readWide(item) || !r.readWide(label)) break;
                cat.items.push_back(std::move(item));
                cat.itemLabels.push_back(std::move(label));
            }
            cats.push_back(std::move(cat));
        }
        m_symbolCategories = std::move(cats);
    }
}

bool KeyKeyEngineRuntime::isInitialized() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_initialized;
}

std::string KeyKeyEngineRuntime::lastError() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_lastError;
}

std::string KeyKeyEngineRuntime::locale() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_locale;
}

std::wstring KeyKeyEngineRuntime::dataDirectory() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_dataDir;
}

std::wstring KeyKeyEngineRuntime::userDirectory() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_userDir;
}

std::string KeyKeyEngineRuntime::databaseVersion() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_databaseVersion;
}

bool KeyKeyEngineRuntime::isMemoryMappedLexiconActive() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_rustRuntime && kk_runtime_is_mmap_active(m_rustRuntime) != 0;
}

size_t KeyKeyEngineRuntime::unigramCount() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_rustRuntime ? static_cast<size_t>(kk_runtime_unigram_count(m_rustRuntime)) : 0;
}

size_t KeyKeyEngineRuntime::bigramCount() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_rustRuntime ? static_cast<size_t>(kk_runtime_bigram_count(m_rustRuntime)) : 0;
}

void KeyKeyEngineRuntime::checkAndReloadConfigIfNeeded(bool force) {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_rustRuntime) return;
    bool signaled = false;
    if (m_reloadEvent && WaitForSingleObject(m_reloadEvent, 0) == WAIT_OBJECT_0) {
        ResetEvent(m_reloadEvent);
        signaled = true;
    }
    const std::string curGenToken = ReadReloadGenToken(m_userDir);
    if (!curGenToken.empty() && curGenToken != m_lastReloadGenToken) {
        m_lastReloadGenToken = curGenToken;
        signaled = true;
    }
    if (kk_runtime_check_reload(m_rustRuntime, force ? 1 : 0, signaled ? 1 : 0) != 0) {
        refreshAppearanceLocked();
        m_symbolCategoriesLoaded = false;
        m_symbolCategories.clear();
    }
}

void KeyKeyEngineRuntime::checkConfigStampsNow() {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_rustRuntime) return;
    bool signaled = false;
    if (m_reloadEvent && WaitForSingleObject(m_reloadEvent, 0) == WAIT_OBJECT_0) {
        ResetEvent(m_reloadEvent);
        signaled = true;
    }
    const std::string curGenToken = ReadReloadGenToken(m_userDir);
    if (!curGenToken.empty() && curGenToken != m_lastReloadGenToken) {
        m_lastReloadGenToken = curGenToken;
        signaled = true;
    }
    if (kk_runtime_check_reload(m_rustRuntime, 2, signaled ? 1 : 0) != 0) {
        refreshAppearanceLocked();
        m_symbolCategoriesLoaded = false;
        m_symbolCategories.clear();
    }
}

KeyKeyAppearanceSettings KeyKeyEngineRuntime::appearanceSettings() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_appearance;
}

std::vector<KeyKeyInputMethodInfo> KeyKeyEngineRuntime::availableInputMethods() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    std::vector<KeyKeyInputMethodInfo> out;
    if (!m_rustRuntime) return out;
    WireReader r(kk_runtime_available_ims(m_rustRuntime));
    uint32_t count = 0;
    if (!r.readU32(count)) return out;
    out.reserve(count);
    for (uint32_t i = 0; i < count; ++i) {
        KeyKeyInputMethodInfo info;
        if (!r.readString(info.identifier) || !r.readWide(info.localizedName) || !r.readBool(info.suppressed)) {
            break;
        }
        out.push_back(std::move(info));
    }
    return out;
}

std::string KeyKeyEngineRuntime::primaryInputMethod() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_rustRuntime) return "";
    return ConsumeBytesToString(kk_runtime_primary_im(m_rustRuntime));
}

std::wstring KeyKeyEngineRuntime::primaryInputMethodLocalizedName() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_rustRuntime) return L"KeyKey";
    return Utf8ToWide(ConsumeBytesToString(kk_runtime_primary_im_localized(m_rustRuntime)));
}

bool KeyKeyEngineRuntime::setPrimaryInputMethod(const std::string& identifier) {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_rustRuntime || identifier.empty()) return false;
    return kk_runtime_set_primary_im(m_rustRuntime,
                                     reinterpret_cast<const uint8_t*>(identifier.data()),
                                     identifier.size()) != 0;
}

std::string KeyKeyEngineRuntime::cycleNextInputMethod() {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_rustRuntime) return "";
    return ConsumeBytesToString(kk_runtime_cycle_next_im(m_rustRuntime));
}

bool KeyKeyEngineRuntime::isSimplifiedChineseEnabled() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_rustRuntime && kk_runtime_is_sc_enabled(m_rustRuntime) != 0;
}

bool KeyKeyEngineRuntime::toggleSimplifiedChinese() {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_rustRuntime && kk_runtime_toggle_sc(m_rustRuntime) != 0;
}

bool KeyKeyEngineRuntime::setSimplifiedChineseEnabled(bool enabled) {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    return m_rustRuntime && kk_runtime_set_sc_enabled(m_rustRuntime, enabled ? 1 : 0) != 0;
}

std::string KeyKeyEngineRuntime::activeReverseLookup() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_rustRuntime) return "";
    return ConsumeBytesToString(kk_runtime_active_reverse_lookup(m_rustRuntime));
}

bool KeyKeyEngineRuntime::setReverseLookup(const std::string& identifier) {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_rustRuntime) return false;
    return kk_runtime_set_reverse_lookup(m_rustRuntime,
                                         reinterpret_cast<const uint8_t*>(identifier.data()),
                                         identifier.size()) != 0;
}

std::vector<KeyKeySymbolCategory> KeyKeyEngineRuntime::symbolCategories() const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_symbolCategoriesLoaded) {
        const_cast<KeyKeyEngineRuntime*>(this)->loadSymbolCategoriesLocked();
        m_symbolCategoriesLoaded = true;
    }
    return m_symbolCategories;
}

std::wstring KeyKeyEngineRuntime::convertOutputFilters(const std::wstring& input) const {
    std::lock_guard<std::recursive_mutex> lock(m_mutex);
    if (!m_rustRuntime || input.empty()) return input;
    std::string utf8 = WideToUtf8(input);
    std::string out = ConsumeBytesToString(kk_runtime_convert_output_filters(
        m_rustRuntime,
        reinterpret_cast<const uint8_t*>(utf8.data()),
        utf8.size()));
    return Utf8ToWide(out);
}

std::unique_ptr<KeyKeyEngineSession> KeyKeyEngineRuntime::createSession() {
    return std::make_unique<KeyKeyEngineSession>(this);
}

// ---------------------------------------------------------------------------
// KeyKeyEngineSession
// ---------------------------------------------------------------------------

KeyKeyEngineSession::KeyKeyEngineSession(KeyKeyEngineRuntime* runtime)
    : m_runtime(runtime) {
    if (m_runtime) {
        std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
        if (m_runtime->m_rustRuntime) {
            m_rustSession = kk_session_create();
            m_alphanumericMode = (m_runtime->m_appearance.initialInputMode == "English");
        }
    }
}

KeyKeyEngineSession::~KeyKeyEngineSession() {
    deactivate();
    if (m_runtime) {
        std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
        kk_session_destroy(m_rustSession);
        m_rustSession = nullptr;
    }
}

void KeyKeyEngineSession::activate() {
    if (!m_runtime) return;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    if (!m_rustSession || !m_runtime->m_rustRuntime || m_activated) return;
    m_runtime->checkAndReloadConfigIfNeeded(false);
    kk_session_activate(m_rustSession, m_runtime->m_rustRuntime);
    m_activated = true;
}

void KeyKeyEngineSession::deactivate() {
    if (!m_runtime) return;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    if (!m_rustSession || !m_runtime->m_rustRuntime || !m_activated) return;
    kk_session_deactivate(m_rustSession, m_runtime->m_rustRuntime);
    m_activated = false;
}

void KeyKeyEngineSession::clearComposition() {
    if (!m_runtime) return;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    if (m_rustSession) {
        kk_session_clear(m_rustSession);
    }
    m_shiftTapPending = false;
}

void KeyKeyEngineSession::cancelPendingShiftTap() {
    if (!m_runtime) {
        m_shiftTapPending = false;
        return;
    }
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    m_shiftTapPending = false;
}

bool KeyKeyEngineSession::isAlphanumericMode() const {
    if (m_runtime) {
        std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
        if (m_runtime->m_appearance.capsLockAlphanumeric) {
            return (GetKeyState(VK_CAPITAL) & 0x0001) != 0;
        }
    }
    return m_alphanumericMode;
}

void KeyKeyEngineSession::setAlphanumericMode(bool alphanumeric) {
    if (m_runtime) {
        std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
        if (m_runtime->m_appearance.capsLockAlphanumeric) {
            return;
        }
    }
    m_alphanumericMode = alphanumeric;
}

bool KeyKeyEngineSession::isFullWidthMode() const {
    return m_fullWidthMode;
}

void KeyKeyEngineSession::setFullWidthMode(bool fullWidth) {
    m_fullWidthMode = fullWidth;
}

bool KeyKeyEngineSession::isComposing() const {
    if (!m_runtime) return false;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    return m_rustSession && kk_session_is_composing(m_rustSession) != 0;
}

bool KeyKeyEngineSession::isCandidateVisible() const {
    if (!m_runtime) return false;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    return m_rustSession && kk_session_is_candidate_visible(m_rustSession) != 0;
}

std::wstring KeyKeyEngineSession::toFullWidthAscii(char c) const {
    if (c == ' ') return L"\u3000";
    if (c >= 0x21 && c <= 0x7E) {
        return std::wstring(1, static_cast<wchar_t>(0xFF00 + (c - 0x20)));
    }
    return std::wstring(1, static_cast<wchar_t>(static_cast<unsigned char>(c)));
}

bool KeyKeyEngineSession::shouldPassThroughWhenIdle(UINT vk, bool ctrl, bool alt, bool win, bool shift) const {
    if (win) return true;
    if (vk >= VK_F1 && vk <= VK_F24) return true;
    if (vk == VK_TAB || vk == VK_RETURN || vk == VK_BACK || vk == VK_ESCAPE ||
        vk == VK_DELETE || vk == VK_INSERT || vk == VK_HOME || vk == VK_END ||
        vk == VK_LEFT || vk == VK_RIGHT || vk == VK_UP || vk == VK_DOWN ||
        vk == VK_PRIOR || vk == VK_NEXT) {
        return true;
    }
    if (ctrl && !alt && vk == VK_SPACE) return true;
    if (alt && !ctrl) return true;
    if (ctrl && !alt) {
        if (vk == VK_OEM_5) {
            return !(m_runtime && m_runtime->m_appearance.toggleInputMethodWithCtrlBackslash);
        }
        if (vk == '0' || vk == '1' || vk == '9') return false;
        // Only claim Ctrl+? when the configured punctuation mode handles it.
        if (vk == VK_OEM_2 && shift && !isAlphanumericMode() &&
            m_runtime && m_runtime->m_appearance.oneKeyTrigger == "msctrl") {
            return false;
        }
        if (!isAlphanumericMode() &&
            (vk == VK_OEM_COMMA || vk == VK_OEM_PERIOD || vk == VK_OEM_1 ||
             vk == VK_OEM_7 || vk == VK_OEM_4 || vk == VK_OEM_6)) {
            return false;
        }
        return true;
    }
    if (!ctrl && !alt && !shift && vk == VK_SPACE && !m_fullWidthMode) return true;
    return false;
}

namespace {

const wchar_t* LocalizedToastText(const std::string& uiLang,
                                  const wchar_t* zhHk,
                                  const wchar_t* zhCn,
                                  const wchar_t* en) {
    if (KeyKeyEngineRuntime::IsEnglishUiLocaleTag(uiLang)) {
        return en;
    }
    if (KeyKeyEngineRuntime::IsSimplifiedChineseUiLocaleTag(uiLang)) {
        return zhCn;
    }
    return zhHk;
}

} // namespace

KeyKeyStepResult KeyKeyEngineSession::toggleAlphanumericModeWithToast() {
    KeyKeyStepResult res;
    if (!m_runtime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    if (m_runtime->m_appearance.capsLockAlphanumeric) {
        return res;
    }
    m_shiftTapPending = false;
    if (m_rustSession && m_runtime->m_rustRuntime && isComposing()) {
        std::string residue = ConsumeBytesToString(kk_session_residue_text(m_rustSession, m_runtime->m_rustRuntime));
        if (!residue.empty()) {
            res.committedText = KeyKeyEngineRuntime::Utf8ToWide(residue);
        }
        kk_session_clear(m_rustSession);
    }
    m_alphanumericMode = !m_alphanumericMode;
    res.handled = true;
    res.stateChanged = true;
    if (m_runtime->m_appearance.showNotifyWindow) {
        const std::string& lang = m_runtime->m_appearance.uiLanguage;
        res.statusToastTitle.clear();
        if (m_alphanumericMode) {
            res.statusToastBody = m_fullWidthMode
                ? LocalizedToastText(lang, L"英文（全形）", L"英文（全角）", L"English (Full-Width)")
                : LocalizedToastText(lang, L"英文", L"英文", L"English");
        } else {
            res.statusToastBody = m_fullWidthMode
                ? LocalizedToastText(lang, L"中文（全形）", L"中文（全角）", L"Chinese (Full-Width)")
                : LocalizedToastText(lang, L"中文", L"中文", L"Chinese");
        }
    }
    return res;
}

KeyKeyStepResult KeyKeyEngineSession::toggleFullWidthModeWithToast() {
    KeyKeyStepResult res;
    if (!m_runtime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    m_shiftTapPending = false;
    if (m_rustSession && m_runtime->m_rustRuntime) {
        res = populateSnapshotLocked(true);
    }
    m_fullWidthMode = !m_fullWidthMode;
    res.handled = true;
    res.stateChanged = true;
    if (m_runtime->m_appearance.showNotifyWindow) {
        const std::string& lang = m_runtime->m_appearance.uiLanguage;
        res.statusToastTitle.clear();
        res.statusToastBody = m_fullWidthMode
            ? LocalizedToastText(lang, L"全形", L"全角", L"Full-Width")
            : LocalizedToastText(lang, L"半形", L"半角", L"Half-Width");
    }
    return res;
}

KeyKeyStepResult KeyKeyEngineSession::toggleSimplifiedChineseWithToast() {
    KeyKeyStepResult res;
    if (!m_runtime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    m_shiftTapPending = false;
    if (m_rustSession && m_runtime->m_rustRuntime) {
        res = populateSnapshotLocked(true);
    }
    bool enabled = m_runtime->toggleSimplifiedChinese();
    res.handled = true;
    res.stateChanged = true;
    if (m_runtime->m_appearance.showNotifyWindow) {
        const std::string& lang = m_runtime->m_appearance.uiLanguage;
        res.statusToastTitle.clear();
        res.statusToastBody = enabled
            ? LocalizedToastText(lang, L"簡體中文", L"简体中文", L"Simplified Chinese")
            : LocalizedToastText(lang, L"繁體中文", L"繁体中文", L"Traditional Chinese");
    }
    return res;
}

KeyKeyStepResult KeyKeyEngineSession::cycleInputMethodWithToast() {
    KeyKeyStepResult res;
    if (!m_runtime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    m_shiftTapPending = false;
    if (m_rustSession && m_runtime->m_rustRuntime && isComposing()) {
        std::string residue = ConsumeBytesToString(kk_session_residue_text(m_rustSession, m_runtime->m_rustRuntime));
        if (!residue.empty()) {
            res.committedText = KeyKeyEngineRuntime::Utf8ToWide(residue);
        }
        kk_session_clear(m_rustSession);
    }
    m_runtime->cycleNextInputMethod();
    m_alphanumericMode = false;
    res.handled = true;
    res.stateChanged = true;
    if (m_runtime->m_appearance.showNotifyWindow) {
        res.statusToastTitle.clear();
        res.statusToastBody = m_runtime->primaryInputMethodLocalizedName();
    }
    return res;
}

KeyKeyStepResult KeyKeyEngineSession::selectInputMethodWithToast(const std::string& identifier) {
    KeyKeyStepResult res;
    if (!m_runtime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    m_shiftTapPending = false;
    if (m_rustSession && m_runtime->m_rustRuntime && isComposing()) {
        std::string residue = ConsumeBytesToString(kk_session_residue_text(m_rustSession, m_runtime->m_rustRuntime));
        if (!residue.empty()) {
            res.committedText = KeyKeyEngineRuntime::Utf8ToWide(residue);
        }
        kk_session_clear(m_rustSession);
    }
    if (!m_runtime->setPrimaryInputMethod(identifier)) {
        return res;
    }
    m_alphanumericMode = false;
    res.handled = true;
    res.stateChanged = true;
    if (m_runtime->m_appearance.showNotifyWindow) {
        res.statusToastTitle.clear();
        res.statusToastBody = m_runtime->primaryInputMethodLocalizedName();
    }
    return res;
}

KeyKeyStepResult KeyKeyEngineSession::handleVirtualKey(UINT vk,
                                                       UINT /*scanCode*/,
                                                       const BYTE keyState[256],
                                                       bool isKeyUp,
                                                       bool testOnly) {
    KeyKeyStepResult res;
    if (!m_runtime || !m_rustSession || !m_runtime->m_rustRuntime) return res;

    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    if (!m_activated) activate();

    const bool shiftDown = (keyState[VK_SHIFT] & 0x80) != 0;
    const bool ctrlDown = (keyState[VK_CONTROL] & 0x80) != 0;
    const bool altDown = (keyState[VK_MENU] & 0x80) != 0;
    const bool winDown = ((keyState[VK_LWIN] & 0x80) != 0) || ((keyState[VK_RWIN] & 0x80) != 0);
    const bool mouseDown = ((keyState[VK_LBUTTON] | keyState[VK_RBUTTON] | keyState[VK_MBUTTON] |
                             keyState[VK_XBUTTON1] | keyState[VK_XBUTTON2]) & 0x80) != 0;
    const bool capsLockOn = (keyState[VK_CAPITAL] & 0x01) != 0;
    const bool isShiftKey = (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT);

    if (isShiftKey) {
        const auto& cfg = m_runtime->m_appearance;
        if (cfg.ignoreShiftToggle || cfg.capsLockAlphanumeric) {
            m_shiftTapPending = false;
            return res;
        }
        if (!isKeyUp) {
            if (!ctrlDown && !altDown && !winDown && !mouseDown) {
                if (!m_shiftTapPending) {
                    m_shiftTapPending = true;
                    m_shiftDownTick = GetTickCount64();
                }
            } else {
                m_shiftTapPending = false;
            }
            return res;
        } else {
            if (m_shiftTapPending && !ctrlDown && !altDown && !winDown && !mouseDown &&
                (GetTickCount64() - m_shiftDownTick) < kShiftTapTimeoutMs) {
                if (testOnly) {
                    res.handled = true;
                    return res;
                }
                m_shiftTapPending = false;
                return toggleAlphanumericModeWithToast();
            }
            m_shiftTapPending = false;
            return res;
        }
    }

    if (!isKeyUp) m_shiftTapPending = false;
    if (isKeyUp) return res;

    const bool composingOrCand = isComposing() || isCandidateVisible();

    if (vk == VK_CAPITAL) {
        if (m_runtime->m_appearance.capsLockAlphanumeric && !testOnly) {
            if (composingOrCand) {
                std::string residue = ConsumeBytesToString(
                    kk_session_residue_text(m_rustSession, m_runtime->m_rustRuntime));
                if (!residue.empty()) {
                    res.committedText = KeyKeyEngineRuntime::Utf8ToWide(residue);
                }
                kk_session_clear(m_rustSession);
            }
            res.stateChanged = true;
        }
        return res;
    }
    if (vk == VK_LWIN || vk == VK_RWIN || vk == VK_CONTROL || vk == VK_MENU) {
        return res;
    }

    // Shift+Space: Full-width / Half-width toggle (ignored mid-composition to avoid breaking input flow).
    if (vk == VK_SPACE && shiftDown && !ctrlDown && !altDown && !winDown) {
        if (composingOrCand) {
            res = snapshotState();
            res.handled = true;
            res.stateChanged = false;
            return res;
        }
        if (testOnly) {
            res.handled = true;
            return res;
        }
        return toggleFullWidthModeWithToast();
    }

    if (!composingOrCand) {
        m_runtime->checkAndReloadConfigIfNeeded(false);
    }

    // Ctrl+\ : cycle input method (when ToggleInputMethodWithControlBackslash is enabled).
    if (vk == VK_OEM_5 && ctrlDown && !altDown && !winDown) {
        if (!m_runtime->m_appearance.toggleInputMethodWithCtrlBackslash) {
            return res;
        }
        if (testOnly) {
            res.handled = true;
            return res;
        }
        return cycleInputMethodWithToast();
    }

    // Ctrl+Alt+, : open 46-key QWERTY punctuation keyboard (`BIKeyboardForm`).
    if (vk == VK_OEM_COMMA && ctrlDown && altDown && !winDown) {
        if (testOnly) {
            res.handled = true;
            return res;
        }
        res = populateSnapshotLocked(true);
        res.handled = true;
        res.openPunctuationKeyboard = true;
        return res;
    }

    // Ctrl+Alt+. : toggle persistent Symbol Table window (`BISymbolForm`).
    if (vk == VK_OEM_PERIOD && ctrlDown && altDown && !winDown) {
        if (testOnly) {
            res.handled = true;
            return res;
        }
        res = populateSnapshotLocked(true);
        res.handled = true;
        res.openSymbolWindow = true;
        return res;
    }

    // Ctrl+Alt+<toggleKey> (default 'S'): toggle Simplified Chinese output.
    if (ctrlDown && altDown && !winDown && !m_runtime->m_appearance.chineseConverterToggleKey.empty()) {
        char target = static_cast<char>(std::toupper(static_cast<unsigned char>(m_runtime->m_appearance.chineseConverterToggleKey[0])));
        if (vk == static_cast<UINT>(target)) {
            if (testOnly) {
                res.handled = true;
                return res;
            }
            return toggleSimplifiedChineseWithToast();
        }
    }

    // Ctrl+Alt+<repeatKey> (default 'G'): repeat last committed text when idle.
    if (ctrlDown && altDown && !winDown && !m_runtime->m_appearance.repeatLastCommitTextKey.empty()) {
        char target = static_cast<char>(std::toupper(static_cast<unsigned char>(m_runtime->m_appearance.repeatLastCommitTextKey[0])));
        if (vk == static_cast<UINT>(target)) {
            if (!composingOrCand) {
                if (testOnly) {
                    res.handled = true;
                    return res;
                }
                return repeatLastCommittedText();
            }
        }
    }

    const bool effectiveAlpha = m_runtime->m_appearance.capsLockAlphanumeric
        ? capsLockOn
        : m_alphanumericMode;

    if (effectiveAlpha && !composingOrCand) {
        if (m_fullWidthMode && !ctrlDown && !altDown && !winDown) {
            if (vk == VK_SPACE) {
                res.handled = true;
                if (!testOnly) res.committedText = L"\u3000";
                return res;
            }
            char ch = 0;
            bool effCaps = m_runtime->m_appearance.capsLockAlphanumeric ? false : capsLockOn;
            if (KeyKeyEngineRuntime::PrintableAsciiFromVirtualKey(vk, shiftDown, effCaps, ch)) {
                res.handled = true;
                if (!testOnly) res.committedText = toFullWidthAscii(ch);
                return res;
            }
        } else if (m_runtime->m_appearance.capsLockAlphanumeric && capsLockOn && !ctrlDown && !altDown && !winDown) {
            if (vk >= 'A' && vk <= 'Z') {
                res.handled = true;
                if (!testOnly) {
                    char ch = static_cast<char>(shiftDown ? vk : (vk - 'A' + 'a'));
                    res.committedText = std::wstring(1, static_cast<wchar_t>(ch));
                }
                return res;
            }
        }
        return res;
    }

    if (!composingOrCand && shouldPassThroughWhenIdle(vk, ctrlDown, altDown, winDown, shiftDown)) {
        return res;
    }

    if (!composingOrCand && vk == VK_SPACE && !shiftDown && !ctrlDown && !altDown && m_fullWidthMode) {
        res.handled = true;
        if (!testOnly) res.committedText = L"\u3000";
        return res;
    }

    unsigned int ovModifiers = 0;
    if (shiftDown) ovModifiers |= OVKeyMask::Shift;
    if (ctrlDown)  ovModifiers |= OVKeyMask::Ctrl;
    if (altDown)   ovModifiers |= OVKeyMask::Alt;
    if (capsLockOn && !m_runtime->m_appearance.capsLockAlphanumeric) ovModifiers |= OVKeyMask::CapsLock;
    if (vk >= VK_NUMPAD0 && vk <= VK_DIVIDE) ovModifiers |= OVKeyMask::NumLock;

    unsigned int ovKeyCode = 0;
    switch (vk) {
        case VK_SPACE:  ovKeyCode = OVKeyCode::Space; break;
        case VK_RETURN: ovKeyCode = OVKeyCode::Return; break;
        case VK_BACK:   ovKeyCode = OVKeyCode::Backspace; break;
        case VK_ESCAPE: ovKeyCode = OVKeyCode::Esc; break;
        case VK_TAB:    ovKeyCode = OVKeyCode::Tab; break;
        case VK_DELETE: ovKeyCode = OVKeyCode::Delete; break;
        case VK_HOME:   ovKeyCode = OVKeyCode::Home; break;
        case VK_END:    ovKeyCode = OVKeyCode::End; break;
        case VK_LEFT:   ovKeyCode = OVKeyCode::Left; break;
        case VK_RIGHT:  ovKeyCode = OVKeyCode::Right; break;
        case VK_UP:     ovKeyCode = OVKeyCode::Up; break;
        case VK_DOWN:   ovKeyCode = OVKeyCode::Down; break;
        case VK_PRIOR:  ovKeyCode = OVKeyCode::PageUp; break;
        case VK_NEXT:   ovKeyCode = OVKeyCode::PageDown; break;
        default: {
            char printable = 0;
            if (KeyKeyEngineRuntime::PrintableAsciiFromVirtualKey(vk, shiftDown, capsLockOn, printable)) {
                ovKeyCode = static_cast<unsigned int>(static_cast<unsigned char>(printable));
            } else {
                return res;
            }
            break;
        }
    }

    if (testOnly) {
        res.handled = true;
        return res;
    }

    return handleOVKey(ovKeyCode, ovModifiers);
}

KeyKeyStepResult KeyKeyEngineSession::handleOVKey(unsigned int keyCode,
                                                  unsigned int ovModifiers,
                                                  const std::string& directText) {
    KeyKeyStepResult res;
    if (!m_runtime || !m_rustSession || !m_runtime->m_rustRuntime) return res;

    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    if (!m_activated) activate();

    unsigned int mods = ovModifiers;
    if (!directText.empty()) {
        mods |= OVKeyMask::DirectText;
    }

    res = DecodeStepSnapshot(kk_session_handle_key(
        m_rustSession,
        m_runtime->m_rustRuntime,
        keyCode,
        mods,
        reinterpret_cast<const uint8_t*>(directText.data()),
        directText.size()));

    if (m_fullWidthMode && !res.committedText.empty()) {
        std::wstring converted;
        converted.reserve(res.committedText.size());
        for (wchar_t ch : res.committedText) {
            if (ch >= 0x20 && ch <= 0x7E) {
                converted += toFullWidthAscii(static_cast<char>(ch));
            } else {
                converted.push_back(ch);
            }
        }
        res.committedText = std::move(converted);
    }
    return res;
}

KeyKeyStepResult KeyKeyEngineSession::highlightCandidateAtGlobalIndex(size_t globalIndex) {
    KeyKeyStepResult res;
    if (!m_runtime || !m_rustSession || !m_runtime->m_rustRuntime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    return DecodeStepSnapshot(kk_session_highlight_candidate(m_rustSession, m_runtime->m_rustRuntime, globalIndex));
}

KeyKeyStepResult KeyKeyEngineSession::selectCandidateAtPageIndex(size_t pageLocalIndex) {
    KeyKeyStepResult res;
    if (!m_runtime || !m_rustSession || !m_runtime->m_rustRuntime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    return DecodeStepSnapshot(kk_session_select_candidate(m_rustSession, m_runtime->m_rustRuntime, pageLocalIndex));
}

KeyKeyStepResult KeyKeyEngineSession::changeCandidatePage(bool nextPage) {
    KeyKeyStepResult res;
    if (!m_runtime || !m_rustSession || !m_runtime->m_rustRuntime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    return DecodeStepSnapshot(kk_session_change_page(m_rustSession, m_runtime->m_rustRuntime, nextPage ? 1 : 0));
}

KeyKeyStepResult KeyKeyEngineSession::cancelCandidates() {
    KeyKeyStepResult res;
    if (!m_runtime || !m_rustSession || !m_runtime->m_rustRuntime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    return DecodeStepSnapshot(kk_session_cancel_candidates(m_rustSession, m_runtime->m_rustRuntime));
}

KeyKeyStepResult KeyKeyEngineSession::commitDirectText(const std::wstring& text) {
    KeyKeyStepResult res;
    if (!m_runtime || !m_rustSession || !m_runtime->m_rustRuntime || text.empty()) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    std::string utf8 = KeyKeyEngineRuntime::WideToUtf8(text);
    return DecodeStepSnapshot(kk_session_commit_direct(
        m_rustSession,
        m_runtime->m_rustRuntime,
        reinterpret_cast<const uint8_t*>(utf8.data()),
        utf8.size()));
}

KeyKeyStepResult KeyKeyEngineSession::repeatLastCommittedText() {
    KeyKeyStepResult res;
    if (!m_runtime || !m_rustSession || !m_runtime->m_rustRuntime) return res;
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    if (!m_activated) activate();
    return DecodeStepSnapshot(kk_session_repeat_last_commit(m_rustSession, m_runtime->m_rustRuntime));
}

KeyKeyStepResult KeyKeyEngineSession::snapshotState() const {
    if (!m_runtime || !m_rustSession || !m_runtime->m_rustRuntime) return {};
    std::lock_guard<std::recursive_mutex> lock(m_runtime->m_mutex);
    return populateSnapshotLocked(false);
}

KeyKeyStepResult KeyKeyEngineSession::populateSnapshotLocked(bool handled) const {
    if (!m_rustSession || !m_runtime || !m_runtime->m_rustRuntime) return {};
    return DecodeStepSnapshot(kk_session_snapshot(m_rustSession, m_runtime->m_rustRuntime, handled ? 1 : 0));
}

} // namespace KeyKeyWin
