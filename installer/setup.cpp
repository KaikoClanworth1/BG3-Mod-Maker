// BG3 Mod Maker Setup: one program that installs the app for the person running it (no administrator rights),
// and, started with /uninstall, takes it away again.
//
// The app's files travel inside this program: the build appends a .zip to the finished .exe, followed by the
// zip's size (8 bytes) and the mark "BG3MMPAY". Installing means: write that zip to the temp folder, unpack it with
// the tar.exe that is part of Windows 10 and 11, fetch the model reader (granny2.dll) from LSLib's official
// release, make shortcuts, and list the app under "Installed apps".
//
// What it never touches: the mods you make (Documents\BG3 Mod Maker) and the app's settings and cache
// (%APPDATA%\BG3ModMaker). Uninstalling leaves those where they are.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commctrl.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <urlmon.h>
#include <tlhelp32.h>
#include <string>
#include <vector>

#pragma comment(linker, "\"/manifestdependency:type='win32' name='Microsoft.Windows.Common-Controls' version='6.0.0.0' processorArchitecture='*' publicKeyToken='6595b64144ccf1df' language='*'\"")

static const wchar_t* APP = L"BG3 Mod Maker";
static const wchar_t* VERSION = L"1.0.0";
static const wchar_t* PUBLISHER = L"Kaiko";
static const wchar_t* UNINSTALL_KEY = L"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\BG3ModMaker";
static const wchar_t* MODEL_READER_URL = L"https://github.com/Norbyte/lslib/releases/download/v1.20.4/ExportTool-v1.20.4.zip";
static const char MARK[8] = { 'B', 'G', '3', 'M', 'M', 'P', 'A', 'Y' };

static std::wstring g_dir;          // where the app goes
static std::wstring g_error;        // why installing stopped, when it did
static std::wstring g_note;         // something that went less than well but does not stop the install
static bool g_desktop = true;
static bool g_portable = false;     // /portable: only unpack, no shortcuts and no entry under Installed apps
static bool g_fetch = true;         // /nofetch: leave the model reader to the app
static std::wstring g_source = MODEL_READER_URL;
static HWND g_progress = nullptr, g_label = nullptr, g_window = nullptr;

static std::wstring Known(REFKNOWNFOLDERID id)
{
    PWSTR p = nullptr;
    std::wstring s;
    if (SUCCEEDED(SHGetKnownFolderPath(id, 0, nullptr, &p))) s = p;
    CoTaskMemFree(p);
    return s;
}

static std::wstring Self()
{
    wchar_t buf[MAX_PATH * 4];
    GetModuleFileNameW(nullptr, buf, ARRAYSIZE(buf));
    return buf;
}

static std::wstring Temp(const wchar_t* name)
{
    wchar_t buf[MAX_PATH];
    GetTempPathW(MAX_PATH, buf);
    return std::wstring(buf) + name;
}

static bool Exists(const std::wstring& p) { return GetFileAttributesW(p.c_str()) != INVALID_FILE_ATTRIBUTES; }

static void Say(const wchar_t* text)
{
    if (g_label) SetWindowTextW(g_label, text);
}

/// Runs a program without showing a window and waits for it. True when it ended with 0.
static bool Run(std::wstring command, DWORD wait = 15 * 60 * 1000)
{
    STARTUPINFOW si = { sizeof si };
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;
    PROCESS_INFORMATION pi = {};
    if (!CreateProcessW(nullptr, command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi)) return false;
    DWORD code = 1;
    if (WaitForSingleObject(pi.hProcess, wait) == WAIT_OBJECT_0) GetExitCodeProcess(pi.hProcess, &code);
    else TerminateProcess(pi.hProcess, 1);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return code == 0;
}

static std::wstring Tar()
{
    wchar_t sys[MAX_PATH];
    GetSystemDirectoryW(sys, MAX_PATH);
    return std::wstring(sys) + L"\\tar.exe";
}

/// Removes a folder and everything in it.
static void RemoveTree(const std::wstring& dir)
{
    if (!Exists(dir)) return;
    std::wstring from = dir;
    from.push_back(L'\0');   // the list ends with two zeroes
    SHFILEOPSTRUCTW op = {};
    op.wFunc = FO_DELETE;
    op.pFrom = from.c_str();
    op.fFlags = FOF_NO_UI;
    SHFileOperationW(&op);
}

