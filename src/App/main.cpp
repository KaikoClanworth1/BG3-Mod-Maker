// BG3 Mod Maker: the Windows program.
//
// One window, like any desktop app. It starts the mod maker's engine (engine\BG3ModMaker.exe, which does the
// work: reading the game, converting models, building mods) as a hidden helper on this computer, shows the
// engine's pages inside its own window (WebView2), and gives those pages what a web page cannot have:
// Windows' own folder and file pickers. Closing the window stops the engine.
//
//   BG3ModMakerApp.exe            the app
//   BG3ModMakerApp.exe --smoke    start hidden, load the first page, write the result to smoke.log, exit
//                                 (a check that takes no focus)

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <winhttp.h>
#include <wrl.h>
#include <string>
#include <thread>
#include <atomic>
#include "WebView2.h"

using Microsoft::WRL::Callback;
using Microsoft::WRL::ComPtr;

namespace {

const wchar_t* kClass = L"BG3ModMakerAppWindow";
const wchar_t* kTitle = L"BG3 Mod Maker";
const UINT WM_ENGINE_READY = WM_APP + 1;   // wParam: 1 ready, 0 failed
const UINT_PTR kSmokeTimer = 1;
const UINT_PTR kUpdateTimer = 2;
bool g_updating = false;
bool g_updated = false;       // an engine update went through since the start
bool g_smokeUpdate = false;   // --smoke-update: the hidden check waits for an engine update before it ends

HWND g_hwnd = nullptr;
HANDLE g_job = nullptr;
HANDLE g_engine = nullptr;
int g_port = 0;
bool g_smoke = false;
std::wstring g_status = L"Starting the mod maker…";
std::wstring g_dataDir;     // %APPDATA%\BG3ModMaker
ComPtr<ICoreWebView2Controller> g_controller;
ComPtr<ICoreWebView2> g_web;

std::wstring ExeDir() {
    wchar_t path[MAX_PATH * 4];
    GetModuleFileNameW(nullptr, path, ARRAYSIZE(path));
    PathRemoveFileSpecW(path);
    return path;
}

std::wstring KnownFolder(REFKNOWNFOLDERID id) {
    PWSTR p = nullptr;
    std::wstring result;
    if (SUCCEEDED(SHGetKnownFolderPath(id, KF_FLAG_CREATE, nullptr, &p))) result = p;
    CoTaskMemFree(p);
    return result;
}

void Log(const std::wstring& line) {
    std::wstring path = g_dataDir + (g_smoke ? L"\\smoke.log" : L"\\app.log");
    HANDLE f = CreateFileW(path.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ, nullptr, OPEN_ALWAYS, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    int n = WideCharToMultiByte(CP_UTF8, 0, line.c_str(), (int)line.size(), nullptr, 0, nullptr, nullptr);
    std::string utf8(n, 0);
    WideCharToMultiByte(CP_UTF8, 0, line.c_str(), (int)line.size(), utf8.data(), n, nullptr, nullptr);
    utf8 += "\r\n";
    DWORD written;
    WriteFile(f, utf8.data(), (DWORD)utf8.size(), &written, nullptr);
    CloseHandle(f);
}

// ---------------------------------------------------------------- Start menu

// A Start menu entry that points at this program, made on first start and corrected when the folder moved.
bool EnsureShortcut() {
    wchar_t exe[MAX_PATH * 4];
    GetModuleFileNameW(nullptr, exe, ARRAYSIZE(exe));
    std::wstring link = KnownFolder(FOLDERID_Programs) + L"\\BG3 Mod Maker.lnk";
    ComPtr<IShellLinkW> shortcut;
    if (FAILED(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&shortcut)))) return false;
    ComPtr<IPersistFile> file;
    if (FAILED(shortcut.As(&file))) return false;
    if (PathFileExistsW(link.c_str()) && SUCCEEDED(file->Load(link.c_str(), STGM_READ))) {
        wchar_t target[MAX_PATH * 4] = L"";
        shortcut->GetPath(target, ARRAYSIZE(target), nullptr, SLGP_RAWPATH);
        if (_wcsicmp(target, exe) == 0) return true;   // already right
    }
    shortcut->SetPath(exe);
    shortcut->SetWorkingDirectory(ExeDir().c_str());
    shortcut->SetIconLocation(exe, 0);
    shortcut->SetDescription(L"Make Baldur's Gate 3 mods: races, outfits, hair and more");
    bool ok = SUCCEEDED(file->Save(link.c_str(), TRUE));
    Log(std::wstring(ok ? L"Start menu shortcut written: " : L"Start menu shortcut could not be written: ") + link);
    return ok;
}

