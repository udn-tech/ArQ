// Tests of the parts of the reuse caches that need no GPU: arq_cache.hpp and arq_mod_file.hpp of patches/0001.
// Built and run by tests/test_arq_cache.py. argv[1]: an empty folder for the files.
#include <cstdio>
#include <string>
#include <thread>
#include <vector>

#include "arq_cache.hpp"
#include "arq_mod_file.hpp"

static int failed = 0;
#define CHECK(x)                                              \
    do {                                                      \
        if (!(x)) {                                           \
            std::printf("FAILED line %d: %s\n", __LINE__, #x); \
            ++failed;                                         \
        }                                                     \
    } while (0)

namespace fs   = std::filesystem;
namespace file = sd::arq_mod_file;
using Key      = std::vector<uint32_t>;

static void lru() {
    sd::ArqLruCache<std::string, int> cache;
    CHECK(cache.find(std::string("a")) == nullptr);
    CHECK(cache.put("a", 1, 40, 100) && cache.put("b", 2, 40, 100));
    CHECK(cache.find(std::string("a")) && *cache.find(std::string("a")) == 1);  // a is now the newer one
    CHECK(cache.put("c", 3, 40, 100));
    CHECK(cache.find(std::string("b")) == nullptr && cache.find(std::string("a")) && cache.find(std::string("c")));
    CHECK(cache.size() == 2 && cache.bytes() == 80);
    CHECK(!cache.put("big", 4, 101, 100) && cache.size() == 2);  // does not empty the cache for nothing
    CHECK(cache.put("a", 5, 60, 100) && *cache.find(std::string("a")) == 5 && cache.bytes() == 100);
    CHECK(cache.put("d", 6, 100, 100) && cache.size() == 1 && cache.bytes() == 100);
    cache.clear();
    CHECK(cache.size() == 0 && cache.bytes() == 0 && cache.find(std::string("d")) == nullptr);
}

static std::string slurp(const fs::path& path) {
    std::ifstream in(path, std::ios::binary);
    return std::string((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
}

static void spill(const fs::path& path, const std::string& bytes) {
    std::ofstream(path, std::ios::binary | std::ios::trunc) << bytes;
}

static void files(const fs::path& dir) {
    const uint64_t limit = 1 << 20;
    const std::string model = "model.safetensors|size|time|lora x 1.0";
    const Key t1{1, 0, 1, 0x447a0000}, t2{1, 0, 1, 0x447a0001};
    file::Values in{{3, 2}, {1.5f, -0.f, 3e-41f, 4.f, 5.f, 6.f}}, out;
    CHECK(!file::load(dir, model, t1, out));  // no folder yet
    CHECK(file::save(dir, model, t1, in, limit));
    CHECK(file::load(dir, model, t1, out));
    CHECK(out.shape == in.shape && out.data.size() == in.data.size());
    CHECK(std::memcmp(out.data.data(), in.data.data(), in.data.size() * sizeof(float)) == 0);  // bit for bit
    // anything that changes the values is another identity or key
    CHECK(!file::load(dir, model, t2, out));
    CHECK(!file::load(dir, "model.safetensors|size|time|lora x 0.9", t1, out));
    CHECK(!file::load(dir, "", t1, out));

    // a file whose name matches but whose contents are for something else (a hash collision) is not used
    const auto path  = file::file_of(dir, model, t1);
    const auto other = file::file_of(dir, "another model", t1);
    fs::copy_file(path, other);
    CHECK(!file::load(dir, "another model", t1, out));
    fs::remove(other);

    // damage: every length and a flipped bit anywhere are refused, and save() replaces the file
    const auto good = slurp(path);
    for (size_t size = 0; size < good.size(); ++size) {
        spill(path, good.substr(0, size));
        CHECK(!file::load(dir, model, t1, out));
    }
    spill(path, good + "x");
    CHECK(!file::load(dir, model, t1, out));
    for (size_t at = 0; at < good.size(); ++at) {
        auto bad = good;
        bad[at]  = static_cast<char>(bad[at] ^ 4);
        spill(path, bad);
        CHECK(!file::load(dir, model, t1, out));
    }
    CHECK(file::save(dir, model, t1, in, limit) && file::load(dir, model, t1, out));

    // the limit drops the file unused for longest and nothing that is not ours
    spill(dir / "notes.txt", std::string(5000, 'n'));
    const auto pause = [] { std::this_thread::sleep_for(std::chrono::milliseconds(20)); };
    pause();
    CHECK(file::save(dir, model, t2, in, limit));
    pause();
    CHECK(file::load(dir, model, t1, out));  // used after t2
    pause();
    CHECK(file::save(dir, model, Key{9}, in, 2 * good.size() + 16));
    CHECK(file::load(dir, model, t1, out) && file::load(dir, model, Key{9}, out) && !file::load(dir, model, t2, out));
    CHECK(fs::exists(dir / "notes.txt"));
    CHECK(!file::save(dir, model, t2, in, 10));  // over the limit alone: the others stay
    CHECK(file::load(dir, model, t1, out));
    for (const auto& entry : fs::directory_iterator(dir)) {
        CHECK(entry.path().extension() != ".part");
    }
    // a folder that cannot be made is no error, only no file
    CHECK(!file::save(dir / "notes.txt" / "x", model, t1, in, limit));
}

// The default place is next to the program, in a folder of any name, and nowhere else.
static void place(const fs::path& dir) {
#ifdef _WIN32
    _putenv_s("ARQ_MOD_CACHE_DIR", "");
#else
    unsetenv("ARQ_MOD_CACHE_DIR");
#endif
    const uint64_t limit = 1 << 20;
    const file::Values in{{1}, {2.f}};
    file::Values out;
    const auto engine = dir / fs::u8path("\xE3\x82\xA2\xE3\x83\x97\xE3\x83\xAA \xC3\xA9") / "bin";
    const auto cache  = file::default_dir(engine / "sd-server.exe");
    CHECK(cache == engine / "mod-cache");
    CHECK(file::default_dir(fs::path()).empty() && file::default_dir("sd-server.exe").empty());  // unknown: nothing is kept
#if defined(_WIN32) || defined(__linux__)
    CHECK(file::program_file().is_absolute() && fs::exists(file::program_file()));
    CHECK(file::default_dir() == file::program_file().parent_path() / "mod-cache");
#endif
    CHECK(!file::load(cache, "m", Key{1}, out) && !fs::exists(engine));  // looking makes no folder
    CHECK(file::save(cache, "m", Key{1}, in, limit) && file::load(cache, "m", Key{1}, out) && out.data == in.data);

    // a folder that takes no files: what is there is still read, nothing is written and nothing is thrown
    const auto locked = fs::perms::owner_read | fs::perms::owner_exec;
    fs::permissions(cache, locked);
    fs::permissions(engine, locked);
#ifndef _WIN32  // (there the permissions of a folder are not these)
    CHECK(!file::save(cache, "m", Key{2}, in, limit) && !file::load(cache, "m", Key{2}, out));
    CHECK(file::load(cache, "m", Key{1}, out));
    CHECK(!file::save(engine / "other", "m", Key{1}, in, limit) && !fs::exists(engine / "other"));
#endif
    fs::permissions(engine, fs::perms::owner_all);
    fs::permissions(cache, fs::perms::owner_all);

#ifdef _WIN32
    _putenv_s("ARQ_MOD_CACHE_DIR", "elsewhere");
#else
    setenv("ARQ_MOD_CACHE_DIR", "elsewhere", 1);
#endif
    CHECK(file::default_dir(engine / "sd-server.exe") == fs::path("elsewhere"));
}

int main(int argc, char** argv) {
    if (argc != 2) {
        return 2;
    }
    lru();
    files(fs::path(argv[1]) / "mod-cache");
    place(fs::path(argv[1]));
    std::printf(failed ? "%d checks failed\n" : "ok\n", failed);
    return failed ? 1 : 0;
}
