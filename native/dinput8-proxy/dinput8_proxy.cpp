/*
 * dinput8.dll adapter: the fallback for games that only accept Logitech wheels but have the
 * Logitech SDK built in (so the replacement SDK DLL is never loaded).
 *
 * Put into the game folder as dinput8.dll, it loads the real dinput8.dll from the system folder
 * (or a dinput8.dll the game folder already had, kept as dinput8.dll.ffbwheel-original) and
 * forwards everything. Only the vJoy device is changed on the way:
 *
 *   - it is announced as a Logitech wheel (G29 by default): product GUID, VID/PID, names,
 *     device type "driving", device path;
 *   - while FfbWheel.exe runs, its axes, POV and buttons are read from FfbWheel.exe's shared
 *     memory, which already holds them in Logitech G29 layout, and fitted into the data
 *     format and ranges the game asked for;
 *   - force feedback effects go to the vJoy device unchanged; FfbWheel.exe already turns
 *     vJoy's effects into forces on the real wheel.
 *
 * Optional settings in ffbwheel-dinput8.ini next to the DLL:
 *   [dinput8]
 *   Enabled=1        0 passes everything through unchanged
 *   Model=G29        G29, G27, DFGT or G920
 *   ToolInput=1      0 keeps vJoy's own axes and buttons
 *
 * What happened is written to %LOCALAPPDATA%\FfbWheel\dinput8-proxy.log.
 */
#define DIRECTINPUT_VERSION 0x0800
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <dinput.h>

#include <cstdarg>
#include <cstdio>
#include <cwchar>
#include <new>
#include <vector>

#include "proxy_core.h"
extern "C" {
#include "../logi-bridge/logi_bridge_layout.h"
}