// ---------------------------------------------------------------- the engine

// The engine's usual port when it is free, else one Windows hands out.
int PickPort() {
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return 5088;
    int chosen = 0;
    for (int attempt : {5088, 0}) {
        SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
        if (s == INVALID_SOCKET) break;
        sockaddr_in addr{};
        addr.sin_family = AF_INET;
        addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
        addr.sin_port = htons((u_short)attempt);
        if (bind(s, (sockaddr*)&addr, sizeof(addr)) == 0) {
            int len = sizeof(addr);
            getsockname(s, (sockaddr*)&addr, &len);
            chosen = ntohs(addr.sin_port);
        }
        closesocket(s);
        if (chosen) break;
    }
    WSACleanup();
    return chosen ? chosen : 5088;
}

std::wstring EnginePath() {
    wchar_t custom[MAX_PATH * 4];
    if (GetEnvironmentVariableW(L"BG3MM_ENGINE", custom, ARRAYSIZE(custom)) > 0 && PathFileExistsW(custom)) return custom;
    return ExeDir() + L"\\engine\\BG3ModMaker.exe";
}

bool StartEngine(std::wstring& error) {
    std::wstring exe = EnginePath();
    if (!PathFileExistsW(exe.c_str())) {
        error = L"The mod maker's engine is missing:\n" + exe + L"\n\nUnpack the whole BG3 Mod Maker folder again.";
        return false;
    }
    if (!g_port) g_port = PickPort();   // a restarted engine keeps its address, so the page keeps its place
    SetEnvironmentVariableW(L"BG3MM_PORT", std::to_wstring(g_port).c_str());

    // Whatever happens to this program, the engine goes with it.
    g_job = CreateJobObjectW(nullptr, nullptr);
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
    SetInformationJobObject(g_job, JobObjectExtendedLimitInformation, &limits, sizeof(limits));

    SECURITY_ATTRIBUTES inherit{sizeof(inherit), nullptr, TRUE};
    HANDLE log = CreateFileW((g_dataDir + L"\\engine.log").c_str(), GENERIC_WRITE, FILE_SHARE_READ, &inherit, CREATE_ALWAYS, 0, nullptr);

    wchar_t dir[MAX_PATH * 4];
    wcscpy_s(dir, exe.c_str());
    PathRemoveFileSpecW(dir);
    std::wstring command = L"\"" + exe + L"\" --no-browser";
    STARTUPINFOW si{sizeof(si)};
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdOutput = log;
    si.hStdError = log;
    PROCESS_INFORMATION pi{};
    BOOL ok = CreateProcessW(exe.c_str(), command.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW | CREATE_SUSPENDED, nullptr, dir, &si, &pi);
    if (log != INVALID_HANDLE_VALUE) CloseHandle(log);
    if (!ok) {
        error = L"The mod maker's engine could not be started (Windows error " + std::to_wstring(GetLastError()) + L"):\n" + exe;
        return false;
    }
    AssignProcessToJobObject(g_job, pi.hProcess);
    ResumeThread(pi.hThread);
    CloseHandle(pi.hThread);
    g_engine = pi.hProcess;
    return true;
}

