// Tests of arq_replaced.hpp: which of the models the server keeps a job replaces (tests/test_arq_cache.py builds and runs this).
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

#include "arq_replaced.hpp"

using arq::weights::ModelUse;
using arq::weights::replaced;

#define CHECK(condition)                                               \
    do {                                                               \
        if (!(condition)) {                                            \
            std::printf("line %d failed: %s\n", __LINE__, #condition); \
            std::exit(1);                                              \
        }                                                              \
    } while (0)

enum { DIT, TEXT, VAE, UPSCALER };

using Places = std::vector<size_t>;

int main() {
    const ModelUse dit16{DIT, "model a, 16 bit"}, dit8{DIT, "model a, 8 bit"}, other{DIT, "model b, 16 bit"};
    const ModelUse text{TEXT, "text encoder"}, vae{VAE, "vae"}, upscaler{UPSCALER, "upscaler"};

    // the first job, and the same job again: nothing goes
    CHECK(replaced({}, {dit16, text, vae}).empty());
    CHECK(replaced({dit16, text, vae}, {dit16, text, vae}).empty());

    // another precision or another model file: only the old diffusion model goes
    CHECK((replaced({dit16, dit8, text, vae}, {dit8, text, vae}) == Places{0}));
    CHECK((replaced({dit16, other, text, vae}, {other, text, vae}) == Places{0}));
    // and going back is the same again: the precision before is not kept
    CHECK((replaced({dit8, dit16, text, vae}, {dit16, text, vae}) == Places{0}));

    // the LoRA variants have the key of their model: they go with it, and stay with it
    CHECK((replaced({dit16, dit16, dit16, dit8, text}, {dit8, text}) == Places{0, 1, 2}));
    CHECK(replaced({dit16, dit16, text}, {dit16, text}).empty());

    // several old ones (kept by jobs that failed) go together
    CHECK((replaced({dit16, dit8, other}, {other}) == Places{0, 1}));

    // a model with its own text encoder and VAE in one file replaces all three
    CHECK((replaced({dit16, text, vae, other, {TEXT, "in b"}, {VAE, "in b"}}, {other, {TEXT, "in b"}, {VAE, "in b"}}) == Places{0, 1, 2}));

    // two diffusion models of one job (one for each device) both stay
    const ModelUse second{DIT, "model a, 16 bit, second device"};
    CHECK(replaced({dit16, second}, {dit16, second}).empty());
    CHECK((replaced({dit16, second, dit8}, {dit8}) == Places{0, 1}));

    // a kind the job does not load stays, whatever the others do
    CHECK((replaced({dit16, text, vae, upscaler, dit8}, {dit8}) == Places{0}));
    CHECK(replaced({dit16, text}, {vae}).empty());
    CHECK(replaced({dit16, text}, {}).empty());
    // the same key of another kind is another model
    CHECK((replaced({{TEXT, "one file"}, {DIT, "one file"}}, {{DIT, "one file"}, {TEXT, "x"}}) == Places{0}));

    // a kind that is loaded later under a key not known yet stays
    CHECK(replaced({dit16, dit8}, {dit8}, {DIT}).empty());
    CHECK((replaced({dit16, dit8, text}, {dit8, {TEXT, "new"}}, {DIT}) == Places{2}));

    // the line of the log
    const uint64_t mib = 1024 * 1024;
    const auto line    = arq::weights::describe_release(1, {30000 * mib, 900 * mib}, {8000 * mib, 100 * mib});
    CHECK(line == "released 1 replaced model before reading the new weights: 22000 MiB of main memory, 800 MiB of VRAM "
                  "(8000 MiB of weights stay in main memory)");
    CHECK(arq::weights::describe_release(2, {5 * mib, 0}, {6 * mib, mib}).find("released 2 replaced models before reading the new weights: 0 MiB "
                                                                              "of main memory, 0 MiB of VRAM") == 0);
    std::puts("ok");
}