namespace {

/* ---- settings and diagnostics ------------------------------------------ */

struct Model {
    const wchar_t *key;
    WORD pid;
    const wchar_t *name;
};

const WORD kLogitechVid = 0x046D;
const Model kModels[] = {
    {L"G29", 0xC24F, L"Logitech G29 Driving Force Racing Wheel"},
    {L"G27", 0xC29B, L"Logitech G27 Racing Wheel"},
    {L"DFGT", 0xC29A, L"Logitech Driving Force GT"},
    {L"G920", 0xC262, L"Logitech G920 Driving Force Racing Wheel"},
};

const DWORD kVJoyProductData1 = 0xBEAD1234; /* MAKELONG(VID 0x1234, PID 0xBEAD) */
const DWORD kDevType = DI8DEVTYPE_DRIVING | (DI8DEVTYPEDRIVING_DUALPEDALS << 8) | DIDEVTYPE_HID;

struct Config {
    bool enabled = true;
    bool tool_input = true;
    const Model *model = &kModels[0];
};

HMODULE g_self;
HMODULE g_real;
CRITICAL_SECTION g_lock;
bool g_initialized;
Config g_config;
GUID g_disguised;
bool g_have_disguised;
LONG g_log_lines;

typedef HRESULT(WINAPI *CreateFn)(HINSTANCE, DWORD, REFIID, LPVOID *, LPUNKNOWN);
typedef HRESULT(WINAPI *ClassObjectFn)(REFCLSID, REFIID, LPVOID *);
typedef HRESULT(WINAPI *VoidFn)(void);
typedef const void *(WINAPI *DataFormatFn)(void);

CreateFn g_create;
ClassObjectFn g_class_object;
VoidFn g_register;
VoidFn g_unregister;
DataFormatFn g_df_joystick;

void log_line(const char *format, ...)
{
    if (InterlockedIncrement(&g_log_lines) > 400) {
        return;
    }

    wchar_t path[MAX_PATH];
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", path, MAX_PATH);
    if (n == 0 || n > MAX_PATH - 40) {
        return;
    }
    wcscat(path, L"\\FfbWheel");
    CreateDirectoryW(path, nullptr);
    wcscat(path, L"\\dinput8-proxy.log");

    FILE *file = _wfopen(path, L"a");
    if (!file) {
        return;
    }
    SYSTEMTIME t;
    GetLocalTime(&t);
    fprintf(file, "%04d-%02d-%02d %02d:%02d:%02d pid %lu: ", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute,
            t.wSecond, GetCurrentProcessId());
    va_list args;
    va_start(args, format);
    vfprintf(file, format, args);
    va_end(args);
    fputc('\n', file);
    fclose(file);
}

/* Folder of this DLL with a trailing backslash. */
void own_folder(wchar_t *path, size_t size)
{
    DWORD n = GetModuleFileNameW(g_self, path, (DWORD)size);
    if (n == 0 || n >= size) {
        path[0] = 0;
        return;
    }
    wchar_t *slash = wcsrchr(path, L'\\');
    if (slash) {
        slash[1] = 0;
    }
}

void read_config()
{
    wchar_t ini[MAX_PATH];
    own_folder(ini, MAX_PATH);
    if (wcslen(ini) + 24 >= MAX_PATH) {
        return;
    }
    wcscat(ini, L"ffbwheel-dinput8.ini");

    g_config.enabled = GetPrivateProfileIntW(L"dinput8", L"Enabled", 1, ini) != 0;
    g_config.tool_input = GetPrivateProfileIntW(L"dinput8", L"ToolInput", 1, ini) != 0;
    wchar_t model[16];
    GetPrivateProfileStringW(L"dinput8", L"Model", L"G29", model, 16, ini);
    for (const Model &m : kModels) {
        if (_wcsicmp(model, m.key) == 0) {
            g_config.model = &m;
        }
    }
}

bool initialize()
{
    EnterCriticalSection(&g_lock);
    if (!g_initialized) {
        g_initialized = true;
        read_config();

        wchar_t path[MAX_PATH];
        own_folder(path, MAX_PATH);
        if (wcslen(path) + 32 < MAX_PATH) {
            wcscat(path, L"dinput8.dll.ffbwheel-original");
            if (GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES) {
                g_real = LoadLibraryW(path); /* a dinput8.dll the game folder had before */
            }
        }
        if (!g_real) {
            UINT n = GetSystemDirectoryW(path, MAX_PATH);
            if (n > 0 && n < MAX_PATH - 16) {
                wcscat(path, L"\\dinput8.dll");
                g_real = LoadLibraryW(path);
            }
        }

        if (g_real) {
            g_create = (CreateFn)(void *)GetProcAddress(g_real, "DirectInput8Create");
            g_class_object = (ClassObjectFn)(void *)GetProcAddress(g_real, "DllGetClassObject");
            g_register = (VoidFn)(void *)GetProcAddress(g_real, "DllRegisterServer");
            g_unregister = (VoidFn)(void *)GetProcAddress(g_real, "DllUnregisterServer");
            g_df_joystick = (DataFormatFn)(void *)GetProcAddress(g_real, "GetdfDIJoystick");
        }
        log_line("loaded: %s, model %ls, tool input %s, real dinput8 %s", g_config.enabled ? "enabled" : "disabled",
                 g_config.model->key, g_config.tool_input ? "on" : "off", g_create ? "found" : "MISSING");
    }
    LeaveCriticalSection(&g_lock);
    return g_create != nullptr;
}

/* ---- which device is disguised ------------------------------------------ */

GUID product_guid()
{
    GUID g = {MAKELONG(kLogitechVid, g_config.model->pid), 0, 0, {0, 0, 'P', 'I', 'D', 'V', 'I', 'D'}};
    return g;
}

bool is_vjoy(const GUID &product)
{
    static const BYTE pidvid[] = {'P', 'I', 'D', 'V', 'I', 'D'};
    return product.Data1 == kVJoyProductData1 && memcmp(product.Data4 + 2, pidvid, 6) == 0;
}

/* The first vJoy device the game sees becomes the Logitech wheel; further ones stay vJoy. */
bool claim(const GUID &instance, const GUID &product)
{
    if (!g_config.enabled || !is_vjoy(product)) {
        return false;
    }

    EnterCriticalSection(&g_lock);
    if (!g_have_disguised) {
        g_have_disguised = true;
        g_disguised = instance;
        log_line("vJoy device is shown to the game as %ls", g_config.model->name);
    }
    bool mine = IsEqualGUID(g_disguised, instance) != 0;
    LeaveCriticalSection(&g_lock);
    return mine;
}

/* ---- FfbWheel.exe's shared memory ---------------------------------------- */

class Bridge {
public:
    /* Copies the wheel's state (DIJOYSTATE2, G29 layout) if FfbWheel.exe is running. */
    bool read(uint8_t *state)
    {
        EnterCriticalSection(&g_lock);
        bool ok = read_locked(state);
        LeaveCriticalSection(&g_lock);
        return ok;
    }

private:
    HANDLE map_ = nullptr;
    volatile BYTE *mem_ = nullptr;
    ULONGLONG last_attempt_ = 0;
    LONG last_heartbeat_ = -1;
    ULONGLONG heartbeat_seen_ = 0;
    LONG proxy_heartbeat_ = 0;
    bool reported_ = false;
    bool was_live_ = false;

    LONG get(int offset) { return *(volatile LONG *)(mem_ + offset); }
    void set(int offset, LONG value) { *(volatile LONG *)(mem_ + offset) = value; }

    bool read_locked(uint8_t *state)
    {
        ULONGLONG now = GetTickCount64();
        if (!mem_) {
            if (now - last_attempt_ < 1000) {
                return false;
            }
            last_attempt_ = now;
            map_ = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, LB_MAP_NAME);
            if (!map_) {
                if (!reported_) {
                    reported_ = true;
                    log_line("FfbWheel.exe not running: vJoy's own axes and buttons are used");
                }
                return false;
            }
            mem_ = (volatile BYTE *)MapViewOfFile(map_, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, LB_SIZE);
            if (!mem_) {
                CloseHandle(map_);
                map_ = nullptr;
                return false;
            }
        }