bool EngineAnswers() {
    bool ok = false;
    HINTERNET session = WinHttpOpen(L"BG3ModMakerApp", WINHTTP_ACCESS_TYPE_NO_PROXY, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!session) return false;
    WinHttpSetTimeouts(session, 1000, 1000, 2000, 2000);
    if (HINTERNET connect = WinHttpConnect(session, L"127.0.0.1", (INTERNET_PORT)g_port, 0)) {
        if (HINTERNET request = WinHttpOpenRequest(connect, L"GET", L"/api/status", nullptr, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, 0)) {
            if (WinHttpSendRequest(request, WINHTTP_NO_ADDITIONAL_HEADERS, 0, WINHTTP_NO_REQUEST_DATA, 0, 0, 0) && WinHttpReceiveResponse(request, nullptr)) {
                DWORD status = 0, size = sizeof(status);
                WinHttpQueryHeaders(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &status, &size, WINHTTP_NO_HEADER_INDEX);
                ok = status == 200;
            }
            WinHttpCloseHandle(request);
        }
        WinHttpCloseHandle(connect);
    }
    WinHttpCloseHandle(session);
    return ok;
}

void WaitForEngine() {
    for (int i = 0; i < 240; i++) {   // up to a minute
        if (EngineAnswers()) { PostMessageW(g_hwnd, WM_ENGINE_READY, 1, 0); return; }
        if (WaitForSingleObject(g_engine, 250) == WAIT_OBJECT_0) break;   // it stopped by itself
    }
    PostMessageW(g_hwnd, WM_ENGINE_READY, 0, 0);
}

// ---------------------------------------------------------------- a newer engine, swapped in while the app is open

// A newer engine arrives as a folder "engine.new" beside the program, complete once it holds a file
// "update.ready". The app then stops its engine, puts the new folder in its place (the one before stays as
// "engine.old"), starts it on the same address and reloads the page, which comes back where the user was.
void Fail(const std::wstring& why);

void RemoveFolder(const std::wstring& path) {
    if (!PathFileExistsW(path.c_str())) return;
    std::wstring from = path + L'\0';   // the list SHFileOperation wants ends with two zeros
    SHFILEOPSTRUCTW op{};
    op.wFunc = FO_DELETE;
    op.pFrom = from.c_str();
    op.fFlags = FOF_NO_UI;
    SHFileOperationW(&op);
}

bool UpdateWaiting() {
    return !g_updating && g_engine && g_web && PathFileExistsW((ExeDir() + L"\\engine.new\\update.ready").c_str())
        && PathFileExistsW((ExeDir() + L"\\engine.new\\BG3ModMaker.exe").c_str());
}

void SwapEngine() {
    std::wstring dir = ExeDir();
    g_updating = true;
    Log(L"update: a newer engine is waiting");
    g_status = L"Updating the mod maker…";
    if (g_controller) g_controller->put_IsVisible(FALSE);
    InvalidateRect(g_hwnd, nullptr, TRUE);
    UpdateWindow(g_hwnd);

    if (g_job) { CloseHandle(g_job); g_job = nullptr; }   // stops the engine
    if (g_engine) { WaitForSingleObject(g_engine, 15000); CloseHandle(g_engine); g_engine = nullptr; }

    RemoveFolder(dir + L"\\engine.old");
    bool moved = false;
    for (int i = 0; i < 40 && !moved; i++) {   // its files can stay held for a moment after it stops
        moved = MoveFileW((dir + L"\\engine").c_str(), (dir + L"\\engine.old").c_str()) != 0;
        if (!moved) Sleep(250);
    }
    if (moved && !MoveFileW((dir + L"\\engine.new").c_str(), (dir + L"\\engine").c_str())) {
        MoveFileW((dir + L"\\engine.old").c_str(), (dir + L"\\engine").c_str());   // back to the one that worked
        moved = false;
    }
    if (moved) DeleteFileW((dir + L"\\engine\\update.ready").c_str());
    else DeleteFileW((dir + L"\\engine.new\\update.ready").c_str());   // not again every two seconds
    Log(moved ? L"update: the new engine is in place" : L"update: could not swap the folders; the engine as it was starts again");

    std::wstring error;
    if (StartEngine(error)) std::thread(WaitForEngine).detach();
    else Fail(error);
}

// ---------------------------------------------------------------- Windows' own pickers, for the page

std::wstring JsonString(const std::wstring& s) {
    std::wstring out = L"\"";
    for (wchar_t c : s) {
        if (c == L'\\' || c == L'"') { out += L'\\'; out += c; }
        else if (c < 0x20) { wchar_t buf[8]; swprintf_s(buf, L"\\u%04x", c); out += buf; }
        else out += c;
    }
    return out + L"\"";
}

