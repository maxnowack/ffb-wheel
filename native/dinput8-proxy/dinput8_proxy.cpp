/*
 * dinput8.dll adapter: the fallback for games that only accept Logitech wheels but have the
 * Logitech SDK built in (so the replacement SDK DLL is never loaded).
 *
 * Put into the game folder as dinput8.dll, it loads the real dinput8.dll from the system folder
 * (or a dinput8.dll the game folder already had, kept as dinput8.dll.ffbwheel-original) and
 * forwards everything. Only the FR-TEC FR-Force wheel is changed on the way:
 *
 *   - it is announced as a Logitech wheel (G29 by default): product GUID, VID/PID, names,
 *     device type "driving", device path;
 *   - while FfbWheel.exe runs, its axes, POV and buttons are read from FfbWheel.exe's shared
 *     memory, which already holds them in Logitech G29 layout, and fitted into the data
 *     format and ranges the game asked for;
 *   - force feedback effects go to the wheel unchanged; it plays them itself.
 *
 * Optional settings in ffbwheel-dinput8.ini next to the DLL:
 *   [dinput8]
 *   Enabled=1        0 passes everything through unchanged
 *   Model=G29        G29, G27, DFGT or G920
 *   ToolInput=1      0 keeps the wheel's own axes and buttons
 *
 * What happened is written to %LOCALAPPDATA%\FfbWheel\dinput8-proxy.log.
 */
#define DIRECTINPUT_VERSION 0x0800
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <dinput.h>
#include <mmsystem.h>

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

#ifndef FFBW_VERSION
#define FFBW_VERSION "dev"
#endif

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

const DWORD kWheelProductData1 = 0xFF4711FF; /* MAKELONG(VID 0x11FF, PID 0xFF47): FR-TEC FR-Force */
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

/* Logs a call when its result changes, a few times at most, so polling does not fill the log. */
struct CallTrace {
    LONG last = 0x7FFFFFFF;
    LONG lines = 0;
};

void trace_call(CallTrace &trace, const char *call, HRESULT hr, DWORD detail)
{
    if (InterlockedExchange(&trace.last, hr) != hr && InterlockedIncrement(&trace.lines) <= 6) {
        log_line("%s(0x%lx) -> 0x%08lx", call, (unsigned long)detail, (unsigned long)hr);
    }
}

#define TRACE_CALL(call, hr, detail)                     \
    do {                                                 \
        static CallTrace trace_;                         \
        trace_call(trace_, call, hr, (DWORD)(detail));   \
    } while (0)

/*
 * Games with Logitech's SDK load its DLL from the path in this registry key. Shows from inside the
 * game whether the entry is visible and whether the DLL can be loaded.
 */
void check_sdk_entry()
{
    static LONG once;
    if (InterlockedExchange(&once, 1)) {
        return;
    }
    static const wchar_t key[] = L"SOFTWARE\\Classes\\CLSID\\{63BD165D-1584-4E75-AB56-08330350545F}\\ServerBinary";
    wchar_t path[MAX_PATH] = {};
    DWORD size = sizeof path - sizeof(wchar_t);
    LSTATUS status = RegGetValueW(HKEY_LOCAL_MACHINE, key, nullptr, RRF_RT_REG_SZ, nullptr, path, &size);
    if (status != ERROR_SUCCESS) {
        log_line("SDK entry in the registry: missing (error %ld)", (long)status);
        return;
    }
    const wchar_t *name = wcsrchr(path, L'\\');
    HMODULE loaded = GetModuleHandleW(name ? name + 1 : path);
    log_line("SDK entry in the registry: %ls, %s", path, loaded ? "already loaded by the game" : "not loaded by the game yet");
    if (!loaded) {
        HMODULE test = LoadLibraryW(path);
        log_line("loading it as a test: %s (error %lu)", test ? "ok" : "failed", test ? 0UL : GetLastError());
        if (test) {
            FreeLibrary(test);
        }
    }
}

/* Logs when the game loads or unloads the SDK DLL later on. */
void watch_sdk_dll()
{
    static ULONGLONG last_check;
    static bool was_loaded;
    ULONGLONG now = GetTickCount64();
    if (now - last_check < 2000) {
        return;
    }
    last_check = now;
    bool loaded = GetModuleHandleW(L"LogitechSteeringWheelEnginesWrapper.dll") != nullptr;
    if (loaded != was_loaded) {
        was_loaded = loaded;
        log_line("the game %s the SDK DLL", loaded ? "has loaded" : "has unloaded");
    }
}