        bool live = get(LB_MAGIC_OFFSET) == LB_MAGIC && get(LB_VERSION_OFFSET) == LB_VERSION &&
                    get(LB_WHEEL_CONNECTED_OFFSET) == 1;
        LONG heartbeat = get(LB_TOOL_HEARTBEAT_OFFSET);
        if (heartbeat != last_heartbeat_) {
            last_heartbeat_ = heartbeat;
            heartbeat_seen_ = now;
        }
        live = live && now - heartbeat_seen_ < 1500;
        if (live != was_live_) {
            was_live_ = live;
            log_line(live ? "reading the wheel from FfbWheel.exe" : "FfbWheel.exe stopped: vJoy's own values are used");
        }
        if (!live) {
            return false;
        }

        set(LB_PROXY_PID_OFFSET, (LONG)GetCurrentProcessId());
        set(LB_PROXY_HEARTBEAT_OFFSET, ++proxy_heartbeat_);

        for (int attempt = 0; attempt < 8; attempt++) {
            LONG before = get(LB_INPUT_SEQUENCE_OFFSET);
            if (before & 1) {
                YieldProcessor();
                continue;
            }
            MemoryBarrier();
            memcpy(state, (const void *)(mem_ + LB_INPUT_OFFSET), LB_INPUT_SIZE);
            MemoryBarrier();
            if (get(LB_INPUT_SEQUENCE_OFFSET) == before) {
                return true;
            }
        }
        return false;
    }
};

Bridge g_bridge;

/* ---- A and W variants ---------------------------------------------------- */

template <bool Wide> struct Api;

template <> struct Api<false> {
    using Input = IDirectInput8A;
    using Device = IDirectInputDevice8A;
    using DeviceInstance = DIDEVICEINSTANCEA;
    using ObjectInstance = DIDEVICEOBJECTINSTANCEA;
    using EnumDevicesCallback = LPDIENUMDEVICESCALLBACKA;
    using EnumObjectsCallback = LPDIENUMDEVICEOBJECTSCALLBACKA;
    using EnumEffectsCallback = LPDIENUMEFFECTSCALLBACKA;
    using SemanticsCallback = LPDIENUMDEVICESBYSEMANTICSCBA;
    using EffectInfo = DIEFFECTINFOA;
    using ActionFormat = DIACTIONFORMATA;
    using ImageInfoHeader = DIDEVICEIMAGEINFOHEADERA;
    using ConfigureParams = DICONFIGUREDEVICESPARAMSA;
    using String = LPCSTR;
    static const IID &input_iid() { return IID_IDirectInput8A; }
    static const IID &device_iid() { return IID_IDirectInputDevice8A; }
    static void set_name(CHAR *target, const wchar_t *name)
    {
        WideCharToMultiByte(CP_ACP, 0, name, -1, target, MAX_PATH, nullptr, nullptr);
        target[MAX_PATH - 1] = 0;
    }
};

template <> struct Api<true> {
    using Input = IDirectInput8W;
    using Device = IDirectInputDevice8W;
    using DeviceInstance = DIDEVICEINSTANCEW;
    using ObjectInstance = DIDEVICEOBJECTINSTANCEW;
    using EnumDevicesCallback = LPDIENUMDEVICESCALLBACKW;
    using EnumObjectsCallback = LPDIENUMDEVICEOBJECTSCALLBACKW;
    using EnumEffectsCallback = LPDIENUMEFFECTSCALLBACKW;
    using SemanticsCallback = LPDIENUMDEVICESBYSEMANTICSCBW;
    using EffectInfo = DIEFFECTINFOW;
    using ActionFormat = DIACTIONFORMATW;
    using ImageInfoHeader = DIDEVICEIMAGEINFOHEADERW;
    using ConfigureParams = DICONFIGUREDEVICESPARAMSW;
    using String = LPCWSTR;
    static const IID &input_iid() { return IID_IDirectInput8W; }
    static const IID &device_iid() { return IID_IDirectInputDevice8W; }
    static void set_name(WCHAR *target, const wchar_t *name)
    {
        wcsncpy(target, name, MAX_PATH - 1);
        target[MAX_PATH - 1] = 0;
    }
};

template <bool Wide> void disguise(typename Api<Wide>::DeviceInstance *instance)
{
    instance->guidProduct = product_guid();
    instance->dwDevType = kDevType;
    Api<Wide>::set_name(instance->tszInstanceName, g_config.model->name);
    Api<Wide>::set_name(instance->tszProductName, g_config.model->name);
    if (instance->dwSize >= sizeof(typename Api<Wide>::DeviceInstance)) {
        instance->wUsagePage = 0x01; /* generic desktop */
        instance->wUsage = 0x04;     /* joystick, as Logitech wheels report */
    }
}

/* Replaces "vid_1234&pid_bead" in a device path, so even the path looks like the Logitech wheel. */
void disguise_path(WCHAR *path)
{
    static const WCHAR vjoy[] = L"vid_1234&pid_bead";
    size_t length = wcslen(vjoy);
    for (WCHAR *p = path; *p; p++) {
        if (_wcsnicmp(p, vjoy, length) == 0) {
            WCHAR replacement[24];
            swprintf(replacement, 24, L"vid_%04x&pid_%04x", kLogitechVid, g_config.model->pid);
            memcpy(p, replacement, length * sizeof(WCHAR));
            return;
        }
    }
}

