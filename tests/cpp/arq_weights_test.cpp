// Tests of the precision of the weights: which one a request gets (arq_weights.hpp), how BF16 becomes Q8_0, Q5_K and Q4_K
// while it is read (arq_pack.hpp), and how the GPU kernel reads the blocks (arq-unpack.hpp). The headers come from the patches. Built
// and run by tests/test_arq_cache.py.
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

// Windows.h defines these, and sd-server includes it before the headers under test.
#define small char
#define near
#define far

#include "arq-unpack.hpp"
#include "arq_pack.hpp"
#include "arq_weights.hpp"

#undef small
#undef near
#undef far

static int failed = 0;
#define CHECK(x)                                              \
    do {                                                      \
        if (!(x)) {                                           \
            std::printf("FAILED line %d: %s\n", __LINE__, #x); \
            ++failed;                                         \
        }                                                     \
    } while (0)

using namespace arq::weights;

static Ask ask(const std::string& wtype) {
    Ask a;
    CHECK(parse(wtype, a));
    return a;
}

// the sizes of a BF16 model of 25 GiB, for 8 and for 4 bits
static Measured model(uint64_t packed) { return {{25 * GIB, packed}, true, 25 * GIB, 16}; }
static const Measured big = model(13 * GIB), big4 = model(7 * GIB);
// a GGUF of 7 GiB in 8 bits, widened to 13 GiB of BF16 in the fast mode, and its 4-bit size
static Measured gguf(uint64_t large, uint64_t packed) { return {{large, packed}, packed < 7 * GIB, 7 * GIB, 8}; }

static void marks() {
    Ask a;
    CHECK(parse("arq_auto8", a) && a.automatic && a.bits == 8 && a.base == "auto");
    CHECK(parse("arq_auto8:bf16", a) && a.automatic && a.base == "bf16");
    CHECK(parse("arq_8bit", a) && !a.automatic && a.bits == 8 && a.base == "auto");
    CHECK(parse("arq_5bit", a) && !a.automatic && a.bits == 5);
    CHECK(parse("arq_4bit:bf16", a) && !a.automatic && a.bits == 4 && a.base == "bf16");
    for (const char* other : {"", "auto", "bf16", "q8_0", "arq_4bits", "arq_4bit:", "arq_3bit", "arq_packed:q4_K"})
        CHECK(!parse(other, a));
    CHECK(ask_key(Ask{}) == "16bit" && ask_key(ask("arq_4bit")) == "4bit" && ask_key(ask("arq_auto8")) == "auto");
}

// "auto": enough memory keeps the weights, too little makes them 8-bit, and a file that is small already stays.
static void automatic() {
    const Ask a = ask("arq_auto8");
    CHECK(!choose(a, big, {25 * GIB}, false).packed);
    CHECK(choose(a, big, {25 * GIB}, false).reason == Reason::Enough && choose(a, big, {25 * GIB}, false).bits == 16);
    const auto tight = choose(a, big, {25 * GIB - 1}, false);
    CHECK(tight.packed && tight.convert && tight.bits == 8 && tight.reason == Reason::Short);
    CHECK(choose(a, big, {0}, false).packed);
    const Measured fp8 = {{13 * GIB, 13 * GIB}, false, 13 * GIB, 8};
    CHECK(!choose(a, fp8, {GIB}, false).packed && choose(a, fp8, {GIB}, false).bits == 8);
    CHECK(choose(a, fp8, {GIB}, false).reason == Reason::NothingToDo);
    // an FP8 file with a few BF16 layers has too little to win
    CHECK(choose(a, {{20 * GIB, 19 * GIB}, true, 20 * GIB, 8}, {GIB}, false).reason == Reason::NothingToDo);
    CHECK(choose(a, {{20 * GIB, 17 * GIB}, true, 20 * GIB, 16}, {GIB}, false).packed);
    // weights held as 8-bit go back only with room to spare
    CHECK(choose(a, big, {25 * GIB}, true).packed);
    CHECK(!choose(a, big, {25 * GIB + RETURN_MARGIN}, true).packed);
    // a GGUF in the fast mode: BF16 with enough memory, else its own weights
    const Ask fast = ask("arq_auto8:bf16");
    CHECK(!choose(fast, gguf(13 * GIB, 7 * GIB), {20 * GIB}, false).packed && choose(fast, gguf(13 * GIB, 7 * GIB), {20 * GIB}, false).bits == 16);
    const auto own = choose(fast, gguf(13 * GIB, 7 * GIB), {10 * GIB}, false);
    CHECK(own.packed && !own.convert && own.bits == 8);
}

// A named precision is used however much memory there is, and weights are never made larger than in the file.
static void named() {
    for (const uint64_t room : {uint64_t(0), 100 * GIB}) {
        const auto eight = choose(ask("arq_8bit"), big, {room}, false), four = choose(ask("arq_4bit"), big4, {room}, false);
        CHECK(eight.packed && eight.convert && eight.bits == 8 && eight.reason == Reason::Asked && eight.held() == 13 * GIB);
        CHECK(four.packed && four.convert && four.bits == 4 && four.reason == Reason::Asked && four.held() == 7 * GIB);
        const auto full = choose(Ask{}, big, {room}, false);
        CHECK(!full.packed && full.bits == 16 && full.reason == Reason::Asked);
    }
    // files of 8 bits: 16 and 8 leave them, 4 makes them smaller
    const Measured fp8 = {{13 * GIB, 13 * GIB}, false, 13 * GIB, 8}, fp8to4 = {{13 * GIB, 7 * GIB}, true, 13 * GIB, 8};
    for (const Ask& a : {Ask{}, ask("arq_8bit")}) {
        const auto kept = choose(a, fp8, {GIB}, false);
        CHECK(!kept.packed && !kept.convert && kept.bits == 8 && kept.reason == Reason::NothingToDo && held_key(kept) == "file");
    }
    CHECK(choose(ask("arq_4bit"), fp8to4, {GIB}, false).convert && choose(ask("arq_4bit"), fp8to4, {GIB}, false).bits == 4);
    // a GGUF of "4 bits" has a few layers of 5 and 6 bits: it stays whole
    const auto q4km = choose(ask("arq_4bit"), {{10 * GIB, 95 * GIB / 10}, true, 10 * GIB, 4}, {GIB}, false);
    CHECK(!q4km.packed && !q4km.convert && q4km.bits == 4);
    // the fast mode would widen a GGUF. Asked for 8 bits, its own weights stay; for 4 bits they get smaller
    const auto own = choose(ask("arq_8bit:bf16"), gguf(13 * GIB, 7 * GIB), {100 * GIB}, false);
    CHECK(own.packed && !own.convert && own.bits == 8 && own.reason == Reason::NothingToDo && own.held() == 7 * GIB);
    const auto less = choose(ask("arq_4bit:bf16"), gguf(13 * GIB, 4 * GIB), {100 * GIB}, false);
    CHECK(less.packed && less.convert && less.bits == 4 && less.held() == 4 * GIB);
    // 4 and 5 bits only inside the blocks; 8 bits everywhere, as in v1.7.0
    CHECK(packs("model.diffusion_model.transformer_blocks.7.attn.to_q.weight", 4) && packs("proj_out.weight", 8));
    for (const char* outer : {"proj_out.weight", "model.diffusion_model.txt_in.weight", "norm_out.linear.weight"})
        CHECK(!packs(outer, 4) && !packs(outer, 5));
    Ask wide;
    wide.base = "bf16";
    CHECK(choose(wide, gguf(13 * GIB, 13 * GIB), {GIB}, false).bits == 16);
}

static void words() {
    const Ask a      = ask("arq_auto8");
    const auto kept = choose(a, big, {30 * GIB}, false), small = choose(a, big, {18 * GIB}, false);
    CHECK(std::string(reason_key(kept.reason)) == "enough_memory" && std::string(reason_key(small.reason)) == "memory_short");
    CHECK(std::string(reason_key(Reason::NothingToDo)) == "already_small" && std::string(reason_key(Reason::Asked)) == "asked");
    CHECK(describe(small).find("8-bit") == 0 && describe(kept).find("8-bit") == std::string::npos);
    CHECK(describe(small).find("25.0 GiB") != std::string::npos && describe(small).find("18.0 GiB") != std::string::npos);
    const auto four = choose(ask("arq_4bit"), big4, {0}, false);
    CHECK(describe(four).find("4-bit") == 0 && describe(four).find("7.0 GiB") != std::string::npos);
    CHECK(held_key(four) == "4bit" && held_key(small) == "8bit" && held_key(kept) == "file");
    CHECK(describe(choose(Ask{}, big, {0}, false)).find("16-bit") == 0);
    CHECK(describe(choose(Ask{}, {{GIB, GIB}, false, GIB, 8}, {0}, false)).find("8-bit, as in the file") == 0);
    CHECK(rounded_gib(GIB * 5 / 4 + GIB / 100) == 1.3);
}

// A job loads the same model more than once: the first answer stays until the next job. The head of a file is read once.
static void one_answer_per_job() {
    Picks picks;
    Choice last;
    const Ask a   = ask("arq_auto8");
    uint64_t free = 30 * GIB;
    int measured  = 0;
    auto measure  = [&] {
        ++measured;
        return big;
    };
    auto room = [&] { return Room{free}; };
    picks.begin_run();
    CHECK(!picks.last(last));
    bool fresh = false;
    CHECK(!picks.pick("a", a, measure, room, &fresh).packed && fresh);
    free = 10 * GIB;
    CHECK(!picks.pick("a", a, measure, room, &fresh).packed && !fresh && measured == 1);
    picks.begin_run();
    CHECK(!picks.last(last));
    CHECK(picks.pick("a", a, measure, room, &fresh).packed && fresh && measured == 1);
    CHECK(picks.last(last) && last.packed && last.convert);
    // back over the limit by less than the margin: still 8-bit; another file is judged on its own
    free = 26 * GIB;
    picks.begin_run();
    CHECK(picks.pick("a", a, measure, room).packed);
    CHECK(!picks.pick("b", a, measure, room).packed && measured == 2);
}

static float value_of(uint16_t half) {
    const int e = (half >> 10) & 31, m = half & 1023;
    return e ? std::ldexp(float(1024 + m), e - 25) : std::ldexp(float(m), -24);
}

// Every value comes back within half a step of the scale, and zeros stay zeros.
static void q8() {
    const int blocks = 512, n = blocks * 32;
    std::vector<uint16_t> in(n);
    uint32_t seed = 1;
    for (int i = 0; i < n; ++i) {
        seed = seed * 1664525u + 1013904223u;
        // blocks of different sizes (2^-20 to 2^3), both signs; the first one is all zeros
        const float v = std::ldexp(float(int(seed >> 8) % 2001 - 1000) / 1000.0f, (i / 32) % 24 - 20) * (i < 32 ? 0 : 1);
        uint32_t u;
        std::memcpy(&u, &v, 4);
        in[i] = uint16_t(u >> 16);
    }
    std::vector<uint8_t> out(blocks * arq::Q8_BLOCK_BYTES);
    arq::bf16_to_q8(in.data(), out.data(), n);
    int wrong = 0;
    for (int b = 0; b < blocks; ++b) {
        const uint8_t* block = out.data() + b * arq::Q8_BLOCK_BYTES;
        uint16_t half;
        std::memcpy(&half, block, 2);
        const float scale = value_of(half);
        for (int k = 0; k < 32; ++k) {
            const uint32_t u = uint32_t(in[b * 32 + k]) << 16;
            float want;
            std::memcpy(&want, &u, 4);
            // the scale itself is rounded to F16: 1/2048 of 127 steps, or half of 2^-24 for the tiniest ones
            const float off = 0.5f * scale + 127 * std::max(scale / 2048, std::ldexp(0.5f, -24)) + 1e-12f;
            wrong += std::fabs(int8_t(block[2 + k]) * scale - want) > off;
        }
        if (b == 0)
            wrong += scale != 0.0f;
    }
    CHECK(wrong == 0);
    CHECK(arq::scale_to_f16(1.0f) == 0x3c00 && arq::scale_to_f16(0.0f) == 0 && arq::scale_to_f16(1e6f) == 0x7c00);
    CHECK(arq::scale_to_f16(65504.0f) == 0x7bff && arq::scale_to_f16(std::ldexp(1.0f, -24)) == 1);
}

static float half_at(const uint8_t* p) {
    uint16_t h;
    std::memcpy(&h, p, 2);
    return value_of(h);
}

template <class Block>
static std::vector<float> unpack(const std::vector<uint8_t>& blocks) {
    std::vector<float> out(blocks.size() / Block::BYTES * Block::VALUES);
    for (size_t i = 0; i < out.size(); i += 8)
        Block::read8(blocks.data() + i / Block::VALUES * Block::BYTES, int(i % Block::VALUES / 8), &out[i], half_at);
    return out;
}

static double relative_error(const std::vector<float>& a, const std::vector<float>& b) {
    double off = 0, all = 0;
    for (size_t i = 0; i < a.size(); ++i) {
        off += (double(a[i]) - b[i]) * (double(a[i]) - b[i]);
        all += double(a[i]) * a[i];
    }
    return std::sqrt(off / all);
}

// What is packed while reading comes back through the reader of the GPU, as close as ggml's own packing (7.1% for Q4_K,
// 3.6% for Q5_K and 0.6% for Q8_0 with values like these).
static void round_trip() {
    const int n = 256 * 64;
    std::vector<uint16_t> in(n);
    std::vector<float> want(n);
    uint32_t seed = 7;
    for (int i = 0; i < n; ++i) {
        float v = 0;  // about normal: a sum of 12 even numbers
        for (int k = 0; k < 12; ++k) {
            seed = seed * 1664525u + 1013904223u;
            v += float(seed >> 8) / float(1 << 24) - 0.5f;
        }
        v *= i < 256 ? 0.0f : 0.02f;  // the first block is all zeros
        uint32_t u;
        std::memcpy(&u, &v, 4);
        in[i] = uint16_t(u >> 16);
        u     = uint32_t(in[i]) << 16;
        std::memcpy(&want[i], &u, 4);
    }
    std::vector<uint8_t> four(n / 256 * arq::Q4K_BLOCK_BYTES), five(n / 256 * arq::Q5K_BLOCK_BYTES), eight(n / 32 * arq::Q8_BLOCK_BYTES);
    arq::to_qk<4>(in.data(), 512, four.data(), n, arq::bf16_to_f32);
    arq::to_qk<5>(in.data(), 512, five.data(), n, arq::bf16_to_f32);
    arq::bf16_to_q8(in.data(), eight.data(), n);
    const auto got4 = unpack<arq_unpack::Q4_K>(four), got5 = unpack<arq_unpack::Q5_K>(five);
    CHECK(relative_error(want, got4) < 0.073);
    CHECK(relative_error(want, got5) < 0.037);
    // rounding must not make the weights smaller as a whole
    double along = 0, all = 0;
    for (int i = 0; i < n; ++i) {
        along += double(want[i]) * got4[i];
        all += double(want[i]) * want[i];
    }
    CHECK(std::fabs(along / all - 1.0) < 0.0035);
    CHECK(relative_error(want, unpack<arq_unpack::Q8_0>(eight)) < 0.008);
    for (const auto& got : {got4, got5})
        CHECK(std::all_of(got.begin(), got.begin() + 256, [](float v) { return v == 0.0f; }));
    // one large value among small ones, and values that are all the same
    std::vector<float> odd(256, 0.001f);
    odd[40] = -3.0f;
    std::vector<uint8_t> block(arq::Q4K_BLOCK_BYTES);
    arq::f32_to_qk<4>(odd.data(), block.data());
    const auto back = unpack<arq_unpack::Q4_K>(block);
    CHECK(std::fabs(back[40] + 3.0f) < 0.1f && std::fabs(back[200]) < 0.06f);
}

// Blocks written here bit by bit, the way ggml lays them out.
static void layouts() {
    const uint16_t one = 0x3c00, half = 0x3800;  // 1.0 and 0.5 in F16
    auto level = [](int i, int top) { return (i * 7 + i / 13) % top; };
    std::vector<uint8_t> b(18);
    std::memcpy(b.data(), &half, 2);
    for (int i = 0; i < 32; ++i)
        b[2 + i % 16] |= uint8_t(level(i, 16) << (i < 16 ? 0 : 4));
    auto got = unpack<arq_unpack::Q4_0>(b);
    for (int i = 0; i < 32; ++i)
        CHECK(got[i] == 0.5f * float(level(i, 16) - 8));

    auto scale = [](int j) { return 5 + 8 * j; };  // up to 61: both halves of the 6 bits are used
    auto down  = [](int j) { return 60 - 7 * j; };
    for (const bool five : {false, true}) {
        const int first = five ? 48 : 16, top = five ? 32 : 16;
        b.assign(first + 128, 0);
        std::memcpy(b.data(), &one, 2);
        std::memcpy(b.data() + 2, &half, 2);
        for (int j = 0; j < 4; ++j) {
            b[4 + j]  = uint8_t(scale(j) | (scale(j + 4) >> 4) << 6);
            b[8 + j]  = uint8_t(down(j) | (down(j + 4) >> 4) << 6);
            b[12 + j] = uint8_t((scale(j + 4) & 15) | (down(j + 4) & 15) << 4);
        }
        for (int i = 0; i < 256; ++i) {
            const int j = i / 32, l = level(i, top);
            b[first + j / 2 * 32 + i % 32] |= uint8_t((l & 15) << (j % 2 * 4));
            if (five)
                b[16 + i % 32] |= uint8_t((l >> 4) << j);
        }
        got = five ? unpack<arq_unpack::Q5_K>(b) : unpack<arq_unpack::Q4_K>(b);
        CHECK(got.size() == 256);
        for (int i = 0; i < 256; ++i)
            CHECK(got[i] == float(scale(i / 32) * level(i, top)) - 0.5f * float(down(i / 32)));
    }

    b.assign(210, 0);
    for (int i = 0; i < 256; ++i) {
        const int half_block = i / 128, row = i % 128 / 32, l = level(i, 64);
        b[half_block * 64 + row % 2 * 32 + i % 32] |= uint8_t((l & 15) << (row / 2 * 4));
        b[128 + half_block * 32 + i % 32] |= uint8_t((l >> 4) << (row * 2));
    }
    for (int j = 0; j < 16; ++j)
        b[192 + j] = uint8_t(int8_t(j * 9 - 60));
    std::memcpy(b.data() + 208, &half, 2);
    got = unpack<arq_unpack::Q6_K>(b);
    for (int i = 0; i < 256; ++i)
        CHECK(got[i] == 0.5f * float(i / 16 * 9 - 60) * float(level(i, 64) - 32));
}

int main() {
    marks();
    automatic();
    named();
    words();
    one_answer_per_job();
    q8();
    round_trip();
    layouts();
    if (failed == 0)
        std::printf("ok\n");
    return failed;
}
