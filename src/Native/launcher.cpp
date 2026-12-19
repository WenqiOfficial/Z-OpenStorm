#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <string>

namespace {
constexpr UINT trayMessage = WM_APP + 1;
constexpr wchar_t trayClass[] = L"ZOpenStorm.Idle";
const UINT taskbarCreated = RegisterWindowMessageW(L"TaskbarCreated");
NOTIFYICONDATAW tray{ sizeof(tray) };
std::wstring runtime;

bool launch(const std::wstring& arguments)
{
    auto path = runtime + L"\\ZOpenStorm.App.exe";
    std::wstring command = L"\"" + path + L"\" " + arguments;
    STARTUPINFOW start{ sizeof(start) };
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(path.c_str(), command.data(), nullptr, nullptr, FALSE, 0,
                        nullptr, runtime.c_str(), &start, &process)) {
        MessageBoxW(nullptr, L"无法启动 Runtime\\ZOpenStorm.App.exe", L"Z-OpenStorm", MB_ICONERROR);
        return false;
    }
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return true;
}

LRESULT CALLBACK handleMessage(HWND window, UINT message, WPARAM wp, LPARAM lp)
{
    if (message == taskbarCreated && Shell_NotifyIconW(NIM_ADD, &tray)) return 0;
    if (message == trayMessage && (lp == WM_RBUTTONUP || lp == WM_CONTEXTMENU)) {
        POINT point;
        GetCursorPos(&point);
        HMENU menu = CreatePopupMenu();
        AppendMenuW(menu, MF_STRING, 1, L"打开 Z-OpenStorm");
        AppendMenuW(menu, MF_STRING, 2, L"退出");
        SetForegroundWindow(window);
        int action = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, point.x, point.y, 0, window, nullptr);
        DestroyMenu(menu);
        if (action == 2) DestroyWindow(window);
        if (action != 1) return 0;
        lp = WM_LBUTTONUP;
    }
    if (message == taskbarCreated || (message == trayMessage && lp == WM_LBUTTONUP)) {
        if (launch(L"--resume")) DestroyWindow(window);
        return 0;
    }
    if (message == WM_DESTROY) {
        Shell_NotifyIconW(NIM_DELETE, &tray);
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(window, message, wp, lp);
}
}

int WINAPI wWinMain(HINSTANCE module, HINSTANCE, PWSTR arguments, int)
{
    wchar_t path[32768];
    auto length = GetModuleFileNameW(nullptr, path, ARRAYSIZE(path));
    if (!length || length >= ARRAYSIZE(path)) return 1;
    std::wstring root(path, length);
    runtime = root.substr(0, root.find_last_of(L'\\')) + L"\\Runtime";
    std::wstring args(arguments);
    if (args.rfind(L"--idle ", 0) != 0) {
        if (auto idle = FindWindowW(trayClass, nullptr); idle && args.find(L"--demo") == std::wstring::npos) {
            DWORD owner = 0;
            GetWindowThreadProcessId(idle, &owner);
            AllowSetForegroundWindow(owner);
            PostMessageW(idle, trayMessage, 0, WM_LBUTTONUP);
            return 0;
        }
        return launch(args) ? 0 : 1;
    }
    auto ready = OpenEventW(EVENT_MODIFY_STATE, FALSE, args.substr(7).c_str());
    if (!ready) return 2;
    WNDCLASSW type{};
    type.hInstance = module;
    type.lpfnWndProc = handleMessage;
    type.lpszClassName = trayClass;
    if (!RegisterClassW(&type)) return 3;
    tray.hWnd = CreateWindowExW(0, trayClass, L"", 0, 0, 0, 0, 0, nullptr, nullptr, module, nullptr);
    tray.uID = 1;
    tray.uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP;
    tray.uCallbackMessage = trayMessage;
    tray.hIcon = LoadIconW(module, MAKEINTRESOURCEW(1));
    wcscpy_s(tray.szTip, L"Z-OpenStorm");
    if (!tray.hWnd || !Shell_NotifyIconW(NIM_ADD, &tray)) return 4;
    SetEvent(ready);
    CloseHandle(ready);
    MSG message;
    while (GetMessageW(&message, nullptr, 0, 0) > 0) DispatchMessageW(&message);
    return 0;
}