ffbw::ObjGuid classify(const GUID *guid)
{
    if (!guid) {
        return ffbw::ObjGuid::None;
    }
    if (IsEqualGUID(*guid, GUID_XAxis)) return ffbw::ObjGuid::X;
    if (IsEqualGUID(*guid, GUID_YAxis)) return ffbw::ObjGuid::Y;
    if (IsEqualGUID(*guid, GUID_ZAxis)) return ffbw::ObjGuid::Z;
    if (IsEqualGUID(*guid, GUID_RxAxis)) return ffbw::ObjGuid::Rx;
    if (IsEqualGUID(*guid, GUID_RyAxis)) return ffbw::ObjGuid::Ry;
    if (IsEqualGUID(*guid, GUID_RzAxis)) return ffbw::ObjGuid::Rz;
    if (IsEqualGUID(*guid, GUID_Slider)) return ffbw::ObjGuid::Slider;
    if (IsEqualGUID(*guid, GUID_POV)) return ffbw::ObjGuid::Pov;
    if (IsEqualGUID(*guid, GUID_Button)) return ffbw::ObjGuid::Button;
    return ffbw::ObjGuid::Other;
}

/* DIPROP_* are small integers cast to a GUID reference; compare them by address. */
inline bool is_prop(REFGUID guid, const GUID &prop) { return &guid == &prop; }

/* ---- device ------------------------------------------------------------- */

