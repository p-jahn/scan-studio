#define _CRT_SECURE_NO_WARNINGS
#include <stdint.h>
#include <stddef.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>

#ifdef _WIN32
#include <windows.h>
#include <commdlg.h>
#include <shellapi.h>

// Minimal WinRT C declarations (from combase.dll / runtimeobject.lib) — avoids requiring winrt/ in INCLUDE.
typedef void *HSTRING;
typedef enum { RO_INIT_SINGLETHREADED = 0, RO_INIT_MULTITHREADED = 1 } RO_INIT_TYPE;
HRESULT WINAPI RoInitialize(RO_INIT_TYPE initType);
void    WINAPI RoUninitialize(void);
HRESULT WINAPI RoGetActivationFactory(HSTRING activatableClassId, REFIID iid, void **factory);
HRESULT WINAPI WindowsCreateString(LPCWSTR sourceString, UINT32 length, HSTRING *string);
HRESULT WINAPI WindowsDeleteString(HSTRING string);
PCWSTR  WINAPI WindowsGetStringRawBuffer(HSTRING string, UINT32 *length);

// ── Theme & Locale ──────────────────────────────────────────────────────────

int32_t scan_win_is_dark_mode(void) {
    DWORD val = 1;
    DWORD sz = sizeof(val);
    LSTATUS st = RegGetValueW(
        HKEY_CURRENT_USER,
        L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
        L"AppsUseLightTheme",
        RRF_RT_REG_DWORD,
        NULL,
        &val,
        &sz
    );
    if (st != ERROR_SUCCESS) return 1;
    return val == 0 ? 1 : 0;
}

uint32_t scan_win_accent_rgb(void) {
    DWORD val = 0;
    DWORD sz = sizeof(val);
    LSTATUS st = RegGetValueW(
        HKEY_CURRENT_USER,
        L"Software\\Microsoft\\Windows\\DWM",
        L"AccentColor",
        RRF_RT_REG_DWORD,
        NULL,
        &val,
        &sz
    );
    if (st != ERROR_SUCCESS) return 0x0078D4u;
    uint32_t r = val & 0xFFu;
    uint32_t g = (val >> 8) & 0xFFu;
    uint32_t b = (val >> 16) & 0xFFu;
    return (r << 16) | (g << 8) | b;
}

int32_t scan_win_is_german(void) {
    LANGID lang = GetUserDefaultUILanguage();
    return (PRIMARYLANGID(lang) == LANG_GERMAN) ? 1 : 0;
}

// ── UTF-8 to UTF-16 Conversion Helpers (bounds-checked before int cast) ─────

static int utf8_to_wide_strict(const uint8_t *src, size_t src_len, wchar_t *dst, int dst_cap) {
    if (!src || src_len == 0 || !dst || dst_cap <= 1) return 0;
    if (src_len > 0x7FFFFFFFu) return -1;
    int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)src, (int)src_len, dst, dst_cap - 1);
    if (n <= 0) return -1;
    dst[n] = L'\0';
    return n;
}

static int utf8_to_wide_trunc(const uint8_t *src, size_t src_len, wchar_t *dst, int dst_cap) {
    if (!src || src_len == 0 || !dst || dst_cap <= 1) return 0;
    size_t max_bytes = (size_t)(dst_cap - 1) * 4u;
    if (max_bytes > 0x7FFFFFFFu) max_bytes = 0x7FFFFFFFu;
    size_t use_len = src_len < max_bytes ? src_len : max_bytes;
    if (use_len < src_len) {
        while (use_len > 0 && (src[use_len] & 0xC0u) == 0x80u) {
            use_len--;
        }
        if (use_len == 0) return 0;
    }
    int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)src, (int)use_len, dst, dst_cap - 1);
    if (n > 0) {
        dst[n] = L'\0';
        return n;
    }
    if (GetLastError() == ERROR_INSUFFICIENT_BUFFER) {
        size_t cap_len = (size_t)(dst_cap - 1);
        if (cap_len < use_len) {
            use_len = cap_len;
            while (use_len > 0 && (src[use_len] & 0xC0u) == 0x80u) {
                use_len--;
            }
            if (use_len > 0) {
                n = MultiByteToWideChar(CP_UTF8, 0, (const char *)src, (int)use_len, dst, dst_cap - 1);
                if (n > 0) {
                    dst[n] = L'\0';
                    return n;
                }
            }
        }
    }
    return 0;
}

// ── Single Instance & Reopen Event ──────────────────────────────────────────

static HANDLE g_instance_mutex = NULL;
static HANDLE g_reopen_event = NULL;

int32_t scan_win_single_instance(const uint8_t *name_utf8, size_t name_len) {
    if (!name_utf8 || name_len == 0 || name_len > 200) return 1;
    wchar_t wname[256];
    wchar_t wevent[280];
    int n = utf8_to_wide_strict(name_utf8, name_len, wname, 241);
    if (n <= 0) return 1;
    _snwprintf(wevent, 279, L"%s-Open", wname);
    wevent[279] = L'\0';

    HANDLE ev = CreateEventW(NULL, FALSE, FALSE, wevent);
    HANDLE h = CreateMutexW(NULL, TRUE, wname);
    if (!h) {
        if (ev) CloseHandle(ev);
        return 1;
    }
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        if (ev) {
            SetEvent(ev);
            CloseHandle(ev);
        }
        CloseHandle(h);
        return 0;
    }
    g_instance_mutex = h;
    g_reopen_event = ev;
    return 1;
}

// ── Save PDF Dialog ─────────────────────────────────────────────────────────

