/*
 * Replacement for the Logitech Steering Wheel SDK DLL (LogitechSteeringWheelEnginesWrapper.dll).
 *
 * Games that only support Logitech wheels through this SDK load the DLL from their folder.
 * This one presents the old Thrustmaster wheel as a Logitech G29: it reads the wheel's state
 * from FfbWheel.exe through shared memory and hands the game's force requests back to it.
 *
 * It contains no Logitech code; only the public function signatures of the SDK are
 * implemented. Every function the game calls is noted once in
 * %LOCALAPPDATA%\FfbWheel\logi-bridge.log, which shows how a game uses the SDK.
 */
#define WIN32_LEAN_AND_MEAN
#include <share.h>
#include <stdarg.h>
#include <windows.h>
#include <stdbool.h>
#include <stdio.h>
#include <string.h>
#include <math.h>
#include "logi_bridge_layout.h"

#ifndef FFBW_VERSION
#define FFBW_VERSION "dev"
#endif

#define EXPORT __declspec(dllexport)

#define LOGI_MAX_CONTROLLERS 4
#define LOGI_FORCE_SPRING 0
#define LOGI_FORCE_CONSTANT 1
#define LOGI_FORCE_DAMPER 2
#define LOGI_FORCE_SIDE_COLLISION 3
#define LOGI_FORCE_FRONTAL_COLLISION 4
#define LOGI_FORCE_DIRT_ROAD 5
#define LOGI_FORCE_BUMPY_ROAD 6
#define LOGI_FORCE_SLIPPERY_ROAD 7
#define LOGI_FORCE_SURFACE_EFFECT 8
#define LOGI_FORCE_SOFTSTOP 10
#define LOGI_FORCE_CAR_AIRBORNE 11
#define LOGI_DEVICE_TYPE_WHEEL 0
#define LOGI_MANUFACTURER_LOGITECH 0
#define LOGI_MODEL_G29 26

#define TOOL_TIMEOUT_MS 1500
#define COLLISION_MS 150

/* Same layout as DIJOYSTATE2 and the SDK's DIJOYSTATE2ENGINES. */
typedef struct {
    LONG lX, lY, lZ, lRx, lRy, lRz;
    LONG rglSlider[2];
    DWORD rgdwPOV[4];
    BYTE rgbButtons[128];
    LONG lVX, lVY, lVZ, lVRx, lVRy, lVRz;
    LONG rglVSlider[2];
    LONG lAX, lAY, lAZ, lARx, lARy, lARz;
    LONG rglASlider[2];
    LONG lFX, lFY, lFZ, lFRx, lFRy, lFRz;
    LONG rglFSlider[2];
} JoyState;

_Static_assert(sizeof(JoyState) == LB_INPUT_SIZE, "DIJOYSTATE2 size");

typedef struct {
    bool forceEnable;
    int overallGain;
    int springGain;
    int damperGain;
    bool defaultSpringEnabled;
    int defaultSpringGain;
    bool combinePedals;
    int wheelRange;
    bool gameSettingsEnabled;
    bool allowGameSettings;
} LogiControllerPropertiesData;

static CRITICAL_SECTION g_lock;
static HANDLE g_map;
static volatile BYTE *g_mem;
static JoyState g_state, g_previous, g_neutral;
static int g_forces[LB_FORCE_FIELDS];
static ULONGLONG g_side_until, g_frontal_until;
static LONG g_last_tool_heartbeat = -1;
static ULONGLONG g_last_tool_seen;
static int g_nonlinear[LOGI_MAX_CONTROLLERS];
static LogiControllerPropertiesData g_properties = { true, 100, 100, 100, false, 0, false, 900, true, true };

/* ---- diagnostics ------------------------------------------------------- */