template <bool Wide> class ProxyDevice final : public Api<Wide>::Device {
    using A = Api<Wide>;
    using Real = typename A::Device;

public:
    /* Takes over one reference to the real device. */
    explicit ProxyDevice(Real *real) : real_(real)
    {
        for (auto &r : ranges_) {
            r = ffbw::kDefaultRange;
        }
    }

    /* IUnknown */
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, LPVOID *out) override
    {
        if (!out) {
            return E_POINTER;
        }
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, A::device_iid())) {
            AddRef();
            *out = this;
            return S_OK;
        }
        if (IsEqualIID(riid, Api<!Wide>::device_iid())) {
            typename Api<!Wide>::Device *other = nullptr;
            HRESULT hr = real_->QueryInterface(riid, (LPVOID *)&other);
            if (SUCCEEDED(hr)) {
                *out = static_cast<typename Api<!Wide>::Device *>(new (std::nothrow) ProxyDevice<!Wide>(other));
                if (!*out) {
                    other->Release();
                    return E_OUTOFMEMORY;
                }
            }
            return hr;
        }
        return real_->QueryInterface(riid, out);
    }

    ULONG STDMETHODCALLTYPE AddRef() override { return (ULONG)InterlockedIncrement(&refs_); }

    ULONG STDMETHODCALLTYPE Release() override
    {
        LONG refs = InterlockedDecrement(&refs_);
        if (refs == 0) {
            real_->Release();
            delete this;
        }
        return (ULONG)refs;
    }

    /* Identity */
    HRESULT STDMETHODCALLTYPE GetCapabilities(LPDIDEVCAPS caps) override
    {
        HRESULT hr = real_->GetCapabilities(caps);
        if (SUCCEEDED(hr) && caps) {
            caps->dwDevType = kDevType;
        }
        return hr;
    }

    HRESULT STDMETHODCALLTYPE GetDeviceInfo(typename A::DeviceInstance *info) override
    {
        HRESULT hr = real_->GetDeviceInfo(info);
        if (SUCCEEDED(hr) && info) {
            disguise<Wide>(info);
        }
        return hr;
    }

    HRESULT STDMETHODCALLTYPE GetProperty(REFGUID prop, LPDIPROPHEADER header) override
    {
        if (!header) {
            return real_->GetProperty(prop, header);
        }
        if (is_prop(prop, DIPROP_VIDPID) && header->dwSize >= sizeof(DIPROPDWORD)) {
            reinterpret_cast<DIPROPDWORD *>(header)->dwData = MAKELONG(kLogitechVid, g_config.model->pid);
            return DI_OK;
        }
        if ((is_prop(prop, DIPROP_PRODUCTNAME) || is_prop(prop, DIPROP_INSTANCENAME)) &&
            header->dwSize >= sizeof(DIPROPSTRING) && header->dwHow == DIPH_DEVICE) {
            auto *text = reinterpret_cast<DIPROPSTRING *>(header);
            wcsncpy(text->wsz, g_config.model->name, MAX_PATH - 1);
            text->wsz[MAX_PATH - 1] = 0;
            return DI_OK;
        }

        HRESULT hr = real_->GetProperty(prop, header);
        if (is_prop(prop, DIPROP_GUIDANDPATH) && SUCCEEDED(hr) && header->dwSize >= sizeof(DIPROPGUIDANDPATH)) {
            disguise_path(reinterpret_cast<DIPROPGUIDANDPATH *>(header)->wszPath);
        }
        if (is_prop(prop, DIPROP_RANGE) && FAILED(hr) && header->dwSize >= sizeof(DIPROPRANGE)) {
            int axis = axis_for(header);
            if (axis >= 0) {
                auto *range = reinterpret_cast<DIPROPRANGE *>(header);
                range->lMin = ranges_[axis].min;
                range->lMax = ranges_[axis].max;
                hr = DI_OK;
            }
        }
        return hr;
    }

    HRESULT STDMETHODCALLTYPE SetProperty(REFGUID prop, LPCDIPROPHEADER header) override
    {
        HRESULT hr = real_->SetProperty(prop, header);
        if (is_prop(prop, DIPROP_RANGE) && header && header->dwSize >= sizeof(DIPROPRANGE)) {
            const auto *range = reinterpret_cast<const DIPROPRANGE *>(header);
            ffbw::Range value = {range->lMin, range->lMax};
            if (header->dwHow == DIPH_DEVICE) {
                for (auto &r : ranges_) {
                    r = value;
                }
            } else {
                int axis = axis_for(header);
                if (axis >= 0) {
                    ranges_[axis] = value;
                    if (FAILED(hr)) {
                        hr = DI_OK; /* an axis vJoy lacks but the G29 layout fills in */
                    }
                }
            }
        }
        return hr;
    }

    /* Data */
    HRESULT STDMETHODCALLTYPE SetDataFormat(LPCDIDATAFORMAT format) override
    {
        HRESULT hr = real_->SetDataFormat(format);
        if (FAILED(hr) && format && format->rgodf && format->dwNumObjs > 0 &&
            format->dwObjSize >= sizeof(DIOBJECTDATAFORMAT)) {
            /* The game wants an object vJoy lacks (e.g. Rz): let vJoy skip it, the adapter fills it. */
            std::vector<DIOBJECTDATAFORMAT> objects(format->rgodf, format->rgodf + format->dwNumObjs);
            for (auto &o : objects) {
                o.dwType |= DIDFT_OPTIONAL;
            }
            DIDATAFORMAT relaxed = *format;
            relaxed.dwObjSize = sizeof(DIOBJECTDATAFORMAT);
            relaxed.rgodf = objects.data();
            hr = real_->SetDataFormat(&relaxed);
            log_line("SetDataFormat needed optional objects: %s", SUCCEEDED(hr) ? "ok" : "still failed");
        }
        if (SUCCEEDED(hr)) {
            remember_format(format);
        }
        return hr;
    }

    HRESULT STDMETHODCALLTYPE GetDeviceState(DWORD size, LPVOID data) override
    {
        HRESULT hr = real_->GetDeviceState(size, data);
        if (SUCCEEDED(hr) && data) {
            overlay(static_cast<uint8_t *>(data), size);
        }
        return hr;
    }

    HRESULT STDMETHODCALLTYPE GetDeviceData(DWORD object_size, LPDIDEVICEOBJECTDATA data, LPDWORD count,
                                            DWORD flags) override
    {
        if (!count || object_size < sizeof(DIDEVICEOBJECTDATA_DX3) || mappings_.empty()) {
            return real_->GetDeviceData(object_size, data, count, flags);
        }

        std::vector<uint8_t> now(format_size_);
        HRESULT hr = real_->GetDeviceState(format_size_, now.data());
        if (FAILED(hr) || !overlay(now.data(), format_size_)) {
            return real_->GetDeviceData(object_size, data, count, flags);
        }

        /* The adapter reports the changes itself; vJoy's own events would be in its layout. */
        DWORD drain = INFINITE;
        real_->GetDeviceData(object_size, nullptr, &drain, 0);

        if (previous_.size() != now.size()) {
            previous_ = now;
        }

        bool peek = (flags & DIGDD_PEEK) != 0;
        DWORD capacity = *count;
        DWORD written = 0;
        DWORD sequence = sequence_;
        for (const ffbw::Mapping &m : mappings_) {
            if (written >= capacity || !ffbw::changed(m, previous_.data(), now.data(), now.size())) {
                continue;
            }
            if (data) {
                auto *event = reinterpret_cast<DIDEVICEOBJECTDATA *>(reinterpret_cast<BYTE *>(data) +
                                                                     (size_t)written * object_size);
                memset(event, 0, object_size);
                event->dwOfs = m.offset;
                event->dwData = ffbw::buffered_value(m, now.data());
                event->dwTimeStamp = GetTickCount();
                event->dwSequence = sequence++;
            }
            if (!peek) {
                memcpy(previous_.data() + m.offset, now.data() + m.offset, ffbw::width(m.kind));
            }
            written++;
        }
        if (!peek) {
            sequence_ = sequence;
        }
        *count = written;
        return DI_OK;
    }

    HRESULT STDMETHODCALLTYPE Acquire() override
    {
        previous_.clear();
        return real_->Acquire();
    }

    /* Everything else goes straight to vJoy, force feedback included. */
    HRESULT STDMETHODCALLTYPE EnumObjects(typename A::EnumObjectsCallback callback, LPVOID ref, DWORD flags) override
    {
        return real_->EnumObjects(callback, ref, flags);
    }
    HRESULT STDMETHODCALLTYPE Unacquire() override { return real_->Unacquire(); }
    HRESULT STDMETHODCALLTYPE SetEventNotification(HANDLE event) override { return real_->SetEventNotification(event); }
    HRESULT STDMETHODCALLTYPE SetCooperativeLevel(HWND window, DWORD flags) override
    {
        return real_->SetCooperativeLevel(window, flags);
    }
    HRESULT STDMETHODCALLTYPE GetObjectInfo(typename A::ObjectInstance *info, DWORD object, DWORD how) override
    {
        return real_->GetObjectInfo(info, object, how);
    }
    HRESULT STDMETHODCALLTYPE RunControlPanel(HWND owner, DWORD flags) override
    {
        return real_->RunControlPanel(owner, flags);
    }
    HRESULT STDMETHODCALLTYPE Initialize(HINSTANCE instance, DWORD version, REFGUID guid) override
    {
        return real_->Initialize(instance, version, guid);
    }
    HRESULT STDMETHODCALLTYPE CreateEffect(REFGUID guid, LPCDIEFFECT effect, LPDIRECTINPUTEFFECT *out,
                                           LPUNKNOWN outer) override
    {
        return real_->CreateEffect(guid, effect, out, outer);
    }
    HRESULT STDMETHODCALLTYPE EnumEffects(typename A::EnumEffectsCallback callback, LPVOID ref, DWORD type) override
    {
        return real_->EnumEffects(callback, ref, type);
    }
    HRESULT STDMETHODCALLTYPE GetEffectInfo(typename A::EffectInfo *info, REFGUID guid) override
    {
        return real_->GetEffectInfo(info, guid);
    }
    HRESULT STDMETHODCALLTYPE GetForceFeedbackState(LPDWORD state) override
    {
        return real_->GetForceFeedbackState(state);
    }
    HRESULT STDMETHODCALLTYPE SendForceFeedbackCommand(DWORD command) override
    {
        return real_->SendForceFeedbackCommand(command);
    }
    HRESULT STDMETHODCALLTYPE EnumCreatedEffectObjects(LPDIENUMCREATEDEFFECTOBJECTSCALLBACK callback, LPVOID ref,
                                                       DWORD flags) override
    {
        return real_->EnumCreatedEffectObjects(callback, ref, flags);
    }
    HRESULT STDMETHODCALLTYPE Escape(LPDIEFFESCAPE escape) override { return real_->Escape(escape); }
    HRESULT STDMETHODCALLTYPE Poll() override { return real_->Poll(); }
    HRESULT STDMETHODCALLTYPE SendDeviceData(DWORD size, LPCDIDEVICEOBJECTDATA data, LPDWORD count,
                                             DWORD flags) override
    {
        return real_->SendDeviceData(size, data, count, flags);
    }
    HRESULT STDMETHODCALLTYPE EnumEffectsInFile(typename A::String file, LPDIENUMEFFECTSINFILECALLBACK callback,
                                                LPVOID ref, DWORD flags) override
    {
        return real_->EnumEffectsInFile(file, callback, ref, flags);
    }
    HRESULT STDMETHODCALLTYPE WriteEffectToFile(typename A::String file, DWORD count, LPDIFILEEFFECT effects,
                                                DWORD flags) override
    {
        return real_->WriteEffectToFile(file, count, effects, flags);
    }
    HRESULT STDMETHODCALLTYPE BuildActionMap(typename A::ActionFormat *format, typename A::String user,
                                             DWORD flags) override
    {
        return real_->BuildActionMap(format, user, flags);
    }
    HRESULT STDMETHODCALLTYPE SetActionMap(typename A::ActionFormat *format, typename A::String user,
                                           DWORD flags) override
    {
        return real_->SetActionMap(format, user, flags);
    }
    HRESULT STDMETHODCALLTYPE GetImageInfo(typename A::ImageInfoHeader *header) override
    {
        return real_->GetImageInfo(header);
    }

