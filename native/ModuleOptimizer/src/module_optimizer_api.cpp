#include "module_optimizer_api.h"
#include "module_optimizer.h"

#include <algorithm>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#ifdef USE_CUDA
extern "C" int TestCuda();
#endif
#ifdef USE_OPENCL
extern "C" int TestOpenCL();
#endif

namespace {

constexpr int kMaxModules = 4095;
constexpr int kMaxSolutionsLimit = 1000;
constexpr int kMaxPartCount = 64;

using AttrIdSet = std::unordered_set<int>;
using MinAttrMap = std::unordered_map<int, int>;

bool ValidateCount(const void* pointer, int32_t count) {
    return count >= 0 && (count == 0 || pointer != nullptr);
}

bool BuildInputs(
    const MoModuleInput* modules,
    int32_t module_count,
    std::vector<ModuleInfo>& out_modules) {
    if (module_count < 0 || module_count > kMaxModules) {
        return false;
    }
    if (module_count > 0 && modules == nullptr) {
        return false;
    }

    out_modules.clear();
    out_modules.reserve(static_cast<size_t>(module_count));
    for (int32_t i = 0; i < module_count; ++i) {
        const MoModuleInput& source = modules[i];
        if (source.part_count < 0 || source.part_count > kMaxPartCount) {
            return false;
        }
        if (source.part_count > 0 && source.parts == nullptr) {
            return false;
        }

        std::vector<ModulePart> parts;
        parts.reserve(static_cast<size_t>(source.part_count));
        for (int32_t j = 0; j < source.part_count; ++j) {
            const MoPartInput& source_part = source.parts[j];
            const char* part_name = source_part.name != nullptr ? source_part.name : "";
            parts.emplace_back(source_part.id, std::string(part_name), source_part.value);
        }
        out_modules.emplace_back(
            std::string(),
            source.config_id,
            source.uuid,
            source.quality,
            parts);
    }
    return true;
}

bool BuildAttrSet(const int32_t* ids, int32_t count, AttrIdSet& out) {
    if (!ValidateCount(ids, count)) {
        return false;
    }
    out.clear();
    out.reserve(static_cast<size_t>(count));
    for (int32_t i = 0; i < count; ++i) {
        out.insert(ids[i]);
    }
    return true;
}

bool BuildMinAttrMap(
    const int32_t* ids,
    const int32_t* values,
    int32_t count,
    MinAttrMap& out) {
    if (!ValidateCount(ids, count) || !ValidateCount(values, count)) {
        return false;
    }
    out.clear();
    out.reserve(static_cast<size_t>(count));
    for (int32_t i = 0; i < count; ++i) {
        if (values[i] > 0) {
            out[ids[i]] = values[i];
        }
    }
    return true;
}

MoFlatSolutions* AllocateResult(int32_t solution_count, int32_t combination_size) {
    if (solution_count < 0 || combination_size <= 0 || combination_size > 6) {
        return nullptr;
    }
    const size_t count = static_cast<size_t>(solution_count);
    const size_t columns = static_cast<size_t>(combination_size);
    const size_t score_bytes = count * sizeof(int32_t);
    const size_t index_bytes = count * columns * sizeof(int32_t);
    const size_t total_bytes = sizeof(MoFlatSolutions) + score_bytes + index_bytes;
    void* raw = std::malloc(total_bytes);
    if (raw == nullptr) {
        return nullptr;
    }
    auto* result = static_cast<MoFlatSolutions*>(raw);
    result->count = solution_count;
    result->combination_size = combination_size;
    auto* score_ptr = reinterpret_cast<int32_t*>(result + 1);
    result->scores = score_ptr;
    result->module_indices = reinterpret_cast<int32_t*>(
        reinterpret_cast<unsigned char*>(score_ptr) + score_bytes);
    return result;
}

MoFlatSolutions* BuildFlatResult(
    const std::vector<ModuleSolution>& solutions,
    const std::vector<ModuleInfo>& input_modules,
    int combination_size) {
    if (combination_size <= 0 || combination_size > 6) {
        return nullptr;
    }

    std::unordered_map<int64_t, size_t> uuid_to_index;
    uuid_to_index.reserve(input_modules.size());
    for (size_t i = 0; i < input_modules.size(); ++i) {
        uuid_to_index.emplace(input_modules[i].uuid, i);
    }

    const size_t max_count = solutions.size();
    MoFlatSolutions* result = AllocateResult(static_cast<int32_t>(max_count), combination_size);
    if (result == nullptr) {
        return nullptr;
    }

    int32_t written = 0;
    for (const ModuleSolution& solution : solutions) {
        if (solution.modules.size() != static_cast<size_t>(combination_size)) {
            continue;
        }
        bool valid = true;
        int32_t indices[6] = {0, 0, 0, 0, 0, 0};
        for (int j = 0; j < combination_size; ++j) {
            auto it = uuid_to_index.find(solution.modules[static_cast<size_t>(j)].uuid);
            if (it == uuid_to_index.end() || it->second > static_cast<size_t>(std::numeric_limits<int32_t>::max())) {
                valid = false;
                break;
            }
            indices[j] = static_cast<int32_t>(it->second);
        }
        if (!valid) {
            continue;
        }

        result->scores[written] = solution.score;
        for (int j = 0; j < combination_size; ++j) {
            result->module_indices[static_cast<size_t>(written) * static_cast<size_t>(combination_size) + static_cast<size_t>(j)] = indices[j];
        }
        ++written;
    }
    result->count = written;
    return result;
}

int32_t ClampMaxSolutions(int32_t value) {
    if (value <= 0) {
        return 1;
    }
    return std::min(value, kMaxSolutionsLimit);
}

int32_t ClampWorkers(int32_t value) {
    if (value <= 0) {
        return 1;
    }
    return std::min(value, 64);
}

} // namespace