static void trace(const char *function, volatile LONG *seen)
{
    if (InterlockedExchange(seen, 1)) {
        return;
    }

    wchar_t path[MAX_PATH];
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", path, MAX_PATH);
    if (n == 0 || n > MAX_PATH - 40) {
        return;
    }

    wcscat(path, L"\\FfbWheel");
    CreateDirectoryW(path, NULL);
    wcscat(path, L"\\logi-bridge.log");
    FILE *file = _wfopen(path, L"a");
    if (file) {
        SYSTEMTIME t;
        GetLocalTime(&t);
        fprintf(file, "%04d-%02d-%02d %02d:%02d:%02d pid %lu: %s\n", t.wYear, t.wMonth, t.wDay, t.wHour,
                t.wMinute, t.wSecond, GetCurrentProcessId(), function);
        fclose(file);
    }
}

/* Adds a detail to the log, a few times at most. */
static void trace_text(const char *what, int index, const wchar_t *text)
{
    static volatile LONG lines;
    if (InterlockedIncrement(&lines) > 20) {
        return;
    }
    char line[3300];
    snprintf(line, sizeof line, "%.40s(%d): %.260ls", what, index, text);
    volatile LONG seen = 0;
    trace(line, &seen);
}

/*
 * Everything the game does with the wheel, with the time of every call. The clock is the same as in
 * the tool's own recording, so both can be put side by side. Call under the lock.
 */
#define RECORD_MAX_BYTES 80000000L

static FILE *g_record;
static long g_record_bytes;
static double g_record_flushed;

static double clock_ms(void)
{
    static LARGE_INTEGER frequency;
    LARGE_INTEGER now;
    if (frequency.QuadPart == 0) {
        QueryPerformanceFrequency(&frequency);
    }
    QueryPerformanceCounter(&now);
    return (double)now.QuadPart * 1000.0 / (double)frequency.QuadPart;
}

static void record_open(void)
{
    static bool tried;
    if (g_record || tried) {
        return;
    }
    tried = true;
    wchar_t path[MAX_PATH];
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", path, MAX_PATH);
    if (n == 0 || n > MAX_PATH - 60) {
        return;
    }
    /* Recording is switched off in the tool (see ForceRecorder.cs). */
    swprintf(path + n, MAX_PATH - n, L"\\FfbWheel\\aufzeichnung-aus");
    if (GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES) {
        return;
    }
    SYSTEMTIME t;
    GetLocalTime(&t);
    swprintf(path + n, MAX_PATH - n, L"\\FfbWheel\\spiel-%04d%02d%02d-%02d%02d%02d.log", t.wYear, t.wMonth, t.wDay,
             t.wHour, t.wMinute, t.wSecond);
    g_record = _wfsopen(path, L"w", _SH_DENYWR);
    if (g_record) {
        setvbuf(g_record, NULL, _IOFBF, 65536);
        fprintf(g_record, "DLL %s; ms;call;values\n", FFBW_VERSION);
    }
}

static void record(const char *format, ...)
{
    if (!g_record || g_record_bytes > RECORD_MAX_BYTES) {
        return;
    }
    double now = clock_ms();
    int written = fprintf(g_record, "%.1f;", now);
    va_list arguments;
    va_start(arguments, format);
    written += vfprintf(g_record, format, arguments);
    va_end(arguments);
    fputc('\n', g_record);
    g_record_bytes += written + 1;
    if (now - g_record_flushed > 2000) {
        g_record_flushed = now;
        fflush(g_record);
    }
}

#define TRACE()                                    \
    do {                                           \
        static volatile LONG seen_;                \
        trace(__func__, &seen_);                   \
    } while (0)

/* ---- shared memory ----------------------------------------------------- */

static LONG mem_read(int offset) { return *(volatile LONG *)(g_mem + offset); }

static void mem_write(int offset, LONG value) { *(volatile LONG *)(g_mem + offset) = value; }

static bool ensure_map(void)
{
    if (g_mem) {
        return true;
    }

    g_map = CreateFileMappingW(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, LB_SIZE, LB_MAP_NAME);
    if (!g_map) {
        return false;
    }

    g_mem = (volatile BYTE *)MapViewOfFile(g_map, FILE_MAP_ALL_ACCESS, 0, 0, LB_SIZE);
    if (!g_mem) {
        CloseHandle(g_map);
        g_map = NULL;
        return false;
    }

    return true;
}

