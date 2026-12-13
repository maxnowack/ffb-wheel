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
#include <windows.h>
#include <stdbool.h>
#include <stdio.h>
#include <string.h>
#include <math.h>
#include "logi_bridge_layout.h"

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
    for (int attempt = 0; attempt < 8; attempt++) {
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

/* Sets fields under the lock and publishes them; returns whether the wheel is there. */
#define SET_FORCES(index, body)          \
    do {                                 \
        if (!connected(index)) {         \
            return false;                \
        }                                \
        EnterCriticalSection(&g_lock);   \
        body;                            \
        publish();                       \
        LeaveCriticalSection(&g_lock);   \
        return true;                     \
    } while (0)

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

EXPORT bool LogiGetDevicePath(const int index, wchar_t *buffer, int bufferSize)
{
    TRACE();
    if (!connected(index) || !buffer || bufferSize <= 0) {
        return false;
    }
    wcsncpy(buffer, L"\\\\?\\hid#vid_046d&pid_c24f#ffbwheel#{4d1e55b2-f16f-11cf-88cb-001111000030}",
            (size_t)bufferSize - 1);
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
    (void)currentRPM;
    (void)rpmFirstLedTurnsOn;
    (void)rpmRedLine;
    return connected(index); /* the old wheel has no LEDs */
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
