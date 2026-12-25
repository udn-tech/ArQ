// Tests of the store that keeps the prefix K/V of Qwen-Image 2.1 from one job to the next: arq_prefix_store.hpp of
// patches/qwen21/0001. Built and run by tests/test_arq_cache.py.
#include <cstdio>
#include <string>

#include "arq_prefix_store.hpp"

static int failed = 0;
#define CHECK(x)                                              \
    do {                                                      \
        if (!(x)) {                                           \
            std::printf("FAILED line %d: %s\n", __LINE__, #x); \
            ++failed;                                         \
        }                                                     \
    } while (0)

static const int runner_a = 0, runner_b = 0;

// The bytes of a key are 8 per setting plus its inputs: 16 here for texts of 4 letters and pictures of 4.
static sd::ArqPrefixKey key(const void* owner, const std::string& text, const std::string& picture, int64_t size = 64) {
    sd::ArqPrefixKey k;
    k.owner    = owner;
    k.settings = {size};
    k.add(text.data(), text.size());
    k.add(picture.data(), picture.size());
    return k;
}

static sd::ArqPrefixValues values(uint8_t fill, size_t bytes = 84) {
    sd::ArqPrefixValues v;
    v.data.reset(new uint8_t[bytes]);
    std::memset(v.data.get(), fill, bytes);
    v.bytes = bytes;
    return v;
}

// Only an equal text, picture, size and runner finds the values.
static void keys() {
    sd::ArqPrefixStore store;
    CHECK(store.find(key(&runner_a, "text", "cat1")) == nullptr);
    CHECK(store.put(key(&runner_a, "text", "cat1"), values(7), 1000));
    const auto kept = store.find(key(&runner_a, "text", "cat1"));
    CHECK(kept != nullptr && kept->bytes == 84 && kept->data[0] == 7 && kept->data[83] == 7);
    CHECK(store.find(key(&runner_a, "test", "cat1")) == nullptr);
    CHECK(store.find(key(&runner_a, "text", "cat2")) == nullptr);
    CHECK(store.find(key(&runner_a, "text", "cat1", 32)) == nullptr);
    CHECK(store.find(key(&runner_b, "text", "cat1")) == nullptr);
    CHECK(store.find(key(&runner_a, "textc", "at1")) == nullptr);  // the same letters, split elsewhere
}

static void limits() {
    sd::ArqPrefixStore store;  // every entry is 100 bytes
    CHECK(store.put(key(&runner_a, "aaaa", "cat1"), values(1), 250) && store.bytes() == 100);
    CHECK(store.put(key(&runner_a, "bbbb", "cat1"), values(2), 250) && store.bytes() == 200);
    CHECK(store.find(key(&runner_a, "aaaa", "cat1")) != nullptr);  // now the newer one
    CHECK(store.put(key(&runner_a, "cccc", "cat1"), values(3), 250) && store.size() == 2);
    CHECK(store.find(key(&runner_a, "bbbb", "cat1")) == nullptr && store.find(key(&runner_a, "aaaa", "cat1")) != nullptr);
    CHECK(!store.put(key(&runner_a, "dddd", "cat1"), values(4), 99) && store.size() == 2);  // drops nothing for nothing
    CHECK(!store.make_room(251, 250) && store.size() == 2);
    CHECK(store.make_room(100, 200) && store.size() == 1 && store.find(key(&runner_a, "aaaa", "cat1")) != nullptr);
    CHECK(store.put(key(&runner_a, "aaaa", "cat1"), values(5), 250) && store.size() == 1 && store.bytes() == 100);
    CHECK(store.find(key(&runner_a, "aaaa", "cat1"))->data[0] == 5);
    CHECK(store.make_room(0, 0) && store.size() == 0 && store.bytes() == 0);
}

// A runner that goes away (other weights or LoRAs) takes its entries along; a job that reads one keeps it alive.
static void drops() {
    sd::ArqPrefixStore store;
    CHECK(!store.clear());
    CHECK(store.put(key(&runner_a, "aaaa", "cat1"), values(1), 1000) && store.put(key(&runner_a, "bbbb", "cat1"), values(2), 1000));
    CHECK(store.put(key(&runner_b, "aaaa", "cat1"), values(3), 1000) && store.bytes() == 300);
    store.drop_owner(&runner_a);
    CHECK(store.size() == 1 && store.bytes() == 100 && store.find(key(&runner_a, "aaaa", "cat1")) == nullptr);
    const auto kept = store.find(key(&runner_b, "aaaa", "cat1"));
    CHECK(store.clear() && store.bytes() == 0 && store.size() == 0);
    CHECK(kept != nullptr && kept->data[0] == 3);
}

int main() {
    keys();
    limits();
    drops();
    if (failed == 0) {
        std::printf("ok\n");
    }
    return failed != 0;
}
