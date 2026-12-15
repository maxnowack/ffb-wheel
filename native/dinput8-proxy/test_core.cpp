// Checks proxy_core.h on the build machine: c++ -std=c++17 test_core.cpp && ./a.out
#include "proxy_core.h"

#include <cstdio>
#include <vector>

using namespace ffbw;

static int failures = 0;

#define CHECK(cond)                                                     \
    do {                                                                \
        if (!(cond)) {                                                  \
            std::printf("%s:%d: check failed: %s\n", __FILE__, __LINE__, #cond); \
            failures++;                                                 \
        }                                                               \
    } while (0)

static const uint32_t kAnyAxis = 0x00FFFF00 | 0x3;
static const uint32_t kAnyPov = 0x00FFFF00 | 0x10;
static const uint32_t kAnyButton = 0x00FFFF00 | 0x0C;

// The objects of c_dfDIJoystick2, in order (positions, then velocity, acceleration and force axes).
static std::vector<ObjDesc> joystick2()
{
    std::vector<ObjDesc> o;
    const ObjGuid axes[] = {ObjGuid::X, ObjGuid::Y, ObjGuid::Z, ObjGuid::Rx, ObjGuid::Ry, ObjGuid::Rz};
    for (int i = 0; i < 6; i++) o.push_back({axes[i], uint32_t(i * 4), kAnyAxis, 0x100});
    o.push_back({ObjGuid::Slider, 24, kAnyAxis, 0x100});
    o.push_back({ObjGuid::Slider, 28, kAnyAxis, 0x100});
    for (int i = 0; i < 4; i++) o.push_back({ObjGuid::Pov, uint32_t(32 + i * 4), kAnyPov, 0});
    for (int i = 0; i < 128; i++) o.push_back({ObjGuid::None, uint32_t(48 + i), kAnyButton, 0});
    uint32_t offset = 176;
    for (uint32_t aspect : {0x200u, 0x300u, 0x400u}) {
        for (int i = 0; i < 6; i++, offset += 4) o.push_back({axes[i], offset, kAnyAxis, aspect});
        for (int i = 0; i < 2; i++, offset += 4) o.push_back({ObjGuid::Slider, offset, kAnyAxis, aspect});
    }
    return o;
}

static void put(uint8_t *state, size_t offset, int32_t value) { std::memcpy(state + offset, &value, 4); }

static void test_scale()
{
    CHECK(scale(-32768, {0, 65535}) == 0);
    CHECK(scale(32767, {0, 65535}) == 65535);
    CHECK(scale(-32768, {-32768, 32767}) == -32768);
    CHECK(scale(32767, {-32768, 32767}) == 32767);
    CHECK(scale(0, {-32768, 32767}) == 0);
    CHECK(scale(32767, {-100, 100}) == 100);
    CHECK(scale(-32768, {-100, 100}) == -100);
    CHECK(scale(0, {-100, 100}) == 0);
    CHECK(scale(99999, {0, 1000}) == 1000);
    CHECK(scale(0, {0, 255}) == 128);
}

static void test_joystick2_maps_like_directinput()
{
    auto objects = joystick2();
    std::vector<Mapping> m(objects.size());
    resolve(objects.data(), objects.size(), m.data());

    CHECK(m[0].kind == Kind::Axis && m[0].index == 0);  // X
    CHECK(m[5].kind == Kind::Axis && m[5].index == 5);  // Rz
    CHECK(m[6].kind == Kind::Axis && m[6].index == 6);  // slider 0
    CHECK(m[7].kind == Kind::Axis && m[7].index == 7);  // slider 1
    CHECK(m[8].kind == Kind::Pov && m[8].index == 0);
    CHECK(m[11].kind == Kind::Pov && m[11].index == 3);
    CHECK(m[12].kind == Kind::Button && m[12].index == 0);
    CHECK(m[139].kind == Kind::Button && m[139].index == 127);
    for (size_t i = 140; i < m.size(); i++) CHECK(m[i].kind == Kind::None);

    uint8_t state[kStateSize] = {};
    put(state, 0, 32767);   // wheel full right
    put(state, 4, 32767);   // gas released
    put(state, 20, -32768); // brake pressed
    put(state, 32, 9000);   // hat right
    put(state, 36, -1);
    state[48 + 3] = 0x80;

    Range ranges[kAxes];
    for (auto &r : ranges) r = kDefaultRange;
    ranges[0] = {-450, 450};

    uint8_t buffer[kStateSize];
    std::memset(buffer, 0x55, sizeof buffer);
    apply(m.data(), m.size(), state, ranges, buffer, sizeof buffer);

    CHECK(read_i32(buffer + 0) == 450);
    CHECK(read_i32(buffer + 4) == 65535);
    CHECK(read_i32(buffer + 20) == 0);
    CHECK(read_i32(buffer + 32) == 9000);
    CHECK(read_i32(buffer + 36) == -1);
    CHECK(buffer[48 + 3] == 0x80);
    CHECK(buffer[48 + 4] == 0);
    CHECK(buffer[176] == 0x55); // velocity axes stay as the device reported them
}

static void test_custom_format()
{
    // A game that asks for the wheel, the brake, button 5 and any further button.
    std::vector<ObjDesc> objects = {
        {ObjGuid::Rz, 0, kAnyAxis, 0},
        {ObjGuid::X, 4, kAnyAxis, 0},
        {ObjGuid::X, 8, kAnyAxis, 0}, // second X: the wheel has only one
        {ObjGuid::None, 12, 0x0C | (5u << 8), 0},
        {ObjGuid::Button, 13, kAnyButton, 0},
        {ObjGuid::Other, 16, kAnyAxis, 0},
    };
    std::vector<Mapping> m(objects.size());
    resolve(objects.data(), objects.size(), m.data());

    CHECK(m[0].kind == Kind::Axis && m[0].index == 5);
    CHECK(m[1].kind == Kind::Axis && m[1].index == 0);
    CHECK(m[2].kind == Kind::None);
    CHECK(m[3].kind == Kind::Button && m[3].index == 5);
    CHECK(m[4].kind == Kind::Button && m[4].index == 0);
    CHECK(m[5].kind == Kind::None);

    uint8_t state[kStateSize] = {};
    state[48 + 5] = 0x80;
    Range ranges[kAxes];
    for (auto &r : ranges) r = kDefaultRange;
    uint8_t buffer[20] = {};
    apply(m.data(), m.size(), state, ranges, buffer, sizeof buffer);
    CHECK(buffer[12] == 0x80);
    CHECK(buffer[13] == 0);
    CHECK(read_i32(buffer + 4) == 32768); // centered wheel in 0 .. 65535
}

static void test_out_of_range_offsets_are_skipped()
{
    std::vector<ObjDesc> objects = {{ObjGuid::X, 18, kAnyAxis, 0}};
    std::vector<Mapping> m(1);
    resolve(objects.data(), 1, m.data());
    uint8_t state[kStateSize] = {};
    Range ranges[kAxes];
    for (auto &r : ranges) r = kDefaultRange;
    uint8_t buffer[20] = {};
    apply(m.data(), 1, state, ranges, buffer, sizeof buffer);
    CHECK(read_i32(buffer + 16) == 0);
}

static void test_changes()
{
    Mapping axis = {Kind::Axis, 0, 0};
    Mapping button = {Kind::Button, 0, 4};
    uint8_t a[8] = {}, b[8] = {};
    CHECK(!changed(axis, a, b, sizeof a));
    b[4] = 0x80;
    CHECK(changed(button, a, b, sizeof a));
    CHECK(!changed(axis, a, b, sizeof a));
    CHECK(buffered_value(button, b) == 0x80);
    put(b, 0, -5);
    CHECK(changed(axis, a, b, sizeof a));
    CHECK(buffered_value(axis, b) == static_cast<uint32_t>(-5));
}

int main()
{
    test_scale();
    test_joystick2_maps_like_directinput();
    test_custom_format();
    test_out_of_range_offsets_are_skipped();
    test_changes();
    if (failures) {
        std::printf("%d check(s) failed\n", failures);
        return 1;
    }
    std::printf("proxy_core: all checks passed\n");
    return 0;
}