/* The wheel counts as connected while FfbWheel.exe is running and its heartbeat moves. */
static bool tool_alive(void)
{
    if (!g_mem || mem_read(LB_MAGIC_OFFSET) != LB_MAGIC || mem_read(LB_VERSION_OFFSET) != LB_VERSION ||
        mem_read(LB_WHEEL_CONNECTED_OFFSET) != 1) {
        return false;
    }

    LONG heartbeat = mem_read(LB_TOOL_HEARTBEAT_OFFSET);
    ULONGLONG now = GetTickCount64();
    if (heartbeat != g_last_tool_heartbeat) {
        g_last_tool_heartbeat = heartbeat;
        g_last_tool_seen = now;
    }

    return now - g_last_tool_seen < TOOL_TIMEOUT_MS;
}

static void read_input(void)
{
    JoyState copy;
    for (int attempt = 0; attempt < 200; attempt++) {
        LONG before = mem_read(LB_INPUT_SEQUENCE_OFFSET);
        if (before & 1) {
            YieldProcessor();
            continue;
        }

        MemoryBarrier();
        memcpy(&copy, (const void *)(g_mem + LB_INPUT_OFFSET), sizeof copy);
        MemoryBarrier();
        if (mem_read(LB_INPUT_SEQUENCE_OFFSET) == before) {
            g_state = copy;
            return;
        }
    }
}

/* Publishes g_forces with a sequence counter (odd while writing). */
static void publish(void)
{
    if (!ensure_map()) {
        return;
    }

    g_forces[LBF_SEQUENCE] += 1;
    mem_write(LB_FORCE_OFFSET, g_forces[LBF_SEQUENCE]);
    MemoryBarrier();
    for (int i = 1; i < LB_FORCE_FIELDS; i++) {
        mem_write(LB_FORCE_OFFSET + i * 4, g_forces[i]);
    }
    MemoryBarrier();
    g_forces[LBF_SEQUENCE] += 1;
    mem_write(LB_FORCE_OFFSET, g_forces[LBF_SEQUENCE]);
}

static void reset_forces(void)
{
    int sequence = g_forces[LBF_SEQUENCE];
    int side = g_forces[LBF_SIDE_COUNT], frontal = g_forces[LBF_FRONTAL_COUNT];
    memset(g_forces, 0, sizeof g_forces);
    g_forces[LBF_SEQUENCE] = sequence;
    g_forces[LBF_SIDE_COUNT] = side;
    g_forces[LBF_FRONTAL_COUNT] = frontal;
    g_forces[LBF_FORCE_ENABLED] = g_properties.forceEnable ? 1 : 0;
    g_forces[LBF_OVERALL_GAIN] = g_properties.overallGain;
    g_forces[LBF_SPRING_GAIN] = g_properties.springGain;
    g_forces[LBF_DAMPER_GAIN] = g_properties.damperGain;
    g_forces[LBF_OPERATING_RANGE] = g_properties.wheelRange;
}

static bool connected(int index) { return index == 0 && tool_alive(); }

static int clamp(int value, int min, int max) { return value < min ? min : value > max ? max : value; }

/* The call and every force field it changed, as number=value. */
static void record_forces(const char *function)
{
    static int last[LB_FORCE_FIELDS];
    char line[600];
    int n = snprintf(line, sizeof line, "%s", function + 4); /* without "Logi" */
    for (int i = 1; i < LB_FORCE_FIELDS && n < (int)sizeof line - 24; i++) {
        if (g_forces[i] != last[i]) {
            last[i] = g_forces[i];
            n += snprintf(line + n, sizeof line - n, ";%d=%d", i, g_forces[i]);
        }
    }
    record("%s", line);
}

/* Sets fields under the lock and publishes them; returns whether the wheel is there. */
#define SET_FORCES(index, body)          \
    do {                                 \
        if (!connected(index)) {         \
            return false;                \
        }                                \
        EnterCriticalSection(&g_lock);   \
        body;                            \
        publish();                       \
        record_forces(__func__);         \
        LeaveCriticalSection(&g_lock);   \
        return true;                     \
    } while (0)

/* ---- force statistics -------------------------------------------------- */