/* Other ways the game could read controllers. */
void log_modules()
{
    static const wchar_t *const names[] = {
        L"LogitechSteeringWheelEnginesWrapper.dll", L"LogitechSteeringWheel.dll", L"xinput1_4.dll", L"xinput1_3.dll",
        L"xinput9_1_0.dll", L"Windows.Gaming.Input.dll", L"GameInput.dll", L"gameoverlayrenderer64.dll"};
    static LONG times;
    if (InterlockedIncrement(&times) > 3) {
        return;
    }
    for (const wchar_t *name : names) {
        if (GetModuleHandleW(name)) {
            log_line("also loaded: %ls", name);
        }
    }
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
        log_line("adapter " FFBW_VERSION " loaded: %s, model %ls, tool input %s, real dinput8 %s", g_config.enabled ? "enabled" : "disabled",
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

bool is_wheel(const GUID &product)
{
    static const BYTE pidvid[] = {'P', 'I', 'D', 'V', 'I', 'D'};
    return product.Data1 == kWheelProductData1 && memcmp(product.Data4 + 2, pidvid, 6) == 0;
}

/* The first matching device the game sees becomes the Logitech wheel. */
bool claim(const GUID &instance, const GUID &product)
{
    if (!g_config.enabled || !is_wheel(product)) {
        return false;
    }

    EnterCriticalSection(&g_lock);
    if (!g_have_disguised) {
        g_have_disguised = true;
        g_disguised = instance;
        log_line("wheel is shown to the game as %ls", g_config.model->name);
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

    /* Force of the end stop, -10000 .. 10000, positive pushes right; 0 if FfbWheel.exe is not running. */
    LONG end_stop()
    {
        EnterCriticalSection(&g_lock);
        LONG force = live_locked() ? get(LB_END_STOP_FORCE_OFFSET) : 0;
        LeaveCriticalSection(&g_lock);
        return force < -10000 ? -10000 : force > 10000 ? 10000 : force;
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
    BYTE last_good_[LB_INPUT_SIZE] = {};
    bool have_last_good_ = false;

    LONG get(int offset) { return *(volatile LONG *)(mem_ + offset); }
    void set(int offset, LONG value) { *(volatile LONG *)(mem_ + offset) = value; }

    bool live_locked()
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
                    log_line("FfbWheel.exe not running: the wheel's own axes and buttons are used");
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
            log_line(live ? "reading the wheel from FfbWheel.exe" : "FfbWheel.exe stopped: the wheel's own values are used");
        }
        return live;
    }

    bool read_locked(uint8_t *state)
    {
        if (!live_locked()) {
            return false;
        }

        set(LB_PROXY_PID_OFFSET, (LONG)GetCurrentProcessId());
        set(LB_PROXY_HEARTBEAT_OFFSET, ++proxy_heartbeat_);

        for (int attempt = 0; attempt < 200; attempt++) {
            LONG before = get(LB_INPUT_SEQUENCE_OFFSET);
            if (before & 1) {
                YieldProcessor();
                continue;
            }
            MemoryBarrier();
            memcpy(state, (const void *)(mem_ + LB_INPUT_OFFSET), LB_INPUT_SIZE);
            MemoryBarrier();
            if (get(LB_INPUT_SEQUENCE_OFFSET) == before) {
                memcpy(last_good_, state, LB_INPUT_SIZE);
                have_last_good_ = true;
                return true;
            }
        }
        /* FfbWheel.exe was interrupted while writing. The wheel's own values have another layout, so
           repeat the last ones instead of mixing the two. */
        if (have_last_good_) {
            memcpy(state, last_good_, LB_INPUT_SIZE);
        }
        return have_last_good_;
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

/* ---- end stop ----------------------------------------------------------- */

/*
 * Makes the wheel resist at the end of the rotation the game uses. FfbWheel.exe computes the force;
 * it is played here because the game owns the wheel's effects. It is a spring that pulls to the
 * opposite end, with the wanted force as its saturation, so it can never push outwards.
 */
template <bool Wide> class EndStop {
    using A = Api<Wide>;

public:
    explicit EndStop(typename A::Device *device) : device_(device) {}

    void start()
    {
        if (thread_ || !g_config.tool_input) {
            return;
        }
        quit_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        thread_ = quit_ ? CreateThread(nullptr, 0, &EndStop::run, this, 0, nullptr) : nullptr;
    }

    void stop()
    {
        if (thread_) {
            SetEvent(quit_);
            WaitForSingleObject(thread_, INFINITE);
            CloseHandle(thread_);
            thread_ = nullptr;
        }
        if (quit_) {
            CloseHandle(quit_);
            quit_ = nullptr;
        }
        if (effect_) {
            effect_->Release();
            effect_ = nullptr;
        }
    }

    /* The game stopped all effects or acquired the wheel again. */
    void restart() { InterlockedExchange(&interrupted_, 1); }

    bool owns(LPDIRECTINPUTEFFECT effect) const { return effect && effect == effect_; }

private:
    typename A::Device *device_;
    HANDLE thread_ = nullptr;
    HANDLE quit_ = nullptr;
    LPDIRECTINPUTEFFECT volatile effect_ = nullptr;
    LONG interrupted_ = 0;
    bool reported_ = false;

    static BOOL CALLBACK find_axis(const typename A::ObjectInstance *object, LPVOID context)
    {
        if (!(object->dwFlags & DIDOI_FFACTUATOR)) {
            return DIENUM_CONTINUE;
        }
        *static_cast<DWORD *>(context) = object->dwType;
        return DIENUM_STOP;
    }

    static DWORD WINAPI run(LPVOID self)
    {
        timeBeginPeriod(1);
        static_cast<EndStop *>(self)->loop();
        timeEndPeriod(1);
        return 0;
    }

    void loop()
    {
        LONG current = 0; /* what the wheel plays */
        ULONGLONG retry = 0;
        while (WaitForSingleObject(quit_, 3) == WAIT_TIMEOUT) {
            if (InterlockedExchange(&interrupted_, 0)) {
                current = 0;
            }
            LONG force = g_bridge.end_stop();
            if (force == current) {
                continue;
            }
            if (force == 0) {
                if (effect_) {
                    effect_->Stop();
                }
                current = 0;
                continue;
            }
            if (GetTickCount64() < retry) {
                continue;
            }
            HRESULT hr = play(force, current == 0);
            if (SUCCEEDED(hr)) {
                current = force;
            } else {
                current = 0;
                retry = GetTickCount64() + 250;
            }
            if (!reported_) {
                reported_ = true;
                log_line("end stop: %s (0x%08lx)", SUCCEEDED(hr) ? "playing" : "not possible", (unsigned long)hr);
            }
        }
    }

    HRESULT play(LONG force, bool begin)
    {
        DWORD magnitude = (DWORD)(force < 0 ? -force : force);
        DICONDITION spring = {};
        spring.lOffset = force < 0 ? -10000 : 10000;
        spring.lPositiveCoefficient = 10000;
        spring.lNegativeCoefficient = 10000;
        spring.dwPositiveSaturation = magnitude;
        spring.dwNegativeSaturation = magnitude;

        DWORD axis = 0;
        LONG direction = 0;
        DIEFFECT effect = {};
        effect.dwSize = sizeof effect;
        effect.dwFlags = DIEFF_CARTESIAN | DIEFF_OBJECTIDS;
        effect.dwDuration = INFINITE;
        effect.dwGain = 10000;
        effect.dwTriggerButton = DIEB_NOTRIGGER;
        effect.cAxes = 1;
        effect.rgdwAxes = &axis;
        effect.rglDirection = &direction;
        effect.cbTypeSpecificParams = sizeof spring;
        effect.lpvTypeSpecificParams = &spring;

        if (!effect_) {
            HRESULT hr = device_->EnumObjects(&EndStop::find_axis, &axis, DIDFT_AXIS);
            if (FAILED(hr) || !axis) {
                return FAILED(hr) ? hr : E_FAIL;
            }
            LPDIRECTINPUTEFFECT created = nullptr;
            hr = device_->CreateEffect(GUID_Spring, &effect, &created, nullptr);
            if (FAILED(hr)) {
                return hr;
            }
            effect_ = created;
        }
        return effect_->SetParameters(&effect, DIEP_TYPESPECIFICPARAMS | (begin ? DIEP_START : 0));
    }
};

/* ---- device ------------------------------------------------------------- */

template <bool Wide> class ProxyDevice final : public Api<Wide>::Device {
    using A = Api<Wide>;
    using Real = typename A::Device;

public:
    /* Takes over one reference to the real device. */
    explicit ProxyDevice(Real *real) : real_(real), end_stop_(real)
    {
        for (auto &r : ranges_) {
            r = ffbw::kDefaultRange;
        }
        DIPROPGUIDANDPATH path = {};
        path.diph.dwSize = sizeof path;
        path.diph.dwHeaderSize = sizeof path.diph;
        path.diph.dwHow = DIPH_DEVICE;
        if (SUCCEEDED(real_->GetProperty(DIPROP_GUIDANDPATH, &path.diph))) {
            SetEnvironmentVariableW(LB_PATH_VARIABLE, path.wszPath); /* for the Logitech SDK bridge */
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
            end_stop_.stop();
            real_->Release();
            delete this;
        }
        return (ULONG)refs;
    }

    /* Identity */
    HRESULT STDMETHODCALLTYPE GetCapabilities(LPDIDEVCAPS caps) override
    {
        HRESULT hr = real_->GetCapabilities(caps);
        TRACE_CALL("GetCapabilities", hr, 0);
        if (SUCCEEDED(hr) && caps) {
            static LONG once;
            if (!InterlockedExchange(&once, 1)) {
                log_line("wheel has %lu axes, %lu buttons, %lu POVs, flags 0x%lx", caps->dwAxes, caps->dwButtons,
                         caps->dwPOVs, caps->dwFlags);
            }
        }
        if (SUCCEEDED(hr) && caps) {
            caps->dwDevType = kDevType;
            caps->dwAxes = 4; /* wheel, accelerator, brake, clutch */
            caps->dwButtons = ffbw::kG29Buttons;
            caps->dwPOVs = 1;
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
        TRACE_CALL("GetProperty", (HRESULT)(size_t)&prop, 0);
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
            /* Not disguised: games compare it with LogiGetDevicePath() and with what Windows lists. */
            static LONG once;
            if (!InterlockedExchange(&once, 1)) {
                log_line("device path: %ls", reinterpret_cast<DIPROPGUIDANDPATH *>(header)->wszPath);
            }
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
                        hr = DI_OK; /* an axis the wheel lacks but the G29 layout fills in */
                    }
                }
            }
        }
        if (FAILED(hr) && header && (is_prop(prop, DIPROP_DEADZONE) || is_prop(prop, DIPROP_SATURATION))) {
            int axis = axis_for(header);
            if (axis == ffbw::kG29GasAxis || axis == ffbw::kClutchAxis) {
                hr = DI_OK; /* the wheel lacks this axis */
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
            /* The game wants an object the wheel lacks: let DirectInput skip it, the adapter fills it. */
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
        TRACE_CALL("SetDataFormat", hr, format ? format->dwFlags : 0);
        if (SUCCEEDED(hr)) {
            remember_format(format);
        }
        return hr;
    }

    HRESULT STDMETHODCALLTYPE GetDeviceState(DWORD size, LPVOID data) override
    {
        HRESULT hr = real_->GetDeviceState(size, data);
        TRACE_CALL("GetDeviceState", hr, size);
        watch_sdk_dll();
        if (SUCCEEDED(hr) && data) {
            bool from_tool = overlay(static_cast<uint8_t *>(data), size);
            TRACE_CALL("values from FfbWheel.exe", from_tool ? S_OK : S_FALSE, size);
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
        TRACE_CALL("GetDeviceData", hr, *count);
        if (FAILED(hr) || !overlay(now.data(), format_size_)) {
            return real_->GetDeviceData(object_size, data, count, flags);
        }

        /* The adapter reports the changes itself; the wheel's own events would be in its layout. */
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
        HRESULT hr = real_->Acquire();
        TRACE_CALL("Acquire", hr, 0);
        log_modules();
        check_sdk_entry();
        if (hr == DI_OK) { /* S_FALSE: was acquired already */
            end_stop_.restart();
            end_stop_.start();
        }
        return hr;
    }

    /* Everything else goes straight to the wheel, force feedback included. */
    HRESULT STDMETHODCALLTYPE EnumObjects(typename A::EnumObjectsCallback callback, LPVOID ref, DWORD flags) override
    {
        if (!callback) {
            return real_->EnumObjects(callback, ref, flags);
        }
        ObjectsContext context = {callback, ref, this, false, 0};
        HRESULT hr = real_->EnumObjects(&ProxyDevice::enum_object, &context, flags);
        TRACE_CALL("EnumObjects", hr, flags);
        if (FAILED(hr) || context.stopped || (flags & ~(DWORD)(DIDFT_AXIS | DIDFT_BUTTON))) {
            return hr;
        }

        /* What a G29 has and this wheel lacks: the clutch and one more button. */
        if (flags == DIDFT_ALL || (flags & DIDFT_ABSAXIS)) {
            typename A::ObjectInstance clutch;
            missing_object(&clutch, GUID_Slider, DIDFT_ABSAXIS | DIDFT_MAKEINSTANCE(ffbw::kClutchAxis), L"Clutch");
            if (callback(&clutch, ref) == DIENUM_STOP) {
                return hr;
            }
        }
        if (flags == DIDFT_ALL || (flags & DIDFT_PSHBUTTON)) {
            for (int i = context.buttons; i < ffbw::kG29Buttons; i++) {
                wchar_t name[16];
                swprintf(name, 16, L"Button %d", i);
                typename A::ObjectInstance button;
                missing_object(&button, GUID_Button, DIDFT_PSHBUTTON | DIDFT_MAKEINSTANCE(i), name);
                if (callback(&button, ref) == DIENUM_STOP) {
                    return hr;
                }
            }
        }
        return hr;
    }
    HRESULT STDMETHODCALLTYPE Unacquire() override
    {
        HRESULT hr = real_->Unacquire();
        TRACE_CALL("Unacquire", hr, 0);
        return hr;
    }
    HRESULT STDMETHODCALLTYPE SetEventNotification(HANDLE event) override
    {
        HRESULT hr = real_->SetEventNotification(event);
        TRACE_CALL("SetEventNotification", hr, event != nullptr);
        return hr;
    }
    HRESULT STDMETHODCALLTYPE SetCooperativeLevel(HWND window, DWORD flags) override
    {
        HRESULT hr = real_->SetCooperativeLevel(window, flags);
        TRACE_CALL("SetCooperativeLevel", hr, flags);
        return hr;
    }
    HRESULT STDMETHODCALLTYPE GetObjectInfo(typename A::ObjectInstance *info, DWORD object, DWORD how) override
    {
        int axis = -1;
        if (how == DIPH_BYID && (object & DIDFT_AXIS)) {
            axis = (int)DIDFT_GETINSTANCE(object);
        } else if (how == DIPH_BYOFFSET) {
            axis = axis_at(object);
        }
        if (axis == ffbw::kG29GasAxis) {
            HRESULT hr = real_->GetObjectInfo(info, DIDFT_ABSAXIS | DIDFT_MAKEINSTANCE(ffbw::kWheelGasAxis), DIPH_BYID);
            if (SUCCEEDED(hr) && info) {
                disguise_object(info);
            }
            return hr;
        }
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
        HRESULT hr = real_->CreateEffect(guid, effect, out, outer);
        TRACE_CALL("CreateEffect", hr, guid.Data1);
        return hr;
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
        HRESULT hr = real_->SendForceFeedbackCommand(command);
        if (command == DISFFC_RESET || command == DISFFC_STOPALL) {
            end_stop_.restart();
        }
        return hr;
    }
    HRESULT STDMETHODCALLTYPE EnumCreatedEffectObjects(LPDIENUMCREATEDEFFECTOBJECTSCALLBACK callback, LPVOID ref,
                                                       DWORD flags) override
    {
        if (!callback) {
            return real_->EnumCreatedEffectObjects(callback, ref, flags);
        }
        CreatedEffects context = {callback, ref, &end_stop_};
        return real_->EnumCreatedEffectObjects(&ProxyDevice::created_effect, &context, flags);
    }
    HRESULT STDMETHODCALLTYPE Escape(LPDIEFFESCAPE escape) override
    {
        HRESULT hr = real_->Escape(escape);
        TRACE_CALL("Escape", hr, 0);
        return hr;
    }
    HRESULT STDMETHODCALLTYPE Poll() override
    {
        HRESULT hr = real_->Poll();
        TRACE_CALL("Poll", hr, 0);
        return hr;
    }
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
    EndStop<Wide> end_stop_;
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
        if (header->dwHow == DIPH_BYID && (header->dwObj & DIDFT_AXIS)) {
            int axis = (int)DIDFT_GETINSTANCE(header->dwObj);
            return axis < ffbw::kAxes ? axis : -1;
        }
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
        return axis_at(offset);
    }

    int axis_at(DWORD offset) const
    {
        for (const auto &m : mappings_) {
            if (m.kind == ffbw::Kind::Axis && m.offset == offset) {
                return m.index;
            }
        }
        return -1;
    }

    /* Offset of an axis or button in the game's format, or where DIJOYSTATE2 has it. */
    DWORD offset_of(ffbw::Kind kind, int index) const
    {
        for (const auto &m : mappings_) {
            if (m.kind == kind && m.index == index) {
                return m.offset;
            }
        }
        return kind == ffbw::Kind::Axis ? index * 4 : (DWORD)ffbw::kButtonOffset + index;
    }

    struct ObjectsContext {
        typename A::EnumObjectsCallback callback;
        LPVOID ref;
        const ProxyDevice *device;
        bool stopped;
        int buttons;
    };

    static BOOL CALLBACK enum_object(const typename A::ObjectInstance *object, LPVOID ref)
    {
        auto *context = static_cast<ObjectsContext *>(ref);
        if (object->dwType & DIDFT_AXIS) {
            int axis = (int)DIDFT_GETINSTANCE(object->dwType);
            if (axis != 0 && axis != ffbw::kWheelGasAxis && axis != ffbw::kBrakeAxis) {
                return DIENUM_CONTINUE; /* the wheel reports unused axes a G29 does not have */
            }
        }
        typename A::ObjectInstance copy = {};
        memcpy(&copy, object, object->dwSize < sizeof copy ? object->dwSize : sizeof copy);
        if (copy.dwType & DIDFT_BUTTON) {
            int next = (int)DIDFT_GETINSTANCE(copy.dwType) + 1;
            context->buttons = next > context->buttons ? next : context->buttons;
        }
        context->device->disguise_object(&copy);
        BOOL result = context->callback(&copy, context->ref);
        context->stopped = result == DIENUM_STOP;
        return result;
    }

    /* The accelerator is the Z axis on this wheel but the Y axis on a G29. */
    void disguise_object(typename A::ObjectInstance *object) const
    {
        if (!(object->dwType & DIDFT_AXIS) || DIDFT_GETINSTANCE(object->dwType) != ffbw::kWheelGasAxis) {
            return;
        }
        object->guidType = GUID_YAxis;
        object->dwType = (object->dwType & ~(DWORD)DIDFT_INSTANCEMASK) | DIDFT_MAKEINSTANCE(ffbw::kG29GasAxis);
        object->dwOfs = offset_of(ffbw::Kind::Axis, ffbw::kG29GasAxis);
        A::set_name(object->tszName, L"Accelerator");
        if (object->dwSize >= sizeof *object && object->wUsagePage == 0x01) {
            object->wUsage = 0x31; /* Y */
        }
    }

    void missing_object(typename A::ObjectInstance *object, const GUID &guid, DWORD type, const wchar_t *name) const
    {
        *object = {};
        object->dwSize = sizeof *object;
        object->guidType = guid;
        object->dwType = type;
        object->dwOfs = offset_of(type & DIDFT_AXIS ? ffbw::Kind::Axis : ffbw::Kind::Button, (int)DIDFT_GETINSTANCE(type));
        object->dwFlags = type & DIDFT_AXIS ? DIDOI_ASPECTPOSITION : 0;
        A::set_name(object->tszName, name);
    }

    /* Games must not see (and release) the adapter's own effect. */
    struct CreatedEffects {
        LPDIENUMCREATEDEFFECTOBJECTSCALLBACK callback;
        LPVOID ref;
        const EndStop<Wide> *end_stop;
    };

    static BOOL CALLBACK created_effect(LPDIRECTINPUTEFFECT effect, LPVOID ref)
    {
        auto *context = static_cast<CreatedEffects *>(ref);
        return context->end_stop->owns(effect) ? DIENUM_CONTINUE : context->callback(effect, context->ref);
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
        for (int i = 0; i < ffbw::kButtons; i++) {
            if (state[ffbw::kButtonOffset + i]) {
                static CallTrace pressed;
                trace_call(pressed, "button given to the game", i, 0);
                break;
            }
        }
        ffbw::apply(mappings_.data(), mappings_.size(), state, ranges_, buffer, size);
        return true;
    }
};

/* Wraps a device the game got if it is the disguised wheel. Returns the device to hand out. */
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
        TRACE_CALL("CreateDevice", hr, guid.Data1);
        if (SUCCEEDED(hr) && out && *out && !outer) {
            *out = maybe_wrap<Wide>(*out);
        }
        return hr;
    }

    HRESULT STDMETHODCALLTYPE EnumDevices(DWORD type, typename A::EnumDevicesCallback callback, LPVOID ref,
                                          DWORD flags) override
    {
        TRACE_CALL("EnumDevices type/flags", (HRESULT)type, flags);
        if (!callback || !g_config.enabled) {
            return real_->EnumDevices(type, callback, ref, flags);
        }
        /* A game looking only for wheels might not get the wheel (listed as a joystick): ask for all game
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
