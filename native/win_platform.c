#define _CRT_SECURE_NO_WARNINGS
#include <stdint.h>
#include <stddef.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>

#ifdef _WIN32
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <commdlg.h>
#include <wincodec.h>
#include <winhttp.h>
#include <bcrypt.h>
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

// ── Single Instance & Reopen Event ──────────────────────────────────────────

static HANDLE g_instance_mutex = NULL;
static HANDLE g_reopen_event = NULL;

int32_t scan_win_single_instance(const uint8_t *name_utf8, size_t name_len) {
    if (!name_utf8 || name_len == 0 || name_len > 200) return 1;
    wchar_t wname[256];
    wchar_t wevent[280];
    int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)name_utf8, (int)name_len, wname, 240);
    if (n <= 0) return 1;
    wname[n] = L'\0';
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

// ── Clipboard ───────────────────────────────────────────────────────────────

int32_t scan_win_copy_clipboard(const uint8_t *utf8, size_t len) {
    if (!utf8 && len > 0) return -1;
    int wlen = len == 0 ? 0 : MultiByteToWideChar(CP_UTF8, 0, (const char *)utf8, (int)len, NULL, 0);
    if (len > 0 && wlen <= 0) return -1;
    HGLOBAL hmem = GlobalAlloc(GMEM_MOVEABLE, (size_t)(wlen + 1) * sizeof(wchar_t));
    if (!hmem) return -1;
    wchar_t *dst = (wchar_t *)GlobalLock(hmem);
    if (!dst) {
        GlobalFree(hmem);
        return -1;
    }
    if (wlen > 0) {
        MultiByteToWideChar(CP_UTF8, 0, (const char *)utf8, (int)len, dst, wlen);
    }
    dst[wlen] = L'\0';
    GlobalUnlock(hmem);
    if (!OpenClipboard(NULL)) {
        GlobalFree(hmem);
        return -1;
    }
    EmptyClipboard();
    if (!SetClipboardData(CF_UNICODETEXT, hmem)) {
        CloseClipboard();
        GlobalFree(hmem);
        return -1;
    }
    CloseClipboard();
    return 0;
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
        int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)default_name, (int)default_name_len, wfile, MAX_PATH * 2 - 1);
        if (n > 0) wfile[n] = L'\0';
    }
    if (init_dir && init_dir_len > 0) {
        int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)init_dir, (int)init_dir_len, wdir, MAX_PATH * 2 - 1);
        if (n > 0) wdir[n] = L'\0';
    }
    if (title_utf8 && title_len > 0) {
        int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)title_utf8, (int)title_len, wtitle, 255);
        if (n > 0) wtitle[n] = L'\0';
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
    WideCharToMultiByte(CP_UTF8, 0, wfile, -1, (char *)out_buf, (int)out_cap, NULL, NULL);
    return (int64_t)slen;
}

// ── mDNS Discovery (_uscan._tcp.local. and _uscans._tcp.local.) ─────────────

typedef struct {
    char target[256];
    uint16_t port;
    int is_https;
} MdnsSrv;

typedef struct {
    char host[256];
    char ip[32];
} MdnsHost;

static int dns_read_name(const uint8_t *pkt, size_t pkt_len, size_t offset, char *out, size_t out_cap, size_t *next_offset) {
    size_t pos = offset;
    size_t out_pos = 0;
    int jumped = 0;
    int jumps = 0;
    while (pos < pkt_len) {
        uint8_t len = pkt[pos];
        if (len == 0) {
            if (!jumped && next_offset) *next_offset = pos + 1;
            if (out_pos < out_cap) out[out_pos] = '\0';
            return 0;
        }
        if ((len & 0xC0) == 0xC0) {
            if (pos + 1 >= pkt_len) return -1;
            uint16_t ptr = (uint16_t)(((len & 0x3F) << 8) | pkt[pos + 1]);
            if (ptr >= pkt_len) return -1;
            if (!jumped && next_offset) *next_offset = pos + 2;
            jumped = 1;
            pos = ptr;
            if (++jumps > 32) return -1;
            continue;
        }
        pos++;
        if (pos + len > pkt_len) return -1;
        if (out_pos + len + 2 >= out_cap) return -1;
        if (out_pos > 0) out[out_pos++] = '.';
        memcpy(out + out_pos, pkt + pos, len);
        out_pos += len;
        pos += len;
    }
    return -1;
}

