#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <aclapi.h>
#include <bcrypt.h>
#include <shlobj.h>
#include <sddl.h>
#include <array>
#include <cwctype>
#include <cstring>
#include <filesystem>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <system_error>
#include <vector>

namespace fs = std::filesystem;
using Bytes = std::span<const unsigned char>;
// Public Brotli decoder ABI, statically linked from the same NativeAOT runtime pack.
extern "C" int BrotliDecoderDecompress(size_t inputSize, const unsigned char* input,
    size_t* outputSize, unsigned char* output);

static void check(BOOL success)
{
    if (!success) throw std::system_error(GetLastError(), std::system_category());
}

static Bytes take(Bytes& data, size_t size)
{
    if (size > data.size()) throw std::runtime_error("Invalid archive length");
    auto head = data.first(size);
    data = data.subspan(size);
    return head;
}

static DWORD number(Bytes& data)
{
    DWORD value;
    std::memcpy(&value, take(data, sizeof(value)).data(), sizeof(value));
    return value;
}

static bool isHexDigitW(wchar_t c)
{
    return (c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f') || (c >= L'A' && c <= L'F');
}

static bool isPortableIdSuffix(std::wstring_view suffix)
{
    if (suffix.size() == 32)
    {
        for (wchar_t c : suffix)
        {
            if (!isHexDigitW(c)) return false;
        }
        return true;
    }
    if (suffix.size() == 38 && suffix.front() == L'{' && suffix.back() == L'}')
    {
        for (size_t i = 1; i + 1 < suffix.size(); ++i)
        {
            wchar_t c = suffix[i];
            bool expectDash = (i == 9 || i == 14 || i == 19 || i == 24);
            if (expectDash ? (c != L'-') : !isHexDigitW(c)) return false;
        }
        return true;
    }
    return false;
}

static std::wstring formatCompactGuid(const GUID& g)
{
    wchar_t buf[33]{};
    swprintf_s(buf, L"%08lx%04x%04x%02x%02x%02x%02x%02x%02x%02x%02x",
        g.Data1, g.Data2, g.Data3,
        g.Data4[0], g.Data4[1], g.Data4[2], g.Data4[3],
        g.Data4[4], g.Data4[5], g.Data4[6], g.Data4[7]);
    return std::wstring(buf, 32);
}

static bool deleteDirectoryNoReparse(const fs::path& dir, bool scheduleDelayOnFail)
{
    DWORD attrs = GetFileAttributesW(dir.c_str());
    if (attrs == INVALID_FILE_ATTRIBUTES)
        return GetLastError() == ERROR_FILE_NOT_FOUND || GetLastError() == ERROR_PATH_NOT_FOUND;
    if ((attrs & FILE_ATTRIBUTE_DIRECTORY) == 0 || (attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        return false;

    bool allRemoved = true;
    std::wstring pattern = (dir / L"*").wstring();
    WIN32_FIND_DATAW findData{};
    HANDLE find = FindFirstFileExW(pattern.c_str(), FindExInfoBasic, &findData, FindExSearchNameMatch, nullptr, 0);
    if (find != INVALID_HANDLE_VALUE)
    {
        do
        {
            std::wstring_view entryName(findData.cFileName);
            if (entryName == L"." || entryName == L"..") continue;
            fs::path child = dir / entryName;
            if ((findData.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                BOOL removed = (findData.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
                    ? RemoveDirectoryW(child.c_str())
                    : DeleteFileW(child.c_str());
                if (!removed) allRemoved = false;
                continue;
            }
            if ((findData.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
            {
                if (!deleteDirectoryNoReparse(child, scheduleDelayOnFail))
                    allRemoved = false;
            }
            else
            {
                if ((findData.dwFileAttributes & FILE_ATTRIBUTE_READONLY) != 0)
                    SetFileAttributesW(child.c_str(), FILE_ATTRIBUTE_NORMAL);
                if (!DeleteFileW(child.c_str()))
                {
                    allRemoved = false;
                    if (scheduleDelayOnFail)
                        MoveFileExW(child.c_str(), nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
                }
            }
        }
        while (FindNextFileW(find, &findData));
        FindClose(find);
    }

    if ((attrs & FILE_ATTRIBUTE_READONLY) != 0)
        SetFileAttributesW(dir.c_str(), FILE_ATTRIBUTE_DIRECTORY);
    if (!RemoveDirectoryW(dir.c_str()))
    {
        DWORD err = GetLastError();
        if (err != ERROR_FILE_NOT_FOUND && err != ERROR_PATH_NOT_FOUND)
        {
            allRemoved = false;
            if (scheduleDelayOnFail)
                MoveFileExW(dir.c_str(), nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
        }
    }
    return allRemoved;
}

static constexpr std::wstring_view kInstanceLockFile = L".portable.lock";
static constexpr ULONGLONG kLocklessOrphanGrace100ns = 30ULL * 10000000ULL;

static bool isDirectoryOlderThanGrace(const FILETIME& creationTime)
{
    FILETIME nowFt{};
    GetSystemTimeAsFileTime(&nowFt);
    ULARGE_INTEGER created{}, now{};
    created.LowPart = creationTime.dwLowDateTime;
    created.HighPart = creationTime.dwHighDateTime;
    now.LowPart = nowFt.dwLowDateTime;
    now.HighPart = nowFt.dwHighDateTime;
    return now.QuadPart > created.QuadPart && (now.QuadPart - created.QuadPart) >= kLocklessOrphanGrace100ns;
}

static bool tryAcquireExclusiveFile(const fs::path& filePath, bool& missing)
{
    missing = false;
    HANDLE handle = CreateFileW(
        filePath.c_str(),
        GENERIC_READ | GENERIC_WRITE,
        0,
        nullptr,
        OPEN_EXISTING,
        FILE_FLAG_OPEN_REPARSE_POINT,
        nullptr);
    if (handle == INVALID_HANDLE_VALUE)
    {
        DWORD err = GetLastError();
        missing = (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND);
        return false;
    }
    BY_HANDLE_FILE_INFORMATION info{};
    bool ok = GetFileInformationByHandle(handle, &info) != FALSE
        && (info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0;
    CloseHandle(handle);
    return ok;
}

static void sweepOrphanDirectories(const fs::path& parent)
{
    constexpr std::wstring_view prefix = L"ExHyperV-";
    std::wstring searchPattern = (parent / L"ExHyperV-*").wstring();
    WIN32_FIND_DATAW findData{};
    HANDLE find = FindFirstFileExW(searchPattern.c_str(), FindExInfoBasic, &findData, FindExSearchNameMatch, nullptr, 0);
    if (find == INVALID_HANDLE_VALUE) return;

    do
    {
        if ((findData.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0 ||
            (findData.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            continue;
        }
        std::wstring_view name(findData.cFileName);
        if (name.size() <= prefix.size() || name.substr(0, prefix.size()) != prefix)
            continue;
        std::wstring_view suffix = name.substr(prefix.size());
        if (!isPortableIdSuffix(suffix))
            continue;

        // Check host-wide Global\ synchronization first so concurrent sessions cannot race directory creation.
        std::wstring mutexName = L"Global\\ExHyperV-Portable-" + std::wstring(suffix);
        HANDLE existing = OpenMutexW(SYNCHRONIZE, FALSE, mutexName.c_str());
        bool mutexOwned = false;
        if (existing != nullptr)
        {
            DWORD waitRc = WaitForSingleObject(existing, 0);
            if (waitRc == WAIT_OBJECT_0 || waitRc == WAIT_ABANDONED)
            {
                mutexOwned = true;
            }
            else
            {
                CloseHandle(existing);
                continue;
            }
        }
        else
        {
            DWORD openErr = GetLastError();
            if (openErr != ERROR_FILE_NOT_FOUND && openErr != ERROR_PATH_NOT_FOUND)
                continue;
        }

        // Confirm the exclusive lock file inside the extracted directory is not held by any live Windows session.
        fs::path candidateDir = parent / name;
        bool lockMissing = false;
        bool canSweep = tryAcquireExclusiveFile(candidateDir / kInstanceLockFile, lockMissing);
        if (!canSweep && lockMissing && isDirectoryOlderThanGrace(findData.ftCreationTime))
        {
            bool exeMissing = false;
            canSweep = tryAcquireExclusiveFile(candidateDir / L"ExHyperV.exe", exeMissing) || exeMissing;
        }
        if (canSweep)
        {
            deleteDirectoryNoReparse(candidateDir, false);
        }
        if (existing != nullptr)
        {
            if (mutexOwned) ReleaseMutex(existing);
            CloseHandle(existing);
        }
    }
    while (FindNextFileW(find, &findData));

    FindClose(find);
}

static std::vector<unsigned char> unpack(HINSTANCE module)
{
    auto info = FindResourceW(module, MAKEINTRESOURCEW(101), RT_RCDATA);
    check(info != nullptr);
    auto memory = LoadResource(module, info);
    check(memory != nullptr);
    Bytes compressed(static_cast<const unsigned char*>(LockResource(memory)), SizeofResource(module, info));
    DWORD size = number(compressed);
    if (size > 512u * 1024u * 1024u) throw std::runtime_error("Invalid application size");
    DWORD rangeCount = number(compressed);
    if (rangeCount == 0 || rangeCount > 256u) throw std::runtime_error("Invalid code range count");
    struct CodeRange { DWORD offset; DWORD length; };
    std::vector<CodeRange> codeRanges(rangeCount);
    for (DWORD r = 0; r < rangeCount; ++r)
    {
        DWORD offset = number(compressed), length = number(compressed);
        if (offset > size || length > size - offset) throw std::runtime_error("Invalid code range");
        codeRanges[r] = { offset, length };
    }
    auto digest = take(compressed, 32);
    std::vector<unsigned char> raw(size);
    size_t actual = size;
    if (BrotliDecoderDecompress(compressed.size(), compressed.data(), &actual, raw.data()) != 1 || actual != size)
        throw std::runtime_error("Invalid Brotli payload");
    for (const auto& range : codeRanges)
    {
        DWORD codeOffset = range.offset, codeLength = range.length;
#ifdef _M_ARM64
        for (DWORD i = 0; i + 4 <= codeLength; i += 4)
        {
            unsigned char* location = raw.data() + codeOffset + i;
            DWORD instruction;
            std::memcpy(&instruction, location, sizeof(instruction));
            if ((instruction >> 26) == 0x25)
            {
                instruction = 0x94000000u | ((instruction - i / 4) & 0x03ffffffu);
                std::memcpy(location, &instruction, sizeof(instruction));
            }
        }
#else
        for (DWORD i = 0; i + 5 <= codeLength; ++i)
        {
            unsigned char* location = raw.data() + codeOffset + i;
            if (*location != 0xe8 && *location != 0xe9) continue;
            if (location[4] == 0 || location[4] == 255)
            {
                DWORD address;
                std::memcpy(&address, location + 1, sizeof(address));
                DWORD relative = (address - i - 5) & 0x01ffffffu;
                if (relative & 0x01000000u) relative |= 0xfe000000u;
                std::memcpy(location + 1, &relative, sizeof(relative));
            }
            i += 4;
        }
#endif
    }
    std::array<unsigned char, 32> hash{};
    if (BCryptHash(BCRYPT_SHA256_ALG_HANDLE, nullptr, 0, raw.data(), size,
        hash.data(), static_cast<ULONG>(hash.size())) < 0 || std::memcmp(hash.data(), digest.data(), hash.size()))
        throw std::runtime_error("Application archive failed SHA-256 verification");
    return raw;
}

// An elevated process must never execute code from a directory writable by a medium-integrity user.
// A fresh directory also rules out stale DLLs and makes concurrent launches independent.
class ExtractedApplication
{
    fs::path root;
    HANDLE instanceMutex = nullptr;
    HANDLE instanceLockFile = INVALID_HANDLE_VALUE;
    std::vector<fs::path> files;
    std::vector<fs::path> folders;

    void releaseLocks()
    {
        if (instanceLockFile != INVALID_HANDLE_VALUE)
        {
            CloseHandle(instanceLockFile);
            instanceLockFile = INVALID_HANDLE_VALUE;
        }
        if (instanceMutex)
        {
            ReleaseMutex(instanceMutex);
            CloseHandle(instanceMutex);
            instanceMutex = nullptr;
        }
    }

public:
    ExtractedApplication()
    {
        TOKEN_ELEVATION elevation{};
        DWORD length;
        check(GetTokenInformation(GetCurrentProcessToken(), TokenElevation, &elevation, sizeof(elevation), &length));
        fs::path parent;
        if (elevation.TokenIsElevated)
        {
            PWSTR path = nullptr;
            if (FAILED(SHGetKnownFolderPath(FOLDERID_ProgramFiles, KF_FLAG_DEFAULT, nullptr, &path)))
                throw std::runtime_error("Cannot resolve Program Files");
            parent = path;
            CoTaskMemFree(path);
        }
        else parent = fs::temp_directory_path();

        sweepOrphanDirectories(parent);

        GUID guid{};
        if (FAILED(CoCreateGuid(&guid)))
            throw std::runtime_error("Cannot create extraction identifier");
        std::wstring id = formatCompactGuid(guid);
        root = parent / (L"ExHyperV-" + id);

        PSECURITY_DESCRIPTOR security = nullptr;
        SECURITY_ATTRIBUTES attributes{sizeof(attributes), nullptr, FALSE};
        if (elevation.TokenIsElevated)
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
                L"O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)", SDDL_REVISION_1, &security, nullptr))
            {
                throw std::system_error(GetLastError(), std::system_category());
            }
            attributes.lpSecurityDescriptor = security;
        }

        // Acquire host-wide Global\ mutex before creating the extraction directory so concurrent
        // Windows sessions never mistake a freshly created directory for an orphan.
        std::wstring mutexName = L"Global\\ExHyperV-Portable-" + id;
        instanceMutex = CreateMutexW(security ? &attributes : nullptr, TRUE, mutexName.c_str());
        DWORD mutexError = GetLastError();
        if (instanceMutex && mutexError == ERROR_ALREADY_EXISTS)
        {
            CloseHandle(instanceMutex);
            instanceMutex = nullptr;
            if (security) LocalFree(security);
            throw std::runtime_error("Cannot acquire portable instance lock");
        }
        if (!instanceMutex && (elevation.TokenIsElevated || mutexError != ERROR_ACCESS_DENIED))
        {
            if (security) LocalFree(security);
            throw std::system_error(mutexError, std::system_category());
        }

        BOOL created = CreateDirectoryW(root.c_str(), security ? &attributes : nullptr);
        DWORD createErr = GetLastError();
        if (!created)
        {
            if (security) LocalFree(security);
            releaseLocks();
            throw std::system_error(createErr, std::system_category());
        }

        // Hold an exclusive lock file inside the extracted directory for the lifetime of this instance
        // so cross-session orphan sweeps cannot delete live files even without Global\ mutex privileges.
        fs::path lockPath = root / kInstanceLockFile;
        instanceLockFile = CreateFileW(
            lockPath.c_str(),
            GENERIC_READ | GENERIC_WRITE,
            0,
            security ? &attributes : nullptr,
            CREATE_NEW,
            FILE_ATTRIBUTE_HIDDEN,
            nullptr);
        DWORD lockErr = GetLastError();
        if (security) LocalFree(security);
        if (instanceLockFile == INVALID_HANDLE_VALUE)
        {
            deleteDirectoryNoReparse(root, false);
            releaseLocks();
            throw std::system_error(lockErr, std::system_category());
        }
    }

    ~ExtractedApplication()
    {
        for (auto it = files.rbegin(); it != files.rend(); ++it) DeleteFileW(it->c_str());
        for (auto it = folders.rbegin(); it != folders.rend(); ++it) RemoveDirectoryW(it->c_str());
        if (instanceLockFile != INVALID_HANDLE_VALUE)
        {
            CloseHandle(instanceLockFile);
            instanceLockFile = INVALID_HANDLE_VALUE;
        }
        bool cleaned = false;
        for (int attempt = 0; attempt < 5; ++attempt)
        {
            for (auto it = files.rbegin(); it != files.rend(); ++it) DeleteFileW(it->c_str());
            for (auto it = folders.rbegin(); it != folders.rend(); ++it) RemoveDirectoryW(it->c_str());
            if (deleteDirectoryNoReparse(root, false))
            {
                cleaned = true;
                break;
            }
            Sleep(60);
        }
        if (!cleaned)
        {
            deleteDirectoryNoReparse(root, true);
        }
        releaseLocks();
    }

    void write(Bytes data)
    {
        auto count = number(data);
        for (DWORD i = 0; i < count; ++i)
        {
            auto name = take(data, number(data));
            if (name.empty() || name.size() % sizeof(wchar_t)) throw std::runtime_error("Invalid filename");
            std::wstring text(name.size() / sizeof(wchar_t), L'\0');
            std::memcpy(text.data(), name.data(), name.size());
            fs::path relative(text);
            if (relative.has_root_path() || text.find(L':') != text.npos || text.find(L'\0') != text.npos)
                throw std::runtime_error("Invalid application path");
            fs::path path = root;
            for (const auto& part : relative)
            {
                if (part.empty() || part == L".." || part == L"." || part.native().back() == L'.' || part.native().back() == L' ')
                    throw std::runtime_error("Invalid application path component");
                if (path != root && fs::create_directory(path)) folders.push_back(path);
                path /= part;
            }
            auto bytes = take(data, number(data));
            HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
            check(file != INVALID_HANDLE_VALUE);
            DWORD written;
            BOOL ok = WriteFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr);
            DWORD error = GetLastError();
            BOOL closed = CloseHandle(file);
            files.push_back(path);
            if (!ok) throw std::system_error(error, std::system_category());
            check(closed);
            if (written != bytes.size()) throw std::runtime_error("Incomplete application file");
        }
        if (!data.empty()) throw std::runtime_error("Invalid application archive");
    }

    DWORD run(const wchar_t* arguments) const
    {
        auto exe = root / L"ExHyperV.exe";
        std::wstring command = L"\"" + exe.wstring() + L"\" " + arguments;
        std::wstring launcher(32768, L'\0');
        DWORD length = GetModuleFileNameW(nullptr, launcher.data(), static_cast<DWORD>(launcher.size()));
        check(length != 0 && length < launcher.size());
        launcher.resize(length);
        check(SetEnvironmentVariableW(L"EXHYPERV_PORTABLE_LAUNCHER", launcher.c_str()));
        STARTUPINFOW startup{sizeof(startup)};
        PROCESS_INFORMATION process{};
        check(CreateProcessW(exe.c_str(), command.data(), nullptr, nullptr, FALSE, 0, nullptr, root.c_str(), &startup, &process));
        CloseHandle(process.hThread);
        DWORD status = ERROR_PROCESS_ABORTED;
        if (WaitForSingleObject(process.hProcess, INFINITE) == WAIT_OBJECT_0)
            GetExitCodeProcess(process.hProcess, &status);
        CloseHandle(process.hProcess);
        return status;
    }
};

static constexpr std::wstring_view kSingleInstanceMutex = L"Local\\ExHyperV.App.SingleInstance";
static constexpr std::wstring_view kSingleInstanceActivateEvent = L"Local\\ExHyperV.App.SingleInstance.Activate";
static constexpr std::wstring_view kSingleInstanceCommandPipePrefix = L"\\\\.\\pipe\\ExHyperV.App.SingleInstance.Command.";
static constexpr size_t kMaxSingleInstanceCommandBytes = 4096;

static std::wstring_view trimWhitespaceW(std::wstring_view text)
{
    size_t start = 0;
    while (start < text.size() && std::iswspace(text[start])) ++start;
    size_t end = text.size();
    while (end > start && std::iswspace(text[end - 1])) --end;
    return text.substr(start, end - start);
}

static bool equalsIgnoreCaseAsciiW(std::wstring_view a, std::wstring_view b)
{
    if (a.size() != b.size()) return false;
    for (size_t i = 0; i < a.size(); ++i)
    {
        wchar_t ca = a[i];
        wchar_t cb = b[i];
        if (ca >= L'A' && ca <= L'Z') ca = static_cast<wchar_t>(ca - L'A' + L'a');
        if (cb >= L'A' && cb <= L'Z') cb = static_cast<wchar_t>(cb - L'A' + L'a');
        if (ca != cb) return false;
    }
    return true;
}

static bool containsSwitchTokenW(std::wstring_view args, std::wstring_view flag)
{
    size_t i = 0;
    bool inQuotes = false;
    while (i < args.size())
    {
        while (i < args.size() && !inQuotes && std::iswspace(args[i])) ++i;
        if (i >= args.size()) break;
        if (args[i] == L'"')
        {
            inQuotes = !inQuotes;
            ++i;
            continue;
        }
        size_t start = i;
        while (i < args.size() && (inQuotes || !std::iswspace(args[i])))
        {
            if (args[i] == L'"') inQuotes = !inQuotes;
            ++i;
        }
        if (equalsIgnoreCaseAsciiW(args.substr(start, i - start), flag))
            return true;
    }
    return false;
}

static bool isPrimaryAppInstanceActive()
{
    HANDLE mutex = OpenMutexW(SYNCHRONIZE, FALSE, kSingleInstanceMutex.data());
    if (!mutex)
        return GetLastError() == ERROR_ACCESS_DENIED;
    DWORD waitRc = WaitForSingleObject(mutex, 0);
    if (waitRc == WAIT_OBJECT_0 || waitRc == WAIT_ABANDONED)
    {
        ReleaseMutex(mutex);
        CloseHandle(mutex);
        return false;
    }
    CloseHandle(mutex);
    return waitRc == WAIT_TIMEOUT;
}

static bool isHandleOwnedByCurrentOwner(HANDLE handle)
{
    DWORD tokenLen = 0;
    GetTokenInformation(GetCurrentProcessToken(), TokenOwner, nullptr, 0, &tokenLen);
    if (GetLastError() != ERROR_INSUFFICIENT_BUFFER || tokenLen == 0)
        return false;
    std::vector<unsigned char> tokenBuf(tokenLen);
    if (!GetTokenInformation(GetCurrentProcessToken(), TokenOwner, tokenBuf.data(), tokenLen, &tokenLen))
        return false;
    const auto* tokenOwner = reinterpret_cast<const TOKEN_OWNER*>(tokenBuf.data());
    if (!tokenOwner->Owner) return false;

    PSID ownerSid = nullptr;
    PSECURITY_DESCRIPTOR sd = nullptr;
    if (GetSecurityInfo(handle, SE_KERNEL_OBJECT, OWNER_SECURITY_INFORMATION,
        &ownerSid, nullptr, nullptr, nullptr, &sd) != ERROR_SUCCESS)
    {
        return false;
    }
    bool sameOwner = ownerSid != nullptr && EqualSid(ownerSid, tokenOwner->Owner) != FALSE;
    if (sd) LocalFree(sd);
    return sameOwner;
}

static bool tryForwardCommandOverPipe(std::wstring_view command)
{
    std::wstring sanitized;
    sanitized.reserve(command.size());
    for (wchar_t c : command)
        sanitized.push_back((c == L'\r' || c == L'\n') ? L' ' : c);

    int utf8Len = WideCharToMultiByte(CP_UTF8, 0, sanitized.data(), static_cast<int>(sanitized.size()),
        nullptr, 0, nullptr, nullptr);
    if (utf8Len <= 0 || static_cast<size_t>(utf8Len) + 1 > kMaxSingleInstanceCommandBytes)
        return false;

    std::string payload(static_cast<size_t>(utf8Len) + 1, '\n');
    int writtenChars = WideCharToMultiByte(CP_UTF8, 0, sanitized.data(), static_cast<int>(sanitized.size()),
        payload.data(), utf8Len, nullptr, nullptr);
    if (writtenChars != utf8Len) return false;

    DWORD sessionId = 0;
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &sessionId))
        return false;
    std::wstring pipeName = std::wstring(kSingleInstanceCommandPipePrefix) + std::to_wstring(sessionId);

    AllowSetForegroundWindow(ASFW_ANY);
    const ULONGLONG deadline = GetTickCount64() + 1500ULL;
    while (true)
    {
        HANDLE pipe = CreateFileW(
            pipeName.c_str(),
            GENERIC_WRITE | READ_CONTROL,
            0,
            nullptr,
            OPEN_EXISTING,
            SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION,
            nullptr);
        if (pipe != INVALID_HANDLE_VALUE)
        {
            if (!isHandleOwnedByCurrentOwner(pipe))
            {
                CloseHandle(pipe);
                return false;
            }
            size_t totalWritten = 0;
            bool writeOk = true;
            while (totalWritten < payload.size())
            {
                DWORD chunk = 0;
                if (!WriteFile(pipe, payload.data() + totalWritten,
                    static_cast<DWORD>(payload.size() - totalWritten), &chunk, nullptr) || chunk == 0)
                {
                    writeOk = false;
                    break;
                }
                totalWritten += chunk;
            }
            if (writeOk) FlushFileBuffers(pipe);
            CloseHandle(pipe);
            if (writeOk) return true;
        }
        else
        {
            DWORD err = GetLastError();
            if (err == ERROR_ACCESS_DENIED)
                return false;
            if (err == ERROR_FILE_NOT_FOUND && !isPrimaryAppInstanceActive())
                return false;
            ULONGLONG now = GetTickCount64();
            if (now >= deadline) return false;
            DWORD remaining = static_cast<DWORD>(deadline - now);
            if (err == ERROR_PIPE_BUSY)
            {
                WaitNamedPipeW(pipeName.c_str(), remaining < 200u ? remaining : 200u);
                continue;
            }
        }
        if (GetTickCount64() >= deadline) return false;
        Sleep(25);
    }
}

static bool tryForwardToRunningInstance(const wchar_t* arguments)
{
    std::wstring_view trimmed = trimWhitespaceW(arguments ? std::wstring_view(arguments) : std::wstring_view{});
    if (trimmed.empty())
    {
        if (!isPrimaryAppInstanceActive()) return false;
        AllowSetForegroundWindow(ASFW_ANY);
        HANDLE wake = OpenEventW(EVENT_MODIFY_STATE, FALSE, kSingleInstanceActivateEvent.data());
        if (!wake) return false;
        BOOL signaled = SetEvent(wake);
        CloseHandle(wake);
        return signaled != FALSE;
    }
    if (containsSwitchTokenW(trimmed, L"--launch-app") || containsSwitchTokenW(trimmed, L"--launch-console"))
    {
        if (!isPrimaryAppInstanceActive()) return false;
        return tryForwardCommandOverPipe(trimmed);
    }
    return false;
}

int WINAPI wWinMain(HINSTANCE module, HINSTANCE, PWSTR arguments, int)
{
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    try
    {
        if (tryForwardToRunningInstance(arguments))
            return 0;
        ExtractedApplication application;
        application.write(unpack(module));
        return application.run(arguments);
    }
    catch (const std::exception& error)
    {
        MessageBoxA(nullptr, error.what(), "ExHyperV", MB_ICONERROR | MB_OK);
        return 1;
    }
}