extern "C" int32_t mo_test_cuda(void) {
#ifdef USE_CUDA
    try {
        return TestCuda() ? 1 : 0;
    } catch (...) {
        return 0;
    }
#else
    return 0;
#endif
}

extern "C" int32_t mo_test_opencl(void) {
#ifdef USE_OPENCL
    try {
        return TestOpenCL() ? 1 : 0;
    } catch (...) {
        return 0;
    }
#else
    return 0;
#endif
}

extern "C" MoFlatSolutions* mo_optimize_enumeration(
    const MoModuleInput* modules,
    int32_t module_count,
    const int32_t* target_attr_ids,
    int32_t target_count,
    const int32_t* exclude_attr_ids,
    int32_t exclude_count,
    const int32_t* min_attr_ids,
    const int32_t* min_attr_values,
    int32_t min_attr_count,
    int32_t max_solutions,
    int32_t max_workers,
    int32_t combination_size) {
    try {
        if (combination_size <= 0 || combination_size > 6) {
            return nullptr;
        }
        std::vector<ModuleInfo> input_modules;
        if (!BuildInputs(modules, module_count, input_modules)) {
            return nullptr;
        }
        AttrIdSet target_attrs;
        AttrIdSet exclude_attrs;
        MinAttrMap min_attrs;
        if (!BuildAttrSet(target_attr_ids, target_count, target_attrs) ||
            !BuildAttrSet(exclude_attr_ids, exclude_count, exclude_attrs) ||
            !BuildMinAttrMap(min_attr_ids, min_attr_values, min_attr_count, min_attrs)) {
            return nullptr;
        }

        const int solved_max = ClampMaxSolutions(max_solutions);
        const int workers = ClampWorkers(max_workers);
        std::vector<ModuleSolution> solutions = ModuleOptimizerCpp::StrategyEnumerationGPU(
            input_modules,
            target_attrs,
            exclude_attrs,
            min_attrs,
            solved_max,
            workers,
            combination_size);
        return BuildFlatResult(solutions, input_modules, combination_size);
    } catch (...) {
        return nullptr;
    }
}

extern "C" MoFlatSolutions* mo_optimize_beam_search(
    const MoModuleInput* modules,
    int32_t module_count,
    const int32_t* target_attr_ids,
    int32_t target_count,
    const int32_t* exclude_attr_ids,
    int32_t exclude_count,
    const int32_t* min_attr_ids,
    const int32_t* min_attr_values,
    int32_t min_attr_count,
    int32_t max_solutions,
    int32_t beam_width,
    int32_t expand_per_state,
    int32_t combination_size,
    int32_t max_workers) {
    try {
        if (combination_size <= 0 || combination_size > 6) {
            return nullptr;
        }
        std::vector<ModuleInfo> input_modules;
        if (!BuildInputs(modules, module_count, input_modules)) {
            return nullptr;
        }
        AttrIdSet target_attrs;
        AttrIdSet exclude_attrs;
        MinAttrMap min_attrs;
        if (!BuildAttrSet(target_attr_ids, target_count, target_attrs) ||
            !BuildAttrSet(exclude_attr_ids, exclude_count, exclude_attrs) ||
            !BuildMinAttrMap(min_attr_ids, min_attr_values, min_attr_count, min_attrs)) {
            return nullptr;
        }

        const int solved_max = ClampMaxSolutions(max_solutions);
        const int workers = ClampWorkers(max_workers);
        const int width = std::clamp(beam_width, 1, 100000);
        const int expand = std::clamp(expand_per_state, 0, 1000);
        std::vector<ModuleSolution> solutions = ModuleOptimizerCpp::StrategyBeamSearch(
            input_modules,
            target_attrs,
            exclude_attrs,
            min_attrs,
            solved_max,
            width,
            expand,
            combination_size,
            workers);
        return BuildFlatResult(solutions, input_modules, combination_size);
    } catch (...) {
        return nullptr;
    }
}

extern "C" void mo_free_solutions(MoFlatSolutions* result) {
    std::free(result);
}