int64_t scan_win_save_pdf_dialog(
    const uint8_t *init_dir, size_t init_dir_len,
    const uint8_t *default_name, size_t default_name_len,
    const uint8_t *title_utf8, size_t title_len,
    uint8_t *out_buf, size_t out_cap
) {
    wchar_t wfile[MAX_PATH * 2];
    wchar_t wdir[MAX_PATH * 2];
    wchar_t wtitle[256];
    wfile[0] = L'\0';
    wdir[0] = L'\0';
    wtitle[0] = L'\0';

    if (default_name && default_name_len > 0) {
        if (utf8_to_wide_strict(default_name, default_name_len, wfile, MAX_PATH * 2) < 0) return -1;
    }
    if (init_dir && init_dir_len > 0) {
        if (utf8_to_wide_strict(init_dir, init_dir_len, wdir, MAX_PATH * 2) < 0) return -1;
    }
    if (title_utf8 && title_len > 0) {
        if (utf8_to_wide_strict(title_utf8, title_len, wtitle, 256) < 0) return -1;
    }

    OPENFILENAMEW ofn;
    memset(&ofn, 0, sizeof(ofn));
    ofn.lStructSize = sizeof(ofn);
    ofn.hwndOwner = GetActiveWindow();
    ofn.lpstrFilter = L"PDF (*.pdf)\0*.pdf\0\0";
    ofn.lpstrFile = wfile;
    ofn.nMaxFile = (DWORD)(sizeof(wfile) / sizeof(wfile[0]));
    ofn.lpstrInitialDir = wdir[0] ? wdir : NULL;
    ofn.lpstrTitle = wtitle[0] ? wtitle : L"Save PDF";
    ofn.lpstrDefExt = L"pdf";
    ofn.Flags = OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;

    if (!GetSaveFileNameW(&ofn)) {
        DWORD err = CommDlgExtendedError();
        return err == 0 ? 0 : -1;
    }

    int needed = WideCharToMultiByte(CP_UTF8, 0, wfile, -1, NULL, 0, NULL, NULL);
    if (needed <= 1) return -1;
    size_t slen = (size_t)(needed - 1);
    if (!out_buf || slen > out_cap) return -1;
    int write_cap = out_cap > 0x7FFFFFFFu ? 0x7FFFFFFF : (int)out_cap;
    WideCharToMultiByte(CP_UTF8, 0, wfile, -1, (char *)out_buf, write_cap, NULL, NULL);
    return (int64_t)slen;
}

// ── Windows OCR via WinRT COM ───────────────────────────────────────────────

typedef struct { float X, Y, Width, Height; } WRect;

typedef enum { WAsync_Started = 0, WAsync_Completed = 1, WAsync_Canceled = 2, WAsync_Error = 3 } WAsyncStatus;

// Minimal WinRT COM vtable definitions (exact ABI from Windows SDK)
typedef struct IInspectable_v {
    HRESULT (STDMETHODCALLTYPE *QueryInterface)(void *This, REFIID riid, void **ppv);
    ULONG   (STDMETHODCALLTYPE *AddRef)(void *This);
    ULONG   (STDMETHODCALLTYPE *Release)(void *This);
    HRESULT (STDMETHODCALLTYPE *GetIids)(void *This, ULONG *iidCount, IID **iids);
    HRESULT (STDMETHODCALLTYPE *GetRuntimeClassName)(void *This, HSTRING *className);
    HRESULT (STDMETHODCALLTYPE *GetTrustLevel)(void *This, int *trustLevel);
} IInspectable_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *CreateLanguage)(void *This, HSTRING languageTag, void **result);
} ILanguageFactory_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *get_MaxImageDimension)(void *This, UINT32 *value);
    HRESULT (STDMETHODCALLTYPE *get_AvailableRecognizerLanguages)(void *This, void **value);
    HRESULT (STDMETHODCALLTYPE *IsLanguageSupported)(void *This, void *language, uint8_t *result);
    HRESULT (STDMETHODCALLTYPE *TryCreateFromLanguage)(void *This, void *language, void **result);
    HRESULT (STDMETHODCALLTYPE *TryCreateFromUserProfileLanguages)(void *This, void **result);
} IOcrEngineStatics_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *RecognizeAsync)(void *This, void *bitmap, void **result);
    HRESULT (STDMETHODCALLTYPE *get_RecognizerLanguage)(void *This, void **value);
} IOcrEngine_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *Create)(void *This, int format, INT32 width, INT32 height, void **value);
    HRESULT (STDMETHODCALLTYPE *CreateWithAlpha)(void *This, int format, INT32 width, INT32 height, int alpha, void **value);
} ISoftwareBitmapFactory_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *get_BitmapPixelFormat)(void *This, int *value);
    HRESULT (STDMETHODCALLTYPE *get_BitmapAlphaMode)(void *This, int *value);
    HRESULT (STDMETHODCALLTYPE *get_PixelWidth)(void *This, INT32 *value);
    HRESULT (STDMETHODCALLTYPE *get_PixelHeight)(void *This, INT32 *value);
    HRESULT (STDMETHODCALLTYPE *get_IsReadOnly)(void *This, uint8_t *value);
    HRESULT (STDMETHODCALLTYPE *put_DpiX)(void *This, double value);
    HRESULT (STDMETHODCALLTYPE *get_DpiX)(void *This, double *value);
    HRESULT (STDMETHODCALLTYPE *put_DpiY)(void *This, double value);
    HRESULT (STDMETHODCALLTYPE *get_DpiY)(void *This, double *value);
    HRESULT (STDMETHODCALLTYPE *LockBuffer)(void *This, int mode, void **value);
    HRESULT (STDMETHODCALLTYPE *CopyTo)(void *This, void *bitmap);
    HRESULT (STDMETHODCALLTYPE *CopyFromBuffer)(void *This, void *buffer);
    HRESULT (STDMETHODCALLTYPE *CopyToBuffer)(void *This, void *buffer);
    HRESULT (STDMETHODCALLTYPE *GetReadOnlyView)(void *This, void **value);
} ISoftwareBitmap_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *CreateReference)(void *This, void **value);
} IMemoryBuffer_v;

