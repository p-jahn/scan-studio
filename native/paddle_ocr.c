#define _CRT_SECURE_NO_WARNINGS
#include <stdint.h>
#include <stddef.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>
#include <math.h>

#ifdef _WIN32
#include <windows.h>
#include "onnxruntime_c_api.h"

typedef const OrtApiBase *(ORT_API_CALL *PFN_OrtGetApiBase)(void);

typedef struct {
    int initialized;
    wchar_t loaded_dir[MAX_PATH * 2];
    HMODULE h_ort;
    const OrtApi *api;
    OrtEnv *env;
    OrtMemoryInfo *mem_info;
    OrtSession *det_sess;
    OrtSession *cls_sess;
    OrtSession *rec_sess;
    char det_in[64], det_out[64];
    char cls_in[64], cls_out[64];
    char rec_in[64], rec_out[64];
    char **dict;
    size_t dict_len;
} PaddleState;

static SRWLOCK g_paddle_lock = SRWLOCK_INIT;
static PaddleState g_paddle = {0};

static void ort_check_release(const OrtApi *api, OrtStatus *st) {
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

static int load_dict(const wchar_t *path, char ***out_dict, size_t *out_len) {
    FILE *f = _wfopen(path, L"rb");
    if (!f) return -1;
    fseek(f, 0, SEEK_END);
    long sz = ftell(f);
    fseek(f, 0, SEEK_SET);
    if (sz <= 0 || sz > 4 * 1024 * 1024) { fclose(f); return -1; }
    char *buf = (char *)malloc((size_t)sz + 1);
    if (!buf) { fclose(f); return -1; }
    size_t rd = fread(buf, 1, (size_t)sz, f);
    fclose(f);
    buf[rd] = '\0';

    size_t cap = 1024, cnt = 0;
    char **lines = (char **)malloc(cap * sizeof(char *));
    if (!lines) { free(buf); return -1; }
    char *p = buf;
    while (*p) {
        char *start = p;
        while (*p && *p != '\n' && *p != '\r') p++;
        size_t len = (size_t)(p - start);
        if (*p == '\r') p++;
        if (*p == '\n') p++;
        if (cnt == cap) {
            cap *= 2;
            char **nl = (char **)realloc(lines, cap * sizeof(char *));
            if (!nl) {
                for (size_t k = 0; k < cnt; k++) free(lines[k]);
                free(lines);
                free(buf);
                return -1;
            }
            lines = nl;
        }
        char *copy = (char *)malloc(len + 1);
        if (!copy) {
            for (size_t k = 0; k < cnt; k++) free(lines[k]);
            free(lines);
            free(buf);
            return -1;
        }
        memcpy(copy, start, len);
        copy[len] = '\0';
        lines[cnt++] = copy;
    }
    free(buf);
    *out_dict = lines;
    *out_len = cnt;
    return 0;
}

static int ensure_paddle_init(const wchar_t *dir) {
    if (g_paddle.initialized && wcscmp(g_paddle.loaded_dir, dir) == 0) return 0;

    wchar_t dll_path[MAX_PATH * 2];
    wchar_t det_path[MAX_PATH * 2];
    wchar_t cls_path[MAX_PATH * 2];
    wchar_t rec_path[MAX_PATH * 2];
    wchar_t dict_path[MAX_PATH * 2];
    _snwprintf(dll_path,  MAX_PATH * 2 - 1, L"%s\\onnxruntime.dll", dir); dll_path[MAX_PATH * 2 - 1] = L'\0';
    _snwprintf(det_path,  MAX_PATH * 2 - 1, L"%s\\ch_PP-OCRv5_mobile_det.onnx", dir); det_path[MAX_PATH * 2 - 1] = L'\0';
    _snwprintf(cls_path,  MAX_PATH * 2 - 1, L"%s\\ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx", dir); cls_path[MAX_PATH * 2 - 1] = L'\0';
    _snwprintf(rec_path,  MAX_PATH * 2 - 1, L"%s\\latin_PP-OCRv5_rec_mobile_infer.onnx", dir); rec_path[MAX_PATH * 2 - 1] = L'\0';
    _snwprintf(dict_path, MAX_PATH * 2 - 1, L"%s\\ppocrv5_latin_dict.txt", dir); dict_path[MAX_PATH * 2 - 1] = L'\0';

    HMODULE h_ort = LoadLibraryExW(dll_path, NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!h_ort) return -2; // Not installed / missing DLL

    PFN_OrtGetApiBase get_base = (PFN_OrtGetApiBase)GetProcAddress(h_ort, "OrtGetApiBase");
    if (!get_base) { FreeLibrary(h_ort); return -3; }
    const OrtApi *api = get_base()->GetApi(ORT_API_VERSION);
    if (!api) { FreeLibrary(h_ort); return -3; }

    OrtEnv *env = NULL;
    OrtSessionOptions *opts = NULL;
    OrtMemoryInfo *mem = NULL;
    OrtSession *det = NULL, *cls = NULL, *rec = NULL;
    char **dict = NULL;
    size_t dict_len = 0;

    OrtStatus *st = api->CreateEnv(ORT_LOGGING_LEVEL_ERROR, "ScanStudioPaddle", &env);
    if (st) { ort_check_release(api, st); FreeLibrary(h_ort); return -4; }

    st = api->CreateSessionOptions(&opts);
    if (st) goto fail;
    ort_check_release(api, api->SetIntraOpNumThreads(opts, 4));
    ort_check_release(api, api->SetSessionGraphOptimizationLevel(opts, ORT_ENABLE_ALL));

    st = api->CreateCpuMemoryInfo(OrtArenaAllocator, OrtMemTypeDefault, &mem);
    if (st) goto fail;

    st = api->CreateSession(env, det_path, opts, &det);
    if (st) goto fail;
    st = api->CreateSession(env, cls_path, opts, &cls);
    if (st) goto fail;
    st = api->CreateSession(env, rec_path, opts, &rec);
    if (st) goto fail;

    if (get_io_names(api, det, g_paddle.det_in, 64, g_paddle.det_out, 64) != 0) goto fail;
    if (get_io_names(api, cls, g_paddle.cls_in, 64, g_paddle.cls_out, 64) != 0) goto fail;
    if (get_io_names(api, rec, g_paddle.rec_in, 64, g_paddle.rec_out, 64) != 0) goto fail;
    if (load_dict(dict_path, &dict, &dict_len) != 0) goto fail;

    api->ReleaseSessionOptions(opts);
    wcsncpy(g_paddle.loaded_dir, dir, MAX_PATH * 2 - 1);
    g_paddle.h_ort = h_ort;
    g_paddle.api = api;
    g_paddle.env = env;
    g_paddle.mem_info = mem;
    g_paddle.det_sess = det;
    g_paddle.cls_sess = cls;
    g_paddle.rec_sess = rec;
    g_paddle.dict = dict;
    g_paddle.dict_len = dict_len;
    g_paddle.initialized = 1;
    return 0;

fail:
    ort_check_release(api, st);
    if (rec) api->ReleaseSession(rec);
    if (cls) api->ReleaseSession(cls);
    if (det) api->ReleaseSession(det);
    if (mem) api->ReleaseMemoryInfo(mem);
    if (opts) api->ReleaseSessionOptions(opts);
    if (env) api->ReleaseEnv(env);
    FreeLibrary(h_ort);
    return -5;
}

typedef struct {
    float x0, y0, x1, y1;
} DetBox;

static int cmp_box_y(const void *a, const void *b) {
    const DetBox *ba = (const DetBox *)a;
    const DetBox *bb = (const DetBox *)b;
    if (ba->y0 < bb->y0) return -1;
    if (ba->y0 > bb->y0) return 1;
    if (ba->x0 < bb->x0) return -1;
    if (ba->x0 > bb->x0) return 1;
    return 0;
}

static int cmp_box_x(const void *a, const void *b) {
    const DetBox *ba = (const DetBox *)a;
    const DetBox *bb = (const DetBox *)b;
    if (ba->x0 < bb->x0) return -1;
    if (ba->x0 > bb->x0) return 1;
    if (ba->y0 < bb->y0) return -1;
    if (ba->y0 > bb->y0) return 1;
    return 0;
}

static void sort_boxes_reading_order(DetBox *boxes, size_t n) {
    if (n <= 1) return;
    qsort(boxes, n, sizeof(DetBox), cmp_box_y);
    size_t i = 0;
    while (i < n) {
        float line_y0 = boxes[i].y0;
        float line_h = boxes[i].y1 - boxes[i].y0;
        if (line_h < 4.0f) line_h = 4.0f;
        size_t j = i + 1;
        while (j < n && (boxes[j].y0 - line_y0) <= line_h * 0.5f) {
            j++;
        }
        if (j - i > 1) {
            qsort(boxes + i, j - i, sizeof(DetBox), cmp_box_x);
        }
        i = j;
    }
}

static void sample_bilinear_rgb(
    const uint8_t *rgba, uint32_t sw, uint32_t sh,
    float fx, float fy, float *r, float *g, float *b
) {
    if (fx < 0.0f) fx = 0.0f;
    if (fy < 0.0f) fy = 0.0f;
    if (fx > (float)(sw - 1)) fx = (float)(sw - 1);
    if (fy > (float)(sh - 1)) fy = (float)(sh - 1);
    uint32_t x0 = (uint32_t)fx;
    uint32_t y0 = (uint32_t)fy;
    uint32_t x1 = x0 + 1 < sw ? x0 + 1 : x0;
    uint32_t y1 = y0 + 1 < sh ? y0 + 1 : y0;
    float dx = fx - (float)x0;
    float dy = fy - (float)y0;
    const uint8_t *p00 = rgba + ((size_t)y0 * sw + x0) * 4;
    const uint8_t *p10 = rgba + ((size_t)y0 * sw + x1) * 4;
    const uint8_t *p01 = rgba + ((size_t)y1 * sw + x0) * 4;
    const uint8_t *p11 = rgba + ((size_t)y1 * sw + x1) * 4;
    float w00 = (1.0f - dx) * (1.0f - dy);
    float w10 = dx * (1.0f - dy);
    float w01 = (1.0f - dx) * dy;
    float w11 = dx * dy;
    *r = p00[0] * w00 + p10[0] * w10 + p01[0] * w01 + p11[0] * w11;
    *g = p00[1] * w00 + p10[1] * w10 + p01[1] * w01 + p11[1] * w11;
    *b = p00[2] * w00 + p10[2] * w10 + p01[2] * w01 + p11[2] * w11;
}

int64_t scan_win_paddle_ocr_rgba(
    const uint8_t *dir_utf8, size_t dir_len,
    const uint8_t *rgba, size_t rgba_len, uint32_t width, uint32_t height,
    uint8_t *out_buf, size_t out_cap
) {
    if (!dir_utf8 || dir_len == 0 || !rgba || rgba_len < (size_t)width * (size_t)height * 4 || width == 0 || height == 0) {
        return -1;
    }

    wchar_t wdir[MAX_PATH * 2];
    int dl = MultiByteToWideChar(CP_UTF8, 0, (const char *)dir_utf8, (int)dir_len, wdir, MAX_PATH * 2 - 1);
    if (dl <= 0) return -1;
    wdir[dl] = L'\0';

    AcquireSRWLockExclusive(&g_paddle_lock);

    int init_rc = ensure_paddle_init(wdir);
    if (init_rc != 0) {
        ReleaseSRWLockExclusive(&g_paddle_lock);
        return (int64_t)init_rc;
    }

    const OrtApi *api = g_paddle.api;

    // ── Stage 1: DBNet Text Detection ───────────────────────────────────────
    uint32_t max_side = 1536;
    uint32_t longest = width >= height ? width : height;
    float det_scale = longest > max_side ? (float)max_side / (float)longest : 1.0f;
    uint32_t dw = (uint32_t)(((int)(width * det_scale) + 31) / 32) * 32;
    uint32_t dh = (uint32_t)(((int)(height * det_scale) + 31) / 32) * 32;
    if (dw < 32) dw = 32;
    if (dh < 32) dh = 32;

    size_t det_plane = (size_t)dw * (size_t)dh;
    float *det_in = (float *)malloc(det_plane * 3 * sizeof(float));
    if (!det_in) { ReleaseSRWLockExclusive(&g_paddle_lock); return -1; }

    // PP-OCRv5 det normalization (BGR order with ImageNet mean/std)
    const float mean_b = 0.406f, mean_g = 0.456f, mean_r = 0.485f;
    const float std_b  = 0.225f, std_g  = 0.224f, std_r  = 0.229f;
    float sx_det = (float)width / (float)dw;
    float sy_det = (float)height / (float)dh;
    for (uint32_t y = 0; y < dh; y++) {
        float fy = ((float)y + 0.5f) * sy_det - 0.5f;
        for (uint32_t x = 0; x < dw; x++) {
            float fx = ((float)x + 0.5f) * sx_det - 0.5f;
            float r, g, b;
            sample_bilinear_rgb(rgba, width, height, fx, fy, &r, &g, &b);
            size_t idx = (size_t)y * dw + x;
            det_in[idx]                 = (b / 255.0f - mean_b) / std_b;
            det_in[det_plane + idx]     = (g / 255.0f - mean_g) / std_g;
            det_in[2 * det_plane + idx] = (r / 255.0f - mean_r) / std_r;
        }
    }

    int64_t det_shape[4] = {1, 3, (int64_t)dh, (int64_t)dw};
    OrtValue *det_tensor = NULL;
    OrtValue *det_out_tensor = NULL;
    OrtStatus *st = api->CreateTensorWithDataAsOrtValue(g_paddle.mem_info, det_in, det_plane * 3 * sizeof(float), det_shape, 4, ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT, &det_tensor);
    if (st) { ort_check_release(api, st); free(det_in); ReleaseSRWLockExclusive(&g_paddle_lock); return -1; }

    const char *det_in_names[1]  = { g_paddle.det_in };
    const char *det_out_names[1] = { g_paddle.det_out };
    st = api->Run(g_paddle.det_sess, NULL, det_in_names, (const OrtValue *const *)&det_tensor, 1, det_out_names, 1, &det_out_tensor);
    api->ReleaseValue(det_tensor);
    free(det_in);
    if (st || !det_out_tensor) {
        ort_check_release(api, st);
        ReleaseSRWLockExclusive(&g_paddle_lock);
        return -1;
    }

    float *prob_map = NULL;
    api->GetTensorMutableData(det_out_tensor, (void **)&prob_map);

    // Connected components on prob_map > 0.3
    uint8_t *visited = (uint8_t *)calloc(det_plane, 1);
    uint32_t *queue = (uint32_t *)malloc(det_plane * sizeof(uint32_t));
    DetBox *boxes = (DetBox *)malloc(2048 * sizeof(DetBox));
    size_t box_count = 0;

    if (visited && queue && boxes && prob_map) {
        for (uint32_t y = 0; y < dh; y++) {
            for (uint32_t x = 0; x < dw; x++) {
                size_t start = (size_t)y * dw + x;
                if (visited[start] || prob_map[start] < 0.3f) continue;
                visited[start] = 1;
                size_t qh = 0, qt = 0;
                queue[qt++] = (uint32_t)start;
                uint32_t min_x = x, max_x = x, min_y = y, max_y = y;
                float score_sum = 0.0f;
                size_t area = 0;
                while (qh < qt) {
                    uint32_t cur = queue[qh++];
                    uint32_t cy = cur / dw;
                    uint32_t cx = cur % dw;
                    score_sum += prob_map[cur];
                    area++;
                    if (cx < min_x) min_x = cx;
                    if (cx > max_x) max_x = cx;
                    if (cy < min_y) min_y = cy;
                    if (cy > max_y) max_y = cy;
                    const int dx4[4] = {-1, 1, 0, 0};
                    const int dy4[4] = {0, 0, -1, 1};
                    for (int k = 0; k < 4; k++) {
                        int nx = (int)cx + dx4[k];
                        int ny = (int)cy + dy4[k];
                        if (nx < 0 || ny < 0 || nx >= (int)dw || ny >= (int)dh) continue;
                        size_t ni = (size_t)ny * dw + (size_t)nx;
                        if (!visited[ni] && prob_map[ni] >= 0.3f) {
                            visited[ni] = 1;
                            queue[qt++] = (uint32_t)ni;
                        }
                    }
                }
                uint32_t bw = max_x - min_x + 1;
                uint32_t bh = max_y - min_y + 1;
                float mean_score = score_sum / (float)area;
                if (area >= 8 && bw >= 3 && bh >= 3 && mean_score >= 0.45f && box_count < 2048) {
                    // DBNet unclip expansion proportional to min(bw, bh)
                    float unclip = (float)(bh < bw ? bh : bw) * 0.45f;
                    float pad_x = unclip * 1.1f;
                    float pad_y = unclip * 0.85f;
                    float x0 = ((float)min_x - pad_x) * sx_det;
                    float y0 = ((float)min_y - pad_y) * sy_det;
                    float x1 = ((float)(max_x + 1) + pad_x) * sx_det;
                    float y1 = ((float)(max_y + 1) + pad_y) * sy_det;
                    if (x0 < 0.0f) x0 = 0.0f;
                    if (y0 < 0.0f) y0 = 0.0f;
                    if (x1 > (float)width) x1 = (float)width;
                    if (y1 > (float)height) y1 = (float)height;
                    if (x1 - x0 >= 4.0f && y1 - y0 >= 4.0f) {
                        boxes[box_count++] = (DetBox){x0, y0, x1, y1};
                    }
                }
            }
        }
    }
    free(visited);
    free(queue);
    api->ReleaseValue(det_out_tensor);

    sort_boxes_reading_order(boxes, box_count);

    // ── Stage 2 & 3: Orientation + CTC Recognition per detected line ────────
    size_t out_pos = 0;
    const char *cls_in_names[1]  = { g_paddle.cls_in };
    const char *cls_out_names[1] = { g_paddle.cls_out };
    const char *rec_in_names[1]  = { g_paddle.rec_in };
    const char *rec_out_names[1] = { g_paddle.rec_out };
    const uint32_t cls_h = 48, cls_w = 192;
    const size_t cls_plane = (size_t)cls_h * cls_w;
    float *cls_in = (float *)malloc(3 * cls_plane * sizeof(float));
    if (!cls_in) { free(boxes); ReleaseSRWLockExclusive(&g_paddle_lock); return -1; }

    for (size_t bi = 0; bi < box_count; bi++) {
        DetBox bx = boxes[bi];
        float cw = bx.x1 - bx.x0;
        float ch = bx.y1 - bx.y0;
        if (cw < 4.0f || ch < 4.0f) continue;

        // Stage 2: cls (48 x 192)
        int flip180 = 0;
        uint32_t used_w = (uint32_t)ceilf((float)cls_h * cw / ch);
        if (used_w > cls_w) used_w = cls_w;
        if (used_w < 1) used_w = 1;
        for (uint32_t y = 0; y < cls_h; y++) {
            float fy = bx.y0 + ((float)y + 0.5f) * (ch / (float)cls_h);
            for (uint32_t x = 0; x < cls_w; x++) {
                size_t idx = (size_t)y * cls_w + x;
                if (x < used_w) {
                    float fx = bx.x0 + ((float)x + 0.5f) * (cw / (float)used_w);
                    float r, g, b;
                    sample_bilinear_rgb(rgba, width, height, fx, fy, &r, &g, &b);
                    cls_in[idx]                 = (b / 255.0f - 0.5f) / 0.5f;
                    cls_in[cls_plane + idx]     = (g / 255.0f - 0.5f) / 0.5f;
                    cls_in[2 * cls_plane + idx] = (r / 255.0f - 0.5f) / 0.5f;
                } else {
                    cls_in[idx] = cls_in[cls_plane + idx] = cls_in[2 * cls_plane + idx] = 0.0f;
                }
            }
        }
        int64_t cls_shape[4] = {1, 3, 48, 192};
        OrtValue *cls_tensor = NULL, *cls_out = NULL;
        st = api->CreateTensorWithDataAsOrtValue(g_paddle.mem_info, cls_in, 3 * cls_plane * sizeof(float), cls_shape, 4, ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT, &cls_tensor);
        if (!st) {
            st = api->Run(g_paddle.cls_sess, NULL, cls_in_names, (const OrtValue *const *)&cls_tensor, 1, cls_out_names, 1, &cls_out);
            api->ReleaseValue(cls_tensor);
            if (!st && cls_out) {
                float *probs = NULL;
                OrtStatus *st_p = api->GetTensorMutableData(cls_out, (void **)&probs);
                if (!st_p && probs && probs[1] > probs[0] && probs[1] > 0.9f) flip180 = 1;
                ort_check_release(api, st_p);
                api->ReleaseValue(cls_out);
            } else {
                ort_check_release(api, st);
            }
        } else {
            ort_check_release(api, st);
        }

        // Stage 3: rec (height = 48, dynamic width)
        const uint32_t rec_h = 48;
        uint32_t rec_w = (uint32_t)ceilf((float)rec_h * cw / ch);
        if (rec_w < 16) rec_w = 16;
        if (rec_w > 2048) rec_w = 2048;
        size_t rec_plane = (size_t)rec_h * rec_w;
        float *rec_in = (float *)malloc(rec_plane * 3 * sizeof(float));
        if (!rec_in) continue;

        for (uint32_t y = 0; y < rec_h; y++) {
            float ty = flip180 ? (float)(rec_h - 1 - y) : (float)y;
            float fy = bx.y0 + (ty + 0.5f) * (ch / (float)rec_h);
            for (uint32_t x = 0; x < rec_w; x++) {
                float tx = flip180 ? (float)(rec_w - 1 - x) : (float)x;
                float fx = bx.x0 + (tx + 0.5f) * (cw / (float)rec_w);
                float r, g, b;
                sample_bilinear_rgb(rgba, width, height, fx, fy, &r, &g, &b);
                size_t idx = (size_t)y * rec_w + x;
                rec_in[idx]                 = (b / 255.0f - 0.5f) / 0.5f;
                rec_in[rec_plane + idx]     = (g / 255.0f - 0.5f) / 0.5f;
                rec_in[2 * rec_plane + idx] = (r / 255.0f - 0.5f) / 0.5f;
            }
        }

        int64_t rec_shape[4] = {1, 3, (int64_t)rec_h, (int64_t)rec_w};
        OrtValue *rec_tensor = NULL, *rec_out = NULL;
        st = api->CreateTensorWithDataAsOrtValue(g_paddle.mem_info, rec_in, rec_plane * 3 * sizeof(float), rec_shape, 4, ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT, &rec_tensor);
        if (st) { ort_check_release(api, st); free(rec_in); continue; }
        st = api->Run(g_paddle.rec_sess, NULL, rec_in_names, (const OrtValue *const *)&rec_tensor, 1, rec_out_names, 1, &rec_out);
        api->ReleaseValue(rec_tensor);
        free(rec_in);
        if (st || !rec_out) { ort_check_release(api, st); continue; }

        OrtTensorTypeAndShapeInfo *info = NULL;
        size_t ndims = 0;
        int64_t dims[4] = {0, 0, 0, 0};
        OrtStatus *st_i = api->GetTensorTypeAndShape(rec_out, &info);
        if (!st_i && info) {
            OrtStatus *st_n = api->GetDimensionsCount(info, &ndims);
            if (!st_n && ndims == 3) {
                OrtStatus *st_d = api->GetDimensions(info, dims, 3);
                if (st_d) { ndims = 0; ort_check_release(api, st_d); }
            }
            ort_check_release(api, st_n);
            api->ReleaseTensorTypeAndShapeInfo(info);
        } else {
            ort_check_release(api, st_i);
        }

        float *logits = NULL;
        OrtStatus *st_l = api->GetTensorMutableData(rec_out, (void **)&logits);
        if (st_l) { logits = NULL; ort_check_release(api, st_l); }
        if (ndims == 3 && dims[1] > 0 && dims[2] > 1 && logits) {
            int64_t T = dims[1];
            int64_t C = dims[2];
            int64_t prev_cls = 0;

            char word_buf[512];
            size_t word_len = 0;
            int64_t word_t0 = -1, word_t1 = -1;

            for (int64_t t = 0; t <= T; t++) {
                int64_t best_c = 0;
                if (t < T) {
                    const float *row = logits + (size_t)t * (size_t)C;
                    float best_v = row[0];
                    for (int64_t c = 1; c < C; c++) {
                        if (row[c] > best_v) { best_v = row[c]; best_c = c; }
                    }
                }
                const char *tok = NULL;
                int is_space = 0;
                if (t < T && best_c != 0 && best_c != prev_cls) {
                    size_t di = (size_t)(best_c - 1);
                    if (di < g_paddle.dict_len) {
                        tok = g_paddle.dict[di];
                        if (tok[0] == ' ' && tok[1] == '\0') is_space = 1;
                    } else {
                        is_space = 1;
                    }
                }
                if (t < T) prev_cls = best_c;

                if (t == T || is_space) {
                    if (word_len > 0 && word_t0 >= 0) {
                        word_buf[word_len] = '\0';
                        // CTC peaks mark character centers; pad by ~0.6 timesteps on each side
                        // so short 1-3 character words cover their full glyph width.
                        float tl = (float)word_t0 - 0.6f;
                        float tr = (float)(word_t1 + 1) + 0.6f;
                        if (tl < 0.0f) tl = 0.0f;
                        if (tr > (float)T) tr = (float)T;
                        float wx0 = flip180 ? (bx.x1 - (tr / (float)T) * cw) : (bx.x0 + (tl / (float)T) * cw);
                        float wx1 = flip180 ? (bx.x1 - (tl / (float)T) * cw) : (bx.x0 + (tr / (float)T) * cw);
                        if (wx1 <= wx0) wx1 = wx0 + 4.0f;
                        char line_out[640];
                        int rn = snprintf(line_out, sizeof(line_out), "%.1f\t%.1f\t%.1f\t%.1f\t%s\n",
                            (double)wx0, (double)bx.y0, (double)(wx1 - wx0), (double)ch, word_buf);
                        if (rn > 0 && out_pos + (size_t)rn <= out_cap) {
                            memcpy(out_buf + out_pos, line_out, (size_t)rn);
                            out_pos += (size_t)rn;
                        }
                    }
                    word_len = 0;
                    word_t0 = -1;
                    word_t1 = -1;
                } else if (tok && tok[0] != '\0') {
                    size_t tl = strlen(tok);
                    if (word_len + tl < sizeof(word_buf) - 1) {
                        for (size_t k = 0; k < tl; k++) {
                            char ch_c = tok[k];
                            if (ch_c == '\t' || ch_c == '\r' || ch_c == '\n') ch_c = ' ';
                            word_buf[word_len++] = ch_c;
                        }
                        if (word_t0 < 0) word_t0 = t;
                        word_t1 = t;
                    }
                }
            }
        }
        api->ReleaseValue(rec_out);
    }

    free(cls_in);
    free(boxes);
    ReleaseSRWLockExclusive(&g_paddle_lock);
    return (int64_t)out_pos;
}

#else
int64_t scan_win_paddle_ocr_rgba(const uint8_t *a, size_t b, const uint8_t *c, size_t d, uint32_t e, uint32_t f, uint8_t *g, size_t h) {
    (void)a;(void)b;(void)c;(void)d;(void)e;(void)f;(void)g;(void)h; return -2;
}
#endif