/// Is a program with this file name running? Optionally ends it.
static bool Running(const wchar_t* exe, bool end)
{
    bool found = false;
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return false;
    PROCESSENTRY32W e = { sizeof e };
    for (BOOL ok = Process32FirstW(snap, &e); ok; ok = Process32NextW(snap, &e))
    {
        if (_wcsicmp(e.szExeFile, exe) != 0) continue;
        found = true;
        if (end)
        {
            HANDLE p = OpenProcess(PROCESS_TERMINATE | SYNCHRONIZE, FALSE, e.th32ProcessID);
            if (p)
            {
                TerminateProcess(p, 0);
                WaitForSingleObject(p, 5000);
                CloseHandle(p);
            }
        }
    }
    CloseHandle(snap);
    return found;
}

static bool Shortcut(const std::wstring& link, const std::wstring& target, const std::wstring& workDir)
{
    IShellLinkW* sl = nullptr;
    if (FAILED(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&sl)))) return false;
    sl->SetPath(target.c_str());
    sl->SetWorkingDirectory(workDir.c_str());
    sl->SetDescription(L"Make Baldur's Gate 3 mods");
    IPersistFile* pf = nullptr;
    bool ok = false;
    if (SUCCEEDED(sl->QueryInterface(IID_PPV_ARGS(&pf))))
    {
        ok = SUCCEEDED(pf->Save(link.c_str(), TRUE));
        pf->Release();
    }
    sl->Release();
    return ok;
}

static void SetReg(HKEY key, const wchar_t* name, const std::wstring& value)
{
    RegSetValueExW(key, name, 0, REG_SZ, (const BYTE*)value.c_str(), (DWORD)((value.size() + 1) * sizeof(wchar_t)));
}

