/*
 * Platform-independent part of the dinput8.dll adapter: works out which field of the wheel's
 * state (in Logitech G29 layout, as FfbWheel.exe publishes it) belongs to which object of the
 * data format a game chose with SetDataFormat(), and writes the values into the game's buffer.
 *
 * Kept free of Windows headers so test_core.cpp can check it on any machine.
 */
#pragma once

#include <cstddef>
#include <cstdint>
#include <cstring>

namespace ffbw {

/* The DirectInput values this file needs (from dinput.h). */
constexpr uint32_t kTypeAxis = 0x00000003;      /* DIDFT_AXIS */
constexpr uint32_t kTypeButton = 0x0000000C;    /* DIDFT_BUTTON */
constexpr uint32_t kTypePov = 0x00000010;       /* DIDFT_POV */
constexpr uint32_t kAnyInstance = 0xFFFF;       /* DIDFT_GETINSTANCE(DIDFT_ANYINSTANCE) */
constexpr uint32_t kAspectMask = 0x00000F00;    /* DIDOI_ASPECTMASK */
constexpr uint32_t kAspectPosition = 0x00000100;

constexpr int kAxes = 8; /* X, Y, Z, Rx, Ry, Rz, slider 0, slider 1 */
constexpr int kPovs = 4;
constexpr int kButtons = 128;
/* Where the FR-TEC wheel and a Logitech G29 differ. */
constexpr int kWheelGasAxis = 2; /* Z */
constexpr int kG29GasAxis = 1;   /* Y */
constexpr int kBrakeAxis = 5;    /* Rz on both */
constexpr int kClutchAxis = 6;   /* slider 0 */
constexpr int kG29Buttons = 25;
constexpr size_t kStateSize = 272; /* DIJOYSTATE2 */
constexpr size_t kPovOffset = 32;
constexpr size_t kButtonOffset = 48;

/* What the GUID of a data format object says. */
enum class ObjGuid { None, X, Y, Z, Rx, Ry, Rz, Slider, Pov, Button, Other };

/* One object of a game's DIDATAFORMAT. */
struct ObjDesc {
    ObjGuid guid;
    uint32_t offset;
    uint32_t type;
    uint32_t flags;
};

enum class Kind { None, Axis, Button, Pov };

/* Where one object of the game's format gets its value from. */
struct Mapping {
    Kind kind;
    int index; /* axis 0..7, POV 0..3 or button 0..127 in the wheel's state */
    uint32_t offset;
};

struct Range {
    int32_t min;
    int32_t max;
};

constexpr Range kDefaultRange = {0, 65535}; /* DirectInput's default for joystick axes */

inline size_t width(Kind kind) { return kind == Kind::Button ? 1 : kind == Kind::None ? 0 : 4; }

/*
 * Assigns the wheel's axes, POVs and buttons to the objects of a data format the way
 * DirectInput does: a GUID picks the object type, DIDFT_ANYINSTANCE takes the next unused one.
 * Objects that report velocity, acceleration or force get nothing (the wheel has none).
 */
inline void resolve(const ObjDesc *objects, size_t count, Mapping *out)
{
    bool axis_used[kAxes] = {};
    bool pov_used[kPovs] = {};
    bool button_used[kButtons] = {};

    auto next_free = [](bool *used, int first, int last) {
        for (int i = first; i <= last; i++) {
            if (!used[i]) {
                return i;
            }
        }
        return -1;
    };
    auto take = [](bool *used, int index, int limit) {
        if (index < 0 || index >= limit || used[index]) {
            return -1;
        }
        used[index] = true;
        return index;
    };

    for (size_t i = 0; i < count; i++) {
        const ObjDesc &o = objects[i];
        Mapping &m = out[i];
        m = {Kind::None, -1, o.offset};

        uint32_t aspect = o.flags & kAspectMask;
        if (aspect != 0 && aspect != kAspectPosition) {
            continue;
        }

        uint32_t instance = (o.type >> 8) & 0xFFFF;
        bool any = instance == kAnyInstance;

        switch (o.guid) {
        case ObjGuid::X:
        case ObjGuid::Y:
        case ObjGuid::Z:
        case ObjGuid::Rx:
        case ObjGuid::Ry:
        case ObjGuid::Rz: {
            int axis = static_cast<int>(o.guid) - static_cast<int>(ObjGuid::X);
            if (take(axis_used, axis, kAxes) >= 0) {
                m = {Kind::Axis, axis, o.offset};
            }
            break;
        }
        case ObjGuid::Slider: {
            int axis = take(axis_used, next_free(axis_used, 6, 7), kAxes);
            if (axis >= 0) {
                m = {Kind::Axis, axis, o.offset};
            }
            break;
        }
        case ObjGuid::Pov: {
            int pov = take(pov_used, any ? next_free(pov_used, 0, kPovs - 1) : static_cast<int>(instance), kPovs);
            if (pov >= 0) {
                m = {Kind::Pov, pov, o.offset};
            }
            break;
        }
        case ObjGuid::Button: {
            int button = take(button_used, any ? next_free(button_used, 0, kButtons - 1) : static_cast<int>(instance),
                              kButtons);
            if (button >= 0) {
                m = {Kind::Button, button, o.offset};
            }
            break;
        }
        case ObjGuid::None:
            if (o.type & kTypeButton) {
                int button = take(button_used,
                                  any ? next_free(button_used, 0, kButtons - 1) : static_cast<int>(instance), kButtons);
                if (button >= 0) {
                    m = {Kind::Button, button, o.offset};
                }
            } else if (o.type & kTypePov) {
                int pov = take(pov_used, any ? next_free(pov_used, 0, kPovs - 1) : static_cast<int>(instance), kPovs);
                if (pov >= 0) {
                    m = {Kind::Pov, pov, o.offset};
                }
            } else if (o.type & kTypeAxis) {
                int axis = take(axis_used, any ? next_free(axis_used, 0, kAxes - 1) : static_cast<int>(instance), kAxes);
                if (axis >= 0) {
                    m = {Kind::Axis, axis, o.offset};
                }
            }
            break;
        case ObjGuid::Other:
            break;
        }
    }
}

inline int32_t read_i32(const uint8_t *p)
{
    int32_t v;
    std::memcpy(&v, p, 4);
    return v;
}

/* Maps -32768 .. 32767 (the wheel's state) onto the range the game asked for. */
inline int32_t scale(int32_t value, Range range)
{
    if (value < -32768) {
        value = -32768;
    } else if (value > 32767) {
        value = 32767;
    }

    int64_t span = static_cast<int64_t>(range.max) - range.min;
    int64_t step = static_cast<int64_t>(value) + 32768; /* 0 .. 65535 */
    int64_t scaled = (step * span * 2 + 65535) / (2 * 65535);
    return static_cast<int32_t>(range.min + scaled);
}

/* The value an object gets, as it lands in the game's buffer. */
inline uint32_t value_for(const Mapping &m, const uint8_t *state, const Range *ranges)
{
    switch (m.kind) {
    case Kind::Axis:
        return static_cast<uint32_t>(scale(read_i32(state + m.index * 4), ranges[m.index]));
    case Kind::Pov:
        return static_cast<uint32_t>(read_i32(state + kPovOffset + m.index * 4));
    case Kind::Button:
        return state[kButtonOffset + m.index];
    case Kind::None:
        break;
    }
    return 0;
}

inline void write_value(const Mapping &m, uint32_t value, uint8_t *buffer)
{
    if (m.kind == Kind::Button) {
        buffer[m.offset] = static_cast<uint8_t>(value);
    } else {
        std::memcpy(buffer + m.offset, &value, 4);
    }
}

/* Overwrites every mapped object in the game's buffer; other objects keep their value. */
inline void apply(const Mapping *mappings, size_t count, const uint8_t *state, const Range *ranges, uint8_t *buffer,
                  size_t size)
{
    for (size_t i = 0; i < count; i++) {
        const Mapping &m = mappings[i];
        if (m.kind == Kind::None || m.offset + width(m.kind) > size) {
            continue;
        }
        write_value(m, value_for(m, state, ranges), buffer);
    }
}

/* Whether a mapped object differs between two buffers in the game's format. */
inline bool changed(const Mapping &m, const uint8_t *before, const uint8_t *after, size_t size)
{
    size_t w = width(m.kind);
    if (w == 0 || m.offset + w > size) {
        return false;
    }
    return std::memcmp(before + m.offset, after + m.offset, w) != 0;
}

/* The value of a mapped object as it stands in a buffer in the game's format. */
inline uint32_t buffered_value(const Mapping &m, const uint8_t *buffer)
{
    if (m.kind == Kind::Button) {
        return buffer[m.offset];
    }
    uint32_t v;
    std::memcpy(&v, buffer + m.offset, 4);
    return v;
}

} // namespace ffbw
