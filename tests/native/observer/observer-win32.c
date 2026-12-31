// Test-only Win32 ABI for the Observer. Every hook and window handle is synthetic.
#include <stdint.h>
#include <stddef.h>
#include <wchar.h>

#define EXPORT __declspec(dllexport)

typedef intptr_t Handle;
typedef struct { int x, y; } Point;
typedef struct { int left, top, right, bottom; } Rect;
typedef struct { unsigned size, flags, show; Point min, max; Rect normal; } Placement;
typedef struct { unsigned size; Rect monitor, work; unsigned flags; } MonitorInfo;
typedef struct { unsigned size; Rect bar; unsigned state[6]; Rect bounds[6]; } TitleInfo;
typedef struct { Point point; unsigned data, flags, time; uintptr_t extra; } MouseData;
typedef struct { unsigned key, scan, flags, time; uintptr_t extra; } KeyData;
typedef struct {
    unsigned size, flags;
    Handle active, focus, capture, menu_owner, move_size, caret;
    Rect caret_bounds;
} GuiThreadInfo;
typedef Handle (*InputHook)(int, Handle, void *);
typedef void (*EventHook)(Handle, unsigned, Handle, int, int, unsigned, unsigned);
typedef int (*WindowCallback)(Handle, Handle);
typedef int (*MonitorCallback)(Handle, Handle, Rect *, Handle);

enum { root = 101, child = 102, other = 103, next_hook = 73 };
enum { hit_test = 0x84, title_info = 0x33f, client_hit = 1, caption_hit = 2 };
enum { no_owned_window, tool_palette, confirmation_dialog, unavailable_owner };

static Handle foreground = root, logical = root, physical = root;
// Casting this ID to a managed int gives -1, which never selects a real process.
static unsigned target_pid = UINT32_MAX;
static unsigned show = 1;
static int root_hit = client_hit, child_hit = caption_hit;
static int shift_pressed;
static int win_pressed, root_title_fails, child_reparents;
static int thread_lookup_fails;
static int snap_style;
static int root_destroyed;
static int root_hidden;
static int root_disabled;
static int other_borderless;
static Handle other_owner;
static int title_buttons = 1;
static Point cursor = { 10, 10 };
static int cursor_reads;
static InputHook mouse_hook, key_hook;
static EventHook event_hook;
static unsigned tick;
static int standard_windows;
static int generic_window_ready;
static wchar_t windows_directory[520];
extern char __ImageBase;

EXPORT void FixtureStandardWindows(const wchar_t *directory) {
    standard_windows = directory != NULL;
    if (directory) wcscpy_s(windows_directory, 520, directory);
}

EXPORT void FixtureNewAppWindow(int ready) { generic_window_ready = ready; }

EXPORT void FixtureTargets(Handle front, Handle logical_hit, Handle physical_hit) {
    foreground = front;
    logical = logical_hit;
    physical = physical_hit;
}

EXPORT void FixtureProcess(unsigned pid) { target_pid = pid ? pid : UINT32_MAX; }

EXPORT void FixtureHit(int root_value, int child_value, int title_fails, int reparent) {
    root_hit = root_value;
    child_hit = child_value;
    root_title_fails = title_fails;
    child_reparents = reparent;
}

EXPORT void FixtureState(unsigned window_state, int win) {
    show = window_state;
    win_pressed = win;
}

EXPORT void FixturePointer(int x, int y) {
    cursor = (Point){ x, y };
    cursor_reads = 0;
}
EXPORT int FixturePointerReads(void) { return cursor_reads; }
EXPORT void FixtureSnapStyle(int enabled) { snap_style = enabled; }
EXPORT void FixtureThreadLookupFails(int fails) { thread_lookup_fails = fails; }

EXPORT Handle FixtureMouseAt(int code, Handle message, unsigned flags, int x, int y) {
    MouseData data = { { x, y }, 0, flags, ++tick, 0 };
    return mouse_hook(code, message, &data);
}

EXPORT Handle FixtureMouse(int code, Handle message, unsigned flags) {
    return FixtureMouseAt(code, message, flags, 10, 10);
}

EXPORT void FixtureRootDestroyed(int destroyed) { root_destroyed = destroyed; }
EXPORT void FixtureRootHidden(int hidden) { root_hidden = hidden; }
EXPORT void FixtureOtherBorderless(int enabled) { other_borderless = enabled; }
EXPORT void FixtureOwnedWindow(int scenario) {
    root_disabled = scenario == confirmation_dialog;
    other_owner = scenario == unavailable_owner ? 900 : root;
    if (scenario == no_owned_window) other_owner = 0;
}
EXPORT void FixtureTitleButtons(int enabled) { title_buttons = enabled; }

