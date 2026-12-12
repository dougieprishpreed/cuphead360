/* Code paging (from cult360, 2026-12-12): the translated functions that never ran on the PC's coverage runs over the
 * whole game (tools/paging.py) aren't in the XEX. They are packed in groups in GameData/CODE.PAK
 * (console/xsdk/page_pack.py) and loaded here, into the .jit region, when one is first called: its stub's slot held
 * its group's thunk, which came through ch360_page_fault (paging_entry.S) to ch360_page_in. A group's first load logs
 * a CODEPAGE line; tools/coverage.py --console-log turns them into functions the next build keeps resident.
 *
 * The region is a ring: a group goes at the next place it fits, evicting what lies there (the oldest loads), but
 * never a group the game thread's stack returns into: the back chain's saved return addresses, and the caller's
 * own. Only the game thread runs translated code (ch360_start), so this runs on it alone.
 *
 * cult360's first paged build (its run 13) read each group with the kernel's file read straight into the region and
 * ran garbage: groups are read into ordinary memory and copied in with the CPU's stores, then read back.
 */
#include <pthread.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <xsdk/jit.h>
#include "srt_plat.h"
#include "ch360_host.h"

/* main.cpp: a CODEPAGE line for a group's first load (the frame, the scene): tools/coverage.py --console-log keeps
 * the group's functions resident in the next build */
void ch360_page_note(unsigned group, unsigned bytes, unsigned ms);

#ifndef CH360_PAGE_REGION_MB
#define CH360_PAGE_REGION_MB 8
#endif
#ifndef CH360_PAGE_REGION_BYTES
#define CH360_PAGE_REGION_BYTES (CH360_PAGE_REGION_MB * 1048576)
#endif
#define PAGE_STR2(x) #x
#define PAGE_STR(x) PAGE_STR2(x)

/* The region: executable pages at the image's end (xsdk.ld's .jit, docs/scope/55-windows-threads-and-memory.md),
 * zero-filled, so no bytes in the XEX file. */
__asm__(".section .jit,\"awx\",@nobits\n"
        ".balign 65536\n"
        ".globl ch360_page_region\n"
        "ch360_page_region:\n"
        ".space " PAGE_STR(CH360_PAGE_REGION_BYTES) "\n"
        ".previous\n");

extern uint32_t ch360_page_slots[];
extern char ch360_page_thunks[];
extern const uint32_t ch360_page_build, ch360_page_slot_count, ch360_page_group_count;

typedef struct { uint32_t at, size, nfix, nfunc; } page_dir;
typedef struct { uint32_t group, base, size, nslots; uint32_t* slots; } page_loaded;

static page_dir* dir;
static int32_t* where;              /* group -> index in loaded, or -1 */
static page_loaded* loaded;         /* in address order */
static int nloaded, cap_loaded;
static uint32_t region_lo, region_hi, next_at;
static srt_file* pak;
static unsigned char* meta;         /* a group's bytes as read (code, fixups, functions), copied into the region */
static uint32_t meta_cap;
static uint32_t groups, slots_n;
static char pak_path[256];

/* the report line's figures (ch360_page_stats) */
static uint32_t st_loads, st_evicted, st_ms_max, st_used, st_used_max, st_us;
static uint64_t st_bytes;

static void page_log(const char* fmt, ...) __attribute__((format(printf, 1, 2)));
static void page_log(const char* fmt, ...) {
    char buf[512];
    va_list ap;
    int n;
    va_start(ap, fmt);
    n = vsnprintf(buf, sizeof buf - 1, fmt, ap);
    va_end(ap);
    if (n < 0) return;
    if (n > (int)sizeof buf - 2) n = sizeof buf - 2;
    buf[n++] = '\n';
    ch360_plat_log(buf, (size_t)n);
}

void ch360_plat_log_flush(void);   /* main.cpp: the log on the drive now */

static void page_fatal(const char* what, uint32_t group) {
    page_log("paging: %s (group %u, %s)", what, (unsigned)group, pak_path);
    ch360_plat_log_flush();
    abort();
}

/* microseconds, wrapping (durations only; no 64-bit division) */
static uint32_t now_us(void) {
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (uint32_t)ts.tv_sec * 1000000u + (uint32_t)ts.tv_nsec / 1000u;
}