private:
    Real *real_;
    LONG refs_ = 1;
    std::vector<ffbw::Mapping> mappings_;
    DWORD format_size_ = 0;
    ffbw::Range ranges_[ffbw::kAxes];
    std::vector<uint8_t> previous_;
    DWORD sequence_ = 1;

    ~ProxyDevice() = default;

    void remember_format(LPCDIDATAFORMAT format)
    {
        mappings_.clear();
        previous_.clear();
        format_size_ = 0;
        if (!format || !format->rgodf || format->dwObjSize < sizeof(DIOBJECTDATAFORMAT)) {
            return;
        }

        std::vector<ffbw::ObjDesc> objects;
        for (DWORD i = 0; i < format->dwNumObjs; i++) {
            const auto *o = reinterpret_cast<const DIOBJECTDATAFORMAT *>(reinterpret_cast<const BYTE *>(format->rgodf) +
                                                                         (size_t)i * format->dwObjSize);
            objects.push_back({classify(o->pguid), o->dwOfs, o->dwType, o->dwFlags});
        }
        mappings_.resize(objects.size());
        ffbw::resolve(objects.data(), objects.size(), mappings_.data());
        format_size_ = format->dwDataSize;

        int axes = 0, buttons = 0, povs = 0;
        for (const auto &m : mappings_) {
            axes += m.kind == ffbw::Kind::Axis;
            buttons += m.kind == ffbw::Kind::Button;
            povs += m.kind == ffbw::Kind::Pov;
        }
        log_line("data format: %lu bytes, %lu objects -> %d axes, %d buttons, %d POVs from the wheel",
                 format->dwDataSize, format->dwNumObjs, axes, buttons, povs);
    }

    /* The axis a DIPROPHEADER points at, or -1. */
    int axis_for(LPCDIPROPHEADER header)
    {
        DWORD offset;
        if (header->dwHow == DIPH_BYOFFSET) {
            offset = header->dwObj;
        } else if (header->dwHow == DIPH_BYID || header->dwHow == DIPH_BYUSAGE) {
            typename A::ObjectInstance info = {};
            info.dwSize = sizeof info;
            if (FAILED(real_->GetObjectInfo(&info, header->dwObj, header->dwHow))) {
                return -1;
            }
            offset = info.dwOfs;
        } else {
            return -1;
        }
        for (const auto &m : mappings_) {
            if (m.kind == ffbw::Kind::Axis && m.offset == offset) {
                return m.index;
            }
        }
        return -1;
    }

    /* Puts the wheel's state from FfbWheel.exe into a buffer in the game's format. */
    bool overlay(uint8_t *buffer, DWORD size)
    {
        if (!g_config.tool_input || mappings_.empty() || size != format_size_) {
            return false;
        }
        uint8_t state[ffbw::kStateSize];
        if (!g_bridge.read(state)) {
            return false;
        }
        ffbw::apply(mappings_.data(), mappings_.size(), state, ranges_, buffer, size);
        return true;
    }
};