EXPORT Handle FixtureKey(int code, Handle message, unsigned key, unsigned flags) {
    KeyData data = { key, 0, flags, ++tick, 0 };
    return key_hook(code, message, &data);
}

EXPORT void FixtureEvent(unsigned kind, Handle window, int object, int component) {
    event_hook(1, kind, window, object, component, 1, ++tick);
}

#pragma comment(linker, "/export:GetModuleHandleW=FixtureGetModuleHandle")
#pragma comment(linker, "/export:OpenProcess=FixtureOpenProcess")
#pragma comment(linker, "/export:CloseHandle=FixtureCloseHandle")
Handle FixtureGetModuleHandle(const wchar_t *name) { return (Handle)&__ImageBase; }
EXPORT int IsWindowArranged(Handle window) { return 0; }
EXPORT int GetSystemMetrics(int index) { return 0; }
EXPORT Handle SetThreadDpiAwarenessContext(Handle context) { return -4; }
EXPORT int SystemParametersInfoW(unsigned action, unsigned param, int *out, unsigned flags) {
    *out = 8;
    return 1;
}

EXPORT int EnumWindows(WindowCallback callback, Handle data) {
    if (standard_windows) {
        for (Handle window = 710; window <= 722; window++)
            if (!callback(window, data)) return 0;
        return !generic_window_ready || callback(723, data);
    }
    return callback(root, data) && callback(other, data);
}

EXPORT int EnumChildWindows(Handle window, WindowCallback callback, Handle data) {
    return window == 713 && callback(711, data);
}

EXPORT Handle SetWindowsHookExW(int kind, InputHook callback, Handle module, unsigned thread) {
    if (kind == 14) mouse_hook = callback;
    if (kind == 13) key_hook = callback;
    return kind;
}

EXPORT int UnhookWindowsHookEx(Handle hook) { return 1; }
EXPORT Handle CallNextHookEx(Handle hook, int code, Handle message, void *data) { return next_hook; }
EXPORT int UnhookWinEvent(Handle hook) { return 1; }

EXPORT Handle SetWinEventHook(unsigned min, unsigned max, Handle module, EventHook callback,
                             unsigned pid, unsigned thread, unsigned flags) {
    event_hook = callback;
    return min;
}

EXPORT Handle GetAncestor(Handle window, unsigned flags) {
    if (flags == 3 && window == other) return other_owner ? other_owner : other;
    return window == child ? (child_reparents == 2 ? other : root) : window;
}

EXPORT Handle GetForegroundWindow(void) { return foreground; }
EXPORT int GetGUIThreadInfo(unsigned thread, GuiThreadInfo *info) {
    info->active = foreground;
    info->focus = foreground;
    return 1;
}
EXPORT Handle GetDesktopWindow(void) { return 1; }
EXPORT Handle GetShellWindow(void) { return 2; }
EXPORT Handle GetWindow(Handle window, unsigned command) {
    return window == other && command == 4 ? other_owner : 0;
}
int FixtureTrayVisible(void);
EXPORT Handle FindWindowW(const wchar_t *class_name, const wchar_t *name) {
    return class_name && wcscmp(class_name, L"Shell_TrayWnd") == 0 ? 620 : 2;
}
EXPORT Handle WindowFromPoint(Point point) { return logical; }
EXPORT Handle WindowFromPhysicalPoint(Point point) { return physical; }
static int FixtureAppVisible(Handle window) {
    return window == 723 ? generic_window_ready : window != 716;
}

EXPORT int IsWindowVisible(Handle window) {
    if (standard_windows && window >= 710 && window <= 723) return FixtureAppVisible(window);
    return window == 620 ? FixtureTrayVisible() :
        (window == root && !root_destroyed && !root_hidden) || window == other;
}
EXPORT int IsWindow(Handle window) {
    return window == child || (window == root && !root_destroyed) || window == other;
}
EXPORT int IsWindowEnabled(Handle window) {
    return window == root && root_disabled ? 0 : IsWindow(window);
}
EXPORT int IsIconic(Handle window) { return show == 2; }
EXPORT int IsZoomed(Handle window) { return show == 3; }
EXPORT uint32_t GetDpiForWindow(Handle window) { return 96; }
EXPORT uint32_t GetDoubleClickTime(void) { return 500; }
EXPORT void FixtureShift(int pressed) { shift_pressed = pressed; }
EXPORT short GetAsyncKeyState(int key) {
    if (key == 0x10 && shift_pressed) return (short)0x8000;
    return key == 0x5b && win_pressed ? (short)0x8000 : 0;
}

EXPORT int GetPhysicalCursorPos(Point *point) {
    ++cursor_reads;
    *point = cursor;
    return 1;
}

static int IsFixtureApp(Handle window) {
    if (window == 723) return generic_window_ready;
    return window == 2 || (window >= 710 && window <= 722);
}