typedef struct {
    HRESULT (STDMETHODCALLTYPE *QueryInterface)(void *This, REFIID riid, void **ppv);
    ULONG   (STDMETHODCALLTYPE *AddRef)(void *This);
    ULONG   (STDMETHODCALLTYPE *Release)(void *This);
    HRESULT (STDMETHODCALLTYPE *GetBuffer)(void *This, BYTE **value, UINT32 *capacity);
} IMemoryBufferByteAccess_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *get_Id)(void *This, UINT32 *id);
    HRESULT (STDMETHODCALLTYPE *get_Status)(void *This, WAsyncStatus *status);
    HRESULT (STDMETHODCALLTYPE *get_ErrorCode)(void *This, HRESULT *errorCode);
    HRESULT (STDMETHODCALLTYPE *Cancel)(void *This);
    HRESULT (STDMETHODCALLTYPE *Close)(void *This);
} IAsyncInfo_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *put_Completed)(void *This, void *handler);
    HRESULT (STDMETHODCALLTYPE *get_Completed)(void *This, void **handler);
    HRESULT (STDMETHODCALLTYPE *GetResults)(void *This, void **results);
} IAsyncOperation_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *get_Lines)(void *This, void **value);
    HRESULT (STDMETHODCALLTYPE *get_TextAngle)(void *This, void **value);
    HRESULT (STDMETHODCALLTYPE *get_Text)(void *This, HSTRING *value);
} IOcrResult_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *get_Words)(void *This, void **value);
    HRESULT (STDMETHODCALLTYPE *get_Text)(void *This, HSTRING *value);
} IOcrLine_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *get_BoundingRect)(void *This, WRect *value);
    HRESULT (STDMETHODCALLTYPE *get_Text)(void *This, HSTRING *value);
} IOcrWord_v;

typedef struct {
    IInspectable_v base;
    HRESULT (STDMETHODCALLTYPE *GetAt)(void *This, UINT32 index, void **item);
    HRESULT (STDMETHODCALLTYPE *get_Size)(void *This, UINT32 *size);
} IVectorView_v;

static const GUID IID_ILanguageFactory         = {0x9B0252AC,0x0C27,0x44F8,{0xB7,0x92,0x97,0x93,0xFB,0x66,0xC6,0x3E}};
static const GUID IID_IOcrEngineStatics        = {0x5BFFA85A,0x3384,0x3540,{0x99,0x40,0x69,0x91,0x20,0xD4,0x28,0xA8}};
static const GUID IID_ISoftwareBitmapFactory   = {0xC99FEB69,0x2D62,0x4D47,{0xA6,0xB3,0x4F,0xDB,0x6A,0x07,0xFD,0xF8}};
static const GUID IID_IMemoryBuffer            = {0xFBC4DD2A,0x245B,0x11E4,{0xAF,0x98,0x68,0x94,0x23,0x26,0x0C,0xF8}};
static const GUID IID_IMemoryBufferByteAccess  = {0x5B0D3235,0x4DBA,0x4D44,{0x86,0x5E,0x8F,0x1D,0x0E,0x4F,0xD0,0x4D}};
static const GUID IID_IAsyncInfo               = {0x00000036,0x0000,0x0000,{0xC0,0x00,0x00,0x00,0x00,0x00,0x00,0x46}};
static const GUID IID_IUnknown_Local           = {0x00000000,0x0000,0x0000,{0xC0,0x00,0x00,0x00,0x00,0x00,0x00,0x46}};
static const GUID IID_IAgileObject_Local       = {0x94EA2B94,0xE9CC,0x49E0,{0xC0,0xFF,0xEE,0x64,0xCA,0x8F,0x5B,0x90}};
static const GUID IID_OcrCompletedHandler      = {0x989C1371,0x444A,0x5E7E,{0xB1,0x97,0x9E,0xAF,0x9D,0x25,0x82,0x9A}};

typedef struct OcrCompletedHandler_v {
    HRESULT (STDMETHODCALLTYPE *QueryInterface)(void *This, REFIID riid, void **ppv);
    ULONG   (STDMETHODCALLTYPE *AddRef)(void *This);
    ULONG   (STDMETHODCALLTYPE *Release)(void *This);
    HRESULT (STDMETHODCALLTYPE *Invoke)(void *This, void *asyncInfo, WAsyncStatus asyncStatus);
} OcrCompletedHandler_v;

typedef struct {
    const OcrCompletedHandler_v *vtbl;
    volatile LONG ref_count;
    HANDLE event;
    volatile LONG status;
} OcrCompletedHandler;

static ULONG STDMETHODCALLTYPE ocr_handler_addref(void *This) {
    OcrCompletedHandler *self = (OcrCompletedHandler *)This;
    return (ULONG)InterlockedIncrement(&self->ref_count);
}

static ULONG STDMETHODCALLTYPE ocr_handler_release(void *This) {
    OcrCompletedHandler *self = (OcrCompletedHandler *)This;
    ULONG rc = (ULONG)InterlockedDecrement(&self->ref_count);
    if (rc == 0) {
        if (self->event) CloseHandle(self->event);
        free(self);
    }
    return rc;
}

static int guid_eq(REFIID a, const GUID *b) {
    return a && b && memcmp(a, b, sizeof(GUID)) == 0;
}

static HRESULT STDMETHODCALLTYPE ocr_handler_qi(void *This, REFIID riid, void **ppv) {
    if (!ppv) return E_POINTER;
    if (guid_eq(riid, &IID_IUnknown_Local) ||
        guid_eq(riid, &IID_IAgileObject_Local) ||
        guid_eq(riid, &IID_OcrCompletedHandler)) {
        *ppv = This;
        ocr_handler_addref(This);
        return S_OK;
    }
    *ppv = NULL;
    return E_NOINTERFACE;
}

static HRESULT STDMETHODCALLTYPE ocr_handler_invoke(void *This, void *asyncInfo, WAsyncStatus asyncStatus) {
    OcrCompletedHandler *self = (OcrCompletedHandler *)This;
    (void)asyncInfo;
    InterlockedExchange(&self->status, (LONG)asyncStatus);
    if (self->event) SetEvent(self->event);
    return S_OK;
}

static const OcrCompletedHandler_v g_ocr_handler_vtbl = {
    ocr_handler_qi,
    ocr_handler_addref,
    ocr_handler_release,
    ocr_handler_invoke
};

static OcrCompletedHandler *ocr_handler_create(void) {
    HANDLE ev = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!ev) return NULL;
    OcrCompletedHandler *h = (OcrCompletedHandler *)calloc(1, sizeof(OcrCompletedHandler));
    if (!h) {
        CloseHandle(ev);
        return NULL;
    }
    h->vtbl = &g_ocr_handler_vtbl;
    h->ref_count = 1;
    h->event = ev;
    h->status = WAsync_Started;
    return h;
}

#define COM_RELEASE(p) do { if (p) { ((*(IInspectable_v **)(p))->Release)(p); (p) = NULL; } } while (0)

