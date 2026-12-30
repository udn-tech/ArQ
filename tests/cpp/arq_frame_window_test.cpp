// Tests of arq_frame_window.hpp: which attention ops of a video see only some of the frames, and of arq-kept.hpp: when a copy
// of a weight can be left out (tests/test_arq_cache.py builds and runs this).
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <memory>
#include <vector>

// The parts of ggml.h the headers use
constexpr int GGML_MAX_OP_PARAMS = 64;
enum ggml_op { GGML_OP_NONE, GGML_OP_VIEW, GGML_OP_CONT, GGML_OP_RESHAPE, GGML_OP_MUL_MAT, GGML_OP_FLASH_ATTN_EXT };
struct ggml_tensor {
    ggml_op op         = GGML_OP_NONE;
    int64_t ne[4]      = {1, 1, 1, 1};
    int32_t op_params[GGML_MAX_OP_PARAMS / sizeof(int32_t)] = {};
    ggml_tensor* src[10] = {};
    int from = 0, to = 0;  // the memory
};
struct ggml_cgraph {
    std::vector<ggml_tensor*> nodes;
    int n_nodes = 0;
};
inline int ggml_graph_n_nodes(ggml_cgraph* g) { return g->n_nodes; }
inline ggml_tensor* ggml_graph_node(ggml_cgraph* g, int i) { return g->nodes[i]; }

#include "arq-kept.hpp"
#include "arq_frame_window.hpp"

#define CHECK(condition)                                               \
    do {                                                               \
        if (!(condition)) {                                            \
            std::printf("line %d failed: %s\n", __LINE__, #condition); \
            std::exit(1);                                              \
        }                                                              \
    } while (0)

using namespace arq::frames;

struct Graph {
    ggml_cgraph g;
    std::vector<std::unique_ptr<ggml_tensor>> all;

    ggml_tensor* add(ggml_op op, ggml_tensor* a = nullptr, ggml_tensor* b = nullptr) {
        all.push_back(std::make_unique<ggml_tensor>());
        ggml_tensor* t = all.back().get();
        t->op = op, t->src[0] = a, t->src[1] = b;
        if (op != GGML_OP_NONE) {
            g.nodes.push_back(t), g.n_nodes++;
        }
        return t;
    }
    // query and key of these lengths, and what follows the op in ggml_ext_attention_ext()
    ggml_tensor* attention(int64_t query, int64_t key) {
        ggml_tensor *q = add(GGML_OP_NONE), *k = add(GGML_OP_NONE);
        q->ne[1] = query, k->ne[1] = key;
        return add(GGML_OP_RESHAPE, add(GGML_OP_CONT, add(GGML_OP_VIEW, add(GGML_OP_FLASH_ATTN_EXT, q, k))));
    }
};

// Blocks of a self-attention and a cross-attention; what each sees: 1 = a window
static void run(int num_layers, int64_t frame_tokens, int64_t frames, int64_t text, std::vector<int>& self, std::vector<int>& cross) {
    Graph graph;
    const int64_t tokens = frame_tokens * frames;
    for (int i = 0; i < num_layers; ++i) {
        ggml_tensor* out = graph.attention(tokens, tokens);
        mark_self_attention(out);
        graph.add(GGML_OP_MUL_MAT, out, out);
        graph.attention(tokens, text);
    }
    CHECK(mark_frame_window(&graph.g, frame_tokens, frames, num_layers, 2, 3) == num_layers);
    bool is_self = true;
    for (ggml_tensor* node : graph.g.nodes) {
        if (node->op != GGML_OP_FLASH_ATTN_EXT) {
            CHECK(node->op_params[LAST] == 0);
            continue;
        }
        const bool window = node->op_params[LAST] == FRAME_WINDOW;
        CHECK(!window || (node->op_params[LAST - 1] == frame_tokens && node->op_params[LAST - 2] == 2 && node->op_params[LAST - 3] == 3));
        CHECK(is_self || node->op_params[LAST] == 0);  // nothing at all on the text side
        (is_self ? self : cross).push_back(window);
        is_self = !is_self;
    }
}

static void windows() {
    // 832x480 with 81 frames; and 256x256 with 29 frames of the 5B model, which has as many tokens as the text: 8 * 8 * 8 = 512
    const int64_t sizes[][2] = {{1560, 21}, {64, 8}};
    for (int num_layers : {30, 40}) {
        for (const auto& size : sizes) {
            std::vector<int> self, cross;
            run(num_layers, size[0], size[1], 512, self, cross);
            CHECK(int(self.size()) == num_layers && int(cross.size()) == num_layers);
            for (int i = 0; i < num_layers; ++i) {
                const bool whole = i == 0 || i == 9 || i == 19 || i == 29 || i == 39;
                CHECK(self[i] == !whole);
                CHECK(cross[i] == 0);
            }
        }
    }
}

static void kept() {
    auto runs     = [](const ggml_tensor* t) { return t->op != GGML_OP_VIEW; };
    auto overlaps = [](const ggml_tensor* a, const ggml_tensor* b) { return a->from < b->to && b->from < a->to; };
    // 0: the copy, 1: some op, 2: a view, 3: the linear, 4: its bias, 5 and 6: ops after it
    auto ok = [&](int node, int from, int to, int ahead) {
        Graph graph;
        ggml_tensor* weight = graph.add(GGML_OP_NONE);
        weight->from = 100, weight->to = 200;
        for (int i = 0; i < 7; ++i) {
            ggml_tensor* t = graph.add(i == 2 ? GGML_OP_VIEW : GGML_OP_MUL_MAT);
            t->from = 1000 + 100 * i, t->to = t->from + 100;
        }
        graph.g.nodes[node]->from = from, graph.g.nodes[node]->to = to;
        return ggml_sycl_arq_kept(graph.g, weight, 0, 4, ahead, runs, overlaps);
    };
    CHECK(ok(1, 200, 300, 0) && ok(1, 0, 100, 0));          // beside it
    CHECK(!ok(1, 150, 160, 0) && !ok(1, 0, 101, 0));        // written between the copy and the linear
    CHECK(!ok(3, 199, 300, 0) && !ok(4, 100, 200, 0));      // the linear's own output, and that of the last node it takes over
    CHECK(ok(2, 100, 200, 0));                              // a view writes nothing
    CHECK(ok(0, 100, 200, 0));                              // the copy itself is left out
    CHECK(ok(5, 100, 200, 0) && !ok(5, 100, 200, 1) && ok(6, 100, 200, 1) && !ok(6, 100, 200, 64));
}

int main() {
    windows();
    kept();
    std::puts("ok");
    return 0;
}
