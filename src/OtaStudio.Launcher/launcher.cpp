#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <string>
#include <vector>
#include <cstdio>

#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "user32.lib")

namespace
{
    constexpr int PAYLOAD_RESOURCE = 101;
    constexpr int ICON_RESOURCE = 102;
    constexpr DWORD NET48_RELEASE = 528040;
    const wchar_t* DOWNLOAD_URL = L"https://dotnet.microsoft.com/download/dotnet-framework/net48";
    bool FileExistsW(const wchar_t* path);

    std::wstring PayloadFingerprint()
    {
        HRSRC resource = FindResourceW(nullptr, MAKEINTRESOURCEW(PAYLOAD_RESOURCE), RT_RCDATA);
        DWORD size = resource ? SizeofResource(nullptr, resource) : 0;
        HGLOBAL loaded = resource ? LoadResource(nullptr, resource) : nullptr;
        const unsigned char* bytes = loaded ? static_cast<const unsigned char*>(LockResource(loaded)) : nullptr;
        if (!bytes || size == 0) return L"missing";
        unsigned long long hash = 14695981039346656037ULL;
        for (DWORD index = 0; index < size; index++)
        {
            hash ^= bytes[index];
            hash *= 1099511628211ULL;
        }
        wchar_t buffer[17]{};
        swprintf(buffer, 17, L"%016llx", hash);
        return buffer;
    }

    bool HasNet48()
    {
        HKEY key = nullptr;
        LONG result = RegOpenKeyExW(HKEY_LOCAL_MACHINE,
            L"SOFTWARE\\Microsoft\\NET Framework Setup\\NDP\\v4\\Full",
            0, KEY_READ | KEY_WOW64_64KEY, &key);
        if (result != ERROR_SUCCESS)
            result = RegOpenKeyExW(HKEY_LOCAL_MACHINE,
                L"SOFTWARE\\Microsoft\\NET Framework Setup\\NDP\\v4\\Full", 0, KEY_READ, &key);
        if (result != ERROR_SUCCESS) return false;
        DWORD release = 0;
        DWORD size = sizeof(release);
        DWORD type = 0;
        result = RegQueryValueExW(key, L"Release", nullptr, &type,
            reinterpret_cast<LPBYTE>(&release), &size);
        RegCloseKey(key);
        return result == ERROR_SUCCESS && type == REG_DWORD && release >= NET48_RELEASE;
    }

    std::wstring KnownFolder(REFKNOWNFOLDERID id)
    {
        PWSTR raw = nullptr;
        if (FAILED(SHGetKnownFolderPath(id, KF_FLAG_CREATE, nullptr, &raw))) return L"";
        std::wstring value(raw);
        CoTaskMemFree(raw);
        return value;
    }