// A folder, or (with a filter such as "exe") a file. Empty when the user cancels.
std::wstring Pick(bool folder, const std::wstring& title, const std::wstring& start, const std::wstring& extension) {
    std::wstring result;
    ComPtr<IFileOpenDialog> dialog;
    if (FAILED(CoCreateInstance(CLSID_FileOpenDialog, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dialog)))) return result;
    DWORD options = 0;
    dialog->GetOptions(&options);
    dialog->SetOptions(options | FOS_FORCEFILESYSTEM | (folder ? FOS_PICKFOLDERS : FOS_FILEMUSTEXIST));
    if (!title.empty()) dialog->SetTitle(title.c_str());
    std::wstring pattern = L"*." + extension;
    COMDLG_FILTERSPEC filter[] = {{pattern.c_str(), pattern.c_str()}};
    if (!folder && !extension.empty()) dialog->SetFileTypes(1, filter);
    if (!start.empty()) {
        std::wstring dir = start;
        DWORD attributes = GetFileAttributesW(dir.c_str());
        if (attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY)) {
            size_t slash = dir.find_last_of(L"\\/");
            if (slash != std::wstring::npos) dir.resize(slash);
        }
        ComPtr<IShellItem> item;
        if (SUCCEEDED(SHCreateItemFromParsingName(dir.c_str(), nullptr, IID_PPV_ARGS(&item)))) dialog->SetFolder(item.Get());
    }
    if (dialog->Show(g_hwnd) != S_OK) return result;
    ComPtr<IShellItem> chosen;
    if (FAILED(dialog->GetResult(&chosen))) return result;
    PWSTR path = nullptr;
    if (SUCCEEDED(chosen->GetDisplayName(SIGDN_FILESYSPATH, &path))) result = path;
    CoTaskMemFree(path);
    return result;
}

// The page sends "pick|<id>|folder or file|<extension>|<title>|<start path>"; the answer goes back as
// {"type":"picked","id":<id>,"path":"..." or null}.
void OnPageMessage(const std::wstring& message) {
    std::wstring parts[6];
    size_t at = 0;
    for (int i = 0; i < 6; i++) {
        size_t bar = i < 5 ? message.find(L'|', at) : std::wstring::npos;
        parts[i] = message.substr(at, bar == std::wstring::npos ? std::wstring::npos : bar - at);
        if (bar == std::wstring::npos) break;
        at = bar + 1;
    }
    if (parts[0] != L"pick" || !g_web) return;
    std::wstring path = Pick(parts[2] != L"file", parts[4], parts[5], parts[3]);
    std::wstring id;
    for (wchar_t c : parts[1]) if (c >= L'0' && c <= L'9') id += c;
    if (id.empty()) return;
    std::wstring reply = L"{\"type\":\"picked\",\"id\":" + id + L",\"path\":" + (path.empty() ? L"null" : JsonString(path)) + L"}";
    g_web->PostWebMessageAsJson(reply.c_str());
}

// ---------------------------------------------------------------- the window

void Resize() {
    if (!g_controller) return;
    RECT r;
    GetClientRect(g_hwnd, &r);
    g_controller->put_Bounds(r);
}

void Fail(const std::wstring& why) {
    Log(L"failed: " + why);
    if (g_smoke) { DestroyWindow(g_hwnd); return; }
    g_status = why;
    InvalidateRect(g_hwnd, nullptr, TRUE);
}