static HSTRING make_hstring(const wchar_t *s) {
    HSTRING h = NULL;
    WindowsCreateString(s, (UINT32)wcslen(s), &h);
    return h;
}

int64_t scan_win_ocr_rgba(
    const uint8_t *rgba, size_t rgba_len, uint32_t width, uint32_t height,
    const uint8_t *lang_utf8, size_t lang_len,
    uint8_t *out_buf, size_t out_cap
) {
    if (!rgba || !lang_utf8 || lang_len == 0 || lang_len > 63) return -1;
    if (width == 0 || height == 0 || width > 16384u || height > 16384u) return -1;
    size_t needed_rgba = (size_t)width * (size_t)height * 4u;
    if (rgba_len < needed_rgba) return -1;

    HRESULT init_hr = RoInitialize(RO_INIT_MULTITHREADED);
    int did_init = (init_hr == S_OK || init_hr == S_FALSE);

    void *lang_factory = NULL;
    void *lang_obj = NULL;
    void *ocr_statics = NULL;
    void *ocr_engine = NULL;
    void *bmp_factory = NULL;
    void *bitmap = NULL;
    void *buf_obj = NULL;
    void *mem_buf = NULL;
    void *byte_access = NULL;
    void *async_op = NULL;
    void *async_info = NULL;
    void *ocr_result = NULL;
    void *lines_vec = NULL;
    int64_t ret = -1;

    HSTRING h_lang_cls = make_hstring(L"Windows.Globalization.Language");
    HSTRING h_ocr_cls  = make_hstring(L"Windows.Media.Ocr.OcrEngine");
    HSTRING h_bmp_cls  = make_hstring(L"Windows.Graphics.Imaging.SoftwareBitmap");
    wchar_t wlang[64];
    int wl = utf8_to_wide_strict(lang_utf8, lang_len, wlang, 64);
    if (wl <= 0) goto cleanup;
    HSTRING h_lang_tag = make_hstring(wlang);

    if (FAILED(RoGetActivationFactory(h_lang_cls, &IID_ILanguageFactory, &lang_factory))) goto cleanup_h;
    if (FAILED((*(ILanguageFactory_v **)lang_factory)->CreateLanguage(lang_factory, h_lang_tag, &lang_obj))) goto cleanup_h;

    if (FAILED(RoGetActivationFactory(h_ocr_cls, &IID_IOcrEngineStatics, &ocr_statics))) goto cleanup_h;
    if (FAILED((*(IOcrEngineStatics_v **)ocr_statics)->TryCreateFromLanguage(ocr_statics, lang_obj, &ocr_engine)) || !ocr_engine) {
        ret = -2; // Language not installed
        goto cleanup_h;
    }

    if (FAILED(RoGetActivationFactory(h_bmp_cls, &IID_ISoftwareBitmapFactory, &bmp_factory))) goto cleanup_h;
    // BitmapPixelFormat.Rgba8 = 30, BitmapAlphaMode.Premultiplied = 0
    if (FAILED((*(ISoftwareBitmapFactory_v **)bmp_factory)->CreateWithAlpha(bmp_factory, 30, (INT32)width, (INT32)height, 0, &bitmap))) goto cleanup_h;

    // BitmapBufferAccessMode.Write = 2
    if (FAILED((*(ISoftwareBitmap_v **)bitmap)->LockBuffer(bitmap, 2, &buf_obj))) goto cleanup_h;
    if (FAILED((*(IInspectable_v **)buf_obj)->QueryInterface(buf_obj, &IID_IMemoryBuffer, &mem_buf))) goto cleanup_h;
    void *mem_ref = NULL;
    if (FAILED((*(IMemoryBuffer_v **)mem_buf)->CreateReference(mem_buf, &mem_ref))) goto cleanup_h;
    HRESULT qi_hr = (*(IInspectable_v **)mem_ref)->QueryInterface(mem_ref, &IID_IMemoryBufferByteAccess, &byte_access);
    int copied_ok = 0;
    if (SUCCEEDED(qi_hr) && byte_access) {
        BYTE *dst = NULL;
        UINT32 cap = 0;
        if (SUCCEEDED((*(IMemoryBufferByteAccess_v **)byte_access)->GetBuffer(byte_access, &dst, &cap))) {
            if (dst && cap >= needed_rgba) {
                memcpy(dst, rgba, needed_rgba);
                copied_ok = 1;
            }
        }
    }
    COM_RELEASE(byte_access);
    COM_RELEASE(mem_ref);
    COM_RELEASE(mem_buf);
    COM_RELEASE(buf_obj);
    if (!copied_ok) goto cleanup_h;

    if (FAILED((*(IOcrEngine_v **)ocr_engine)->RecognizeAsync(ocr_engine, bitmap, &async_op)) || !async_op) goto cleanup_h;
    if (FAILED((*(IInspectable_v **)async_op)->QueryInterface(async_op, &IID_IAsyncInfo, &async_info))) goto cleanup_h;

    int completed = 0;
    OcrCompletedHandler *handler = ocr_handler_create();
    if (handler) {
        HRESULT put_hr = (*(IAsyncOperation_v **)async_op)->put_Completed(async_op, handler);
        if (SUCCEEDED(put_hr)) {
            DWORD wr = WaitForSingleObject(handler->event, 30000);
            if (wr == WAIT_OBJECT_0) {
                LONG st = InterlockedCompareExchange(&handler->status, 0, 0);
                if (st == WAsync_Completed) completed = 1;
            }
            handler->vtbl->Release(handler);
            handler = NULL;
        } else {
            handler->vtbl->Release(handler);
            handler = NULL;
            // Fallback polling only if put_Completed failed.
            ULONGLONG start_ms = GetTickCount64();
            for (;;) {
                WAsyncStatus st = WAsync_Started;
                if (FAILED((*(IAsyncInfo_v **)async_info)->get_Status(async_info, &st))) goto cleanup_h;
                if (st == WAsync_Completed) { completed = 1; break; }
                if (st == WAsync_Error || st == WAsync_Canceled) goto cleanup_h;
                if (GetTickCount64() - start_ms >= 30000ULL) break;
                Sleep(1);
            }
        }
    } else {
        ULONGLONG start_ms = GetTickCount64();
        for (;;) {
            WAsyncStatus st = WAsync_Started;
            if (FAILED((*(IAsyncInfo_v **)async_info)->get_Status(async_info, &st))) goto cleanup_h;
            if (st == WAsync_Completed) { completed = 1; break; }
            if (st == WAsync_Error || st == WAsync_Canceled) goto cleanup_h;
            if (GetTickCount64() - start_ms >= 30000ULL) break;
            Sleep(1);
        }
    }
    if (!completed) {
        (*(IAsyncInfo_v **)async_info)->Cancel(async_info);
        goto cleanup_h;
    }

    if (FAILED((*(IAsyncOperation_v **)async_op)->GetResults(async_op, &ocr_result)) || !ocr_result) goto cleanup_h;
    if (FAILED((*(IOcrResult_v **)ocr_result)->get_Lines(ocr_result, &lines_vec)) || !lines_vec) goto cleanup_h;

    UINT32 line_count = 0;
    (*(IVectorView_v **)lines_vec)->get_Size(lines_vec, &line_count);

    size_t out_pos = 0;
    for (UINT32 li = 0; li < line_count; li++) {
        void *line = NULL;
        if (FAILED((*(IVectorView_v **)lines_vec)->GetAt(lines_vec, li, &line)) || !line) continue;
        void *words_vec = NULL;
        if (SUCCEEDED((*(IOcrLine_v **)line)->get_Words(line, &words_vec)) && words_vec) {
            UINT32 word_count = 0;
            (*(IVectorView_v **)words_vec)->get_Size(words_vec, &word_count);
            for (UINT32 wi = 0; wi < word_count; wi++) {
                void *word = NULL;
                if (FAILED((*(IVectorView_v **)words_vec)->GetAt(words_vec, wi, &word)) || !word) continue;
                WRect r = {0, 0, 0, 0};
                HSTRING htxt = NULL;
                (*(IOcrWord_v **)word)->get_BoundingRect(word, &r);
                (*(IOcrWord_v **)word)->get_Text(word, &htxt);
                if (htxt) {
                    UINT32 wlen = 0;
                    const wchar_t *wstr = WindowsGetStringRawBuffer(htxt, &wlen);
                    if (wstr && wlen > 0) {
                        char utf8[512];
                        int ulen = WideCharToMultiByte(CP_UTF8, 0, wstr, (int)wlen, utf8, sizeof(utf8) - 1, NULL, NULL);
                        if (ulen > 0) {
                            utf8[ulen] = '\0';
                            for (int k = 0; k < ulen; k++) {
                                if (utf8[k] == '\t' || utf8[k] == '\r' || utf8[k] == '\n') utf8[k] = ' ';
                            }
                            char row[640];
                            int rn = snprintf(row, sizeof(row), "%.1f\t%.1f\t%.1f\t%.1f\t%s\n",
                                (double)r.X, (double)r.Y, (double)r.Width, (double)r.Height, utf8);
                            if (rn > 0 && (size_t)rn < sizeof(row) && out_pos + (size_t)rn <= out_cap) {
                                memcpy(out_buf + out_pos, row, (size_t)rn);
                                out_pos += (size_t)rn;
                            }
                        }
                    }
                    WindowsDeleteString(htxt);
                }
                COM_RELEASE(word);
            }
            COM_RELEASE(words_vec);
        }
        COM_RELEASE(line);
    }
    ret = (int64_t)out_pos;

cleanup_h:
    WindowsDeleteString(h_lang_tag);
cleanup:
    WindowsDeleteString(h_lang_cls);
    WindowsDeleteString(h_ocr_cls);
    WindowsDeleteString(h_bmp_cls);
    COM_RELEASE(lines_vec);
    COM_RELEASE(ocr_result);
    COM_RELEASE(async_info);
    COM_RELEASE(async_op);
    COM_RELEASE(byte_access);
    COM_RELEASE(mem_buf);
    COM_RELEASE(buf_obj);
    COM_RELEASE(bitmap);
    COM_RELEASE(bmp_factory);
    COM_RELEASE(ocr_engine);
    COM_RELEASE(ocr_statics);
    COM_RELEASE(lang_obj);
    COM_RELEASE(lang_factory);
    if (did_init) RoUninitialize();
    return ret;
}