    bool WritePayload(const std::wstring& destination)
    {
        HRSRC resource = FindResourceW(nullptr, MAKEINTRESOURCEW(PAYLOAD_RESOURCE), RT_RCDATA);
        if (!resource) return false;
        DWORD size = SizeofResource(nullptr, resource);
        HGLOBAL loaded = LoadResource(nullptr, resource);
        const void* bytes = loaded ? LockResource(loaded) : nullptr;
        if (!bytes || size == 0) return false;

        WIN32_FILE_ATTRIBUTE_DATA existing{};
        if (GetFileAttributesExW(destination.c_str(), GetFileExInfoStandard, &existing)
            && existing.nFileSizeHigh == 0 && existing.nFileSizeLow == size)
            return true;

        const auto slash = destination.find_last_of(L"\\/");
        if (slash != std::wstring::npos)
            SHCreateDirectoryExW(nullptr, destination.substr(0, slash).c_str(), nullptr);

        std::wstring temporary = destination + L".tmp";
        HANDLE file = CreateFileW(temporary.c_str(), GENERIC_WRITE, 0, nullptr,
            CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file == INVALID_HANDLE_VALUE) return false;
        DWORD written = 0;
        bool ok = WriteFile(file, bytes, size, &written, nullptr) && written == size;
        FlushFileBuffers(file);
        CloseHandle(file);
        if (!ok) { DeleteFileW(temporary.c_str()); return false; }
        if (!MoveFileExW(temporary.c_str(), destination.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
        {
            DeleteFileW(temporary.c_str());
            return FileExistsW(destination.c_str());
        }
        return true;
    }

    bool FileExistsW(const wchar_t* path)
    {
        DWORD attributes = GetFileAttributesW(path);
        return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY) == 0;
    }

    std::wstring Quote(const std::wstring& value)
    {
        if (value.empty()) return L"\"\"";
        if (value.find_first_of(L" \t\n\v\"") == std::wstring::npos) return value;
        std::wstring result = L"\"";
        size_t backslashes = 0;
        for (wchar_t character : value)
        {
            if (character == L'\\') { backslashes++; continue; }
            if (character == L'"')
            {
                result.append(backslashes * 2 + 1, L'\\');
                result.push_back(L'"');
                backslashes = 0;
                continue;
            }
            result.append(backslashes, L'\\');
            backslashes = 0;
            result.push_back(character);
        }
        result.append(backslashes * 2, L'\\');
        result.push_back(L'"');
        return result;
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    if (!HasNet48())
    {
        const wchar_t* message =
            L"OTA Studio 需要 Microsoft .NET Framework 4.8。\n\n"
            L"当前系统没有安装或未启用该运行时。\n"
            L"是否打开 Microsoft 官方下载页面？";
        int choice = MessageBoxW(nullptr, message, L"OTA Studio · 缺少 .NET Framework 4.8",
            MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON1);
        if (choice == IDYES)
            ShellExecuteW(nullptr, L"open", DOWNLOAD_URL, nullptr, nullptr, SW_SHOWNORMAL);
        CoUninitialize();
        return 0;
    }

    std::wstring local = KnownFolder(FOLDERID_LocalAppData);
    if (local.empty()) local = L".";
    const std::wstring destination = local + L"\\OTA Studio\\runtime\\0.4.0-" + PayloadFingerprint() + L"\\OTAStudio.exe";
    if (!WritePayload(destination))
    {
        MessageBoxW(nullptr, L"无法释放 OTA Studio 主程序，请检查本地临时目录权限。",
            L"OTA Studio 启动失败", MB_OK | MB_ICONERROR);
        CoUninitialize();
        return 1;
    }

    HICON icon = static_cast<HICON>(LoadImageW(GetModuleHandleW(nullptr),
        MAKEINTRESOURCEW(ICON_RESOURCE), IMAGE_ICON, 0, 0, LR_DEFAULTSIZE));
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    std::wstring command = Quote(destination);
    if (argv)
    {
        for (int index = 1; index < argc; index++)
            command += L" " + Quote(argv[index]);
        LocalFree(argv);
    }
    std::vector<wchar_t> mutableCommand(command.begin(), command.end());
    mutableCommand.push_back(L'\0');
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process{};
    BOOL started = CreateProcessW(destination.c_str(), mutableCommand.data(), nullptr, nullptr,
        FALSE, 0, nullptr, nullptr, &startup, &process);
    if (!started)
    {
        std::wstring error = L"无法启动 OTA Studio 主程序。错误代码：" + std::to_wstring(GetLastError());
        MessageBoxW(nullptr, error.c_str(), L"OTA Studio 启动失败", MB_OK | MB_ICONERROR);
        if (icon) DestroyIcon(icon);
        CoUninitialize();
        return 1;
    }
    DWORD exitCode = 0;
    if (argc > 1)
    {
        WaitForSingleObject(process.hProcess, INFINITE);
        GetExitCodeProcess(process.hProcess, &exitCode);
    }
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    if (icon) DestroyIcon(icon);
    CoUninitialize();
    return static_cast<int>(exitCode);
}