static uint32_t rd32(const unsigned char* p) {
    return (uint32_t)p[0] << 24 | (uint32_t)p[1] << 16 | (uint32_t)p[2] << 8 | p[3];
}

static int read_at(uint32_t at, void* dst, uint32_t n) {
    srt_u64 pos;
    size_t done = 0, got;
    if (srt_plat_seek(pak, (srt_i64)at, SRT_SEEK_SET, &pos) != 0) return -1;
    while (done < n) {
        if (srt_plat_read(pak, (unsigned char*)dst + done, n - done, &got) != 0 || got == 0) return -1;
        done += got;
    }
    return 0;
}

/* CODE.PAK's header and directory; the region. Called before the game thread starts (main.cpp). */
int ch360_paging_init(const char* path) {
    unsigned char head[32];
    void* base;
    size_t bytes;
    uint32_t g;
    snprintf(pak_path, sizeof pak_path, "%s", path);
    groups = ch360_page_group_count;
    slots_n = ch360_page_slot_count;
    if (srt_plat_open(path, SRT_OPEN_READ, &pak) != 0) {
        page_log("paging: %s not found: the XEX needs its build's CODE.PAK beside PLAYER.DAT", path);
        return -1;
    }
    if (read_at(0, head, 32) != 0 || memcmp(head, "CPAK", 4) != 0 || rd32(head + 4) != 1) {
        page_log("paging: %s isn't a code pack", path);
        return -1;
    }
    if (rd32(head + 8) != ch360_page_build || rd32(head + 12) != groups || rd32(head + 16) != slots_n) {
        page_log("paging: %s is build %08x with %u groups and %u slots, the XEX build %08x with %u and %u", path,
                 (unsigned)rd32(head + 8), (unsigned)rd32(head + 12), (unsigned)rd32(head + 16),
                 (unsigned)ch360_page_build, (unsigned)groups, (unsigned)slots_n);
        return -1;
    }
    dir = (page_dir*)malloc(groups * sizeof *dir);
    where = (int32_t*)malloc(groups * sizeof *where);
    if (dir == NULL || where == NULL || read_at(rd32(head + 20), dir, groups * sizeof *dir) != 0) {
        page_log("paging: %s: the directory didn't read", path);
        return -1;
    }
    for (g = 0; g < groups; g++) {
        unsigned char* p = (unsigned char*)&dir[g];
        page_dir d = { rd32(p), rd32(p + 4), rd32(p + 8), rd32(p + 12) };
        dir[g] = d;
        where[g] = -1;
    }
    xsdk_jit_pool(&base, &bytes);
    region_lo = (uint32_t)(uintptr_t)base;
    region_hi = region_lo + (uint32_t)bytes;
    next_at = region_lo;
    if (bytes < (rd32(head + 24) + 127u) || bytes == 0) {
        page_log("paging: a %u KB region for groups of up to %u KB", (unsigned)(bytes >> 10), (unsigned)(rd32(head + 24) >> 10));
        return -1;
    }
    page_log("paging: build %08x, %u groups, %u stubs; region %u MB at %08x", (unsigned)ch360_page_build, (unsigned)groups, (unsigned)slots_n,
             (unsigned)(bytes >> 20), (unsigned)region_lo);
    return 0;
}

/* The return addresses the game thread's stack holds into the region (the back chain: each frame's first word is the
 * caller's frame, whose second word a callee saved its return address in), and ra, the faulting call's own. */
static int pinned_ras(uint32_t ra, uint32_t* out, int cap) {
    uint32_t* fp = (uint32_t*)__builtin_frame_address(0);
    int n = 0, guard;
    if (ra >= region_lo && ra < region_hi && n < cap) out[n++] = ra;
    for (guard = 0; fp != NULL && guard < 200000; guard++) {
        uint32_t* back = (uint32_t*)(uintptr_t)fp[0];
        uint32_t r;
        if (back == NULL || back <= fp || (uintptr_t)back - (uintptr_t)fp > (64u << 20)) break;
        r = back[1];
        if (r >= region_lo && r < region_hi) {
            if (n == cap) return -1;
            out[n++] = r;
        }
        fp = back;
    }
    return n;
}

