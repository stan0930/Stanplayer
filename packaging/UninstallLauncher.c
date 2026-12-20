#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <wchar.h>
#include "UninstallProduct.h"

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR arguments, int show)
{
    WCHAR installer[MAX_PATH];
    UINT length = GetSystemDirectoryW(installer, ARRAYSIZE(installer));
    if (!length || length >= ARRAYSIZE(installer) ||
        wcscat_s(installer, ARRAYSIZE(installer), L"\\msiexec.exe") != 0)
        goto launch_error;

    WCHAR command[MAX_PATH + 64];
    if (swprintf_s(command, ARRAYSIZE(command), L"\"%ls\" /x %ls", installer, STANPLAYER_PRODUCT_CODE) < 0)
        goto launch_error;

    STARTUPINFOW startup = { 0 };
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process;
    if (!CreateProcessW(installer, command, NULL, NULL, FALSE, 0, NULL, NULL, &startup, &process))
        goto launch_error;

    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return 0;

launch_error:
    MessageBoxW(NULL, L"无法启动卸载程序。请在 Windows 设置的“已安装的应用”中卸载 StanPlayer。",
                L"StanPlayer", MB_OK | MB_ICONERROR);
    return 1;
}
