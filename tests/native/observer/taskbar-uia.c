// A synthetic UI Automation provider API for the taskbar snapshot reader.
// It returns real BSTRs and SAFEARRAYs without inspecting the desktop.
#define CINTERFACE
#include <UIAutomationClient.h>

enum Layout { normal, fractional_shift, duplicate, overlap, offscreen, overflow, invalid_rect, wrong_class, bad_array, no_buttons, hidden_tray, vertical_tray };
enum { fixture_tray = 620 };
static enum Layout layout;
static unsigned cache_properties;
static int references;

__declspec(dllexport) void FixtureTaskbarLayout(int value) { layout = (enum Layout)value; }
__declspec(dllexport) int FixtureTaskbarReferences(void) { return references; }
int FixtureTrayVisible(void) { return layout != hidden_tray; }

static ULONG STDMETHODCALLTYPE ReleaseAutomation(IUIAutomation *self) { return --references; }
static ULONG STDMETHODCALLTYPE ReleaseCache(IUIAutomationCacheRequest *self) { return --references; }
static ULONG STDMETHODCALLTYPE ReleaseCondition(IUIAutomationCondition *self) { return --references; }
static ULONG STDMETHODCALLTYPE ReleaseElement(IUIAutomationElement *self) { return --references; }
static ULONG STDMETHODCALLTYPE AddRefElement(IUIAutomationElement *self) { return ++references; }
static ULONG STDMETHODCALLTYPE ReleaseArray(IUIAutomationElementArray *self) { return --references; }

static HRESULT STDMETHODCALLTYPE AddProperty(IUIAutomationCacheRequest *self, PROPERTYID id) {
    const PROPERTYID supported[] = { UIA_BoundingRectanglePropertyId, UIA_IsEnabledPropertyId,
        UIA_AutomationIdPropertyId, UIA_ClassNamePropertyId, UIA_IsOffscreenPropertyId };
    for (unsigned index = 0; index < ARRAYSIZE(supported); index++) {
        if (supported[index] == id) {
            cache_properties |= 1u << index;
            return S_OK;
        }
    }
    return E_INVALIDARG;
}

static IUIAutomationCacheRequestVtbl cache_vtable = { .Release = ReleaseCache, .AddProperty = AddProperty };
static IUIAutomationCacheRequest cache = { &cache_vtable };
static IUIAutomationConditionVtbl condition_vtable = { .Release = ReleaseCondition };
static IUIAutomationCondition condition = { &condition_vtable };
static IUIAutomationElement tray;
static IUIAutomationElement order[3];