/*
 * Every 10 seconds: which forces the game asked for, and whether the constant force pulled to the
 * center. In the SDK positive pushes left, so it centers if it has the same sign as the steering.
 * Call under the lock.
 */
static void log_forces(void)
{
    static ULONGLONG since;
    static int lines, samples, to_center, outwards, min_force, max_force;
    static LONGLONG sum;
    ULONGLONG now = GetTickCount64();
    if (since == 0) {
        since = now;
    }
    if (g_forces[LBF_CONSTANT_ACTIVE]) {
        int force = g_forces[LBF_CONSTANT_MAGNITUDE];
        LONG x = g_state.lX;
        min_force = force < min_force ? force : min_force;
        max_force = force > max_force ? force : max_force;
        sum += force < 0 ? -force : force;
        samples++;
        if (force != 0 && (x > 1500 || x < -1500)) {
            if ((force > 0) == (x > 0)) {
                to_center++;
            } else {
                outwards++;
            }
        }
    }
    if (now - since < 10000 || lines >= 120) {
        return;
    }
    since = now;
    if (samples > 0) {
        char line[400];
        snprintf(line, sizeof line,
                 "forces: constant %d..%d, average %d, to center %d, outwards %d; spring %d offset %d sat %d coeff %d; "
                 "damper %d coeff %d; surface %d mag %d period %d; gain %d/%d/%d",
                 min_force, max_force, (int)(sum / samples), to_center, outwards,
                 g_forces[LBF_SPRING_ACTIVE], g_forces[LBF_SPRING_OFFSET], g_forces[LBF_SPRING_SATURATION],
                 g_forces[LBF_SPRING_COEFFICIENT], g_forces[LBF_DAMPER_ACTIVE], g_forces[LBF_DAMPER_COEFFICIENT],
                 g_forces[LBF_SURFACE_ACTIVE], g_forces[LBF_SURFACE_MAGNITUDE], g_forces[LBF_SURFACE_PERIOD],
                 g_forces[LBF_OVERALL_GAIN], g_forces[LBF_SPRING_GAIN], g_forces[LBF_DAMPER_GAIN]);
        volatile LONG seen = 0;
        trace(line, &seen);
        lines++;
    }
    samples = to_center = outwards = min_force = max_force = 0;
    sum = 0;
}

/* ---- initialization ---------------------------------------------------- */

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
    (void)instance;
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        InitializeCriticalSection(&g_lock);
        g_neutral.lX = 0;
        g_neutral.lY = g_neutral.lRz = g_neutral.rglSlider[0] = 32767;
        for (int i = 0; i < 4; i++) {
            g_neutral.rgdwPOV[i] = 0xFFFFFFFF;
        }
        g_state = g_previous = g_neutral;

        static volatile LONG seen;
        trace("DLL " FFBW_VERSION " loaded", &seen);
    }
    return TRUE;
}

EXPORT bool LogiSteeringInitialize(bool ignoreXInputControllers)
{
    (void)ignoreXInputControllers;
    TRACE();
    EnterCriticalSection(&g_lock);
    bool ok = ensure_map();
    reset_forces();
    publish();
    LeaveCriticalSection(&g_lock);
    return ok;
}

EXPORT bool LogiSteeringInitializeWithWindow(bool ignoreXInputControllers, HWND hwnd)
{
    (void)hwnd;
    TRACE();
    return LogiSteeringInitialize(ignoreXInputControllers);
}

EXPORT bool LogiSteeringGetSdkVersion(int *majorNum, int *minorNum, int *buildNum)
{
    TRACE();
    if (majorNum) *majorNum = 8;
    if (minorNum) *minorNum = 75;
    if (buildNum) *buildNum = 30;
    return true;
}

EXPORT void LogiSteeringShutdown(void)
{
    TRACE();
    EnterCriticalSection(&g_lock);
    record("Shutdown");
    if (g_record) {
        fflush(g_record);
    }
    if (g_mem) {
        reset_forces();
        g_forces[LBF_FORCE_ENABLED] = 0;
        publish();
        UnmapViewOfFile((LPCVOID)g_mem);
        CloseHandle(g_map);
        g_mem = NULL;
        g_map = NULL;
    }
    LeaveCriticalSection(&g_lock);
}