void StartWebView() {
    std::wstring userData = KnownFolder(FOLDERID_LocalAppData) + L"\\BG3ModMaker\\WebView";
    HRESULT hr = CreateCoreWebView2EnvironmentWithOptions(nullptr, userData.c_str(), nullptr,
        Callback<ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler>([](HRESULT result, ICoreWebView2Environment* env) -> HRESULT {
            if (FAILED(result) || !env) { Fail(L"The page viewer (Microsoft Edge WebView2) could not be started. Install the WebView2 Runtime from Microsoft and start the mod maker again."); return S_OK; }
            env->CreateCoreWebView2Controller(g_hwnd,
                Callback<ICoreWebView2CreateCoreWebView2ControllerCompletedHandler>([](HRESULT result, ICoreWebView2Controller* controller) -> HRESULT {
                    if (FAILED(result) || !controller) { Fail(L"The page viewer could not be put in the window."); return S_OK; }
                    g_controller = controller;
                    g_controller->get_CoreWebView2(&g_web);
                    Resize();

                    EventRegistrationToken token;
                    g_web->add_WebMessageReceived(Callback<ICoreWebView2WebMessageReceivedEventHandler>(
                        [](ICoreWebView2*, ICoreWebView2WebMessageReceivedEventArgs* args) -> HRESULT {
                            PWSTR text = nullptr;
                            if (SUCCEEDED(args->TryGetWebMessageAsString(&text)) && text) OnPageMessage(text);
                            CoTaskMemFree(text);
                            return S_OK;
                        }).Get(), &token);

                    // A link that wants a window of its own belongs in the user's browser.
                    g_web->add_NewWindowRequested(Callback<ICoreWebView2NewWindowRequestedEventHandler>(
                        [](ICoreWebView2*, ICoreWebView2NewWindowRequestedEventArgs* args) -> HRESULT {
                            PWSTR uri = nullptr;
                            if (SUCCEEDED(args->get_Uri(&uri)) && uri && (wcsncmp(uri, L"http://", 7) == 0 || wcsncmp(uri, L"https://", 8) == 0))
                                ShellExecuteW(nullptr, L"open", uri, nullptr, nullptr, SW_SHOWNORMAL);
                            CoTaskMemFree(uri);
                            args->put_Handled(TRUE);
                            return S_OK;
                        }).Get(), &token);

                    g_web->add_NavigationCompleted(Callback<ICoreWebView2NavigationCompletedEventHandler>(
                        [](ICoreWebView2*, ICoreWebView2NavigationCompletedEventArgs* args) -> HRESULT {
                            BOOL ok = FALSE;
                            args->get_IsSuccess(&ok);
                            if (!g_smoke) return S_OK;
                            // the check: is the page there, and does it know it runs inside the app
                            g_web->ExecuteScript(L"document.title + ' | root children ' + (document.getElementById('root')?.children.length ?? -1) + ' | app ' + !!(window.chrome && window.chrome.webview)",
                                Callback<ICoreWebView2ExecuteScriptCompletedHandler>([ok](HRESULT, LPCWSTR json) -> HRESULT {
                                    Log(std::wstring(g_updated ? L"page loaded after update: " : L"page loaded: ") + (ok ? L"yes" : L"no") + L" | port " + std::to_wstring(g_port) + L" | " + (json ? json : L""));
                                    if (!g_smokeUpdate || g_updated) DestroyWindow(g_hwnd);
                                    return S_OK;
                                }).Get());
                            return S_OK;
                        }).Get(), &token);

                    std::wstring url = L"http://127.0.0.1:" + std::to_wstring(g_port) + L"/";
                    g_web->Navigate(url.c_str());
                    return S_OK;
                }).Get());
            return S_OK;
        }).Get());
    if (FAILED(hr)) Fail(L"The page viewer (Microsoft Edge WebView2) is not installed. Install the WebView2 Runtime from Microsoft and start the mod maker again.");
}

LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    switch (msg) {
    case WM_ENGINE_READY:
        if (wParam && g_web) {
            // the engine is back after an update: show the page again, the newest one
            Log(L"update: the engine answers again");
            g_updating = false;
            g_updated = true;
            g_controller->put_IsVisible(TRUE);
            g_web->Reload();
        }
        else if (wParam) StartWebView();
        else Fail(L"The mod maker's engine did not start.\nIts messages are in " + g_dataDir + L"\\engine.log");
        return 0;
    case WM_SIZE:
        Resize();
        return 0;
    case WM_TIMER:
        if (wParam == kSmokeTimer) { Log(L"timed out waiting for the page"); DestroyWindow(hwnd); }
        if (wParam == kUpdateTimer && UpdateWaiting()) SwapEngine();
        return 0;
    case WM_PAINT: {
        PAINTSTRUCT ps;
        HDC dc = BeginPaint(hwnd, &ps);
        RECT r;
        GetClientRect(hwnd, &r);
        HBRUSH back = CreateSolidBrush(RGB(11, 18, 32));
        FillRect(dc, &r, back);
        DeleteObject(back);
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, RGB(200, 210, 230));
        HFONT font = CreateFontW(-MulDiv(12, GetDpiForWindow(hwnd), 72), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, L"Segoe UI");
        HGDIOBJ old = SelectObject(dc, font);
        RECT text = r;
        DrawTextW(dc, g_status.c_str(), -1, &text, DT_CENTER | DT_WORDBREAK | DT_CALCRECT);
        int height = text.bottom - text.top;
        text = r;
        text.top = (r.bottom - height) / 2;
        DrawTextW(dc, g_status.c_str(), -1, &text, DT_CENTER | DT_WORDBREAK);
        SelectObject(dc, old);
        DeleteObject(font);
        EndPaint(hwnd, &ps);
        return 0;
    }
    case WM_ERASEBKGND:
        return 1;
    case WM_DESTROY:
        g_web.Reset();
        if (g_controller) { g_controller->Close(); g_controller.Reset(); }
        if (g_job) CloseHandle(g_job);   // stops the engine
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

} // namespace

int APIENTRY wWinMain(HINSTANCE instance, HINSTANCE, LPWSTR commandLine, int show) {
    g_smoke = wcsstr(commandLine, L"--smoke") != nullptr;
    g_smokeUpdate = wcsstr(commandLine, L"--smoke-update") != nullptr;
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);

    wchar_t custom[MAX_PATH * 4];
    g_dataDir = GetEnvironmentVariableW(L"BG3MM_DATA", custom, ARRAYSIZE(custom)) > 0 ? custom : KnownFolder(FOLDERID_RoamingAppData) + L"\\BG3ModMaker";
    CreateDirectoryW(g_dataDir.c_str(), nullptr);
    if (g_smoke) DeleteFileW((g_dataDir + L"\\smoke.log").c_str());

    // "--shortcut" only writes the Start menu entry; a normal start makes sure it is there.
    if (wcsstr(commandLine, L"--shortcut")) { bool ok = EnsureShortcut(); CoUninitialize(); return ok ? 0 : 1; }
    if (!g_smoke) EnsureShortcut();

    // One mod maker at a time: a second start brings the first one to the front.
    HANDLE once = CreateMutexW(nullptr, TRUE, g_smoke ? L"BG3ModMakerApp.Smoke" : L"BG3ModMakerApp.Running");
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        if (HWND other = FindWindowW(kClass, nullptr)) {
            if (IsIconic(other)) ShowWindow(other, SW_RESTORE);
            SetForegroundWindow(other);
        }
        return 0;
    }

    WNDCLASSEXW wc{sizeof(wc)};
    wc.lpfnWndProc = WndProc;
    wc.hInstance = instance;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.hIcon = LoadIconW(instance, MAKEINTRESOURCEW(1));
    if (!wc.hIcon) wc.hIcon = LoadIconW(nullptr, IDI_APPLICATION);
    wc.hIconSm = (HICON)LoadImageW(instance, MAKEINTRESOURCEW(1), IMAGE_ICON, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), 0);
    wc.lpszClassName = kClass;
    RegisterClassExW(&wc);

    g_hwnd = CreateWindowExW(0, kClass, kTitle, WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT, 1500, 950, nullptr, nullptr, instance, nullptr);
    if (!g_hwnd) return 1;
    if (!g_smoke) {
        ShowWindow(g_hwnd, show == SW_SHOWDEFAULT || show == SW_SHOWNORMAL ? SW_SHOWMAXIMIZED : show);
        UpdateWindow(g_hwnd);
    } else {
        SetTimer(g_hwnd, kSmokeTimer, 90000, nullptr);
    }

    // what a newer program left behind when it took this one's place
    DeleteFileW((ExeDir() + L"\\BG3ModMakerApp.old.exe").c_str());

    std::wstring error;
    if (StartEngine(error)) std::thread(WaitForEngine).detach();
    else Fail(error);
    SetTimer(g_hwnd, kUpdateTimer, 2000, nullptr);

    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
    if (once) CloseHandle(once);
    CoUninitialize();
    return 0;
}