static void evict(int k) {
    page_loaded* l = &loaded[k];
    uint32_t i, thunk = (uint32_t)(uintptr_t)(ch360_page_thunks + 8 * l->group);
    for (i = 0; i < l->nslots; i++) ch360_page_slots[l->slots[i]] = thunk;
    where[l->group] = -1;
    st_used -= l->size;
    free(l->slots);
    memmove(loaded + k, loaded + k + 1, (nloaded - k - 1) * sizeof *loaded);
    nloaded--;
    for (i = (uint32_t)k; i < (uint32_t)nloaded; i++) where[loaded[i].group] = (int32_t)i;
    st_evicted++;
}

/* A place for size bytes: from next_at on (wrapping to the region's start), evicting the groups in the way unless the
 * stack returns into one, which is stepped over. */
static uint32_t place(uint32_t size, uint32_t ra) {
    uint32_t ras[256];
    int nras = -2, k, laps = 0;
    uint32_t at = next_at;
    for (;;) {
        int clash = 0;
        if (at + size > region_hi) {
            at = region_lo;
            if (++laps > 2) return 0;
        }
        for (k = 0; k < nloaded; k++) {
            page_loaded* l = &loaded[k];
            int r, pin = 0;
            if (l->base >= at + size || l->base + l->size <= at) continue;
            if (nras == -2) nras = pinned_ras(ra, ras, 256);
            if (nras < 0) pin = 1;
            for (r = 0; r < nras && !pin; r++) pin = ras[r] >= l->base && ras[r] < l->base + l->size;
            if (pin) {
                at = (l->base + l->size + 127u) & ~127u;
                clash = 1;
                break;
            }
            evict(k);
            k--;
        }
        if (!clash) return at;
    }
}