EXPORT unsigned GetWindowThreadProcessId(Handle window, unsigned *pid) {
    if (standard_windows && IsFixtureApp(window)) {
        *pid = window == 719 ? 2 : (unsigned)window;
        return window == 717 ? 0 : 1;
    }
    *pid = IsWindow(window) ? target_pid : 0;
    // Simulate an unusable lookup with nonzero output. Callers must check the thread ID.
    return *pid && !thread_lookup_fails ? 1 : 0;
}

EXPORT Handle GetWindowLongPtrW(Handle window, int index) {
    if (window == other && other_borderless) return 0;
    return index == -16 ? 0x00c00000 | (snap_style ? 0x00050000 : 0) : 0;
}

EXPORT int GetClassNameW(Handle window, wchar_t *name, int maximum) {
    const wchar_t *value = L"ObserverFixture";
    if (window == 701) value = L"#32768";
    if (standard_windows) {
        if (window == 710 || window == 718 || window == 720) value = L"CabinetWClass";
        if (window == 713) value = L"ApplicationFrameWindow";
        if (window == 714 || window == 715) value = L"Windows.UI.Core.CoreWindow";
        if (window == 719) value = L"Shell_TrayWnd";
    }
    const int length = 1 + (int)wcslen(value);
    if (maximum < length) return 0;
    for (int i = 0; i < length; i++) name[i] = value[i];
    return length - 1;
}

EXPORT int GetWindowRect(Handle window, Rect *rect) {
    *rect = (Rect){ 0, 0, 800, 600 };
    return IsWindow(window);
}

EXPORT int GetWindowPlacement(Handle window, Placement *placement) {
    placement->show = show;
    return GetWindowRect(window, &placement->normal);
}

EXPORT int DwmGetWindowAttribute(Handle window, unsigned attribute, void *value, unsigned size) {
    if (attribute == 14 && size == sizeof(int)) {
        if (standard_windows && window == 722) return -1;
        if (standard_windows && window == 718) { *(int *)value = 1; return 0; }
        if (standard_windows && window == 720) { *(int *)value = 2; return 0; }
        *(int *)value = 0;
        return 0;
    }
    if (attribute != 9 || size != sizeof(Rect)) return -1;
    return GetWindowRect(window, (Rect *)value) ? 0 : -1;
}

Handle FixtureOpenProcess(unsigned access, int inherit, unsigned pid) {
    if (standard_windows && pid >= 710 && pid <= 723) return pid == 721 ? 0 : pid;
    return pid == target_pid;
}
EXPORT int QueryFullProcessImageNameW(Handle handle, unsigned flags, wchar_t *path, int *size) {
    static const wchar_t *const images[] = {
        L"explorer.exe", L"ImmersiveControlPanel\\SystemSettings.exe", L"System32\\Taskmgr.exe",
        L"System32\\ApplicationFrameHost.exe",
        L"SystemApps\\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\\StartMenuExperienceHost.exe",
        L"SystemApps\\MicrosoftWindows.Client.CBS_cw5n1h2txyewy\\SearchHost.exe",
        NULL, NULL, L"explorer.exe", NULL, L"explorer.exe", NULL, NULL, L"Fictional\\Example.exe",
    };
    if (handle < 710 || handle > 723) return 0;
    const wchar_t *relative = images[handle - 710];
    if (!relative) return 0;
    int length = swprintf_s(path, (size_t)*size, L"%ls\\%ls", windows_directory, relative);
    if (length < 0) return 0;
    *size = length;
    return 1;
}

EXPORT int GetApplicationUserModelId(Handle process, unsigned *size, wchar_t *app_id) {
    const wchar_t *id = L"Fictional.Package_123456789abcd!App";
    if (process != 723) return 15703;
    unsigned required = (unsigned)wcslen(id) + 1;
    if (*size < required) {
        *size = required;
        return 122;
    }
    wcscpy_s(app_id, *size, id);
    *size = required;
    return 0;
}
int FixtureCloseHandle(Handle handle) { return 1; }

EXPORT int OpenProcessToken(Handle process_handle, unsigned access, Handle *token) {
    *token = process_handle;
    return process_handle != 0;
}

EXPORT int GetTokenInformation(Handle token, int kind, int *value, unsigned length, unsigned *size) {
    *value = 0;
    *size = sizeof(int);
    return 1;
}

EXPORT Handle MonitorFromWindow(Handle window, unsigned flags) { return IsWindow(window); }
EXPORT Handle MonitorFromPoint(Point point, unsigned flags) { return 1; }

EXPORT int GetMonitorInfoW(Handle monitor, MonitorInfo *info) {
    info->monitor = (Rect){ 0, 0, 1920, 1080 };
    info->work = (Rect){ 0, 0, 1920, 1040 };
    info->flags = 1;
    return monitor == 1;
}

