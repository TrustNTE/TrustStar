#pragma once

#include <stdint.h>

#ifdef _WIN32
#if defined(MODULE_OPTIMIZER_NATIVE_EXPORTS)
#define MO_API __declspec(dllexport)
#else
#define MO_API __declspec(dllimport)
#endif
#else
#define MO_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct MoPartInput {
    int32_t id;
    int32_t value;
    const char* name;
} MoPartInput;

typedef struct MoModuleInput {
    int32_t config_id;
    int64_t uuid;
    int32_t quality;
    const MoPartInput* parts;
    int32_t part_count;
} MoModuleInput;

/// 连续内存块承载的结果对象，必须由调用方通过 mo_free_solutions 释放。
typedef struct MoFlatSolutions {
    int32_t count;
    int32_t combination_size;
    int32_t* scores;
    int32_t* module_indices;
} MoFlatSolutions;

MO_API int32_t mo_test_cuda(void);
MO_API int32_t mo_test_opencl(void);

MO_API MoFlatSolutions* mo_optimize_enumeration(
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
    int32_t combination_size);

MO_API MoFlatSolutions* mo_optimize_beam_search(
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
    int32_t max_workers);

MO_API void mo_free_solutions(MoFlatSolutions* result);

#ifdef __cplusplus
}
#endif