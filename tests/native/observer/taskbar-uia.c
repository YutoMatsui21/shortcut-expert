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