// ── Window Icon (WM_SETICON workaround for Blood #220) ──────────────────────

typedef struct {
    DWORD pid;
    HICON big_icon;
    HICON small_icon;
    int applied;
} IconEnumCtx;

static BOOL CALLBACK apply_icon_enum_cb(HWND hwnd, LPARAM lp) {
    IconEnumCtx *ctx = (IconEnumCtx *)lp;
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid == ctx->pid && IsWindowVisible(hwnd)) {
        if (ctx->big_icon) SendMessageW(hwnd, WM_SETICON, ICON_BIG, (LPARAM)ctx->big_icon);
        if (ctx->small_icon) SendMessageW(hwnd, WM_SETICON, ICON_SMALL, (LPARAM)ctx->small_icon);
        ctx->applied = 1;
    }
    return TRUE;
}

static HICON g_cached_big_icon = NULL;
static HICON g_cached_sm_icon = NULL;
static int g_icons_loaded = 0;

int32_t scan_win_apply_icon(void) {
    if (!g_icons_loaded) {
        g_icons_loaded = 1;
        HINSTANCE hinst = GetModuleHandleW(NULL);
        int cx_big = GetSystemMetrics(SM_CXICON);
        int cy_big = GetSystemMetrics(SM_CYICON);
        int cx_sm  = GetSystemMetrics(SM_CXSMICON);
        int cy_sm  = GetSystemMetrics(SM_CYSMICON);
        g_cached_big_icon = (HICON)LoadImageW(hinst, MAKEINTRESOURCEW(1), IMAGE_ICON, cx_big, cy_big, LR_DEFAULTCOLOR);
        g_cached_sm_icon  = (HICON)LoadImageW(hinst, MAKEINTRESOURCEW(1), IMAGE_ICON, cx_sm, cy_sm, LR_DEFAULTCOLOR);
    }
    if (!g_cached_big_icon && !g_cached_sm_icon) return 0;

    IconEnumCtx ctx = { GetCurrentProcessId(), g_cached_big_icon, g_cached_sm_icon, 0 };
    EnumWindows(apply_icon_enum_cb, (LPARAM)&ctx);
    return ctx.applied;
}