/* Wraps a device the game got if it is the disguised vJoy device. Returns the device to hand out. */
template <bool Wide> typename Api<Wide>::Device *maybe_wrap(typename Api<Wide>::Device *device)
{
    typename Api<Wide>::DeviceInstance info = {};
    info.dwSize = sizeof info;
    if (!device || FAILED(device->GetDeviceInfo(&info)) || !claim(info.guidInstance, info.guidProduct)) {
        return device;
    }
    auto *proxy = new (std::nothrow) ProxyDevice<Wide>(device);
    return proxy ? static_cast<typename Api<Wide>::Device *>(proxy) : device;
}

/* ---- IDirectInput8 ------------------------------------------------------ */

template <bool Wide> class ProxyInput final : public Api<Wide>::Input {
    using A = Api<Wide>;
    using Real = typename A::Input;

public:
    explicit ProxyInput(Real *real) : real_(real) {}

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, LPVOID *out) override
    {
        if (!out) {
            return E_POINTER;
        }
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, A::input_iid())) {
            AddRef();
            *out = this;
            return S_OK;
        }
        return real_->QueryInterface(riid, out);
    }

    ULONG STDMETHODCALLTYPE AddRef() override { return (ULONG)InterlockedIncrement(&refs_); }

    ULONG STDMETHODCALLTYPE Release() override
    {
        LONG refs = InterlockedDecrement(&refs_);
        if (refs == 0) {
            real_->Release();
            delete this;
        }
        return (ULONG)refs;
    }

    HRESULT STDMETHODCALLTYPE CreateDevice(REFGUID guid, typename A::Device **out, LPUNKNOWN outer) override
    {
        HRESULT hr = real_->CreateDevice(guid, out, outer);
        if (SUCCEEDED(hr) && out && *out && !outer) {
            *out = maybe_wrap<Wide>(*out);
        }
        return hr;
    }

    HRESULT STDMETHODCALLTYPE EnumDevices(DWORD type, typename A::EnumDevicesCallback callback, LPVOID ref,
                                          DWORD flags) override
    {
        if (!callback || !g_config.enabled) {
            return real_->EnumDevices(type, callback, ref, flags);
        }
        /* A game looking only for wheels would not get vJoy (a joystick): ask for all game
           controllers and filter here. */
        EnumContext context = {callback, ref, type == DI8DEVTYPE_DRIVING};
        return real_->EnumDevices(context.wheels_only ? DI8DEVCLASS_GAMECTRL : type, &ProxyInput::enum_devices,
                                  &context, flags);
    }

    HRESULT STDMETHODCALLTYPE EnumDevicesBySemantics(typename A::String user, typename A::ActionFormat *format,
                                                     typename A::SemanticsCallback callback, LPVOID ref,
                                                     DWORD flags) override
    {
        if (!callback || !g_config.enabled) {
            return real_->EnumDevicesBySemantics(user, format, callback, ref, flags);
        }
        SemanticsContext context = {callback, ref};
        return real_->EnumDevicesBySemantics(user, format, &ProxyInput::enum_semantics, &context, flags);
    }

    HRESULT STDMETHODCALLTYPE GetDeviceStatus(REFGUID guid) override { return real_->GetDeviceStatus(guid); }
    HRESULT STDMETHODCALLTYPE RunControlPanel(HWND owner, DWORD flags) override
    {
        return real_->RunControlPanel(owner, flags);
    }
    HRESULT STDMETHODCALLTYPE Initialize(HINSTANCE instance, DWORD version) override
    {
        return real_->Initialize(instance, version);
    }
    HRESULT STDMETHODCALLTYPE FindDevice(REFGUID guid, typename A::String name, LPGUID instance) override
    {
        return real_->FindDevice(guid, name, instance);
    }
    HRESULT STDMETHODCALLTYPE ConfigureDevices(LPDICONFIGUREDEVICESCALLBACK callback,
                                               typename A::ConfigureParams *params, DWORD flags, LPVOID ref) override
    {
        return real_->ConfigureDevices(callback, params, flags, ref);
    }

