// A synthetic UI Automation provider API for the taskbar snapshot reader.
// It returns real BSTRs and SAFEARRAYs without inspecting the desktop.
#define CINTERFACE
#include <UIAutomationClient.h>

enum Layout { normal, fractional_shift, duplicate, overlap, offscreen, overflow, invalid_rect, wrong_class, bad_array, no_buttons, hidden_tray, vertical_tray, search_opener, hidden_opener, invalid_opener };
enum { fixture_tray = 620 };
static enum Layout layout;
static unsigned cache_properties;
static BOOL raw_filter;
static int references;
static IUIAutomationCondition raw_condition;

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

static HRESULT STDMETHODCALLTYPE SetTreeFilter(IUIAutomationCacheRequest *self, IUIAutomationCondition *filter) {
    raw_filter = filter == &raw_condition;
    return S_OK;
}

static IUIAutomationCacheRequestVtbl cache_vtable = {
    .Release = ReleaseCache, .AddProperty = AddProperty, .put_TreeFilter = SetTreeFilter
};
static IUIAutomationCacheRequest cache = { &cache_vtable };
static IUIAutomationConditionVtbl condition_vtable = { .Release = ReleaseCondition };
static IUIAutomationCondition condition = { &condition_vtable };
static IUIAutomationCondition raw_condition = { &condition_vtable };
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
    if (self == &order[2]) {
        if (layout == invalid_opener) return E_FAIL;
        double rect[] = { 12, 12, 20, 32 };
        return NumberArray(output, rect, 4);
    }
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

static const wchar_t *MenuButtonId(void) {
    switch (layout) {
        case overflow: return L"Overflow";
        case search_opener: return L"SearchButton";
        default: return L"StartButton";
    }
}