// ── Window Geometry Get / Restore (for window.json persistence) ────────────

static HWND g_tray_hwnd = NULL;
static HWND g_main_hwnd = NULL;

typedef struct {
    DWORD pid;
    HWND hwnd;
} FindWinCtx;

static BOOL CALLBACK find_main_win_cb(HWND hwnd, LPARAM lp) {
    FindWinCtx *ctx = (FindWinCtx *)lp;
    if (hwnd == g_tray_hwnd) return TRUE;
    if (GetWindow(hwnd, GW_OWNER) != NULL) return TRUE;
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid == ctx->pid && IsWindowVisible(hwnd)) {
        LONG_PTR style = GetWindowLongPtrW(hwnd, GWL_STYLE);
        if ((style & WS_OVERLAPPEDWINDOW) == 0) return TRUE;
        ctx->hwnd = hwnd;
        g_main_hwnd = hwnd;
        return FALSE;
    }
    return TRUE;
}

static BOOL CALLBACK find_any_main_win_cb(HWND hwnd, LPARAM lp) {
    FindWinCtx *ctx = (FindWinCtx *)lp;
    if (hwnd == g_tray_hwnd) return TRUE;
    if (GetWindow(hwnd, GW_OWNER) != NULL) return TRUE;
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid == ctx->pid) {
        LONG_PTR style = GetWindowLongPtrW(hwnd, GWL_STYLE);
        if ((style & WS_OVERLAPPEDWINDOW) == 0) return TRUE;
        ctx->hwnd = hwnd;
        g_main_hwnd = hwnd;
        return FALSE;
    }
    return TRUE;
}

int32_t scan_win_wake_window(void) {
    HWND hwnd = g_main_hwnd;
    if (!hwnd || !IsWindow(hwnd)) {
        FindWinCtx ctx = { GetCurrentProcessId(), NULL };
        EnumWindows(find_any_main_win_cb, (LPARAM)&ctx);
        hwnd = ctx.hwnd;
    }
    if (!hwnd || !IsWindow(hwnd)) return 0;
    PostMessageW(hwnd, WM_NULL, 0, 0);
    return 1;
}

int32_t scan_win_get_window_rect(int32_t *out_x, int32_t *out_y, int32_t *out_w, int32_t *out_h, int32_t *out_max) {
    if (!out_x || !out_y || !out_w || !out_h || !out_max) return 0;
    HWND hwnd = g_main_hwnd;
    if (!hwnd || !IsWindow(hwnd) || !IsWindowVisible(hwnd)) {
        FindWinCtx ctx = { GetCurrentProcessId(), NULL };
        EnumWindows(find_main_win_cb, (LPARAM)&ctx);
        hwnd = ctx.hwnd;
    }
    if (!hwnd) return 0;

    WINDOWPLACEMENT wp;
    memset(&wp, 0, sizeof(wp));
    wp.length = sizeof(wp);
    if (!GetWindowPlacement(hwnd, &wp)) return 0;

    int is_max = (wp.showCmd == SW_SHOWMAXIMIZED) ? 1 : 0;
    int is_min = (wp.showCmd == SW_SHOWMINIMIZED) ? 1 : 0;
    // When snapped to a screen edge (Aero Snap), GetWindowPlacement.rcNormalPosition still holds
    // the pre-snap bounds, while GetWindowRect returns the actual visible snapped rectangle.
    RECT nr = wp.rcNormalPosition;
    if (!is_max && !is_min) {
        RECT wr;
        if (GetWindowRect(hwnd, &wr)) {
            nr = wr;
        }
    }
    int32_t w = (int32_t)(nr.right - nr.left);
    int32_t h = (int32_t)(nr.bottom - nr.top);
    if (w < 640 || h < 480) return 0;

    *out_x = (int32_t)nr.left;
    *out_y = (int32_t)nr.top;
    *out_w = w;
    *out_h = h;
    *out_max = is_max;
    return 1;
}

int32_t scan_win_restore_window_rect(int32_t x, int32_t y, int32_t w, int32_t h, int32_t maximized) {
    FindWinCtx ctx = { GetCurrentProcessId(), NULL };
    EnumWindows(find_main_win_cb, (LPARAM)&ctx);
    if (!ctx.hwnd) return 0;

    UINT flags = SWP_NOZORDER | SWP_NOACTIVATE;
    int has_pos = 0;
    if (x != -32000 && y != -32000) {
        POINT pt = { x + 40, y + 20 };
        if (MonitorFromPoint(pt, MONITOR_DEFAULTTONULL) != NULL) {
            has_pos = 1;
        }
    }
    int has_size = (w >= 640 && w <= 7680 && h >= 480 && h <= 4320);
    if (!has_pos) flags |= SWP_NOMOVE;
    if (!has_size) flags |= SWP_NOSIZE;
    if (has_pos || has_size) {
        SetWindowPos(ctx.hwnd, NULL, x, y, w, h, flags);
    }
    if (maximized != 0) {
        ShowWindow(ctx.hwnd, SW_SHOWMAXIMIZED);
    }
    return 1;
}

// ── System Tray Icon & Native Context Menu (Shell_NotifyIconW) ──────────────

#define WM_SCAN_TRAY (WM_APP + 101)
#define ID_TRAY_OPEN 1001
#define ID_TRAY_QUIT 1002

static volatile LONG g_tray_action = 0;
static HANDLE g_tray_thread = NULL;
static HANDLE g_tray_stop_event = NULL;
static UINT g_wm_taskbar_created = 0;
static HICON g_tray_icon_handle = NULL;
static int g_tray_icon_owned = 0;
static wchar_t g_tray_open_lbl[128] = L"Open Scan Studio";
static wchar_t g_tray_quit_lbl[128] = L"Quit";