EXPORT bool LogiUpdate(void)
{
    TRACE();
    EnterCriticalSection(&g_lock);
    bool ok = ensure_map();
    if (ok) {
        mem_write(LB_GAME_HEARTBEAT_OFFSET, mem_read(LB_GAME_HEARTBEAT_OFFSET) + 1);
        mem_write(LB_GAME_PID_OFFSET, (LONG)GetCurrentProcessId());
        g_previous = g_state;
        if (tool_alive()) {
            read_input();
        } else {
            g_state = g_neutral;
        }
        log_forces();
        record_open();
        record("U;%ld;%ld;%ld;%d", g_state.lX, g_state.lY, g_state.lRz, tool_alive());
    }
    LeaveCriticalSection(&g_lock);
    return ok;
}

/* ---- device info ------------------------------------------------------- */

/* Returns DIJOYSTATE2*; the layout is identical. */
EXPORT JoyState *LogiGetState(const int index)
{
    TRACE();
    return index == 0 ? &g_state : &g_neutral;
}

EXPORT JoyState *LogiGetStateENGINES(const int index)
{
    TRACE();
    return index == 0 ? &g_state : &g_neutral;
}

/*
 * The wheel's real device path. Games compare it with the devices Windows reports to find out which
 * of them is the Logitech wheel, so an invented path makes them ignore it.
 */
static bool wheel_path(wchar_t *path, DWORD size)
{
    /* Exactly as DirectInput spells it, if the dinput8.dll adapter has seen the wheel already. */
    DWORD n = GetEnvironmentVariableW(LB_PATH_VARIABLE, path, size);
    if (n > 0 && n < size) {
        return true;
    }

    RAWINPUTDEVICELIST devices[128];
    UINT count = 128;
    count = GetRawInputDeviceList(devices, &count, sizeof devices[0]);
    if (count == (UINT)-1) {
        return false;
    }
    for (UINT i = 0; i < count; i++) {
        RID_DEVICE_INFO info = {0};
        info.cbSize = sizeof info;
        UINT info_size = sizeof info;
        if (devices[i].dwType != RIM_TYPEHID ||
            GetRawInputDeviceInfoW(devices[i].hDevice, RIDI_DEVICEINFO, &info, &info_size) == (UINT)-1 ||
            info.hid.dwVendorId != LB_WHEEL_VID || info.hid.dwProductId != LB_WHEEL_PID ||
            info.hid.usUsagePage != 1 || (info.hid.usUsage != 4 && info.hid.usUsage != 5)) {
            continue;
        }
        UINT length = size;
        UINT copied = GetRawInputDeviceInfoW(devices[i].hDevice, RIDI_DEVICENAME, path, &length);
        if (copied != (UINT)-1 && copied > 0) {
            path[size - 1] = 0;
            _wcslwr(path); /* DirectInput reports it in lower case */
            return true;
        }
    }
    return false;
}

EXPORT bool LogiGetDevicePath(const int index, wchar_t *buffer, int bufferSize)
{
    TRACE();
    if (!connected(index) || !buffer || bufferSize <= 0) {
        trace_text("LogiGetDevicePath", index, index == 0 ? L"no wheel or FfbWheel.exe not running" : L"none");
        return false;
    }
    wchar_t path[MAX_PATH];
    if (!wheel_path(path, MAX_PATH)) {
        trace_text("LogiGetDevicePath", index, L"wheel not found in Windows");
        return false;
    }
    trace_text("LogiGetDevicePath", index, path);
    wcsncpy(buffer, path, (size_t)bufferSize - 1);
    buffer[bufferSize - 1] = 0;
    return true;
}

EXPORT bool LogiGetFriendlyProductName(const int index, wchar_t *buffer, int bufferSize)
{
    TRACE();
    if (!connected(index) || !buffer || bufferSize <= 0) {
        return false;
    }
    wcsncpy(buffer, L"Logitech G29 Driving Force Racing Wheel USB", (size_t)bufferSize - 1);
    buffer[bufferSize - 1] = 0;
    return true;
}

