#define _CRT_SECURE_NO_WARNINGS
#include <stdint.h>
#include <stddef.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>

#ifdef _WIN32
#include <windows.h>
#include "onnxruntime_c_api.h"

// Minimal ONNX Runtime C API shim for PaddleOCR (PP-OCRv5).
// All preprocessing, DBNet connected-components/unclip, box sorting,
// dictionary loading, and CTC decoding live in pure Blood (src/ocr.blood).

typedef const OrtApiBase *(ORT_API_CALL *PFN_OrtGetApiBase)(void);

typedef struct {
    int initialized;
    wchar_t loaded_dir[MAX_PATH * 2];
    HMODULE h_ort;
    const OrtApi *api;
    OrtEnv *env;
    OrtMemoryInfo *mem_info;
    OrtSession *sessions[3]; // 0 = det, 1 = cls, 2 = rec
    char in_names[3][64];
    char out_names[3][64];
} OrtState;

static SRWLOCK g_ort_lock = SRWLOCK_INIT;
static OrtState g_ort = {0};

static void ort_release_status(const OrtApi *api, OrtStatus *st) {
    if (st) api->ReleaseStatus(st);
}

static int get_io_names(const OrtApi *api, OrtSession *sess, char *in_buf, size_t in_cap, char *out_buf, size_t out_cap) {
    OrtAllocator *alloc = NULL;
    OrtStatus *st = api->GetAllocatorWithDefaultOptions(&alloc);
    if (st) { api->ReleaseStatus(st); return -1; }
    char *iname = NULL;
    char *oname = NULL;
    st = api->SessionGetInputName(sess, 0, alloc, &iname);
    if (st) { api->ReleaseStatus(st); return -1; }
    st = api->SessionGetOutputName(sess, 0, alloc, &oname);
    if (st) {
        api->ReleaseStatus(st);
        (void)api->AllocatorFree(alloc, iname);
        return -1;
    }
    strncpy(in_buf, iname, in_cap - 1);
    in_buf[in_cap - 1] = '\0';
    strncpy(out_buf, oname, out_cap - 1);
    out_buf[out_cap - 1] = '\0';
    (void)api->AllocatorFree(alloc, iname);
    (void)api->AllocatorFree(alloc, oname);
    return 0;
}

int32_t scan_win_ort_init(const uint8_t *dir_utf8, size_t dir_len) {
    if (!dir_utf8 || dir_len == 0) return -1;
    wchar_t dir[MAX_PATH * 2];
    int dl = MultiByteToWideChar(CP_UTF8, 0, (const char *)dir_utf8, (int)dir_len, dir, MAX_PATH * 2 - 1);
    if (dl <= 0) return -1;
    dir[dl] = L'\0';

    AcquireSRWLockExclusive(&g_ort_lock);
    if (g_ort.initialized && wcscmp(g_ort.loaded_dir, dir) == 0) {
        ReleaseSRWLockExclusive(&g_ort_lock);
        return 0;
    }

    wchar_t dll_path[MAX_PATH * 2];
    wchar_t model_paths[3][MAX_PATH * 2];
    _snwprintf(dll_path, MAX_PATH * 2 - 1, L"%s\\onnxruntime.dll", dir); dll_path[MAX_PATH * 2 - 1] = L'\0';
    _snwprintf(model_paths[0], MAX_PATH * 2 - 1, L"%s\\ch_PP-OCRv5_mobile_det.onnx", dir); model_paths[0][MAX_PATH * 2 - 1] = L'\0';
    _snwprintf(model_paths[1], MAX_PATH * 2 - 1, L"%s\\ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx", dir); model_paths[1][MAX_PATH * 2 - 1] = L'\0';
    _snwprintf(model_paths[2], MAX_PATH * 2 - 1, L"%s\\latin_PP-OCRv5_rec_mobile_infer.onnx", dir); model_paths[2][MAX_PATH * 2 - 1] = L'\0';

    HMODULE h_ort = LoadLibraryExW(dll_path, NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!h_ort) { ReleaseSRWLockExclusive(&g_ort_lock); return -2; }

    PFN_OrtGetApiBase get_base = (PFN_OrtGetApiBase)GetProcAddress(h_ort, "OrtGetApiBase");
    if (!get_base) { FreeLibrary(h_ort); ReleaseSRWLockExclusive(&g_ort_lock); return -3; }
    const OrtApi *api = get_base()->GetApi(ORT_API_VERSION);
    if (!api) { FreeLibrary(h_ort); ReleaseSRWLockExclusive(&g_ort_lock); return -3; }

    OrtEnv *env = NULL;
    OrtSessionOptions *opts = NULL;
    OrtMemoryInfo *mem = NULL;
    OrtSession *sessions[3] = {NULL, NULL, NULL};
    char in_names[3][64];
    char out_names[3][64];

    OrtStatus *st = api->CreateEnv(ORT_LOGGING_LEVEL_ERROR, "ScanStudioPaddle", &env);
    if (st) { ort_release_status(api, st); FreeLibrary(h_ort); ReleaseSRWLockExclusive(&g_ort_lock); return -4; }

    st = api->CreateSessionOptions(&opts);
    if (st) goto fail;
    ort_release_status(api, api->SetIntraOpNumThreads(opts, 4));
    ort_release_status(api, api->SetSessionGraphOptimizationLevel(opts, ORT_ENABLE_ALL));

    st = api->CreateCpuMemoryInfo(OrtArenaAllocator, OrtMemTypeDefault, &mem);
    if (st) goto fail;

    for (int i = 0; i < 3; i++) {
        st = api->CreateSession(env, model_paths[i], opts, &sessions[i]);
        if (st) goto fail;
        if (get_io_names(api, sessions[i], in_names[i], 64, out_names[i], 64) != 0) goto fail;
    }

    api->ReleaseSessionOptions(opts);
    wcsncpy(g_ort.loaded_dir, dir, MAX_PATH * 2 - 1);
    g_ort.h_ort = h_ort;
    g_ort.api = api;
    g_ort.env = env;
    g_ort.mem_info = mem;
    for (int i = 0; i < 3; i++) {
        g_ort.sessions[i] = sessions[i];
        memcpy(g_ort.in_names[i], in_names[i], 64);
        memcpy(g_ort.out_names[i], out_names[i], 64);
    }
    g_ort.initialized = 1;
    ReleaseSRWLockExclusive(&g_ort_lock);
    return 0;

fail:
    ort_release_status(api, st);
    for (int i = 0; i < 3; i++) { if (sessions[i]) api->ReleaseSession(sessions[i]); }
    if (mem) api->ReleaseMemoryInfo(mem);
    if (opts) api->ReleaseSessionOptions(opts);
    if (env) api->ReleaseEnv(env);
    FreeLibrary(h_ort);
    ReleaseSRWLockExclusive(&g_ort_lock);
    return -5;
}