EXPORT int EnumDisplayMonitors(Handle dc, Handle bounds, MonitorCallback callback, Handle data) {
    Rect rect = { 0, 0, 1920, 1080 };
    return callback(1, 0, &rect, data);
}

EXPORT int GetScaleFactorForMonitor(Handle monitor, int *scale) {
    *scale = 100;
    return 0;
}

static Handle QueryHit(Handle window, uintptr_t *result) {
    int hit = window == child ? child_hit : root_hit;
    if (window == child && child_reparents == 1) child_reparents = 2;
    if (hit == -1) return 0;
    *result = (uintptr_t)(hit == -1001 ? -1 : hit);
    return 1;
}

static Handle QueryTitle(Handle window, TitleInfo *title) {
    if (window == root && root_title_fails) return 0;
    title->bar = (Rect){ 0, 0, 800, 40 };
    if (!title_buttons) return 1;
    title->bounds[2] = (Rect){ 680, 0, 720, 40 };
    title->bounds[3] = (Rect){ 720, 0, 760, 40 };
    title->bounds[5] = (Rect){ 760, 0, 800, 40 };
    return 1;
}

EXPORT Handle SendMessageTimeoutW(Handle window, unsigned message, Handle wp, Handle lp,
                                  unsigned flags, unsigned timeout, uintptr_t *result) {
    if (message == hit_test) return QueryHit(window, result);
    if (message == title_info) return QueryTitle(window, (TitleInfo *)lp);
    return 0;
}

typedef struct {
    int size;
    Rect bounds;
    Handle menu, window;
    int focus;
} StartMenuInfo;

enum {
    quick_link_popup = 701, quick_link_menu = 702,
    menu_ok = 0, menu_no_info, menu_no_handle, menu_bad_state,
    menu_disabled, menu_separator, menu_submenu, menu_no_bounds,
    menu_no_caption, menu_long_caption, menu_duplicate_caption, menu_oversized,
    menu_no_items
};

static int quick_link_menu_case;

EXPORT void FixtureQuickLinkMenu(int scenario) { quick_link_menu_case = scenario; }

EXPORT int GetMenuBarInfo(Handle window, int part, int item, StartMenuInfo *info) {
    if (window != quick_link_popup || part != -4 || item != 0 ||
        info->size != sizeof(StartMenuInfo) || quick_link_menu_case == menu_no_info) return 0;
    info->menu = quick_link_menu_case == menu_no_handle ? 0 : quick_link_menu;
    return 1;
}

EXPORT int MenuItemFromPoint(Handle window, Handle menu, Point location) {
    return window == quick_link_popup && menu == quick_link_menu &&
        location.x >= 10 && location.x < 140 && location.y >= 20 && location.y < 45 ? 0 : -1;
}

EXPORT unsigned GetMenuState(Handle menu, unsigned item, unsigned flags) {
    if (menu != quick_link_menu || item || flags != 0x400 || quick_link_menu_case == menu_bad_state)
        return UINT32_MAX;
    switch (quick_link_menu_case) {
        case menu_disabled: return 0x2;
        case menu_separator: return 0x800;
        case menu_submenu: return 0x10;
        default: return 0;
    }
}

EXPORT int GetMenuItemRect(Handle window, Handle menu, unsigned item, Rect *rect) {
    if (window != quick_link_popup || menu != quick_link_menu || item ||
        quick_link_menu_case == menu_no_bounds) return 0;
    *rect = (Rect){10, 20, 140, 45};
    return 1;
}

EXPORT int GetMenuItemCount(Handle menu) {
    if (menu != quick_link_menu) return -1;
    switch (quick_link_menu_case) {
        case menu_oversized: return 65;
        case menu_no_items: return 0;
        default: return 2;
    }
}

EXPORT int GetMenuStringW(Handle menu, unsigned item, wchar_t *text, int capacity, unsigned flags) {
    if (menu != quick_link_menu || item > 1 || flags != 0x400 || capacity != 256 ||
        quick_link_menu_case == menu_no_caption) return 0;
    if (quick_link_menu_case == menu_long_caption) {
        for (int i = 0; i < capacity - 1; i++) text[i] = L'x';
        text[capacity - 1] = L'\0';
        return capacity - 1;
    }
    const wchar_t *label = item == 0 || quick_link_menu_case == menu_duplicate_caption
        ? L"  \u30bf\u30b9\u30af &\u30de\u30cd\u30fc\u30b8\u30e3\u30fc\tCtrl+Shift+Esc  "
        : L"Settings";
    int length = (int)wcslen(label);
    for (int i = 0; i <= length; i++) text[i] = label[i];
    return length;
}