static HICON load_app_small_icon(int *out_owned) {
    *out_owned = 0;
    int cx = GetSystemMetrics(SM_CXSMICON);
    int cy = GetSystemMetrics(SM_CYSMICON);
    HICON ico = (HICON)LoadImageW(GetModuleHandleW(NULL), MAKEINTRESOURCEW(1), IMAGE_ICON, cx, cy, LR_DEFAULTCOLOR);
    if (ico) { *out_owned = 1; return ico; }
    return LoadIconW(NULL, IDI_APPLICATION);
}

static void add_tray_icon(HWND hwnd, HICON hico) {
    NOTIFYICONDATAW nid;
    memset(&nid, 0, sizeof(nid));
    nid.cbSize = sizeof(nid);
    nid.hWnd = hwnd;
    nid.uID = 1;
    nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
    nid.uCallbackMessage = WM_SCAN_TRAY;
    nid.hIcon = hico;
    wcsncpy(nid.szTip, L"Scan Studio", (sizeof(nid.szTip) / sizeof(nid.szTip[0])) - 1);
    nid.szTip[(sizeof(nid.szTip) / sizeof(nid.szTip[0])) - 1] = L'\0';
    Shell_NotifyIconW(NIM_ADD, &nid);
}

static LRESULT CALLBACK tray_wnd_proc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (g_wm_taskbar_created != 0 && msg == g_wm_taskbar_created) {
        add_tray_icon(hwnd, g_tray_icon_handle);
        return 0;
    }
    if (msg == WM_SCAN_TRAY) {
        UINT ev = LOWORD(lp);
        if (ev == WM_LBUTTONUP || ev == WM_LBUTTONDBLCLK) {
            InterlockedExchange(&g_tray_action, 1);
            scan_win_wake_window();
            return 0;
        }
        if (ev == WM_RBUTTONUP || ev == WM_CONTEXTMENU) {
            POINT pt;
            GetCursorPos(&pt);
            HMENU menu = CreatePopupMenu();
            if (menu) {
                AppendMenuW(menu, MF_STRING, ID_TRAY_OPEN, g_tray_open_lbl);
                AppendMenuW(menu, MF_SEPARATOR, 0, NULL);
                AppendMenuW(menu, MF_STRING, ID_TRAY_QUIT, g_tray_quit_lbl);
                SetForegroundWindow(hwnd);
                UINT cmd = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.x, pt.y, 0, hwnd, NULL);
                PostMessageW(hwnd, WM_NULL, 0, 0);
                DestroyMenu(menu);
                if (cmd == ID_TRAY_OPEN) {
                    InterlockedExchange(&g_tray_action, 1);
                    scan_win_wake_window();
                } else if (cmd == ID_TRAY_QUIT) {
                    InterlockedExchange(&g_tray_action, 2);
                    scan_win_wake_window();
                }
            }
            return 0;
        }
    } else if (msg == WM_CLOSE) {
        NOTIFYICONDATAW nid;
        memset(&nid, 0, sizeof(nid));
        nid.cbSize = sizeof(nid);
        nid.hWnd = hwnd;
        nid.uID = 1;
        Shell_NotifyIconW(NIM_DELETE, &nid);
        DestroyWindow(hwnd);
        return 0;
    } else if (msg == WM_DESTROY) {
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

static DWORD WINAPI tray_thread_main(LPVOID param) {
    (void)param;
    g_wm_taskbar_created = RegisterWindowMessageW(L"TaskbarCreated");
    HINSTANCE hinst = GetModuleHandleW(NULL);
    WNDCLASSW wc;
    memset(&wc, 0, sizeof(wc));
    wc.lpfnWndProc = tray_wnd_proc;
    wc.hInstance = hinst;
    wc.lpszClassName = L"ScanStudioTrayWindowClass";
    RegisterClassW(&wc);

    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, L"ScanStudioTray", 0, 0, 0, 0, 0, NULL, NULL, hinst, NULL);
    if (!hwnd) return 0;
    g_tray_hwnd = hwnd;

    g_tray_icon_handle = load_app_small_icon(&g_tray_icon_owned);
    add_tray_icon(hwnd, g_tray_icon_handle);

    HANDLE waits[2];
    DWORD wait_cnt = 0;
    if (g_tray_stop_event) waits[wait_cnt++] = g_tray_stop_event;
    if (g_reopen_event) waits[wait_cnt++] = g_reopen_event;

    MSG m;
    for (;;) {
        DWORD r = MsgWaitForMultipleObjects(wait_cnt, waits, FALSE, INFINITE, QS_ALLINPUT);
        if (g_tray_stop_event && r == WAIT_OBJECT_0) {
            SendMessageW(hwnd, WM_CLOSE, 0, 0);
            break;
        }
        if (g_reopen_event && ((g_tray_stop_event && r == WAIT_OBJECT_0 + 1) || (!g_tray_stop_event && r == WAIT_OBJECT_0))) {
            InterlockedExchange(&g_tray_action, 1);
            scan_win_wake_window();
            continue;
        }
        while (PeekMessageW(&m, NULL, 0, 0, PM_REMOVE)) {
            if (m.message == WM_QUIT) goto done;
            TranslateMessage(&m);
            DispatchMessageW(&m);
        }
    }

done:
    g_tray_hwnd = NULL;
    if (g_tray_icon_handle && g_tray_icon_owned) DestroyIcon(g_tray_icon_handle);
    g_tray_icon_handle = NULL;
    g_tray_icon_owned = 0;
    return 0;
}

int32_t scan_win_tray_init(
    const uint8_t *open_lbl, size_t open_len,
    const uint8_t *quit_lbl, size_t quit_len
) {
    if (g_tray_thread) return 1;
    if (open_lbl && open_len > 0) {
        (void)utf8_to_wide_trunc(open_lbl, open_len, g_tray_open_lbl, 128);
    }
    if (quit_lbl && quit_len > 0) {
        (void)utf8_to_wide_trunc(quit_lbl, quit_len, g_tray_quit_lbl, 128);
    }
    g_tray_stop_event = CreateEventW(NULL, TRUE, FALSE, NULL);
    g_tray_thread = CreateThread(NULL, 0, tray_thread_main, NULL, 0, NULL);
    return g_tray_thread ? 1 : 0;
}

int32_t scan_win_tray_poll(void) {
    return (int32_t)InterlockedExchange(&g_tray_action, 0);
}