/* Loads group g; returns the address slot (ch360_page_slots[i], r12 in the stub) now holds. */
uint32_t ch360_page_in(uint32_t g, uint32_t* slot, uint32_t ra) {
    page_dir d;
    page_loaded l;
    uint32_t at, i, need, ms;
    uint32_t t0 = now_us();
    static pthread_t game_thread;
    static int have_thread;
    if (!have_thread) { game_thread = pthread_self(); have_thread = 1; }
    else if (!pthread_equal(game_thread, pthread_self())) page_fatal("a paged function called off the game thread", g);
    if (g >= groups) page_fatal("no such group", g);
    if (where[g] >= 0) {
        if (*slot != (uint32_t)(uintptr_t)(ch360_page_thunks + 8 * g)) return *slot;
        page_fatal("a loaded group's slot still at its thunk", g);
    }
    d = dir[g];
    at = place(d.size, ra);
    if (at == 0) page_fatal("no room in the region (every group in the way is on the stack)", g);
    need = d.nfix * 8 + d.nfunc * 8;
    if (d.size + need > meta_cap) {
        free(meta);
        meta_cap = d.size + need + 4096;
        meta = (unsigned char*)malloc(meta_cap);
        if (meta == NULL) page_fatal("no memory for a group's bytes", g);
    }
    /* Read into ordinary memory, then copy into the region with the CPU's own stores. Run 13 (build 47) read straight
     * into the region with the kernel's file read and its first call ran garbage (C000001D at the function, a word
     * that was neither the code nor zero): the image's code pages take the CPU's stores (xsdk's probe_exec,
     * azahar360's JIT) but not, it seems, the drive's. */
    if (read_at(d.at, meta, d.size + need) != 0) page_fatal("the group didn't read", g);
    {
        const uint32_t* src = (const uint32_t*)meta;
        uint32_t* dst = (uint32_t*)(uintptr_t)at;
        uint32_t n = d.size >> 2;
        for (i = 0; i < n; i++) dst[i] = src[i];
        for (i = n * 4; i < d.size; i++) ((unsigned char*)dst)[i] = meta[i];
    }
    for (i = 0; i < d.nfix; i++) {
        const unsigned char* m = meta + d.size + 8 * i;
        uint32_t w = rd32(m), v = at + rd32(m + 4);
        unsigned char* p = (unsigned char*)(uintptr_t)(at + (w & 0x0FFFFFFFu));
        switch (w >> 28) {
            case 0: *(uint32_t*)p = v; break;
            case 1: *(uint16_t*)p = (uint16_t)v; break;
            case 2: *(uint16_t*)p = (uint16_t)(v >> 16); break;
            default: *(uint16_t*)p = (uint16_t)((v + 0x8000u) >> 16); break;
        }
    }
    xsdk_code_flush((void*)(uintptr_t)at, d.size);
    /* what the region reads back, against what was read (fixed-up words left out): a region that didn't take the
     * stores stops here with its reason instead of running what it holds */
    {
        const uint32_t* src = (const uint32_t*)meta;
        const volatile uint32_t* back = (const volatile uint32_t*)(uintptr_t)at;
        uint32_t n = d.size >> 2, bad = 0, first = 0, f, k;
        for (i = 0; i < n; i++)
            if (back[i] != src[i]) {
                int fixed = 0;
                for (k = 0; k < d.nfix && !fixed; k++) {
                    f = rd32(meta + d.size + 8 * k) & 0x0FFFFFFFu;
                    fixed = (f & ~3u) == i * 4;
                }
                if (!fixed && bad++ == 0) first = i * 4;
            }
        if (bad) {
            page_log("paging: group %u at %08x: %u words read back wrong, the first at +%x (%08x, wrote %08x)",
                     (unsigned)g, (unsigned)at, (unsigned)bad, (unsigned)first, (unsigned)back[first >> 2],
                     (unsigned)src[first >> 2]);
            page_fatal("the region doesn't hold what was written", g);
        }
    }
    l.group = g;
    l.base = at;
    l.size = d.size;
    l.nslots = d.nfunc;
    l.slots = (uint32_t*)malloc((d.nfunc ? d.nfunc : 1) * sizeof(uint32_t));
    if (l.slots == NULL) page_fatal("no memory for a group's slots", g);
    for (i = 0; i < d.nfunc; i++) {
        uint32_t s = rd32(meta + d.size + 8 * d.nfix + 8 * i), off = rd32(meta + d.size + 8 * d.nfix + 8 * i + 4);
        if (s >= slots_n || off >= d.size) page_fatal("a function out of range", g);
        l.slots[i] = s;
        ch360_page_slots[s] = at + off;
    }
    /* in address order */
    if (nloaded == cap_loaded) {
        cap_loaded = cap_loaded ? cap_loaded * 2 : 256;
        loaded = (page_loaded*)realloc(loaded, cap_loaded * sizeof *loaded);
        if (loaded == NULL) page_fatal("no memory for the loaded list", g);
    }
    for (i = (uint32_t)nloaded; i > 0 && loaded[i - 1].base > at; i--) loaded[i] = loaded[i - 1];
    loaded[i] = l;
    nloaded++;
    for (; i < (uint32_t)nloaded; i++) where[loaded[i].group] = (int32_t)i;
    next_at = (at + d.size + 127u) & ~127u;
    st_used += d.size;
    if (st_used > st_used_max) st_used_max = st_used;
    st_loads++;
    st_bytes += d.size + need;
    t0 = now_us() - t0;
    st_us += t0;
    ms = t0 / 1000u;
    if (ms > st_ms_max) st_ms_max = ms;
    if (st_loads <= 4)   /* the first few, to place a fault in the region */
        page_log("paging: group %u (%u KB) at %08x in %u ms", (unsigned)g, (unsigned)(d.size >> 10), (unsigned)at,
                 (unsigned)ms);
    {   /* a group's first load named in the log (CODEPAGE: what ran on the console; reloads only counted) */
        static unsigned char noted[(1u << 16) / 8];
        if (g < (1u << 16) && !(noted[g >> 3] & (1u << (g & 7)))) {
            noted[g >> 3] |= (unsigned char)(1u << (g & 7));
            ch360_page_note(g, d.size + need, ms);
        }
    }
    if (*slot == (uint32_t)(uintptr_t)(ch360_page_thunks + 8 * g)) page_fatal("the called function isn't in its group", g);
    return *slot;
}

/* loads, KB read, ms spent, the slowest load's ms, evictions, KB loaded now, the most, the region's KB */
void ch360_page_stats(uint32_t* out) {
    out[0] = st_loads;
    out[1] = (uint32_t)(st_bytes >> 10);
    out[2] = st_us / 1000u;
    out[3] = st_ms_max;
    out[4] = st_evicted;
    out[5] = st_used >> 10;
    out[6] = st_used_max >> 10;
    out[7] = (region_hi - region_lo) >> 10;
}