/// Writes the app's files, carried at the end of this program, to a zip in the temp folder. Also notes where the
/// program proper ends, so a copy without the files can serve as the uninstaller.
static bool WritePayload(const std::wstring& zip, LONGLONG& programSize)
{
    HANDLE in = CreateFileW(Self().c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (in == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER size;
    GetFileSizeEx(in, &size);
    char tail[16];
    DWORD got = 0;
    LARGE_INTEGER at;
    at.QuadPart = size.QuadPart - 16;
    bool ok = size.QuadPart > 16 && SetFilePointerEx(in, at, nullptr, FILE_BEGIN) && ReadFile(in, tail, 16, &got, nullptr) && got == 16 && memcmp(tail + 8, MARK, 8) == 0;
    LONGLONG length = 0;
    if (ok)
    {
        memcpy(&length, tail, 8);
        ok = length > 0 && length < size.QuadPart - 16;
    }
    if (ok)
    {
        programSize = size.QuadPart - 16 - length;
        at.QuadPart = programSize;
        SetFilePointerEx(in, at, nullptr, FILE_BEGIN);
        HANDLE out = CreateFileW(zip.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
        ok = out != INVALID_HANDLE_VALUE;
        std::vector<char> buf(1 << 20);
        for (LONGLONG left = length; ok && left > 0;)
        {
            DWORD want = (DWORD)(left < (LONGLONG)buf.size() ? left : buf.size()), done = 0, written = 0;
            ok = ReadFile(in, buf.data(), want, &done, nullptr) && done == want && WriteFile(out, buf.data(), done, &written, nullptr) && written == done;
            left -= done;
        }
        if (out != INVALID_HANDLE_VALUE) CloseHandle(out);
    }
    CloseHandle(in);
    return ok;
}

/// A copy of this program without the app's files: the uninstaller.
static bool WriteUninstaller(const std::wstring& to, LONGLONG programSize)
{
    HANDLE in = CreateFileW(Self().c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    HANDLE out = CreateFileW(to.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
    bool ok = in != INVALID_HANDLE_VALUE && out != INVALID_HANDLE_VALUE;
    std::vector<char> buf(1 << 20);
    for (LONGLONG left = programSize; ok && left > 0;)
    {
        DWORD want = (DWORD)(left < (LONGLONG)buf.size() ? left : buf.size()), done = 0, written = 0;
        ok = ReadFile(in, buf.data(), want, &done, nullptr) && done == want && WriteFile(out, buf.data(), done, &written, nullptr) && written == done;
        left -= done;
    }
    if (in != INVALID_HANDLE_VALUE) CloseHandle(in);
    if (out != INVALID_HANDLE_VALUE) CloseHandle(out);
    return ok;
}

static DWORD WINAPI Install(LPVOID)
{
    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    const std::wstring zip = Temp(L"bg3modmaker_setup.zip");
    LONGLONG programSize = 0;

    Say(L"Getting the files ready…");
    if (!WritePayload(zip, programSize)) g_error = L"This setup file is incomplete. Download it again.";

    if (g_error.empty())
    {
        Say(L"Removing the previous version…");
        // only the app's own program folders: nothing a person made lives here
        RemoveTree(g_dir + L"\\engine");
        RemoveTree(g_dir + L"\\engine.old");
        RemoveTree(g_dir + L"\\engine.new");
        SHCreateDirectoryExW(nullptr, g_dir.c_str(), nullptr);

        Say(L"Copying BG3 Mod Maker…");
        if (!Run(L"\"" + Tar() + L"\" -xf \"" + zip + L"\" -C \"" + g_dir + L"\"") || !Exists(g_dir + L"\\BG3ModMakerApp.exe"))
            g_error = L"The files could not be unpacked to\n" + g_dir + L"\n\nCheck that there is free space and that the folder is not open in another program.";
    }
    DeleteFileW(zip.c_str());

    if (g_error.empty() && g_fetch && !Exists(g_dir + L"\\engine\\granny2.dll"))
    {
        // The library that opens the game's model files comes from LSLib's own release, not from this setup.
        Say(L"Fetching the model reader from LSLib's release page…");
        const std::wstring tool = Temp(L"bg3modmaker_lslib.zip"), out = Temp(L"bg3modmaker_lslib");
        RemoveTree(out);
        CreateDirectoryW(out.c_str(), nullptr);
        bool ok = SUCCEEDED(URLDownloadToFileW(nullptr, g_source.c_str(), tool.c_str(), 0, nullptr)) &&
                  Run(L"\"" + Tar() + L"\" -xf \"" + tool + L"\" -C \"" + out + L"\" Packed/granny2.dll", 120000) &&
                  CopyFileW((out + L"\\Packed\\granny2.dll").c_str(), (g_dir + L"\\engine\\granny2.dll").c_str(), FALSE);
        DeleteFileW(tool.c_str());
        RemoveTree(out);
        if (!ok) g_note = L"The model reader could not be downloaded just now (no internet?). The app will offer to get it when you start it.";
    }

    if (g_error.empty() && !g_portable)
    {
        Say(L"Making shortcuts…");
        const std::wstring exe = g_dir + L"\\BG3ModMakerApp.exe", uninstaller = g_dir + L"\\Uninstall.exe";
        WriteUninstaller(uninstaller, programSize);
        Shortcut(Known(FOLDERID_Programs) + L"\\BG3 Mod Maker.lnk", exe, g_dir);
        if (g_desktop) Shortcut(Known(FOLDERID_Desktop) + L"\\BG3 Mod Maker.lnk", exe, g_dir);

        HKEY key;
        if (RegCreateKeyExW(HKEY_CURRENT_USER, UNINSTALL_KEY, 0, nullptr, 0, KEY_WRITE, nullptr, &key, nullptr) == ERROR_SUCCESS)
        {
            SetReg(key, L"DisplayName", APP);
            SetReg(key, L"DisplayVersion", VERSION);
            SetReg(key, L"Publisher", PUBLISHER);
            SetReg(key, L"InstallLocation", g_dir);
            SetReg(key, L"DisplayIcon", exe);
            SetReg(key, L"UninstallString", L"\"" + uninstaller + L"\" /uninstall");
            DWORD one = 1;
            RegSetValueExW(key, L"NoModify", 0, REG_DWORD, (const BYTE*)&one, sizeof one);
            RegSetValueExW(key, L"NoRepair", 0, REG_DWORD, (const BYTE*)&one, sizeof one);
            RegCloseKey(key);
        }
    }
    CoUninitialize();
    PostMessageW(g_window, WM_APP + 1, 0, 0);
    return 0;
}

static LRESULT CALLBACK WindowProc(HWND w, UINT m, WPARAM wp, LPARAM lp)
{
    if (m == WM_APP + 1) { DestroyWindow(w); return 0; }
    if (m == WM_CLOSE) return 0;   // not while files are being copied
    if (m == WM_DESTROY) { PostQuitMessage(0); return 0; }
    return DefWindowProcW(w, m, wp, lp);
}

/// The small window shown while the files are copied.
static void ShowProgress(HINSTANCE inst)
{
    WNDCLASSW wc = {};
    wc.lpfnWndProc = WindowProc;
    wc.hInstance = inst;
    wc.lpszClassName = L"BG3ModMakerSetup";
    wc.hbrBackground = (HBRUSH)(COLOR_WINDOW + 1);
    wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
    wc.hIcon = LoadIconW(inst, MAKEINTRESOURCEW(1));
    RegisterClassW(&wc);
    const int width = 460, height = 150;
    g_window = CreateWindowExW(0, wc.lpszClassName, L"Installing BG3 Mod Maker", WS_OVERLAPPED | WS_CAPTION,
        (GetSystemMetrics(SM_CXSCREEN) - width) / 2, (GetSystemMetrics(SM_CYSCREEN) - height) / 2, width, height, nullptr, nullptr, inst, nullptr);
    HFONT font = (HFONT)GetStockObject(DEFAULT_GUI_FONT);
    g_label = CreateWindowExW(0, L"STATIC", L"Starting…", WS_CHILD | WS_VISIBLE, 20, 22, width - 56, 22, g_window, nullptr, inst, nullptr);
    SendMessageW(g_label, WM_SETFONT, (WPARAM)font, TRUE);
    g_progress = CreateWindowExW(0, PROGRESS_CLASSW, nullptr, WS_CHILD | WS_VISIBLE | PBS_MARQUEE, 20, 54, width - 56, 18, g_window, nullptr, inst, nullptr);
    SendMessageW(g_progress, PBM_SETMARQUEE, TRUE, 30);
    ShowWindow(g_window, SW_SHOW);
    CloseHandle(CreateThread(nullptr, 0, Install, nullptr, 0, nullptr));
    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0)
    {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
}

static int Ask(const wchar_t* title, const wchar_t* main, const wchar_t* text, const TASKDIALOG_BUTTON* buttons, int count, PCWSTR icon, const wchar_t* tick = nullptr, BOOL* ticked = nullptr)
{
    TASKDIALOGCONFIG c = { sizeof c };
    c.dwFlags = TDF_ALLOW_DIALOG_CANCELLATION | TDF_POSITION_RELATIVE_TO_WINDOW | TDF_SIZE_TO_CONTENT;
    c.pszWindowTitle = title;
    c.pszMainInstruction = main;
    c.pszContent = text;
    c.pButtons = buttons;
    c.cButtons = count;
    c.pszMainIcon = icon;
    c.pszVerificationText = tick;
    if (tick && ticked && *ticked) c.dwFlags |= TDF_VERIFICATION_FLAG_CHECKED;
    int pressed = IDCANCEL;
    TaskDialogIndirect(&c, &pressed, nullptr, ticked);
    return pressed;
}

static int Uninstall()
{
    const TASKDIALOG_BUTTON buttons[] = { { IDYES, L"Uninstall" }, { IDCANCEL, L"Keep it" } };
    if (Ask(L"BG3 Mod Maker", L"Uninstall BG3 Mod Maker?",
            L"The app and its shortcuts are removed.\n\nYour mods (Documents\\BG3 Mod Maker) and the app's settings stay where they are. Mods you installed into the game are not touched either.",
            buttons, 2, TD_WARNING_ICON) != IDYES) return 0;
    Running(L"BG3ModMakerApp.exe", true);
    Running(L"BG3ModMaker.exe", true);
    wchar_t self[MAX_PATH * 4];
    GetModuleFileNameW(nullptr, self, ARRAYSIZE(self));
    PathRemoveFileSpecW(self);
    const std::wstring dir = self;
    // only ever a folder that holds the app: never anything else this program happens to be started from
    if (!Exists(dir + L"\\BG3ModMakerApp.exe"))
    {
        MessageBoxW(nullptr, L"BG3 Mod Maker was not found next to this uninstaller, so nothing was removed.", APP, MB_ICONINFORMATION);
        return 1;
    }
    DeleteFileW((Known(FOLDERID_Programs) + L"\\BG3 Mod Maker.lnk").c_str());
    DeleteFileW((Known(FOLDERID_Desktop) + L"\\BG3 Mod Maker.lnk").c_str());
    RegDeleteKeyW(HKEY_CURRENT_USER, UNINSTALL_KEY);
    // this program cannot delete itself while it runs: a helper waits a moment, then removes the folder
    std::wstring command = L"cmd.exe /c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + dir + L"\"";
    STARTUPINFOW si = { sizeof si };
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;
    PROCESS_INFORMATION pi = {};
    wchar_t temp[MAX_PATH];
    GetTempPathW(MAX_PATH, temp);
    if (CreateProcessW(nullptr, command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, temp, &si, &pi))
    {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
    MessageBoxW(nullptr, L"BG3 Mod Maker has been uninstalled.", APP, MB_ICONINFORMATION);
    return 0;
}

int WINAPI wWinMain(HINSTANCE inst, HINSTANCE, PWSTR args, int)
{
    INITCOMMONCONTROLSEX icc = { sizeof icc, ICC_PROGRESS_CLASS | ICC_STANDARD_CLASSES };
    InitCommonControlsEx(&icc);
    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    if (StrStrIW(args, L"/uninstall")) return Uninstall();

    g_dir = Known(FOLDERID_UserProgramFiles);
    if (g_dir.empty()) g_dir = Known(FOLDERID_LocalAppData) + L"\\Programs";
    g_dir += L"\\BG3 Mod Maker";

    // For people who script it:  /quiet  no questions   /dir=<folder>  where to put it
    //   /portable  only unpack (no shortcuts, not listed under Installed apps)   /nofetch  do not download the model reader
    //   /source=<address>  where the LSLib download comes from (for mirrors and testing)
    int count = 0;
    bool quiet = false;
    if (LPWSTR* list = CommandLineToArgvW(GetCommandLineW(), &count))
    {
        for (int i = 1; i < count; i++)
        {
            const std::wstring a = list[i];
            if (_wcsicmp(a.c_str(), L"/quiet") == 0) quiet = true;
            else if (_wcsicmp(a.c_str(), L"/portable") == 0) g_portable = true;
            else if (_wcsicmp(a.c_str(), L"/nofetch") == 0) g_fetch = false;
            else if (_wcsnicmp(a.c_str(), L"/dir=", 5) == 0 && a.size() > 5) g_dir = a.substr(5);
            else if (_wcsnicmp(a.c_str(), L"/source=", 8) == 0 && a.size() > 8) g_source = a.substr(8);
        }
        LocalFree(list);
    }
    if (quiet)
    {
        if (Running(L"BG3ModMakerApp.exe", false) && !g_portable) return 2;   // open: not replaced without asking
        g_desktop = false;
        ShowProgress(inst);
        return g_error.empty() ? 0 : 1;
    }

    const bool update = Exists(g_dir + L"\\BG3ModMakerApp.exe");
    const std::wstring text = std::wstring(update ? L"This updates the copy already on this computer. " : L"") +
        L"The app is installed for you only, in:\n" + g_dir +
        L"\n\nNo administrator rights are needed. Your game files are not changed. A small model reader (6 MB) is downloaded from LSLib's official release page during the install.";
    const TASKDIALOG_BUTTON buttons[] = { { IDOK, update ? L"Update" : L"Install" }, { IDCANCEL, L"Cancel" } };
    BOOL desktop = TRUE;
    const std::wstring heading = std::wstring(update ? L"Update BG3 Mod Maker to " : L"Install BG3 Mod Maker ") + VERSION + L"?";
    if (Ask(L"BG3 Mod Maker Setup", heading.c_str(), text.c_str(), buttons, 2, TD_INFORMATION_ICON, L"Put a shortcut on the desktop", &desktop) != IDOK) return 0;
    g_desktop = desktop != FALSE;

    if (Running(L"BG3ModMakerApp.exe", false) || Running(L"BG3ModMaker.exe", false))
    {
        const TASKDIALOG_BUTTON close[] = { { IDOK, L"Close it and go on" }, { IDCANCEL, L"Cancel" } };
        if (Ask(L"BG3 Mod Maker Setup", L"BG3 Mod Maker is open", L"It has to be closed before it can be replaced. Anything not saved in it is lost.", close, 2, TD_WARNING_ICON) != IDOK) return 0;
        Running(L"BG3ModMakerApp.exe", true);
        Running(L"BG3ModMaker.exe", true);
        Sleep(800);
    }

    ShowProgress(inst);

    if (!g_error.empty())
    {
        Ask(L"BG3 Mod Maker Setup", L"BG3 Mod Maker could not be installed", g_error.c_str(), nullptr, 0, TD_ERROR_ICON);
        return 1;
    }
    const TASKDIALOG_BUTTON done[] = { { IDOK, L"Start BG3 Mod Maker" }, { IDCANCEL, L"Close" } };
    const std::wstring finished = L"You can find it in the Start menu" + std::wstring(g_desktop ? L" and on the desktop" : L"") + L"." +
        (g_note.empty() ? L"" : L"\n\n" + g_note);
    if (Ask(L"BG3 Mod Maker Setup", L"BG3 Mod Maker is installed", finished.c_str(), done, 2, TD_INFORMATION_ICON) == IDOK)
        ShellExecuteW(nullptr, L"open", (g_dir + L"\\BG3ModMakerApp.exe").c_str(), nullptr, g_dir.c_str(), SW_SHOWNORMAL);
    return 0;
}