EXPORT bool LogiIsConnected(const int index)
{
    TRACE();
    return connected(index);
}

EXPORT bool LogiIsDeviceConnected(const int index, const int deviceType)
{
    TRACE();
    return connected(index) && deviceType == LOGI_DEVICE_TYPE_WHEEL;
}

EXPORT bool LogiIsManufacturerConnected(const int index, const int manufacturerName)
{
    TRACE();
    return connected(index) && manufacturerName == LOGI_MANUFACTURER_LOGITECH;
}

EXPORT bool LogiIsModelConnected(const int index, const int modelName)
{
    TRACE();
    return connected(index) && modelName == LOGI_MODEL_G29;
}

EXPORT bool LogiHasForceFeedback(const int index)
{
    TRACE();
    return connected(index);
}

/* ---- buttons and curves ------------------------------------------------ */

static bool pressed(const JoyState *state, int button)
{
    return button >= 0 && button < 128 && (state->rgbButtons[button] & 0x80) != 0;
}

EXPORT bool LogiButtonIsPressed(const int index, const int buttonNbr)
{
    TRACE();
    return index == 0 && pressed(&g_state, buttonNbr);
}

EXPORT bool LogiButtonTriggered(const int index, const int buttonNbr)
{
    TRACE();
    return index == 0 && pressed(&g_state, buttonNbr) && !pressed(&g_previous, buttonNbr);
}

EXPORT bool LogiButtonReleased(const int index, const int buttonNbr)
{
    TRACE();
    return index == 0 && !pressed(&g_state, buttonNbr) && pressed(&g_previous, buttonNbr);
}

EXPORT bool LogiGenerateNonLinearValues(const int index, const int nonLinCoeff)
{
    TRACE();
    if (index < 0 || index >= LOGI_MAX_CONTROLLERS) {
        return false;
    }
    g_nonlinear[index] = clamp(nonLinCoeff, -100, 100);
    return true;
}

/* Positive coefficients make the center less sensitive, negative ones more. */
EXPORT int LogiGetNonLinearValue(const int index, const int inputValue)
{
    TRACE();
    if (index < 0 || index >= LOGI_MAX_CONTROLLERS) {
        return inputValue;
    }
    double x = clamp(inputValue, -32768, 32767) / 32768.0;
    double exponent = 1.0 + g_nonlinear[index] / 100.0;
    if (exponent < 0.3) {
        exponent = 0.3;
    }
    double y = (x < 0 ? -1 : 1) * pow(fabs(x), exponent);
    return clamp((int)lround(y * 32768.0), -32768, 32767);
}

/* ---- forces ------------------------------------------------------------ */

EXPORT bool LogiIsPlaying(const int index, const int forceType)
{
    TRACE();
    if (!connected(index)) {
        return false;
    }
    ULONGLONG now = GetTickCount64();
    switch (forceType) {
    case LOGI_FORCE_SPRING: return g_forces[LBF_SPRING_ACTIVE] != 0;
    case LOGI_FORCE_CONSTANT: return g_forces[LBF_CONSTANT_ACTIVE] != 0;
    case LOGI_FORCE_DAMPER: return g_forces[LBF_DAMPER_ACTIVE] != 0;
    case LOGI_FORCE_SIDE_COLLISION: return now < g_side_until;
    case LOGI_FORCE_FRONTAL_COLLISION: return now < g_frontal_until;
    case LOGI_FORCE_DIRT_ROAD: return g_forces[LBF_DIRT_ACTIVE] != 0;
    case LOGI_FORCE_BUMPY_ROAD: return g_forces[LBF_BUMPY_ACTIVE] != 0;
    case LOGI_FORCE_SLIPPERY_ROAD: return g_forces[LBF_SLIPPERY_ACTIVE] != 0;
    case LOGI_FORCE_SURFACE_EFFECT: return g_forces[LBF_SURFACE_ACTIVE] != 0;
    case LOGI_FORCE_SOFTSTOP: return g_forces[LBF_SOFTSTOP_ACTIVE] != 0;
    case LOGI_FORCE_CAR_AIRBORNE: return g_forces[LBF_AIRBORNE] != 0;
    default: return false;
    }
}

