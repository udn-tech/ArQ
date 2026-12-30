// Tests of arq-inputs.hpp: the 2-byte copy of an activation reaches all its readers, whatever else happens to the memory of the
// GPU meanwhile, and an activation without its own values is never read (tests/test_arq_cache.py builds and runs this).
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <memory>
#include <thread>
#include <vector>

#include "arq-inputs.hpp"

#define CHECK(condition)                                               \
    do {                                                               \
        if (!(condition)) {                                            \
            std::printf("line %d failed: %s\n", __LINE__, #condition); \
            std::exit(1);                                              \
        }                                                              \
    } while (0)

constexpr int UNWRITTEN = -1;

struct Tensor {
    int value = UNWRITTEN;
};
struct Entry {
    const Tensor * t    = nullptr;
    uint64_t       used = 0;
    int            left = 0;
    bool           only = false;
    int            copy = UNWRITTEN;
};

struct Backend {
    ggml_sycl_arq_inputs<Tensor, Entry, 2> inputs;
    int written_back = 0;

    auto write() {
        return [this](Entry & e) {
            CHECK(e.t != nullptr && e.only && e.left > 0);
            const_cast<Tensor *>(e.t)->value = e.copy;
            written_back++;
        };
    }
    // a piece of a graph; a graph of its own when nobody announced one
    void begin() { inputs.piece_begin(); }
    void end() { inputs.piece_end(write()); }
    void graph_begin() { inputs.graph_begin(); }
    void graph_end(bool ok = true) { inputs.graph_end(ok, write()); }
    // the norm before some linear layers
    void make(Tensor & x, int value, int readers, bool only) {
        inputs.take(&x, readers, only, write()).copy = value;
        if (!only) {
            x.value = value;
        }
    }
    // one or more linear layers in one kernel; whether they found the copy
    bool read(const Tensor & x, int value, int n = 1) {
        Entry * e = inputs.find(&x);
        if (e != nullptr) {
            CHECK(e->copy == value);
            inputs.read(*e, n);
            return true;
        }
        CHECK(x.value == value);  // else it reads what nobody wrote
        return false;
    }
};

// q, k and v read one copy, and the tensor itself is never written. The entry is free after the last of them.
void test_all_readers_find_the_copy() {
    Backend b;
    Tensor  x;
    b.begin();
    b.make(x, 7, 4, true);
    CHECK(b.read(x, 7));
    CHECK(b.read(x, 7, 2));
    CHECK(b.read(x, 7));
    CHECK(b.inputs.find(&x) == nullptr);
    b.end();
    CHECK(b.written_back == 0 && x.value == UNWRITTEN);
}

// Another thread uploads weights all the time, through a backend of its own. No reader may notice.
void test_uploads_do_not_take_a_copy_away() {
    std::atomic<bool> stop{ false };
    std::atomic<long> uploads{ 0 };
    std::thread       reader([&] {
        Backend           transfer;
        std::vector<char> weights(4096);
        while (!stop) {
            transfer.begin();
            for (char & w : weights) {
                w++;
            }
            transfer.end();
            uploads++;
        }
    });
    Backend b;
    int     runs = 0;
    for (; runs < 2000 || uploads < 100; ++runs) {
        std::vector<Tensor> x(8);
        b.graph_begin();
        for (int i = 0; i < (int) x.size(); ++i) {
            b.begin();
            b.make(x[i], runs + i, 3, true);
            CHECK(b.read(x[i], runs + i));
            if (i % 2 == 0) {
                b.end();
                b.begin();
            }
            if (runs % 16 == 0) {
                std::this_thread::yield();
            }
            CHECK(b.read(x[i], runs + i, 2));
            b.end();
        }
        b.graph_end();
    }
    stop = true;
    reader.join();
    CHECK(b.written_back == 0);
}

// A third copy makes the oldest one leave: its values go where the tensor belongs, and the readers left find them there.
void test_the_oldest_makes_room() {
    Backend b;
    Tensor  x, y, z;
    b.begin();
    b.make(x, 1, 2, true);
    b.make(y, 2, 2, false);
    CHECK(b.read(x, 1));
    b.make(z, 3, 1, true);
    CHECK(b.written_back == 1 && x.value == 1);
    CHECK(!b.read(x, 1));
    CHECK(b.read(y, 2) && b.read(z, 3));
    b.make(x, 4, 1, true);  // y has its own values: nothing to write
    CHECK(b.written_back == 1);
    CHECK(!b.read(y, 2) || b.inputs.find(&y) == nullptr);
    CHECK(b.read(x, 4));
    b.end();
    CHECK(b.written_back == 1);
}

// The scheduler hands a graph over in pieces: q, k and v read the copy in three of them, and nothing is written twice. The next
// graph starts without it.
void test_a_copy_lives_through_the_pieces_of_a_graph() {
    Backend b;
    Tensor  x, y;
    b.graph_begin();
    b.begin();
    b.make(x, 7, 6, true);
    CHECK(b.read(x, 7, 2));
    b.end();
    for (int piece = 0; piece < 2; ++piece) {
        b.begin();
        CHECK(b.read(x, 7, 2));
        b.end();
    }
    CHECK(b.inputs.find(&x) == nullptr);
    b.begin();
    b.make(y, 8, 2, true);
    CHECK(b.read(y, 8));
    b.end();
    CHECK(b.written_back == 0);
    b.graph_end();  // a reader is missing: a later graph may have it
    CHECK(b.written_back == 1 && b.inputs.find(&y) == nullptr);
    b.graph_begin();
    b.begin();
    CHECK(!b.read(y, 8));
    b.end();
    b.graph_end();
    CHECK(b.written_back == 1);
    // after the announced graph a piece stands for itself again
    b.begin();
    b.make(x, 9, 2, true);
    b.end();
    CHECK(b.written_back == 2 && !b.read(x, 9));
}

// A graph that failed: its tensors are not looked at, not even at its end
void test_a_failed_graph_leaves_nothing() {
    Backend b;
    b.graph_begin();
    b.begin();
    const Tensor * gone = reinterpret_cast<const Tensor *>(uintptr_t(8));
    b.inputs.take(gone, 2, true, b.write());
    b.graph_end(false);
    CHECK(b.inputs.find(gone) == nullptr && b.written_back == 0);
    Tensor x;
    b.begin();
    b.make(x, 1, 1, true);
    CHECK(b.read(x, 1));
    b.end();
    CHECK(b.written_back == 0);
}

// The readers after the end of a graph find the values in the tensor
void test_a_graph_ends_before_the_last_reader() {
    Backend b;
    Tensor  x, y;
    b.begin();
    b.make(x, 5, 3, true);
    b.make(y, 6, 3, false);
    CHECK(b.read(x, 5) && b.read(y, 6));
    b.end();
    CHECK(b.written_back == 1);
    b.begin();
    CHECK(!b.read(x, 5) && !b.read(y, 6));
    b.end();
    CHECK(b.written_back == 1);
}

// A small video, then a large one: the tensors of the first are gone, and new ones can lie at the same addresses. A graph that
// failed did not even get to its end.
void test_a_graph_knows_nothing_of_the_one_before() {
    Backend b;
    for (bool failed : { false, true }) {
        auto graph = std::make_unique<std::vector<Tensor>>(2);
        b.begin();
        b.make((*graph)[0], 1, 1, true);
        b.make((*graph)[1], 2, 2, true);
        CHECK(b.read((*graph)[0], 1));
        if (!failed) {
            b.end();
            CHECK(b.written_back == 1);
        }
        const Tensor * same = &(*graph)[1];
        if (failed) {
            // write() would crash here: the beginning must not look at the tensors
            for (Entry & e : b.inputs.entries) {
                if (e.t != nullptr) {
                    e.t = same = reinterpret_cast<const Tensor *>(uintptr_t(8));
                }
            }
        }
        graph.reset();
        b.begin();
        CHECK(b.inputs.find(same) == nullptr && b.inputs.find(nullptr) == nullptr);
        Tensor x, y, z;
        b.make(x, 3, 1, true);
        b.make(y, 4, 1, true);
        CHECK(b.read(x, 3) && b.read(y, 4));
        b.make(z, 5, 1, true);
        CHECK(b.read(z, 5));
        b.end();
        CHECK(b.written_back == 1);
    }
}

int main() {
    test_all_readers_find_the_copy();
    test_uploads_do_not_take_a_copy_away();
    test_the_oldest_makes_room();
    test_a_copy_lives_through_the_pieces_of_a_graph();
    test_a_failed_graph_leaves_nothing();
    test_a_graph_ends_before_the_last_reader();
    test_a_graph_knows_nothing_of_the_one_before();
    std::printf("ok\n");
}