int32_t scan_win_tray_destroy(void) {
    if (g_tray_stop_event) SetEvent(g_tray_stop_event);
    if (g_tray_hwnd) PostMessageW(g_tray_hwnd, WM_CLOSE, 0, 0);
    int exited = 1;
    if (g_tray_thread) {
        DWORD wr = WaitForSingleObject(g_tray_thread, 2000);
        exited = (wr == WAIT_OBJECT_0) ? 1 : 0;
        CloseHandle(g_tray_thread);
        g_tray_thread = NULL;
    }
    if (exited) {
        if (g_tray_stop_event) { CloseHandle(g_tray_stop_event); g_tray_stop_event = NULL; }
        if (g_reopen_event) { CloseHandle(g_reopen_event); g_reopen_event = NULL; }
    }
    if (g_instance_mutex) {
        CloseHandle(g_instance_mutex);
        g_instance_mutex = NULL;
    }
    return 1;
}

int32_t scan_win_bring_to_front(void) {
    FindWinCtx ctx = { GetCurrentProcessId(), NULL };
    EnumWindows(find_main_win_cb, (LPARAM)&ctx);
    if (!ctx.hwnd) {
        EnumWindows(find_any_main_win_cb, (LPARAM)&ctx);
    }
    HWND hwnd = ctx.hwnd ? ctx.hwnd : g_main_hwnd;
    if (!hwnd || !IsWindow(hwnd)) return 0;
    if (IsIconic(hwnd)) {
        ShowWindow(hwnd, SW_RESTORE);
    } else {
        ShowWindow(hwnd, SW_SHOW);
    }
    SetForegroundWindow(hwnd);
    return 1;
}

int64_t scan_win_exe_path(uint8_t *out_buf, size_t out_cap) {
    wchar_t exe_path[MAX_PATH * 2];
    DWORD n = GetModuleFileNameW(NULL, exe_path, MAX_PATH * 2 - 1);
    if (n == 0 || n >= MAX_PATH * 2) return -1;
    exe_path[n] = L'\0';
    int needed = WideCharToMultiByte(CP_UTF8, 0, exe_path, -1, NULL, 0, NULL, NULL);
    if (needed <= 1) return -1;
    size_t slen = (size_t)(needed - 1);
    if (!out_buf || slen > out_cap) return -1;
    int write_cap = out_cap > 0x7FFFFFFFu ? 0x7FFFFFFF : (int)out_cap;
    WideCharToMultiByte(CP_UTF8, 0, exe_path, -1, (char *)out_buf, write_cap, NULL, NULL);
    return (int64_t)slen;
}

int32_t scan_win_confirm(
    const uint8_t *title_utf8, size_t title_len,
    const uint8_t *msg_utf8, size_t msg_len
) {
    wchar_t wtitle[256];
    wchar_t wmsg[1024];
    wtitle[0] = L'\0';
    wmsg[0] = L'\0';
    if (title_utf8 && title_len > 0) {
        (void)utf8_to_wide_trunc(title_utf8, title_len, wtitle, 256);
    }
    if (msg_utf8 && msg_len > 0) {
        (void)utf8_to_wide_trunc(msg_utf8, msg_len, wmsg, 1024);
    }
    FindWinCtx ctx = { GetCurrentProcessId(), NULL };
    EnumWindows(find_main_win_cb, (LPARAM)&ctx);
    HWND owner = ctx.hwnd ? ctx.hwnd : g_main_hwnd;
    int res = MessageBoxW(owner, wmsg, wtitle[0] ? wtitle : L"Scan Studio", MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2);
    return (res == IDYES) ? 1 : 0;
}

#else
int32_t scan_win_is_dark_mode(void) { return 1; }
uint32_t scan_win_accent_rgb(void) { return 0x0078D4u; }
int32_t scan_win_is_german(void) { return 0; }
int32_t scan_win_single_instance(const uint8_t *name_utf8, size_t name_len) { (void)name_utf8; (void)name_len; return 1; }
int64_t scan_win_save_pdf_dialog(const uint8_t *a, size_t b, const uint8_t *c, size_t d, const uint8_t *e, size_t f, uint8_t *g, size_t h) {
    (void)a;(void)b;(void)c;(void)d;(void)e;(void)f;(void)g;(void)h; return -1;
}
int64_t scan_win_ocr_rgba(const uint8_t *a, size_t al, uint32_t b, uint32_t c, const uint8_t *d, size_t e, uint8_t *f, size_t g) {
    (void)a;(void)al;(void)b;(void)c;(void)d;(void)e;(void)f;(void)g; return -1;
}
int32_t scan_win_apply_icon(void) { return 0; }
int32_t scan_win_get_window_rect(int32_t *a, int32_t *b, int32_t *c, int32_t *d, int32_t *e) { (void)a;(void)b;(void)c;(void)d;(void)e; return 0; }
int32_t scan_win_restore_window_rect(int32_t a, int32_t b, int32_t c, int32_t d, int32_t e) { (void)a;(void)b;(void)c;(void)d;(void)e; return 0; }
int32_t scan_win_wake_window(void) { return 0; }
int32_t scan_win_tray_init(const uint8_t *a, size_t b, const uint8_t *c, size_t d) { (void)a;(void)b;(void)c;(void)d; return 0; }
int32_t scan_win_tray_poll(void) { return 0; }
int32_t scan_win_tray_destroy(void) { return 0; }
int32_t scan_win_bring_to_front(void) { return 0; }
int64_t scan_win_exe_path(uint8_t *a, size_t b) { (void)a;(void)b; return -1; }
int32_t scan_win_confirm(const uint8_t *a, size_t b, const uint8_t *c, size_t d) { (void)a;(void)b;(void)c;(void)d; return 1; }
#endif

#if __has_include("build_hash.h")
#include "build_hash.h"
#endif
#ifndef SCAN_STUDIO_GIT_HASH
#define SCAN_STUDIO_GIT_HASH "dev"
#endif

int64_t scan_win_git_hash(uint8_t *out_buf, size_t out_cap) {
    const char *h = SCAN_STUDIO_GIT_HASH;
    size_t n = strlen(h);
    if (!out_buf || out_cap == 0) return -1;
    if (n > out_cap) n = out_cap;
    memcpy(out_buf, h, n);
    return (int64_t)n;
}