EXPORT bool LogiPlaySpringForce(const int index, const int offsetPercentage, const int saturationPercentage,
                                const int coefficientPercentage)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_SPRING_ACTIVE] = 1;
        g_forces[LBF_SPRING_OFFSET] = clamp(offsetPercentage, -100, 100);
        g_forces[LBF_SPRING_SATURATION] = clamp(saturationPercentage, 0, 100);
        g_forces[LBF_SPRING_COEFFICIENT] = clamp(coefficientPercentage, -100, 100);
    });
}

EXPORT bool LogiStopSpringForce(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_SPRING_ACTIVE] = 0);
}

EXPORT bool LogiPlayConstantForce(const int index, const int magnitudePercentage)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_CONSTANT_ACTIVE] = 1;
        g_forces[LBF_CONSTANT_MAGNITUDE] = clamp(magnitudePercentage, -100, 100);
    });
}

EXPORT bool LogiStopConstantForce(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_CONSTANT_ACTIVE] = 0);
}

EXPORT bool LogiPlayDamperForce(const int index, const int coefficientPercentage)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_DAMPER_ACTIVE] = 1;
        g_forces[LBF_DAMPER_COEFFICIENT] = clamp(coefficientPercentage, -100, 100);
    });
}

EXPORT bool LogiStopDamperForce(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_DAMPER_ACTIVE] = 0);
}

EXPORT bool LogiPlaySideCollisionForce(const int index, const int magnitudePercentage)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_SIDE_COUNT] += 1;
        g_forces[LBF_SIDE_MAGNITUDE] = clamp(magnitudePercentage, -100, 100);
        g_side_until = GetTickCount64() + COLLISION_MS;
    });
}

EXPORT bool LogiPlayFrontalCollisionForce(const int index, const int magnitudePercentage)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_FRONTAL_COUNT] += 1;
        g_forces[LBF_FRONTAL_MAGNITUDE] = clamp(magnitudePercentage, 0, 100);
        g_frontal_until = GetTickCount64() + COLLISION_MS;
    });
}

EXPORT bool LogiPlayDirtRoadEffect(const int index, const int magnitudePercentage)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_DIRT_ACTIVE] = 1;
        g_forces[LBF_DIRT_MAGNITUDE] = clamp(magnitudePercentage, 0, 100);
    });
}

EXPORT bool LogiStopDirtRoadEffect(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_DIRT_ACTIVE] = 0);
}

EXPORT bool LogiPlayBumpyRoadEffect(const int index, const int magnitudePercentage)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_BUMPY_ACTIVE] = 1;
        g_forces[LBF_BUMPY_MAGNITUDE] = clamp(magnitudePercentage, 0, 100);
    });
}

EXPORT bool LogiStopBumpyRoadEffect(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_BUMPY_ACTIVE] = 0);
}

EXPORT bool LogiPlaySlipperyRoadEffect(const int index, const int magnitudePercentage)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_SLIPPERY_ACTIVE] = 1;
        g_forces[LBF_SLIPPERY_MAGNITUDE] = clamp(magnitudePercentage, 0, 100);
    });
}

EXPORT bool LogiStopSlipperyRoadEffect(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_SLIPPERY_ACTIVE] = 0);
}

EXPORT bool LogiPlaySurfaceEffect(const int index, const int type, const int magnitudePercentage,
                                  const int period)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_SURFACE_ACTIVE] = 1;
        g_forces[LBF_SURFACE_TYPE] = clamp(type, 0, 2);
        g_forces[LBF_SURFACE_MAGNITUDE] = clamp(magnitudePercentage, 0, 100);
        g_forces[LBF_SURFACE_PERIOD] = clamp(period, 10, 1000);
    });
}

EXPORT bool LogiStopSurfaceEffect(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_SURFACE_ACTIVE] = 0);
}

EXPORT bool LogiPlayCarAirborne(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_AIRBORNE] = 1);
}

EXPORT bool LogiStopCarAirborne(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_AIRBORNE] = 0);
}