static HRESULT STDMETHODCALLTYPE Length(IUIAutomationElementArray *self, int *count) {
    *count = layout == no_buttons ? 0 : 3;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE Item(IUIAutomationElementArray *self, int index, IUIAutomationElement **item) {
    if (index < 0 || index >= 3) return E_INVALIDARG;
    references++;
    *item = &order[index];
    return S_OK;
}

static IUIAutomationElementArrayVtbl array_vtable = { .Release = ReleaseArray, .get_Length = Length, .GetElement = Item };
static IUIAutomationElementArray array = { &array_vtable };

static HRESULT STDMETHODCALLTYPE FindButtons(IUIAutomationElement *self, enum TreeScope scope,
    IUIAutomationCondition *filter, IUIAutomationCacheRequest *requested, IUIAutomationElementArray **result) {
    if (self != &tray || scope != TreeScope_Descendants) return E_INVALIDARG;
    if (filter != &condition || requested != &cache) return E_INVALIDARG;
    if (cache_properties != 31) return E_INVALIDARG;
    references++;
    *result = &array;
    return S_OK;
}

static HRESULT NumberArray(VARIANT *output, const double *values, ULONG count) {
    VariantInit(output);
    SAFEARRAY *numbers = SafeArrayCreateVector(VT_R8, 0, count);
    if (!numbers) return E_OUTOFMEMORY;
    for (LONG index = 0; index < (LONG)count; index++) {
        HRESULT hr = SafeArrayPutElement(numbers, &index, (void *)&values[index]);
        if (FAILED(hr)) { SafeArrayDestroy(numbers); return hr; }
    }
    V_VT(output) = VT_ARRAY | VT_R8;
    V_ARRAY(output) = numbers;
    return S_OK;
}

static HRESULT ButtonBounds(IUIAutomationElement *self, VARIANT *output) {
    if (self == &order[0]) {
        double rect[] = { layout == overlap ? 45 : 99.5, 12, 30, 32 };
        return NumberArray(output, rect, 4);
    }
    double rect[] = { layout == fractional_shift ? 35.5 : 35.25, 12, layout == invalid_rect ? -10 : 30, 32 };
    return NumberArray(output, rect, layout == bad_array ? 3 : 4);
}

static HRESULT STDMETHODCALLTYPE Bounds(IUIAutomationElement *self, PROPERTYID id, BOOL ignore_default, VARIANT *output) {
    if (id != UIA_BoundingRectanglePropertyId || !ignore_default) return E_INVALIDARG;
    if (self != &tray) return ButtonBounds(self, output);
    double rect[] = { 10.25, 10, 600, layout == vertical_tray ? 700 : 40 };
    return NumberArray(output, rect, 4);
}

static HRESULT STDMETHODCALLTYPE ButtonId(IUIAutomationElement *self, BSTR *output) {
    *output = SysAllocString(self == &order[2] ? (layout == overflow ? L"Overflow" : L"Start") :
        self == &order[1] || layout == duplicate ? L"Appid: fixture-a" : L"Appid: fixture-b");
    return *output ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE ButtonClass(IUIAutomationElement *self, BSTR *output) {
    *output = SysAllocString(self == &order[2] || layout == wrong_class ? L"ToggleButton" : L"Taskbar.TaskListButtonAutomationPeer");
    return *output ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE Offscreen(IUIAutomationElement *self, BOOL *value) {
    *value = self == &order[1] && layout == offscreen;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE Enabled(IUIAutomationElement *self, BOOL *value) {
    *value = TRUE;
    return S_OK;
}

static IUIAutomationElementVtbl element_vtable = {
    .Release = ReleaseElement, .FindAllBuildCache = FindButtons,
    .GetCurrentPropertyValueEx = Bounds, .GetCachedPropertyValueEx = Bounds,
    .get_CachedAutomationId = ButtonId, .get_CachedClassName = ButtonClass,
    .get_CachedIsOffscreen = Offscreen, .get_CachedIsEnabled = Enabled
};
static IUIAutomationElement tray = { &element_vtable };
static IUIAutomationElement order[3] = { { &element_vtable }, { &element_vtable }, { &element_vtable } };

static HRESULT STDMETHODCALLTYPE ElementFromHandle(IUIAutomation *self, UIA_HWND hwnd, IUIAutomationElement **item) {
    if ((INT_PTR)hwnd != fixture_tray) return E_INVALIDARG;
    references++;
    *item = &tray;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE CreateCache(IUIAutomation *self, IUIAutomationCacheRequest **result) {
    cache_properties = 0;
    references++;
    *result = &cache;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE CreateCondition(IUIAutomation *self, PROPERTYID id, VARIANT value, IUIAutomationCondition **result) {
    if (id != UIA_ControlTypePropertyId) return E_INVALIDARG;
    if (V_VT(&value) != VT_I4 || V_I4(&value) != UIA_ButtonControlTypeId) return E_INVALIDARG;
    references++;
    *result = &condition;
    return S_OK;
}

static IUIAutomationVtbl automation_vtable = {
    .Release = ReleaseAutomation,
    .ElementFromHandle = ElementFromHandle, .CreateCacheRequest = CreateCache,
    .CreatePropertyCondition = CreateCondition
};
static IUIAutomation automation = { &automation_vtable };

__declspec(dllexport) IUIAutomation *FixtureTaskbarAutomation(void) {
    references++;
    return &automation;
}

#pragma comment(linker, "/export:VariantClear=FixtureVariantClear")
HRESULT WINAPI FixtureVariantClear(VARIANT *value) { return VariantClear(value); }

// Shell menus are another synthetic tree on the same UIA boundary. The provider
// produces typed properties and real COM references, including wrong-owner,
// overlapping-action and traversal-failure cases.
enum ShellTree {
    search_ready, search_no_window, search_wrong_owner, search_offscreen, search_outside,
    search_wrong_caption, search_non_invokable, search_duplicate, search_blocked, search_mixed_text, search_broken,
    taskbar_start, taskbar_app, taskbar_background, taskbar_menu, taskbar_menu_without_settings,
    desktop_empty, quicklink_disabled
};
static enum ShellTree shell_tree;

enum ShellNode { shell_window, shell_branch, shell_app, shell_other, search_box, search_results,
    search_title, search_kind, search_other_title, search_other_kind, search_document,
    search_title_group, search_kind_group, search_other_title_group, search_other_kind_group };
static IUIAutomationElement shell_nodes[15];

__declspec(dllexport) void FixtureShellTree(int tree) { shell_tree = (enum ShellTree)tree; }

static HRESULT ShellNodeResult(int node, IUIAutomationElement **element) {
    *element = node < 0 ? NULL : &shell_nodes[node];
    if (*element) references++;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellHandle(IUIAutomation *self, UIA_HWND hwnd, IUIAutomationElement **element) {
    return ShellNodeResult(hwnd != (UIA_HWND)(INT_PTR)101 || shell_tree == search_no_window ? -1 : shell_window, element);
}

static HRESULT STDMETHODCALLTYPE ShellPoint(IUIAutomation *self, POINT point, IUIAutomationElement **element) {
    return ShellNodeResult(shell_tree == desktop_empty ? -1 : shell_app, element);
}

static HRESULT STDMETHODCALLTYPE ShellParent(IUIAutomationTreeWalker *self, IUIAutomationElement *node, IUIAutomationElement **element) {
    return ShellNodeResult(node == &shell_nodes[shell_app] ? shell_branch : -1, element);
}

static HRESULT STDMETHODCALLTYPE ShellChild(IUIAutomationTreeWalker *self, IUIAutomationElement *node, IUIAutomationElement **element) {
    if (shell_tree == search_broken) return E_FAIL;
    if (shell_tree <= search_broken) {
        if (node == &shell_nodes[shell_window]) return ShellNodeResult(search_box, element);
        if (node == &shell_nodes[shell_branch]) return ShellNodeResult(search_document, element);
        if (node == &shell_nodes[search_document]) return ShellNodeResult(search_results, element);
        if (node == &shell_nodes[search_results]) return ShellNodeResult(shell_app, element);
        if (node == &shell_nodes[shell_app])
            return ShellNodeResult(shell_tree == search_mixed_text ? search_title : search_title_group, element);
        if (node == &shell_nodes[shell_other]) return ShellNodeResult(search_other_title_group, element);
        if (node == &shell_nodes[search_title_group]) return ShellNodeResult(search_title, element);
        if (node == &shell_nodes[search_kind_group]) return ShellNodeResult(search_kind, element);
        if (node == &shell_nodes[search_other_title_group]) return ShellNodeResult(search_other_title, element);
        if (node == &shell_nodes[search_other_kind_group]) return ShellNodeResult(search_other_kind, element);
    }
    if (node == &shell_nodes[shell_window]) return ShellNodeResult(shell_branch, element);
    if (node == &shell_nodes[shell_branch]) return ShellNodeResult(shell_app, element);
    return ShellNodeResult(-1, element);
}

static HRESULT STDMETHODCALLTYPE ShellSibling(IUIAutomationTreeWalker *self, IUIAutomationElement *node, IUIAutomationElement **element) {
    BOOL has_other = shell_tree == search_duplicate || shell_tree == search_blocked || shell_tree == taskbar_menu;
    if (node == &shell_nodes[search_title] && shell_tree == search_mixed_text)
        return ShellNodeResult(search_kind, element);
    if (node == &shell_nodes[search_title_group]) return ShellNodeResult(search_kind_group, element);
    if (node == &shell_nodes[search_other_title_group]) return ShellNodeResult(search_other_kind_group, element);
    return ShellNodeResult(node == &shell_nodes[shell_app] && has_other ? shell_other : -1, element);
}

static ULONG STDMETHODCALLTYPE ReleaseWalker(IUIAutomationTreeWalker *self) { return --references; }
static IUIAutomationTreeWalkerVtbl shell_walker_vtable = {
    .Release = ReleaseWalker, .GetParentElement = ShellParent,
    .GetFirstChildElement = ShellChild, .GetNextSiblingElement = ShellSibling
};
static IUIAutomationTreeWalker shell_walker = { &shell_walker_vtable };

static HRESULT STDMETHODCALLTYPE ShellWalker(IUIAutomation *self, IUIAutomationTreeWalker **walker) {
    references++;
    *walker = &shell_walker;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellOwner(IUIAutomationElement *self, int *value) {
    *value = shell_tree == search_wrong_owner ? 16 : 17;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellType(IUIAutomationElement *self, CONTROLTYPEID *value) {
    if (self == &shell_nodes[search_box]) { *value = UIA_EditControlTypeId; return S_OK; }
    if (self == &shell_nodes[search_document]) { *value = UIA_DocumentControlTypeId; return S_OK; }
    if (self == &shell_nodes[search_results]) { *value = UIA_ListControlTypeId; return S_OK; }
    if (self >= &shell_nodes[search_title_group]) { *value = UIA_GroupControlTypeId; return S_OK; }
    if (self >= &shell_nodes[search_title]) { *value = UIA_TextControlTypeId; return S_OK; }
    if (self == &shell_nodes[shell_window] || self == &shell_nodes[shell_branch]) {
        *value = UIA_GroupControlTypeId;
        return S_OK;
    }
    switch (shell_tree) {
        case taskbar_start: case taskbar_app: *value = UIA_ButtonControlTypeId; break;
        case taskbar_background: *value = UIA_PaneControlTypeId; break;
        case taskbar_menu: case taskbar_menu_without_settings: case quicklink_disabled:
            *value = UIA_MenuItemControlTypeId; break;
        default: *value = UIA_ListItemControlTypeId; break;
    }
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellId(IUIAutomationElement *self, BSTR *output) {
    const wchar_t *id = L"";
    if (self == &shell_nodes[search_box]) id = L"SearchTextBox";
    if (shell_tree == taskbar_start) id = L"StartButton";
    if (shell_tree == taskbar_app) id = L"Appid: Microsoft.Windows.Explorer";
    if (shell_tree <= search_broken && (self == &shell_nodes[shell_app] ||
        (self == &shell_nodes[shell_other] && shell_tree == search_duplicate)))
        id = L"windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
    *output = SysAllocString(id);
    return *output ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE ShellClass(IUIAutomationElement *self, BSTR *output) {
    *output = SysAllocString(shell_tree == taskbar_background ? L"Taskbar.TaskbarFrameAutomationPeer" : L"");
    return *output ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE ShellLabel(IUIAutomationElement *self, BSTR *output) {
    const wchar_t *label = L"";
    if (self == &shell_nodes[search_results]) label = L"Results";
    if (self == &shell_nodes[search_document]) label = L"Search";
    if (self == &shell_nodes[search_title] || self == &shell_nodes[search_other_title]) label = L"Settings";
    if (self == &shell_nodes[search_kind] || self == &shell_nodes[search_other_kind])
        label = shell_tree == search_wrong_caption || (shell_tree == search_blocked && self == &shell_nodes[search_other_kind])
            ? L"Web" : L"System";
    if (self == &shell_nodes[shell_app] || self == &shell_nodes[shell_other]) {
        if (shell_tree == taskbar_menu || shell_tree == taskbar_menu_without_settings)
            label = self == &shell_nodes[shell_other] ? L"Taskbar settings" : L"Task Manager";
        else if (shell_tree == search_wrong_caption || (shell_tree == search_blocked && self == &shell_nodes[shell_other]))
            label = L"Settings, Web";
        else if (shell_tree <= search_broken || shell_tree == quicklink_disabled)
            label = L"Settings, System, result";
    }
    *output = SysAllocString(label);
    return *output ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE ShellOffscreen(IUIAutomationElement *self, BOOL *value) {
    *value = (shell_tree <= search_broken && self == &shell_nodes[shell_branch])
        || (shell_tree == search_offscreen && self == &shell_nodes[shell_app]);
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellRectangle(IUIAutomationElement *self, RECT *rect) {
    *rect = (RECT){ 0, 0, 80, 80 };
    if (self == &shell_nodes[shell_branch]) *rect = (RECT){ 0, 0, 0, 0 };
    if (shell_tree == search_outside && self == &shell_nodes[shell_app]) *rect = (RECT){ 100, 100, 120, 120 };
    return S_OK;
}

static ULONG STDMETHODCALLTYPE ReleasePattern(IUnknown *self) { return --references; }
static IUnknownVtbl shell_pattern_vtable = { .Release = ReleasePattern };
static IUnknown shell_pattern = { &shell_pattern_vtable };

static HRESULT STDMETHODCALLTYPE ShellPattern(IUIAutomationElement *self, PATTERNID pattern, IUnknown **value) {
    *value = NULL;
    if (pattern != UIA_InvokePatternId || shell_tree == search_non_invokable || shell_tree == quicklink_disabled)
        return S_FALSE;
    references++;
    *value = &shell_pattern;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE EmptyShellArray(IUIAutomationElementArray *self, int *count) {
    *count = 0;
    return S_OK;
}
static IUIAutomationElementArrayVtbl empty_shell_array_vtable = { .Release = ReleaseArray, .get_Length = EmptyShellArray };
static IUIAutomationElementArray empty_shell_array = { &empty_shell_array_vtable };

static HRESULT STDMETHODCALLTYPE ShellRelationCount(IUIAutomationElementArray *self, int *count) {
    *count = 1;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE ShellRelationElement(IUIAutomationElementArray *self, int index, IUIAutomationElement **element) {
    return ShellNodeResult(index == 0 ? shell_branch : -1, element);
}
static IUIAutomationElementArrayVtbl shell_relation_vtable = {
    .Release = ReleaseArray, .get_Length = ShellRelationCount, .GetElement = ShellRelationElement
};
static IUIAutomationElementArray shell_relation = { &shell_relation_vtable };

static HRESULT STDMETHODCALLTYPE ShellController(IUIAutomationElement *self, IUIAutomationElementArray **relation) {
    *relation = self == &shell_nodes[search_box] ? &shell_relation : NULL;
    if (*relation) references++;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellRole(IUIAutomationElement *self, BSTR *role) {
    const wchar_t *label = L"";
    if (self == &shell_nodes[search_results]) label = L"listbox";
    if (self == &shell_nodes[search_document]) label = L"document";
    if (self == &shell_nodes[shell_app] || self == &shell_nodes[shell_other]) label = L"option";
    *role = SysAllocString(label);
    return *role ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE ShellFindItems(IUIAutomationElement *self, enum TreeScope scope,
    IUIAutomationCondition *filter, IUIAutomationCacheRequest *requested, IUIAutomationElementArray **items) {
    if (self != &shell_nodes[shell_window] || scope != TreeScope_Descendants ||
        filter != &condition || requested != &cache || cache_properties != 31)
        return E_INVALIDARG;
    references++;
    *items = &empty_shell_array;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellCondition(IUIAutomation *self, PROPERTYID id, VARIANT value, IUIAutomationCondition **result) {
    if (id != UIA_ControlTypePropertyId || V_VT(&value) != VT_I4 || V_I4(&value) != UIA_ListItemControlTypeId)
        return E_INVALIDARG;
    references++;
    *result = &condition;
    return S_OK;
}

static IUIAutomationElementVtbl shell_element_vtable = {
    .AddRef = AddRefElement, .Release = ReleaseElement, .FindAllBuildCache = ShellFindItems, .GetCurrentPattern = ShellPattern,
    .get_CurrentProcessId = ShellOwner, .get_CurrentControlType = ShellType,
    .get_CurrentIsEnabled = Enabled, .get_CurrentIsOffscreen = ShellOffscreen,
    .get_CurrentAutomationId = ShellId, .get_CurrentClassName = ShellClass,
    .get_CurrentName = ShellLabel, .get_CurrentBoundingRectangle = ShellRectangle,
    .get_CurrentAriaRole = ShellRole, .get_CurrentControllerFor = ShellController
};
static IUIAutomationElement shell_nodes[15] = {
    { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable },
    { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable },
    { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable },
    { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable }
};
static IUIAutomationVtbl shell_automation_vtable = {
    .Release = ReleaseAutomation, .ElementFromHandle = ShellHandle, .ElementFromPoint = ShellPoint,
    .get_ControlViewWalker = ShellWalker, .get_RawViewWalker = ShellWalker, .CreateCacheRequest = CreateCache,
    .CreatePropertyCondition = ShellCondition
};
static IUIAutomation shell_automation = { &shell_automation_vtable };

__declspec(dllexport) IUIAutomation *FixtureShellAutomation(void) {
    references++;
    return &shell_automation;
}
