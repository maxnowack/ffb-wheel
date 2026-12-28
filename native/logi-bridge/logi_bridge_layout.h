/*
 * Shared memory layout between FfbWheel.exe, the replacement Logitech SDK DLL and the
 * dinput8.dll adapter (native/dinput8-proxy).
 * Must match src/FfbWheel.Core/Logi/LogiBridgeLayout.cs exactly.
 */
#pragma once

#define LB_MAP_NAME L"Local\\FfbWheelLogiBridge"
#define LB_SIZE 4096

/* The wheel, and the environment variable (inside the game) with its device path. */
#define LB_WHEEL_VID 0x11FF
#define LB_WHEEL_PID 0xFF47
#define LB_PATH_VARIABLE L"FFBWHEEL_DEVICE_PATH"
#define LB_MAGIC 0x57424646 /* "FFBW" */
#define LB_VERSION 1

#define LB_MAGIC_OFFSET 0
#define LB_VERSION_OFFSET 4
#define LB_TOOL_HEARTBEAT_OFFSET 8
#define LB_WHEEL_CONNECTED_OFFSET 12
#define LB_GAME_HEARTBEAT_OFFSET 16
#define LB_GAME_PID_OFFSET 20
#define LB_INPUT_SEQUENCE_OFFSET 24
/* Written by the dinput8.dll adapter while a game reads the wheel through it. */
#define LB_PROXY_HEARTBEAT_OFFSET 28
#define LB_PROXY_PID_OFFSET 32
/* Written by the tool: end stop force for the adapter to play, -10000 .. 10000, positive = right. */
#define LB_END_STOP_FORCE_OFFSET 36

/* What the game shows on the rev lights: current, first light, red line. Written by the bridge. */
#define LB_RPM_OFFSET 40

#define LB_INPUT_OFFSET 64
#define LB_INPUT_SIZE 272

#define LB_FORCE_OFFSET 512
#define LB_FORCE_FIELDS 32

enum lb_force_field {
    LBF_SEQUENCE = 0,
    LBF_SPRING_ACTIVE, LBF_SPRING_OFFSET, LBF_SPRING_SATURATION, LBF_SPRING_COEFFICIENT,
    LBF_CONSTANT_ACTIVE, LBF_CONSTANT_MAGNITUDE,
    LBF_DAMPER_ACTIVE, LBF_DAMPER_COEFFICIENT,
    LBF_DIRT_ACTIVE, LBF_DIRT_MAGNITUDE,
    LBF_BUMPY_ACTIVE, LBF_BUMPY_MAGNITUDE,
    LBF_SLIPPERY_ACTIVE, LBF_SLIPPERY_MAGNITUDE,
    LBF_SURFACE_ACTIVE, LBF_SURFACE_TYPE, LBF_SURFACE_MAGNITUDE, LBF_SURFACE_PERIOD,
    LBF_AIRBORNE,
    LBF_SOFTSTOP_ACTIVE, LBF_SOFTSTOP_RANGE,
    LBF_SIDE_COUNT, LBF_SIDE_MAGNITUDE,
    LBF_FRONTAL_COUNT, LBF_FRONTAL_MAGNITUDE,
    LBF_FORCE_ENABLED, LBF_OVERALL_GAIN, LBF_SPRING_GAIN, LBF_DAMPER_GAIN,
    LBF_OPERATING_RANGE,
};