int64_t scan_win_ort_run_f32(
    int32_t model_id,
    const float *in_data, size_t in_len,
    int64_t n, int64_t c, int64_t h, int64_t w,
    float *out_data, size_t out_cap,
    int64_t *out_d0, int64_t *out_d1, int64_t *out_d2
) {
    if (model_id < 0 || model_id > 2 || !in_data || !out_data || !out_d0 || !out_d1 || !out_d2) return -1;
    AcquireSRWLockExclusive(&g_ort_lock);
    if (!g_ort.initialized) { ReleaseSRWLockExclusive(&g_ort_lock); return -2; }

    const OrtApi *api = g_ort.api;
    int64_t shape[4] = {n, c, h, w};
    OrtValue *in_tensor = NULL;
    OrtValue *out_tensor = NULL;
    OrtStatus *st = api->CreateTensorWithDataAsOrtValue(
        g_ort.mem_info, (void *)in_data, in_len * sizeof(float),
        shape, 4, ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT, &in_tensor
    );
    if (st) { ort_release_status(api, st); ReleaseSRWLockExclusive(&g_ort_lock); return -3; }

    const char *in_names[1] = { g_ort.in_names[model_id] };
    const char *out_names[1] = { g_ort.out_names[model_id] };
    st = api->Run(g_ort.sessions[model_id], NULL, in_names, (const OrtValue *const *)&in_tensor, 1, out_names, 1, &out_tensor);
    api->ReleaseValue(in_tensor);
    if (st || !out_tensor) { ort_release_status(api, st); ReleaseSRWLockExclusive(&g_ort_lock); return -4; }

    *out_d0 = 0; *out_d1 = 0; *out_d2 = 0;
    size_t total = 1;
    OrtTensorTypeAndShapeInfo *info = NULL;
    st = api->GetTensorTypeAndShape(out_tensor, &info);
    if (!st && info) {
        size_t ndims = 0;
        int64_t dims[8] = {0};
        OrtStatus *st_n = api->GetDimensionsCount(info, &ndims);
        if (!st_n && ndims > 0 && ndims <= 8) {
            OrtStatus *st_d = api->GetDimensions(info, dims, ndims);
            if (!st_d) {
                if (ndims >= 1) *out_d0 = dims[0];
                if (ndims >= 2) *out_d1 = dims[1];
                if (ndims >= 3) *out_d2 = dims[2];
                for (size_t i = 0; i < ndims; i++) {
                    if (dims[i] <= 0) { total = 0; break; }
                    total *= (size_t)dims[i];
                }
            }
            ort_release_status(api, st_d);
        }
        ort_release_status(api, st_n);
        api->ReleaseTensorTypeAndShapeInfo(info);
    } else {
        ort_release_status(api, st);
        total = 0;
    }

    float *raw = NULL;
    st = api->GetTensorMutableData(out_tensor, (void **)&raw);
    int64_t ret = -5;
    if (!st && raw && total > 0 && total <= out_cap) {
        memcpy(out_data, raw, total * sizeof(float));
        ret = (int64_t)total;
    } else {
        ort_release_status(api, st);
    }

    api->ReleaseValue(out_tensor);
    ReleaseSRWLockExclusive(&g_ort_lock);
    return ret;
}

#else
int32_t scan_win_ort_init(const uint8_t *a, size_t b) { (void)a;(void)b; return -2; }
int64_t scan_win_ort_run_f32(int32_t a, const float *b, size_t c, int64_t d, int64_t e, int64_t f, int64_t g, float *h, size_t i, int64_t *j, int64_t *k, int64_t *l) {
    (void)a;(void)b;(void)c;(void)d;(void)e;(void)f;(void)g;(void)h;(void)i;(void)j;(void)k;(void)l; return -2;
}
#endif
