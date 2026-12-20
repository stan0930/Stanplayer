#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <wchar.h>

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR arguments, int show)
{
    WCHAR application[MAX_PATH];
    DWORD length = GetModuleFileNameW(NULL, application, ARRAYSIZE(application));
    if (!length || length >= ARRAYSIZE(application))
        goto launch_error;

    WCHAR *separator = wcsrchr(application, L'\\');
    if (!separator || wcscpy_s(separator + 1, ARRAYSIZE(application) - (separator + 1 - application),
                               L"app\\Play.exe") != 0)
        goto launch_error;

    STARTUPINFOW startup = { 0 };
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process;
    WCHAR command[MAX_PATH * 128];
    if (swprintf_s(command, ARRAYSIZE(command), L"\"%ls\" %ls", application, arguments) < 0)
        goto launch_error;
    if (!CreateProcessW(application, command, NULL, NULL, FALSE, 0, NULL, NULL, &startup, &process))
        goto launch_error;

    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return 0;

launch_error:
    MessageBoxW(NULL, L"Could not start StanPlayer. Extract the entire ZIP and keep the app folder beside StanPlayer.exe.",
                L"StanPlayer", MB_OK | MB_ICONERROR);
    return 1;
}