EXPORT bool LogiPlaySoftstopForce(const int index, const int usableRangePercentage)
{
    TRACE();
    SET_FORCES(index, {
        g_forces[LBF_SOFTSTOP_ACTIVE] = 1;
        g_forces[LBF_SOFTSTOP_RANGE] = clamp(usableRangePercentage, 0, 100);
    });
}

EXPORT bool LogiStopSoftstopForce(const int index)
{
    TRACE();
    SET_FORCES(index, g_forces[LBF_SOFTSTOP_ACTIVE] = 0);
}

/* ---- properties -------------------------------------------------------- */

EXPORT bool LogiSetPreferredControllerProperties(const LogiControllerPropertiesData properties)
{
    TRACE();
    EnterCriticalSection(&g_lock);
    g_properties = properties;
    g_forces[LBF_FORCE_ENABLED] = properties.forceEnable ? 1 : 0;
    g_forces[LBF_OVERALL_GAIN] = clamp(properties.overallGain, 0, 150);
    g_forces[LBF_SPRING_GAIN] = clamp(properties.springGain, 0, 150);
    g_forces[LBF_DAMPER_GAIN] = clamp(properties.damperGain, 0, 150);
    publish();
    record("Properties;force %d gain %d spring %d damper %d default spring %d/%d combine %d range %d",
           properties.forceEnable, properties.overallGain, properties.springGain, properties.damperGain,
           properties.defaultSpringEnabled, properties.defaultSpringGain, properties.combinePedals,
           properties.wheelRange);
    LeaveCriticalSection(&g_lock);
    return true;
}

EXPORT bool LogiGetCurrentControllerProperties(const int index, LogiControllerPropertiesData *properties)
{
    TRACE();
    if (!connected(index) || !properties) {
        return false;
    }
    *properties = g_properties;
    return true;
}

EXPORT int LogiGetShifterMode(const int index)
{
    TRACE();
    (void)index;
    return -1; /* no H-shifter */
}

EXPORT bool LogiSetOperatingRange(const int index, const int range)
{
    TRACE();
    SET_FORCES(index, {
        g_properties.wheelRange = clamp(range, 40, 900);
        g_forces[LBF_OPERATING_RANGE] = g_properties.wheelRange;
    });
}

EXPORT bool LogiGetOperatingRange(const int index, int *range)
{
    TRACE();
    if (!connected(index) || !range) {
        return false;
    }
    *range = g_properties.wheelRange;
    return true;
}

EXPORT bool LogiPlayLeds(const int index, const float currentRPM, const float rpmFirstLedTurnsOn,
                         const float rpmRedLine)
{
    TRACE();
    if (!connected(index)) {
        return false;
    }
    /* This wheel has no LEDs, but the revs tell a lot about how the car is moving. */
    static int last = -1;
    EnterCriticalSection(&g_lock);
    int rpm = (int)currentRPM;
    if (g_mem && rpm != last) {
        last = rpm;
        mem_write(LB_RPM_OFFSET, rpm);
        mem_write(LB_RPM_OFFSET + 4, (LONG)rpmFirstLedTurnsOn);
        mem_write(LB_RPM_OFFSET + 8, (LONG)rpmRedLine);
        record("Leds;%.3f;%.3f;%.3f", currentRPM, rpmFirstLedTurnsOn, rpmRedLine);
    }
    LeaveCriticalSection(&g_lock);
    return true;
}

EXPORT bool LogiSetOperatingRangeDInput(void *deviceHandle, const int range)
{
    TRACE();
    (void)deviceHandle;
    return LogiSetOperatingRange(0, range);
}

EXPORT bool LogiGetOperatingRangeDInput(void *deviceHandle, int *range)
{
    TRACE();
    (void)deviceHandle;
    return LogiGetOperatingRange(0, range);
}

EXPORT bool LogiPlayLedsDInput(void *deviceHandle, const float currentRPM, const float rpmFirstLedTurnsOn,
                               const float rpmRedLine)
{
    TRACE();
    (void)deviceHandle;
    return LogiPlayLeds(0, currentRPM, rpmFirstLedTurnsOn, rpmRedLine);
}