private:
    Real *real_;
    LONG refs_ = 1;

    ~ProxyInput() = default;

    struct EnumContext {
        typename A::EnumDevicesCallback callback;
        LPVOID ref;
        bool wheels_only;
    };

    struct SemanticsContext {
        typename A::SemanticsCallback callback;
        LPVOID ref;
    };

    static BOOL CALLBACK enum_devices(const typename A::DeviceInstance *instance, LPVOID ref)
    {
        auto *context = static_cast<EnumContext *>(ref);
        if (instance && claim(instance->guidInstance, instance->guidProduct)) {
            typename A::DeviceInstance copy = {};
            memcpy(&copy, instance, instance->dwSize <= sizeof copy ? instance->dwSize : sizeof copy);
            disguise<Wide>(&copy);
            return context->callback(&copy, context->ref);
        }
        if (context->wheels_only && instance && GET_DIDEVICE_TYPE(instance->dwDevType) != DI8DEVTYPE_DRIVING) {
            return DIENUM_CONTINUE;
        }
        return context->callback(instance, context->ref);
    }

    static BOOL CALLBACK enum_semantics(const typename A::DeviceInstance *instance, typename A::Device *device,
                                        DWORD flags, DWORD remaining, LPVOID ref)
    {
        auto *context = static_cast<SemanticsContext *>(ref);
        if (!instance || !device || !claim(instance->guidInstance, instance->guidProduct)) {
            return context->callback(instance, device, flags, remaining, context->ref);
        }
        typename A::DeviceInstance copy = {};
        memcpy(&copy, instance, instance->dwSize <= sizeof copy ? instance->dwSize : sizeof copy);
        disguise<Wide>(&copy);
        device->AddRef();
        auto *proxy = new (std::nothrow) ProxyDevice<Wide>(device);
        if (!proxy) {
            device->Release();
            return context->callback(instance, device, flags, remaining, context->ref);
        }
        BOOL result = context->callback(&copy, proxy, flags, remaining, context->ref);
        proxy->Release();
        return result;
    }
};

} // namespace

/* ---- exports (see dinput8.def) ------------------------------------------- */

extern "C" HRESULT WINAPI Proxy_DirectInput8Create(HINSTANCE instance, DWORD version, REFIID riid, LPVOID *out,
                                                   LPUNKNOWN outer)
{
    if (!initialize()) {
        return DIERR_GENERIC;
    }
    HRESULT hr = g_create(instance, version, riid, out, outer);
    if (FAILED(hr) || !out || !*out || outer || !g_config.enabled) {
        return hr;
    }

    if (IsEqualIID(riid, IID_IDirectInput8W)) {
        auto *real = static_cast<IDirectInput8W *>(*out);
        auto *proxy = new (std::nothrow) ProxyInput<true>(real);
        if (proxy) {
            *out = static_cast<IDirectInput8W *>(proxy);
        }
    } else if (IsEqualIID(riid, IID_IDirectInput8A)) {
        auto *real = static_cast<IDirectInput8A *>(*out);
        auto *proxy = new (std::nothrow) ProxyInput<false>(real);
        if (proxy) {
            *out = static_cast<IDirectInput8A *>(proxy);
        }
    }
    return hr;
}

extern "C" HRESULT WINAPI Proxy_DllCanUnloadNow(void) { return S_FALSE; }

extern "C" HRESULT WINAPI Proxy_DllGetClassObject(REFCLSID clsid, REFIID riid, LPVOID *out)
{
    return initialize() && g_class_object ? g_class_object(clsid, riid, out) : CLASS_E_CLASSNOTAVAILABLE;
}

extern "C" HRESULT WINAPI Proxy_DllRegisterServer(void)
{
    return initialize() && g_register ? g_register() : E_FAIL;
}

extern "C" HRESULT WINAPI Proxy_DllUnregisterServer(void)
{
    return initialize() && g_unregister ? g_unregister() : E_FAIL;
}

extern "C" const void *WINAPI Proxy_GetdfDIJoystick(void)
{
    return initialize() && g_df_joystick ? g_df_joystick() : nullptr;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = instance;
        DisableThreadLibraryCalls(instance);
        InitializeCriticalSection(&g_lock);
    }
    return TRUE;
}