static size_t dns_build_ptr_query(uint8_t *buf, const char *service) {
    memset(buf, 0, 12);
    buf[5] = 1; // QDCOUNT = 1
    size_t pos = 12;
    const char *p = service;
    while (*p) {
        const char *dot = strchr(p, '.');
        size_t llen = dot ? (size_t)(dot - p) : strlen(p);
        if (llen == 0) break;
        buf[pos++] = (uint8_t)llen;
        memcpy(buf + pos, p, llen);
        pos += llen;
        if (!dot) break;
        p = dot + 1;
    }
    buf[pos++] = 0;
    buf[pos++] = 0; buf[pos++] = 12; // QTYPE = PTR
    buf[pos++] = 0; buf[pos++] = 1;  // QCLASS = IN
    return pos;
}

static int str_ends_ci(const char *s, const char *suffix) {
    size_t sl = strlen(s), sufl = strlen(suffix);
    if (sl < sufl) return 0;
    return _stricmp(s + sl - sufl, suffix) == 0;
}

int64_t scan_win_mdns_discover(uint32_t timeout_ms, uint8_t *out_buf, size_t out_cap) {
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return -1;

    SOCKET sock = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (sock == INVALID_SOCKET) {
        WSACleanup();
        return -1;
    }

    int reuse = 1;
    setsockopt(sock, SOL_SOCKET, SO_REUSEADDR, (const char *)&reuse, sizeof(reuse));

    struct sockaddr_in bind_addr;
    memset(&bind_addr, 0, sizeof(bind_addr));
    bind_addr.sin_family = AF_INET;
    bind_addr.sin_addr.s_addr = htonl(INADDR_ANY);
    bind_addr.sin_port = htons(0);
    bind(sock, (struct sockaddr *)&bind_addr, sizeof(bind_addr));

    struct sockaddr_in mcast;
    memset(&mcast, 0, sizeof(mcast));
    mcast.sin_family = AF_INET;
    inet_pton(AF_INET, "224.0.0.251", &mcast.sin_addr);
    mcast.sin_port = htons(5353);

    uint8_t q1[128], q2[128];
    size_t q1_len = dns_build_ptr_query(q1, "_uscan._tcp.local");
    size_t q2_len = dns_build_ptr_query(q2, "_uscans._tcp.local");

    sendto(sock, (const char *)q1, (int)q1_len, 0, (struct sockaddr *)&mcast, sizeof(mcast));
    sendto(sock, (const char *)q2, (int)q2_len, 0, (struct sockaddr *)&mcast, sizeof(mcast));

    MdnsSrv srvs[64];
    int srv_count = 0;
    MdnsHost hosts[64];
    int host_count = 0;

    ULONGLONG start = GetTickCount64();
    int resent = 0;
    uint8_t pkt[4096];

    while (1) {
        ULONGLONG elapsed = GetTickCount64() - start;
        if (elapsed >= timeout_ms) break;
        if (!resent && elapsed >= 600) {
            sendto(sock, (const char *)q1, (int)q1_len, 0, (struct sockaddr *)&mcast, sizeof(mcast));
            sendto(sock, (const char *)q2, (int)q2_len, 0, (struct sockaddr *)&mcast, sizeof(mcast));
            resent = 1;
        }
        DWORD rem = (DWORD)(timeout_ms - elapsed);
        if (rem > 200) rem = 200;

        fd_set rfds;
        FD_ZERO(&rfds);
        FD_SET(sock, &rfds);
        struct timeval tv;
        tv.tv_sec = (long)(rem / 1000);
        tv.tv_usec = (long)((rem % 1000) * 1000);
        int sel = select(0, &rfds, NULL, NULL, &tv);
        if (sel <= 0) continue;

        int rlen = recv(sock, (char *)pkt, sizeof(pkt), 0);
        if (rlen < 12) continue;
        size_t plen = (size_t)rlen;

        uint16_t qd = (uint16_t)((pkt[4] << 8) | pkt[5]);
        uint16_t an = (uint16_t)((pkt[6] << 8) | pkt[7]);
        uint16_t ns = (uint16_t)((pkt[8] << 8) | pkt[9]);
        uint16_t ar = (uint16_t)((pkt[10] << 8) | pkt[11]);

        size_t pos = 12;
        char tmp_name[256];
        for (uint16_t i = 0; i < qd; i++) {
            if (dns_read_name(pkt, plen, pos, tmp_name, sizeof(tmp_name), &pos) != 0) { pos = plen; break; }
            pos += 4;
        }
        uint32_t total_rr = (uint32_t)an + ns + ar;
        for (uint32_t i = 0; i < total_rr && pos < plen; i++) {
            char rr_name[256];
            if (dns_read_name(pkt, plen, pos, rr_name, sizeof(rr_name), &pos) != 0) break;
            if (pos + 10 > plen) break;
            uint16_t rtype = (uint16_t)((pkt[pos] << 8) | pkt[pos + 1]);
            uint16_t rdlen = (uint16_t)((pkt[pos + 8] << 8) | pkt[pos + 9]);
            pos += 10;
            if (pos + rdlen > plen) break;

            if (rtype == 33 && rdlen >= 6) { // SRV
                int is_uscan = str_ends_ci(rr_name, "_uscan._tcp.local");
                int is_uscans = str_ends_ci(rr_name, "_uscans._tcp.local");
                if ((is_uscan || is_uscans) && srv_count < 64) {
                    uint16_t port = (uint16_t)((pkt[pos + 4] << 8) | pkt[pos + 5]);
                    char target[256];
                    if (dns_read_name(pkt, plen, pos + 6, target, sizeof(target), NULL) == 0) {
                        int dup = 0;
                        for (int k = 0; k < srv_count; k++) {
                            if (_stricmp(srvs[k].target, target) == 0 && srvs[k].port == port && srvs[k].is_https == is_uscans) {
                                dup = 1; break;
                            }
                        }
                        if (!dup) {
                            strncpy(srvs[srv_count].target, target, sizeof(srvs[srv_count].target) - 1);
                            srvs[srv_count].target[sizeof(srvs[srv_count].target) - 1] = '\0';
                            srvs[srv_count].port = port;
                            srvs[srv_count].is_https = is_uscans ? 1 : 0;
                            srv_count++;
                        }
                    }
                }
            } else if (rtype == 1 && rdlen == 4 && host_count < 64) { // A
                char ip[32];
                snprintf(ip, sizeof(ip), "%u.%u.%u.%u", pkt[pos], pkt[pos + 1], pkt[pos + 2], pkt[pos + 3]);
                int dup = 0;
                for (int k = 0; k < host_count; k++) {
                    if (_stricmp(hosts[k].host, rr_name) == 0 && strcmp(hosts[k].ip, ip) == 0) {
                        dup = 1; break;
                    }
                }
                if (!dup) {
                    strncpy(hosts[host_count].host, rr_name, sizeof(hosts[host_count].host) - 1);
                    hosts[host_count].host[sizeof(hosts[host_count].host) - 1] = '\0';
                    strncpy(hosts[host_count].ip, ip, sizeof(hosts[host_count].ip) - 1);
                    hosts[host_count].ip[sizeof(hosts[host_count].ip) - 1] = '\0';
                    host_count++;
                }
            }
            pos += rdlen;
        }
    }

    closesocket(sock);
    WSACleanup();

    size_t out_pos = 0;
    for (int i = 0; i < srv_count; i++) {
        for (int j = 0; j < host_count; j++) {
            if (_stricmp(srvs[i].target, hosts[j].host) == 0) {
                char line[128];
                int n = snprintf(line, sizeof(line), "%s://%s:%u/\n",
                    srvs[i].is_https ? "https" : "http", hosts[j].ip, (unsigned)srvs[i].port);
                if (n > 0 && out_pos + (size_t)n <= out_cap) {
                    memcpy(out_buf + out_pos, line, (size_t)n);
                    out_pos += (size_t)n;
                }
            }
        }
    }
    return (int64_t)out_pos;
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
    if (!rgba || rgba_len < (size_t)width * (size_t)height * 4 || width == 0 || height == 0 || !lang_utf8 || lang_len == 0) return -1;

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
    int wl = MultiByteToWideChar(CP_UTF8, 0, (const char *)lang_utf8, (int)lang_len, wlang, 63);
    if (wl <= 0) goto cleanup;
    wlang[wl] = L'\0';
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
            size_t needed = (size_t)width * (size_t)height * 4;
            if (dst && cap >= needed) {
                memcpy(dst, rgba, needed);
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
    for (int iter = 0; iter < 6000; iter++) {
        WAsyncStatus st = WAsync_Started;
        if (FAILED((*(IAsyncInfo_v **)async_info)->get_Status(async_info, &st))) goto cleanup_h;
        if (st == WAsync_Completed) { completed = 1; break; }
        if (st == WAsync_Error || st == WAsync_Canceled) goto cleanup_h;
        Sleep(5);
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
                            if (rn > 0 && out_pos + (size_t)rn <= out_cap) {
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

// ── Win32 WIC JPEG Decoder (handles HP DNL height=0 JPEGs) ──────────────────

int32_t scan_win_decode_jpeg_rgba(
    const uint8_t *jpeg, size_t jpeg_len,
    uint32_t max_edge,
    uint32_t *out_orig_w, uint32_t *out_orig_h,
    uint32_t *out_w, uint32_t *out_h,
    uint8_t *out_rgba, size_t out_cap
) {
    if (!jpeg || jpeg_len < 4 || !out_orig_w || !out_orig_h || !out_w || !out_h) return -1;

    HRESULT init_hr = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    int did_init = (init_hr == S_OK || init_hr == S_FALSE);

    IWICImagingFactory *factory = NULL;
    IWICStream *stream = NULL;
    IWICBitmapDecoder *decoder = NULL;
    IWICBitmapFrameDecode *frame = NULL;
    IWICBitmapScaler *scaler = NULL;
    IWICFormatConverter *conv = NULL;
    int32_t ret = -1;

    if (FAILED(CoCreateInstance(&CLSID_WICImagingFactory, NULL, CLSCTX_INPROC_SERVER, &IID_IWICImagingFactory, (void **)&factory))) goto done;
    if (FAILED(factory->lpVtbl->CreateStream(factory, &stream))) goto done;
    if (FAILED(stream->lpVtbl->InitializeFromMemory(stream, (BYTE *)jpeg, (DWORD)jpeg_len))) goto done;
    if (FAILED(factory->lpVtbl->CreateDecoderFromStream(factory, (IStream *)stream, NULL, WICDecodeMetadataCacheOnLoad, &decoder))) goto done;
    if (FAILED(decoder->lpVtbl->GetFrame(decoder, 0, &frame))) goto done;

    UINT ow = 0, oh = 0;
    if (FAILED(frame->lpVtbl->GetSize(frame, &ow, &oh)) || ow == 0 || oh == 0) goto done;
    *out_orig_w = (uint32_t)ow;
    *out_orig_h = (uint32_t)oh;

    UINT tw = ow, th = oh;
    if (max_edge > 0) {
        UINT longest = ow >= oh ? ow : oh;
        if (longest > max_edge) {
            double sc = (double)max_edge / (double)longest;
            tw = (UINT)(ow * sc);
            th = (UINT)(oh * sc);
            if (tw < 1) tw = 1;
            if (th < 1) th = 1;
        }
    }
    *out_w = (uint32_t)tw;
    *out_h = (uint32_t)th;

    size_t needed = (size_t)tw * (size_t)th * 4;
    if (!out_rgba || out_cap < needed) {
        ret = 1; // caller should allocate `needed` bytes
        goto done;
    }

    IWICBitmapSource *src = (IWICBitmapSource *)frame;
    if (tw != ow || th != oh) {
        if (FAILED(factory->lpVtbl->CreateBitmapScaler(factory, &scaler))) goto done;
        if (FAILED(scaler->lpVtbl->Initialize(scaler, src, tw, th, WICBitmapInterpolationModeFant))) goto done;
        src = (IWICBitmapSource *)scaler;
    }

    if (FAILED(factory->lpVtbl->CreateFormatConverter(factory, &conv))) goto done;
    if (FAILED(conv->lpVtbl->Initialize(conv, src, &GUID_WICPixelFormat32bppRGBA, WICBitmapDitherTypeNone, NULL, 0.0, WICBitmapPaletteTypeCustom))) goto done;

    if (FAILED(conv->lpVtbl->CopyPixels(conv, NULL, tw * 4, (UINT)needed, out_rgba))) goto done;
    ret = 0;

done:
    if (conv) conv->lpVtbl->Release(conv);
    if (scaler) scaler->lpVtbl->Release(scaler);
    if (frame) frame->lpVtbl->Release(frame);
    if (decoder) decoder->lpVtbl->Release(decoder);
    if (stream) stream->lpVtbl->Release(stream);
    if (factory) factory->lpVtbl->Release(factory);
    if (did_init) CoUninitialize();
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
        wchar_t exe_path[MAX_PATH * 2];
        DWORD n = GetModuleFileNameW(NULL, exe_path, MAX_PATH * 2 - 1);
        if (n > 0 && n < MAX_PATH * 2 - 32) {
            exe_path[n] = L'\0';
            wchar_t *slash = wcsrchr(exe_path, L'\\');
            if (slash) {
                wcscpy(slash + 1, L"ScanStudio.ico");
                int cx_big = GetSystemMetrics(SM_CXICON);
                int cy_big = GetSystemMetrics(SM_CYICON);
                int cx_sm  = GetSystemMetrics(SM_CXSMICON);
                int cy_sm  = GetSystemMetrics(SM_CYSMICON);
                g_cached_big_icon = (HICON)LoadImageW(NULL, exe_path, IMAGE_ICON, cx_big, cy_big, LR_LOADFROMFILE);
                g_cached_sm_icon  = (HICON)LoadImageW(NULL, exe_path, IMAGE_ICON, cx_sm, cy_sm, LR_LOADFROMFILE);
            }
        }
    }
    if (!g_cached_big_icon && !g_cached_sm_icon) return 0;

    IconEnumCtx ctx = { GetCurrentProcessId(), g_cached_big_icon, g_cached_sm_icon, 0 };
    EnumWindows(apply_icon_enum_cb, (LPARAM)&ctx);
    return ctx.applied;
}

// ── Monotonic Milliseconds & Local Timestamp Filename ────────────────────────

uint64_t scan_win_monotonic_ms(void) {
    return (uint64_t)GetTickCount64();
}

int64_t scan_win_timestamp_pdf_name(uint8_t *out_buf, size_t out_cap) {
    SYSTEMTIME st;
    GetLocalTime(&st);
    char name[64];
    int n = snprintf(name, sizeof(name), "Scan-%04u-%02u-%02u-%02u%02u%02u.pdf",
        (unsigned)st.wYear, (unsigned)st.wMonth, (unsigned)st.wDay,
        (unsigned)st.wHour, (unsigned)st.wMinute, (unsigned)st.wSecond);
    if (n <= 0 || !out_buf || (size_t)n > out_cap) return -1;
    memcpy(out_buf, name, (size_t)n);
    return (int64_t)n;
}

// ── HTTPS Download with Incremental SHA-256 Verification (WinHTTP + BCrypt) ─

int32_t scan_win_https_download(
    const uint8_t *url_utf8, size_t url_len,
    const uint8_t *out_path_utf8, size_t out_path_len,
    const uint8_t *expected_sha256, size_t sha_len
) {
    if (!url_utf8 || url_len == 0 || !out_path_utf8 || out_path_len == 0 || !expected_sha256 || sha_len != 64) {
        return -1;
    }

    wchar_t wurl[2048];
    wchar_t wout[MAX_PATH * 2];
    wchar_t wtmp[MAX_PATH * 2 + 8];
    int ul = MultiByteToWideChar(CP_UTF8, 0, (const char *)url_utf8, (int)url_len, wurl, 2047);
    int ol = MultiByteToWideChar(CP_UTF8, 0, (const char *)out_path_utf8, (int)out_path_len, wout, MAX_PATH * 2 - 1);
    if (ul <= 0 || ol <= 0) return -1;
    wurl[ul] = L'\0';
    wout[ol] = L'\0';
    _snwprintf(wtmp, MAX_PATH * 2 + 7, L"%s.tmp", wout);

    URL_COMPONENTSW uc;
    memset(&uc, 0, sizeof(uc));
    uc.dwStructSize = sizeof(uc);
    wchar_t host[256];
    wchar_t path[1536];
    uc.lpszHostName = host;
    uc.dwHostNameLength = 256;
    uc.lpszUrlPath = path;
    uc.dwUrlPathLength = 1536;
    if (!WinHttpCrackUrl(wurl, 0, 0, &uc) || uc.nScheme != INTERNET_SCHEME_HTTPS) return -2;

    HINTERNET hSession = NULL, hConnect = NULL, hRequest = NULL;
    BCRYPT_ALG_HANDLE hAlg = NULL;
    BCRYPT_HASH_HANDLE hHash = NULL;
    HANDLE hFile = INVALID_HANDLE_VALUE;
    int32_t ret = -1;

    hSession = WinHttpOpen(L"ScanStudio/0.2", WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!hSession) goto done;
    DWORD redirect = WINHTTP_OPTION_REDIRECT_POLICY_DISALLOW_HTTPS_TO_HTTP;
    WinHttpSetOption(hSession, WINHTTP_OPTION_REDIRECT_POLICY, &redirect, sizeof(redirect));
    WinHttpSetTimeouts(hSession, 15000, 15000, 30000, 60000);

    hConnect = WinHttpConnect(hSession, host, uc.nPort, 0);
    if (!hConnect) goto done;
    hRequest = WinHttpOpenRequest(hConnect, L"GET", path, NULL, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, WINHTTP_FLAG_SECURE);
    if (!hRequest) goto done;
    if (!WinHttpSendRequest(hRequest, WINHTTP_NO_ADDITIONAL_HEADERS, 0, WINHTTP_NO_REQUEST_DATA, 0, 0, 0)) goto done;
    if (!WinHttpReceiveResponse(hRequest, NULL)) goto done;

    DWORD status = 0;
    DWORD status_sz = sizeof(status);
    if (!WinHttpQueryHeaders(hRequest, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &status, &status_sz, WINHTTP_NO_HEADER_INDEX) || status < 200 || status >= 300) {
        ret = -3;
        goto done;
    }

    if (BCryptOpenAlgorithmProvider(&hAlg, BCRYPT_SHA256_ALGORITHM, NULL, 0) != 0) goto done;
    if (BCryptCreateHash(hAlg, &hHash, NULL, 0, NULL, 0, 0) != 0) goto done;

    hFile = CreateFileW(wtmp, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (hFile == INVALID_HANDLE_VALUE) goto done;

    uint8_t buf[65536];
    uint64_t total_downloaded = 0;
    const uint64_t max_download_bytes = 256ULL * 1024ULL * 1024ULL;
    for (;;) {
        DWORD avail = 0;
        if (!WinHttpQueryDataAvailable(hRequest, &avail)) goto done;
        if (avail == 0) break;
        while (avail > 0) {
            DWORD chunk = avail > sizeof(buf) ? (DWORD)sizeof(buf) : avail;
            DWORD got = 0;
            if (!WinHttpReadData(hRequest, buf, chunk, &got)) goto done;
            if (got == 0) break;
            total_downloaded += (uint64_t)got;
            if (total_downloaded > max_download_bytes) { ret = -5; goto done; }
            if (BCryptHashData(hHash, buf, got, 0) != 0) goto done;
            DWORD written = 0;
            if (!WriteFile(hFile, buf, got, &written, NULL) || written != got) goto done;
            avail -= got;
        }
    }

    uint8_t digest[32];
    if (BCryptFinishHash(hHash, digest, sizeof(digest), 0) != 0) goto done;
    char hex[65];
    for (int i = 0; i < 32; i++) {
        snprintf(hex + i * 2, 3, "%02X", digest[i]);
    }
    hex[64] = '\0';

    char exp[65];
    memcpy(exp, expected_sha256, 64);
    exp[64] = '\0';
    if (_stricmp(hex, exp) != 0) {
        ret = -4; // SHA-256 mismatch
        goto done;
    }

    CloseHandle(hFile);
    hFile = INVALID_HANDLE_VALUE;
    if (!MoveFileExW(wtmp, wout, MOVEFILE_REPLACE_EXISTING)) goto done;
    ret = 0;

done:
    if (hFile != INVALID_HANDLE_VALUE) CloseHandle(hFile);
    if (ret != 0) DeleteFileW(wtmp);
    if (hHash) BCryptDestroyHash(hHash);
    if (hAlg) BCryptCloseAlgorithmProvider(hAlg, 0);
    if (hRequest) WinHttpCloseHandle(hRequest);
    if (hConnect) WinHttpCloseHandle(hConnect);
    if (hSession) WinHttpCloseHandle(hSession);
    return ret;
}

// ── Cursor Position in Logical Window Points (for OCR box hover preview) ───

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

int32_t scan_win_cursor_in_window(float *out_x, float *out_y, float *out_w, float *out_h) {
    if (!out_x || !out_y || !out_w || !out_h) return 0;
    FindWinCtx ctx = { GetCurrentProcessId(), NULL };
    EnumWindows(find_main_win_cb, (LPARAM)&ctx);
    if (!ctx.hwnd) return 0;

    POINT pt;
    if (!GetCursorPos(&pt)) return 0;
    HWND under = WindowFromPoint(pt);
    if (under != ctx.hwnd && GetAncestor(under, GA_ROOT) != ctx.hwnd) return 0;
    if (!ScreenToClient(ctx.hwnd, &pt)) return 0;

    RECT rc;
    if (!GetClientRect(ctx.hwnd, &rc)) return 0;
    UINT dpi = GetDpiForWindow(ctx.hwnd);
    float scale = dpi > 0 ? ((float)dpi / 96.0f) : 1.0f;
    *out_x = (float)pt.x / scale;
    *out_y = (float)pt.y / scale;
    *out_w = (float)(rc.right - rc.left) / scale;
    *out_h = (float)(rc.bottom - rc.top) / scale;
    return 1;
}

// ── Window Geometry Get / Restore (for window.json persistence) ────────────

int32_t scan_win_get_window_rect(int32_t *out_x, int32_t *out_y, int32_t *out_w, int32_t *out_h, int32_t *out_max) {
    if (!out_x || !out_y || !out_w || !out_h || !out_max) return 0;
    FindWinCtx ctx = { GetCurrentProcessId(), NULL };
    EnumWindows(find_main_win_cb, (LPARAM)&ctx);
    if (!ctx.hwnd) return 0;

    WINDOWPLACEMENT wp;
    memset(&wp, 0, sizeof(wp));
    wp.length = sizeof(wp);
    if (!GetWindowPlacement(ctx.hwnd, &wp)) return 0;

    int is_max = (wp.showCmd == SW_SHOWMAXIMIZED) ? 1 : 0;
    int is_min = (wp.showCmd == SW_SHOWMINIMIZED) ? 1 : 0;
    // When snapped to a screen edge (Aero Snap), GetWindowPlacement.rcNormalPosition still holds
    // the pre-snap bounds, while GetWindowRect returns the actual visible snapped rectangle.
    RECT nr = wp.rcNormalPosition;
    if (!is_max && !is_min) {
        RECT wr;
        if (GetWindowRect(ctx.hwnd, &wr)) {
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
    wchar_t exe_path[MAX_PATH * 2];
    DWORD n = GetModuleFileNameW(NULL, exe_path, MAX_PATH * 2 - 1);
    if (n > 0 && n < MAX_PATH * 2 - 32) {
        exe_path[n] = L'\0';
        wchar_t *slash = wcsrchr(exe_path, L'\\');
        if (slash) {
            wcscpy(slash + 1, L"ScanStudio.ico");
            int cx = GetSystemMetrics(SM_CXSMICON);
            int cy = GetSystemMetrics(SM_CYSMICON);
            HICON ico = (HICON)LoadImageW(NULL, exe_path, IMAGE_ICON, cx, cy, LR_LOADFROMFILE);
            if (ico) { *out_owned = 1; return ico; }
        }
    }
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
                } else if (cmd == ID_TRAY_QUIT) {
                    InterlockedExchange(&g_tray_action, 2);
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
        int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)open_lbl, (int)open_len, g_tray_open_lbl, 127);
        if (n > 0) g_tray_open_lbl[n] = L'\0';
    }
    if (quit_lbl && quit_len > 0) {
        int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)quit_lbl, (int)quit_len, g_tray_quit_lbl, 127);
        if (n > 0) g_tray_quit_lbl[n] = L'\0';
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
    WideCharToMultiByte(CP_UTF8, 0, exe_path, -1, (char *)out_buf, (int)out_cap, NULL, NULL);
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
        int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)title_utf8, (int)title_len, wtitle, 255);
        if (n > 0) wtitle[n] = L'\0';
    }
    if (msg_utf8 && msg_len > 0) {
        int n = MultiByteToWideChar(CP_UTF8, 0, (const char *)msg_utf8, (int)msg_len, wmsg, 1023);
        if (n > 0) wmsg[n] = L'\0';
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
int32_t scan_win_copy_clipboard(const uint8_t *utf8, size_t len) { (void)utf8; (void)len; return -1; }
int64_t scan_win_save_pdf_dialog(const uint8_t *a, size_t b, const uint8_t *c, size_t d, const uint8_t *e, size_t f, uint8_t *g, size_t h) {
    (void)a;(void)b;(void)c;(void)d;(void)e;(void)f;(void)g;(void)h; return -1;
}
int64_t scan_win_mdns_discover(uint32_t timeout_ms, uint8_t *out_buf, size_t out_cap) {
    (void)timeout_ms;(void)out_buf;(void)out_cap; return 0;
}
int64_t scan_win_ocr_rgba(const uint8_t *a, size_t al, uint32_t b, uint32_t c, const uint8_t *d, size_t e, uint8_t *f, size_t g) {
    (void)a;(void)al;(void)b;(void)c;(void)d;(void)e;(void)f;(void)g; return -1;
}
int32_t scan_win_decode_jpeg_rgba(const uint8_t *a, size_t b, uint32_t c, uint32_t *d, uint32_t *e, uint32_t *f, uint32_t *g, uint8_t *h, size_t i) {
    (void)a;(void)b;(void)c;(void)d;(void)e;(void)f;(void)g;(void)h;(void)i; return -1;
}
int32_t scan_win_apply_icon(void) { return 0; }
uint64_t scan_win_monotonic_ms(void) { return 0; }
int64_t scan_win_timestamp_pdf_name(uint8_t *out_buf, size_t out_cap) { (void)out_buf; (void)out_cap; return -1; }
int32_t scan_win_https_download(const uint8_t *a, size_t b, const uint8_t *c, size_t d, const uint8_t *e, size_t f) {
    (void)a;(void)b;(void)c;(void)d;(void)e;(void)f; return -1;
}
int32_t scan_win_cursor_in_window(float *a, float *b, float *c, float *d) { (void)a;(void)b;(void)c;(void)d; return 0; }
int32_t scan_win_get_window_rect(int32_t *a, int32_t *b, int32_t *c, int32_t *d, int32_t *e) { (void)a;(void)b;(void)c;(void)d;(void)e; return 0; }
int32_t scan_win_restore_window_rect(int32_t a, int32_t b, int32_t c, int32_t d, int32_t e) { (void)a;(void)b;(void)c;(void)d;(void)e; return 0; }
int32_t scan_win_tray_init(const uint8_t *a, size_t b, const uint8_t *c, size_t d) { (void)a;(void)b;(void)c;(void)d; return 0; }
int32_t scan_win_tray_poll(void) { return 0; }
int32_t scan_win_tray_destroy(void) { return 0; }
int32_t scan_win_bring_to_front(void) { return 0; }
int64_t scan_win_exe_path(uint8_t *a, size_t b) { (void)a;(void)b; return -1; }
int32_t scan_win_confirm(const uint8_t *a, size_t b, const uint8_t *c, size_t d) { (void)a;(void)b;(void)c;(void)d; return 1; }
#endif