static HRESULT STDMETHODCALLTYPE ButtonId(IUIAutomationElement *self, BSTR *output) {
    const wchar_t *id = self == &order[1] || layout == duplicate ? L"Appid: fixture-a" : L"Appid: fixture-b";
    *output = SysAllocString(self == &order[2] ? MenuButtonId() : id);
    return *output ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE ButtonClass(IUIAutomationElement *self, BSTR *output) {
    *output = SysAllocString(self == &order[2] || layout == wrong_class ? L"ToggleButton" : L"Taskbar.TaskListButtonAutomationPeer");
    return *output ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE Offscreen(IUIAutomationElement *self, BOOL *value) {
    *value = (self == &order[1] && layout == offscreen) || (self == &order[2] && layout == hidden_opener);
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
    raw_filter = FALSE;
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
    search_wrong_caption, search_non_invokable, search_duplicate, search_blocked, search_mixed_text,
    search_external_overlap, search_unrelated_branch, search_recent, search_top,
    search_recent_settings_page, search_top_blocked, search_top_protrusion, search_broken,
    taskbar_start, taskbar_app, taskbar_background, taskbar_menu, taskbar_menu_without_settings,
    desktop_empty, quicklink_disabled
};
static enum ShellTree shell_tree;

enum ShellNode { shell_window, shell_branch, shell_app, shell_other, search_box, search_results,
    search_title, search_kind, search_other_title, search_other_kind, search_document,
    search_title_group, search_kind_group, search_other_title_group, search_other_kind_group, search_external_group };
enum { FIRST_UNRELATED_NODE = 16, SHELL_NODE_COUNT = 456 };
static IUIAutomationElement shell_nodes[SHELL_NODE_COUNT];
static void InitializeUnrelatedNodes(void);

static BOOL SearchCards(void) { return shell_tree >= search_recent && shell_tree <= search_top_protrusion; }

__declspec(dllexport) void FixtureShellTree(int tree) {
    shell_tree = (enum ShellTree)tree;
    if (shell_tree == search_unrelated_branch) InitializeUnrelatedNodes();
}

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
    if (SearchCards() && (node == &shell_nodes[shell_app] || node == &shell_nodes[shell_other]))
        return ShellNodeResult(search_external_group, element);
    if (SearchCards() && node == &shell_nodes[search_external_group]) return ShellNodeResult(search_results, element);
    if (shell_tree <= search_broken && node == &shell_nodes[shell_app])
        return ShellNodeResult(search_results, element);
    if (shell_tree <= search_broken && node == &shell_nodes[shell_other])
        return ShellNodeResult(shell_tree == search_external_overlap ? search_external_group : search_results, element);
    return ShellNodeResult(node == &shell_nodes[shell_app] ? shell_branch : -1, element);
}

static int SearchChild(enum ShellNode node) {
    static const int children[] = {
        search_box, search_document, search_title_group, search_other_title_group,
        -1, shell_app, -1, -1, -1, -1, search_results,
        search_title, search_kind, search_other_title, search_other_kind, shell_other
    };
    if (node >= FIRST_UNRELATED_NODE) return -1;
    if (SearchCards() && node == search_results) return search_external_group;
    if (SearchCards() && node == search_external_group) return shell_app;
    if (SearchCards() && node == search_title_group) return search_other_title_group;
    if (SearchCards() && node == search_other_title_group) return search_title;
    if (shell_tree == search_top_protrusion && node == shell_other) return search_kind_group;
    if (shell_tree == search_top_protrusion && node == search_kind_group) return search_kind;
    if (node == search_external_group && shell_tree == search_unrelated_branch) return FIRST_UNRELATED_NODE;
    if (node == shell_app && shell_tree == search_mixed_text) return search_title;
    return children[node];
}

static HRESULT STDMETHODCALLTYPE ShellChild(IUIAutomationTreeWalker *self, IUIAutomationElement *node, IUIAutomationElement **element) {
    if (shell_tree == search_broken) return E_FAIL;
    if (shell_tree <= search_broken) return ShellNodeResult(SearchChild(node - shell_nodes), element);
    if (node == &shell_nodes[shell_window]) return ShellNodeResult(shell_branch, element);
    if (node == &shell_nodes[shell_branch]) return ShellNodeResult(shell_app, element);
    return ShellNodeResult(-1, element);
}

static int SearchSibling(enum ShellNode node) {
    if (node >= FIRST_UNRELATED_NODE) return node + 1 < SHELL_NODE_COUNT ? node + 1 : -1;
    if (node == search_results && (shell_tree == search_external_overlap || shell_tree == search_unrelated_branch))
        return search_external_group;
    if (SearchCards() && node == search_title_group) return shell_tree == search_top_blocked ? search_kind_group : -1;
    if (shell_tree == search_top_protrusion && node == shell_app) return shell_other;
    if (node == search_title_group) return search_kind_group;
    if (node == search_other_title_group) return search_other_kind_group;
    if (node == search_title && shell_tree == search_mixed_text) return search_kind;
    if (node != shell_app) return -1;
    return shell_tree == search_duplicate || shell_tree == search_blocked ? shell_other : -1;
}

static HRESULT STDMETHODCALLTYPE ShellSibling(IUIAutomationTreeWalker *self, IUIAutomationElement *node, IUIAutomationElement **element) {
    if (shell_tree <= search_broken) return ShellNodeResult(SearchSibling(node - shell_nodes), element);
    return ShellNodeResult(node == &shell_nodes[shell_app] && shell_tree == taskbar_menu ? shell_other : -1, element);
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
    const CONTROLTYPEID search_types[] = {
        UIA_GroupControlTypeId, UIA_PaneControlTypeId, UIA_ListItemControlTypeId, UIA_ListItemControlTypeId,
        UIA_EditControlTypeId, UIA_ListControlTypeId, UIA_TextControlTypeId, UIA_TextControlTypeId,
        UIA_TextControlTypeId, UIA_TextControlTypeId, UIA_DocumentControlTypeId,
        UIA_GroupControlTypeId, UIA_GroupControlTypeId, UIA_GroupControlTypeId, UIA_GroupControlTypeId,
        UIA_GroupControlTypeId
    };
    if (shell_tree <= search_broken) {
        int index = (int)(self - shell_nodes);
        if (SearchCards() && (index == search_title_group || index == search_kind_group)) {
            *value = UIA_ButtonControlTypeId;
            return S_OK;
        }
        *value = index < FIRST_UNRELATED_NODE ? search_types[index] : UIA_GroupControlTypeId;
        return S_OK;
    }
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
    *output = SysAllocString(id);
    return *output ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE ShellClass(IUIAutomationElement *self, BSTR *output) {
    *output = SysAllocString(shell_tree == taskbar_background ? L"Taskbar.TaskbarFrameAutomationPeer" : L"");
    return *output ? S_OK : E_OUTOFMEMORY;
}

static BOOL IsNonAppSearchType(enum ShellNode node) {
    if (shell_tree == search_wrong_caption) return TRUE;
    return shell_tree == search_blocked && (node == shell_other || node == search_other_kind);
}

static const wchar_t *SearchCardCaption(void) {
    switch (shell_tree) {
        case search_recent_settings_page: return L"Recent, Settings, System settings";
        case search_recent: return L"Recent, Settings, System";
        default: return L"Settings, System";
    }
}

static const wchar_t *SearchCardLabel(enum ShellNode node) {
    switch (node) {
        case search_external_group:
            return shell_tree == search_recent || shell_tree == search_recent_settings_page ? L"Recent" : L"Top apps";
        case search_title_group: return L"Settings";
        case shell_app: return SearchCardCaption();
        case shell_other: return shell_tree == search_top_protrusion ? L"File Explorer, System" : NULL;
        case search_kind_group: case search_kind:
            return shell_tree == search_top_protrusion ? L"File Explorer" : NULL;
        default: return NULL;
    }
}

static int generic_search_app;
__declspec(dllexport) void FixtureGenericSearchApp(int enabled) { generic_search_app = enabled; }

static const wchar_t *SearchLabel(enum ShellNode node) {
    const wchar_t *card = SearchCards() ? SearchCardLabel(node) : NULL;
    if (card) return card;
    switch (node) {
        case search_results: return L"Results";
        case search_document: return L"Search";
        case search_title: case search_other_title: return L"Settings";
        case search_kind: case search_other_kind: return IsNonAppSearchType(node) ? L"Web" : L"System";
        case shell_app: case shell_other:
            return IsNonAppSearchType(node) ? L"Settings, Web" : L"Settings, System, result";
        default: return L"";
    }
}

static const wchar_t *GenericCardCaption(void) {
    switch (shell_tree) {
        case search_recent_settings_page: return L"Recent, Packaged, Settings";
        case search_recent: return L"Recent, Packaged, App";
        default: return L"Packaged, App";
    }
}

static const wchar_t *GenericSearchCardLabel(enum ShellNode node) {
    switch (node) {
        case search_title_group: case search_title: return L"Packaged";
        case shell_app: return GenericCardCaption();
        default: return NULL;
    }
}

static const wchar_t *GenericSearchLabel(enum ShellNode node) {
    static const wchar_t *const kinds[] = { L"App", L"Web" };
    static const wchar_t *const captions[] = { L"Packaged, App", L"Packaged, Web" };
    if (SearchCards()) return GenericSearchCardLabel(node);
    const int content = !!IsNonAppSearchType(node);
    switch (node) {
        case search_title: case search_other_title: return L"Packaged";
        case search_kind: case search_other_kind: return kinds[content];
        case shell_app: case shell_other: return captions[content];
        default: return NULL;
    }
}

static const wchar_t *SearchFixtureLabel(enum ShellNode node) {
    const wchar_t *generic = generic_search_app ? GenericSearchLabel(node) : NULL;
    return generic ? generic : SearchLabel(node);
}

static HRESULT STDMETHODCALLTYPE ShellLabel(IUIAutomationElement *self, BSTR *output) {
    const wchar_t *label = shell_tree <= search_broken ? SearchFixtureLabel(self - shell_nodes) : L"";
    if (self == &shell_nodes[shell_app] || self == &shell_nodes[shell_other]) {
        if (shell_tree == taskbar_menu || shell_tree == taskbar_menu_without_settings)
            label = self == &shell_nodes[shell_other] ? L"Taskbar settings" : L"Task Manager";
        else if (shell_tree == quicklink_disabled)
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
    if (self == &shell_nodes[search_external_group]) *rect = (RECT){ 100, 100, 120, 120 };
    if (self == &shell_nodes[shell_branch]) *rect = (RECT){ 0, 0, 0, 0 };
    if (shell_tree == search_outside && self == &shell_nodes[shell_app]) *rect = (RECT){ 100, 100, 120, 120 };
    if (SearchCards() && (self == &shell_nodes[search_title_group] || self == &shell_nodes[search_kind_group]))
        *rect = (RECT){ 5, 5, 60, 60 };
    if (shell_tree == search_top_protrusion) {
        if (self == &shell_nodes[shell_app]) *rect = (RECT){ 0, 0, 40, 80 };
        if (self == &shell_nodes[shell_other]) *rect = (RECT){ 40, 0, 80, 80 };
        if (self == &shell_nodes[search_kind_group]) *rect = (RECT){ 45, 5, 78, 60 };
    }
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
static HRESULT STDMETHODCALLTYPE ShellFindActions(IUIAutomationElement *self, enum TreeScope scope,
    IUIAutomationCondition *filter, IUIAutomationElementArray **items);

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
    if (SearchCards() && self == &shell_nodes[search_external_group]) label = L"group";
    if (SearchCards() && (self == &shell_nodes[search_title_group] || self == &shell_nodes[search_kind_group])) label = L"button";
    *role = SysAllocString(label);
    return *role ? S_OK : E_OUTOFMEMORY;
}

static HRESULT STDMETHODCALLTYPE ShellFindItems(IUIAutomationElement *self, enum TreeScope scope,
    IUIAutomationCondition *filter, IUIAutomationCacheRequest *requested, IUIAutomationElementArray **items) {
    if (self == &shell_nodes[search_document] && requested == &cache && cache_properties == 17)
        return ShellFindActions(self, scope, filter, items);
    if (self != &shell_nodes[shell_window] || scope != TreeScope_Descendants ||
        filter != &condition || requested != &cache || cache_properties != 31)
        return E_INVALIDARG;
    references++;
    *items = &empty_shell_array;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellCondition(IUIAutomation *self, PROPERTYID id, VARIANT value, IUIAutomationCondition **result) {
    if (id != UIA_ControlTypePropertyId || V_VT(&value) != VT_I4)
        return E_INVALIDARG;
    if (shell_tree > search_broken && V_I4(&value) != UIA_ListItemControlTypeId)
        return E_INVALIDARG;
    references++;
    *result = &condition;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellOr(IUIAutomation *self, IUIAutomationCondition **items,
    int count, IUIAutomationCondition **result) {
    if (count != 4) return E_INVALIDARG;
    references++;
    *result = &condition;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellActionCount(IUIAutomationElementArray *self, int *count) {
    if (SearchCards()) {
        *count = shell_tree == search_top_protrusion ? 4 : shell_tree == search_top_blocked ? 3 : 2;
        return S_OK;
    }
    *count = (shell_tree == search_external_overlap && raw_filter) || shell_tree == search_duplicate ||
        shell_tree == search_blocked ? 2 : 1;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellActionAt(IUIAutomationElementArray *self, int index,
    IUIAutomationElement **item) {
    if (SearchCards() && index > 0) return ShellNodeResult(index == 1 ? search_title_group
        : index == 2 ? search_kind_group : shell_other, item);
    return ShellNodeResult(index == 0 ? shell_app : shell_other, item);
}

static IUIAutomationElementArrayVtbl shell_action_array_vtable = {
    .Release = ReleaseArray, .get_Length = ShellActionCount, .GetElement = ShellActionAt
};
static IUIAutomationElementArray shell_action_array = { &shell_action_array_vtable };

static HRESULT STDMETHODCALLTYPE ShellFindActions(IUIAutomationElement *self, enum TreeScope scope,
    IUIAutomationCondition *filter, IUIAutomationElementArray **items) {
    if (self != &shell_nodes[search_document] || scope != TreeScope_Descendants || filter != &condition)
        return E_INVALIDARG;
    references++;
    *items = &shell_action_array;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellRawCondition(IUIAutomation *self, IUIAutomationCondition **result) {
    references++;
    *result = &raw_condition;
    return S_OK;
}

static HRESULT STDMETHODCALLTYPE ShellIsControl(IUIAutomationElement *self, BOOL *visible) {
    *visible = shell_tree != search_external_overlap || self != &shell_nodes[shell_other];
    return S_OK;
}

static IUIAutomationElementVtbl shell_element_vtable = {
    .AddRef = AddRefElement, .Release = ReleaseElement, .FindAllBuildCache = ShellFindItems, .GetCurrentPattern = ShellPattern,
    .get_CurrentProcessId = ShellOwner, .get_CurrentControlType = ShellType,
    .get_CurrentIsEnabled = Enabled, .get_CurrentIsOffscreen = ShellOffscreen,
    .get_CurrentAutomationId = ShellId, .get_CurrentClassName = ShellClass,
    .get_CurrentName = ShellLabel, .get_CurrentBoundingRectangle = ShellRectangle,
    .get_CurrentAriaRole = ShellRole, .get_CurrentControllerFor = ShellController,
    .get_CurrentIsControlElement = ShellIsControl,
    .get_CachedBoundingRectangle = ShellRectangle, .get_CachedIsOffscreen = ShellOffscreen
};
static IUIAutomationElement shell_nodes[SHELL_NODE_COUNT] = {
    { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable },
    { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable },
    { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable },
    { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable }, { &shell_element_vtable },
    { &shell_element_vtable }
};
static void InitializeUnrelatedNodes(void) {
    for (int i = FIRST_UNRELATED_NODE; i < SHELL_NODE_COUNT; i++)
        shell_nodes[i].lpVtbl = &shell_element_vtable;
}
static HRESULT STDMETHODCALLTYPE ShellEquals(IUIAutomation *self, IUIAutomationElement *first,
    IUIAutomationElement *second, BOOL *equal) {
    *equal = first == second;
    return S_OK;
}
static IUIAutomationVtbl shell_automation_vtable = {
    .Release = ReleaseAutomation, .CompareElements = ShellEquals, .ElementFromHandle = ShellHandle, .ElementFromPoint = ShellPoint,
    .get_ControlViewWalker = ShellWalker, .get_RawViewWalker = ShellWalker, .CreateCacheRequest = CreateCache,
    .CreatePropertyCondition = ShellCondition, .CreateOrConditionFromNativeArray = ShellOr,
    .get_RawViewCondition = ShellRawCondition
};
static IUIAutomation shell_automation = { &shell_automation_vtable };

__declspec(dllexport) IUIAutomation *FixtureShellAutomation(void) {
    references++;
    return &shell_automation;
}
