// Tests of arq_uni_pc.hpp against the values of ComfyUI's own function (tests/test_arq_cache.py builds and runs this).
// Input: the start values, then for each run "steps", the sigmas and the expected result, as plain numbers.
#include <cmath>
#include <cstdio>
#include <fstream>
#include <string>
#include <vector>

#include "arq_uni_pc.hpp"

// the few operations the sampler asks of a tensor
struct Values {
    std::vector<double> v;
    bool empty() const { return v.empty(); }
};
static Values operator+(Values a, const Values& b) {
    for (size_t i = 0; i < a.v.size(); ++i)
        a.v[i] += b.v[i];
    return a;
}
static Values operator-(Values a, const Values& b) {
    for (size_t i = 0; i < a.v.size(); ++i)
        a.v[i] -= b.v[i];
    return a;
}
static Values operator*(Values a, float s) {
    for (auto& x : a.v)
        x *= s;
    return a;
}

int main(int argc, char** argv) {
    if (argc < 2)
        return 1;
    std::ifstream in(argv[1]);
    size_t width = 0;
    in >> width;
    Values start;
    start.v.resize(width);
    for (auto& x : start.v)
        in >> x;
    int steps = 0, runs = 0;
    while (in >> steps) {
        std::vector<float> sigmas(size_t(steps) + 1);
        for (auto& s : sigmas)
            in >> s;
        std::vector<double> expected(width);
        for (auto& x : expected)
            in >> x;
        int calls  = 0;
        auto model = [&](const Values& x, float sigma, int step) {
            if (step != ++calls)
                std::printf("step %d is call %d\n", step, calls);
            Values out = x;
            const double s = sigma;
            for (auto& v : out.v)
                v = std::tanh(v * 0.7 / (1 + s)) + 0.3 * std::sin(3 * s) * std::cos(v);
            return out;
        };
        const auto result = arq::sample_uni_pc(model, start, sigmas);
        if (calls != steps) {
            std::printf("%d steps ran the model %d times\n", steps, calls);
            return 1;
        }
        for (size_t i = 0; i < width; ++i)
            if (!(std::fabs(result.v[i] - expected[i]) < 2e-5)) {
                std::printf("%d steps, value %zu: %.9f, ComfyUI %.9f\n", steps, i, result.v[i], expected[i]);
                return 1;
            }
        // a model that stops (cancel) stops the sampler
        if (!arq::sample_uni_pc([](const Values&, float, int) { return Values{}; }, start, sigmas).empty())
            return 1;
        ++runs;
    }
    std::printf("%d runs\n", runs);
    return runs > 0 ? 0 : 1;
}
