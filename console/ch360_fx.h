/* The game's AudioMixer effects, for the native mixer (ch360_ogg.c includes this).
 *
 * The game's mixer isn't only volumes: its groups carry filters, equalisers, compressors, distortion, a flanger
 * and Unity's Duck Volume, set by the snapshot playing. In ordinary play the master's compressor adds 11 dB and
 * holds peaks near -11 dBFS, effects are band-limited, and the music ducks under them; the vintage audio option is
 * nothing but these. Without them the port was much quieter than the game.
 *
 * Voices mix into the bus of the nearest group with effects; fx_run takes the buses in the engine's order (a bus
 * after those sending to it and those below it), each through its effects into the bus above, the last one
 * (the master) in place. Each effect's arithmetic is the original's: checked sample by sample against the player's
 * own routines run in an emulator, the same within float rounding (the flanger within 0.5% of the signal).
 *
 * Not here: the SFX Reverb (its signal passes unchanged).
 *
 * One thread at a time: the mixer's owner (mix_owner). */
#include <math.h>
#include <stdlib.h>
#include <string.h>

enum { FX_UNITS = 64, FX_BUSES = 16, FX_VALUES = 512, FX_PARAMS = 14 };
enum { FX_SEND = -3, FX_DUCK = -5, FX_LOWPASS = 3, FX_HIGHPASS = 5, FX_ECHO = 6, FX_FLANGE = 7, FX_DISTORTION = 8,
       FX_PARAMEQ = 10, FX_COMPRESSOR = 16, FX_LOWPASS_SIMPLE = 18, FX_HIGHPASS_SIMPLE = 22 };

#define FX_RATE 48000.0f
#define FX_PI 3.14159265358979f
#define FX_TAIL 24000u             /* a silent bus runs on for half a second */
#define FX_TINY 1e-20f            /* keeps decaying filters off denormals */

typedef struct { float* data; unsigned room; int fed; } fx_buffer;
typedef struct { float b0, b1, b2, a1, a2; } fx_biquad;

typedef struct {
    int type, bus, wet, target, np, param[FX_PARAMS];
    int on;                       /* does something with the values it has now */
    float mix;                    /* the wet share (the dry one is the rest); a send's gain */
    int sections;
    fx_biquad q[2];
    float z[2][4];                /* biquads: l z1 z2, r z1 z2; the simple filters use the first */
    float k[8];                   /* the effect's coefficients (fx_values) */
    float s[4];                   /* its state */
    int count;
    float* line;                  /* the flanger's and the echo's delay line */
    unsigned line_frames, line_at;
    fx_buffer side;               /* a Duck Volume's side chain */
} fx_unit;

typedef struct { int parent; float gain; unsigned tail; fx_buffer mix; } fx_bus;

static fx_unit fx_units[FX_UNITS];
static fx_bus fx_buses[FX_BUSES];
static int fx_unit_count, fx_bus_count, fx_value_count;

static float fx_db(float db) { return db <= -80.0f ? 0.0f : powf(10.0f, db * 0.05f); }

static int fx_room(fx_buffer* b, unsigned frames) {
    if (b->room < frames) {
        unsigned room = (frames + 1023u) & ~1023u;
        float* p = (float*)realloc(b->data, (size_t)room * 2 * sizeof(float));
        if (p == NULL) return 0;
        b->data = p;
        b->room = room;
    }
    return 1;
}

static void fx_quiet(fx_unit* u) {
    memset(u->z, 0, sizeof(u->z));
    memset(u->s, 0, sizeof(u->s));
    u->count = 0;
    if (u->type == FX_DUCK) u->s[1] = u->k[2];
    if (u->line != NULL) memset(u->line, 0, (size_t)u->line_frames * 2 * sizeof(float));
}

/* The buses and effects: buses, effects, values, then a parent for each bus (the master, last, -1), then for each
 * effect type, bus, wet's value (-1: none), the effect a send goes to, its parameters' count and values. 0: refused. */
static int fx_setup(const int* v, int n) {
    int i, k, at = 3;
    fx_bus_count = 0;
    if (n < 3 || v[0] < 1 || v[0] > FX_BUSES || v[1] < 0 || v[1] > FX_UNITS || v[2] < 0 || v[2] + v[0] > FX_VALUES || n < 3 + v[0]) return 0;
    for (i = 0; i < v[0]; i++) {
        fx_buses[i].parent = v[at++];
        fx_buses[i].gain = 1.0f;
        fx_buses[i].tail = 0;
        if (i + 1 < v[0] ? fx_buses[i].parent <= i || fx_buses[i].parent >= v[0] : fx_buses[i].parent != -1) return 0;
    }
    for (i = 0; i < v[1]; i++) {
        fx_unit* u = &fx_units[i];
        float* line = u->line;
        unsigned line_frames = u->line_frames;
        fx_buffer side = u->side;
        if (at + 5 > n) return 0;
        memset(u, 0, sizeof(*u));
        u->line = line;
        u->line_frames = line_frames;
        u->side = side;
        u->type = v[at];
        u->bus = v[at + 1];
        u->wet = v[at + 2];
        u->target = v[at + 3];
        u->np = v[at + 4];
        at += 5;
        if (u->np < 0 || u->np > FX_PARAMS || at + u->np > n || u->bus < 0 || u->bus >= v[0]) return 0;
        for (k = 0; k < u->np; k++) {
            u->param[k] = v[at++];
            if (u->param[k] < 0 || u->param[k] >= v[2]) return 0;
        }
        if (u->wet >= v[2] || (u->type == FX_SEND && (u->target < 0 || u->target >= v[1]))) return 0;
        fx_quiet(u);
    }
    fx_unit_count = v[1];
    fx_value_count = v[2];
    fx_bus_count = v[0];
    return 1;
}

static int fx_line(fx_unit* u, unsigned frames) {
    if (u->line_frames != frames) {
        free(u->line);
        u->line = (float*)calloc((size_t)frames * 2, sizeof(float));
        u->line_frames = u->line != NULL ? frames : 0;
        u->line_at = 0;
    }
    return u->line != NULL;
}

/* The mixer's values now (each parameter's, then each bus's gain into the one above): every effect's coefficients. */
static void fx_values(const float* v, int n) {
    int i, k;
    if (fx_bus_count == 0 || n != fx_value_count + fx_bus_count) return;
    for (i = 0; i < fx_bus_count; i++) fx_buses[i].gain = v[fx_value_count + i];
    for (i = 0; i < fx_unit_count; i++) {
        fx_unit* u = &fx_units[i];
        float p[FX_PARAMS];
        for (k = 0; k < FX_PARAMS; k++) p[k] = k < u->np ? v[u->param[k]] : 0.0f;
        u->mix = u->wet >= 0 ? fx_db(v[u->wet]) : 1.0f;
        if (u->type != FX_SEND && u->mix > 1.0f) u->mix = 1.0f;
        u->on = u->mix > 0.0f;
        switch (u->type) {
        case FX_SEND:
            break;
        case FX_LOWPASS: {        /* two bilinear second-order sections, the resonance in both */
            static const float b1[2] = { 0.765367f, 1.847759f };
            float f = p[0], wp;
            u->on = u->on && f < 22000.0f;
            if (f < 10.0f) f = 10.0f;
            if (f > FX_RATE * 0.5f - 10.0f) f = FX_RATE * 0.5f - 10.0f;
            wp = 1.0f / tanf(FX_PI * f / FX_RATE);     /* 2 rate / the prewarped cutoff */
            for (k = 0; k < 2; k++) {
                float s1 = b1[k] / (p[1] > 0.0f ? p[1] : 1.0f) * wp, s2 = wp * wp, d = 1.0f / (s2 + s1 + 1.0f);
                fx_biquad* q = &u->q[k];
                q->b0 = q->b2 = d;
                q->b1 = 2.0f * d;
                q->a1 = (2.0f - 2.0f * s2) * d;
                q->a2 = (s2 - s1 + 1.0f) * d;
            }
            u->sections = 2;
            break;
        }
        case FX_HIGHPASS: {
            float w = 2.0f * FX_PI * p[0] / FX_RATE, c = cosf(w), al = sinf(w) / (2.0f * (p[1] > 0.0f ? p[1] : 1.0f)), d = 1.0f / (1.0f + al);
            u->on = u->on && p[0] > 10.0f;    /* its lowest: nothing to hear */
            u->q[0].b0 = u->q[0].b2 = (1.0f + c) * 0.5f * d;
            u->q[0].b1 = -(1.0f + c) * d;
            u->q[0].a1 = -2.0f * c * d;
            u->q[0].a2 = (1.0f - al) * d;
            u->sections = 1;
            break;
        }
        case FX_PARAMEQ: {        /* centre, width, gain */
            float f = p[0] < FX_RATE * 0.5f - 100.0f ? p[0] : FX_RATE * 0.5f - 100.0f, w = 2.0f * FX_PI * f / FX_RATE, c = cosf(w);
            float al = sinf(w) * p[1] * 0.5f, a = p[2] > 0.0001f ? p[2] : 0.0001f, d = 1.0f / (1.0f + al / a);
            u->on = u->on && (a < 0.999f || a > 1.001f);
            u->q[0].b0 = (1.0f + al * a) * d;
            u->q[0].b1 = u->q[0].a1 = -2.0f * c * d;
            u->q[0].b2 = (1.0f - al * a) * d;
            u->q[0].a2 = (1.0f - al / a) * d;
            u->sections = 1;
            break;
        }
        case FX_LOWPASS_SIMPLE: { /* two one-pole filters */
            float f = p[0], edge = FX_RATE / FX_PI, dt = 1.0f / FX_RATE;
            u->on = u->on && f < 22000.0f;
            u->k[0] = f <= edge ? dt / (1.0f / (2.0f * FX_PI * (f > 1.0f ? f : 1.0f)) + dt) : (f - edge) / ((22000.0f - edge) * 3.0f) + 0.66666669f;
            break;
        }
        case FX_HIGHPASS_SIMPLE: {
            float rc = 1.0f / (2.0f * FX_PI * (p[0] > 1.0f ? p[0] : 1.0f));
            u->k[0] = rc / (rc + 1.0f / FX_RATE);
            u->on = u->on && p[0] > 10.0f;
            break;
        }
        case FX_COMPRESSOR:       /* threshold, attack, release, make-up */
            u->k[0] = powf(10.0f, -0.05f * p[0]);
            u->k[1] = p[1] > 0.0f ? expf(-1000.0f / (FX_RATE * p[1])) : 0.0f;
            u->k[2] = p[2] > 0.0f ? expf(-1000.0f / (FX_RATE * p[2])) : 0.0f;
            u->k[3] = powf(10.0f, 0.05f * p[3]);
            break;
        case FX_DISTORTION:
            u->k[0] = p[0] < 0.9999f ? 2.0f * p[0] / (1.0f - p[0]) : 19994.682f;
            u->on = u->on && p[0] > 0.0f;
            break;
        case FX_FLANGE: {         /* dry, wet, depth, rate */
            float sweep = p[2] * 40.0f * FX_RATE * 0.001f * p[2] * 0.5f;
            u->on = u->on && (p[1] > 0.0f || p[0] != 1.0f) && fx_line(u, (unsigned)(FX_RATE * 0.04f));
            u->k[0] = p[0];
            u->k[1] = p[1];
            u->k[2] = sweep > 4.0f ? sweep : 4.0f;
            u->k[3] = p[3] / FX_RATE;
            break;
        }
        case FX_ECHO: {           /* delay (ms), decay, channels, dry, wet */
            unsigned frames = (unsigned)(p[0] * FX_RATE * 0.001f);
            u->on = u->on && (p[4] > 0.0f || p[3] != 1.0f) && frames > 0 && fx_line(u, frames);
            u->k[0] = p[3];
            u->k[1] = p[4];
            u->k[2] = p[1];
            break;
        }
        case FX_DUCK: {           /* threshold, ratio, attack, release, make-up, knee, side chain mix */
            float knee = p[5] > 0.0f ? p[5] : 0.0f;
            float a = FX_RATE * p[2] * 2.0f, r = FX_RATE * p[3] * 2.0f;
            u->k[0] = a > 0.0f ? 1.0f - powf(0.01f, 1.0f / a) : 1.0f;
            u->k[1] = r > 0.0f ? 1.0f - powf(0.01f, 1.0f / r) : 1.0f;
            u->k[2] = powf(10.0f, 0.05f * p[4]);
            u->k[3] = ((p[1] > 0.0f ? 1.0f / p[1] : 1.0f) - 1.0f) * 0.5f;
            u->k[4] = powf(10.0f, -0.1f * p[0]);
            u->k[5] = knee;
            u->k[6] = powf(10.0f, 0.1f * knee);
            u->k[7] = p[6];
            if (u->s[1] == 0.0f) u->s[1] = u->k[2];
            break;
        }
        default:                  /* an attenuation (in the voices' gains), the reverb */
            u->on = 0;
            break;
        }
    }
}

static void fx_biquads(fx_unit* u, float* x, unsigned n) {
    int k;
    for (k = 0; k < u->sections; k++) {
        const float b0 = u->q[k].b0, b1 = u->q[k].b1, b2 = u->q[k].b2, a1 = u->q[k].a1, a2 = u->q[k].a2;
        float l1 = u->z[k][0], l2 = u->z[k][1], r1 = u->z[k][2], r2 = u->z[k][3];
        unsigned i;
        for (i = 0; i < n; i++) {
            float l = x[2 * i] + FX_TINY, r = x[2 * i + 1] + FX_TINY;
            float yl = b0 * l + l1, yr = b0 * r + r1;
            l1 = b1 * l - a1 * yl + l2;
            r1 = b1 * r - a1 * yr + r2;
            l2 = b2 * l - a2 * yl;
            r2 = b2 * r - a2 * yr;
            x[2 * i] = yl;
            x[2 * i + 1] = yr;
        }
        u->z[k][0] = l1;
        u->z[k][1] = l2;
        u->z[k][2] = r1;
        u->z[k][3] = r2;
    }
}

static void fx_duck(fx_unit* u, float* x, unsigned n) {
    const float* side = u->side.fed ? u->side.data : NULL;
    /* nothing in the side chain it listens to, its gain back at 1: it does nothing */
    if (side == NULL && u->k[7] == 1.0f && u->k[2] == 1.0f && fabsf(u->s[1] - 1.0f) < 1e-5f && u->s[0] * u->k[4] * u->k[6] < 0.5f) {
        u->s[0] = 0.0f;
        u->s[1] = 1.0f;
        u->s[2] = 0.0f;
        u->count = 0;
        return;
    }
    const float mix = u->k[7], hi = u->k[6], lo = 1.0f / u->k[6];
    float env = u->s[0], gain = u->s[1], step = u->s[2];
    int count = u->count;
    unsigned i;
    for (i = 0; i < n; i++) {
        float l = x[2 * i], r = x[2 * i + 1], a = l + ((side ? side[2 * i] : 0.0f) - l) * mix, b = r + ((side ? side[2 * i + 1] : 0.0f) - r) * mix;
        a *= a;
        b *= b;
        if (b > a) a = b;
        if (a < 1e-11f) a = 1e-11f;
        env += (a - env) * (a > env ? u->k[0] : u->k[1]);
        if (--count <= 0) {
            float v = env * u->k[4], g = u->k[2];
            count = 8;
            if (v >= hi) g *= powf(v, u->k[3]);
            else if (v >= lo && u->k[5] > 0.0f) {
                float db = 10.0f * log10f(v) + u->k[5];
                g *= powf(10.0f, db * db * u->k[3] * 0.025f / u->k[5]);
            }
            step = (g - gain) * 0.125f;
        }
        gain += step;
        x[2 * i] = l * gain;
        x[2 * i + 1] = r * gain;
    }
    u->s[0] = env;
    u->s[1] = gain;
    u->s[2] = step;
    u->count = count;
}

static void fx_unit_run(fx_unit* u, float* x, unsigned n) {
    unsigned i;
    switch (u->type) {
    case FX_LOWPASS:
    case FX_HIGHPASS:
    case FX_PARAMEQ:
        fx_biquads(u, x, n);
        break;
    case FX_LOWPASS_SIMPLE: {
        const float c = u->k[0];
        float l1 = u->z[0][0], l2 = u->z[0][1], r1 = u->z[0][2], r2 = u->z[0][3];
        for (i = 0; i < n; i++) {
            l1 += (x[2 * i] + FX_TINY - l1) * c;
            r1 += (x[2 * i + 1] + FX_TINY - r1) * c;
            l2 += (l1 - l2) * c;
            r2 += (r1 - r2) * c;
            x[2 * i] = l2;
            x[2 * i + 1] = r2;
        }
        u->z[0][0] = l1;
        u->z[0][1] = l2;
        u->z[0][2] = r1;
        u->z[0][3] = r2;
        break;
    }
    case FX_HIGHPASS_SIMPLE: {
        const float c = u->k[0];
        float l0 = u->z[0][0], ly = u->z[0][1], r0 = u->z[0][2], ry = u->z[0][3];
        for (i = 0; i < n; i++) {
            float l = x[2 * i] + FX_TINY, r = x[2 * i + 1] + FX_TINY;
            ly = c * (ly + l - l0);
            ry = c * (ry + r - r0);
            l0 = l;
            r0 = r;
            x[2 * i] = ly;
            x[2 * i + 1] = ry;
        }
        u->z[0][0] = l0;
        u->z[0][1] = ly;
        u->z[0][2] = r0;
        u->z[0][3] = ry;
        break;
    }
    case FX_COMPRESSOR: {         /* the peak falls 10 a second, the envelope follows it; over the threshold it divides */
        const float inv = u->k[0], attack = u->k[1], release = u->k[2], make_up = u->k[3], fall = 10.0f / FX_RATE;
        float peak = u->s[0], env = u->s[1];
        for (i = 0; i < n; i++) {
            float l = x[2 * i], r = x[2 * i + 1], al = fabsf(l), ar = fabsf(r), v, g = make_up;
            peak -= fall;
            if (al > peak) peak = al;
            if (ar > peak) peak = ar;
            v = peak * inv;
            env = v + (env - v) * (v > 1.0f ? attack : release);
            if (env > 1.0f) g /= env;
            x[2 * i] = l * g;
            x[2 * i + 1] = r * g;
        }
        u->s[0] = peak;
        u->s[1] = env;
        break;
    }
    case FX_DISTORTION: {
        const float k = u->k[0], k1 = 1.0f + k;
        for (i = 0; i < 2 * n; i++) x[i] = k1 * x[i] / (1.0f + k * fabsf(x[i]));
        break;
    }
    case FX_FLANGE: {
        const float dry = u->k[0], wet = u->k[1], frames = (float)u->line_frames;
        float phase = u->s[0], depth = u->s[1];
        unsigned at = u->line_at;
        for (i = 0; i < n;) {     /* the sweep worked out every 32 frames, straight between */
            unsigned m = n - i < 32 ? n - i : 32, j;
            float d0, d1, c0 = cosf(2.0f * FX_PI * phase), step;
            phase += u->k[3] * (float)m;
            phase -= floorf(phase);
            d0 = depth * (1.0f - c0) * 0.5f;
            if (depth < u->k[2]) depth = depth + (float)m * 0.015625f < u->k[2] ? depth + (float)m * 0.015625f : u->k[2];
            else depth = depth - (float)m * 0.015625f > u->k[2] ? depth - (float)m * 0.015625f : u->k[2];
            d1 = depth * (1.0f - cosf(2.0f * FX_PI * phase)) * 0.5f;
            step = (d1 - d0) / (float)m;
            for (j = 0; j < m; j++, i++) {
                float pos = (float)at - d0, t;
                unsigned a, b;
                u->line[2 * at] = x[2 * i];
                u->line[2 * at + 1] = x[2 * i + 1];
                if (pos < 0.0f) pos += frames;
                a = (unsigned)pos;
                if (a >= u->line_frames) a = u->line_frames - 1;
                t = pos - (float)a;
                b = a + 1 < u->line_frames ? a + 1 : 0;
                x[2 * i] = dry * x[2 * i] + wet * (u->line[2 * a] + (u->line[2 * b] - u->line[2 * a]) * t);
                x[2 * i + 1] = dry * x[2 * i + 1] + wet * (u->line[2 * a + 1] + (u->line[2 * b + 1] - u->line[2 * a + 1]) * t);
                if (++at >= u->line_frames) at = 0;
                d0 += step;
            }
        }
        u->s[0] = phase;
        u->s[1] = depth;
        u->line_at = at;
        break;
    }
    case FX_ECHO: {
        const float dry = u->k[0], wet = u->k[1], decay = u->k[2];
        unsigned at = u->line_at;
        for (i = 0; i < n; i++) {
            float l = u->line[2 * at], r = u->line[2 * at + 1];
            u->line[2 * at] = x[2 * i] + l * decay + FX_TINY;
            u->line[2 * at + 1] = x[2 * i + 1] + r * decay + FX_TINY;
            x[2 * i] = dry * x[2 * i] + wet * l;
            x[2 * i + 1] = dry * x[2 * i + 1] + wet * r;
            if (++at >= u->line_frames) at = 0;
        }
        u->line_at = at;
        break;
    }
    case FX_DUCK:
        fx_duck(u, x, n);
        break;
    }
}

/* Where a voice of a bus mixes (block: the master's own, cleared already); one of no bus passes the mixer by. */
static fx_buffer fx_direct;
static float* fx_voice(unsigned bus, float* block, unsigned frames) {
    fx_buffer* m;
    if (fx_bus_count == 0 || bus + 1 == (unsigned)fx_bus_count) return block;
    m = bus < (unsigned)fx_bus_count ? &fx_buses[bus].mix : &fx_direct;
    if (!m->fed) {
        if (!fx_room(m, frames)) return block;
        memset(m->data, 0, (size_t)frames * 2 * sizeof(float));
        m->fed = 1;
    }
    return m->data;
}

/* The buses through their effects into block. */
static void fx_run(float* block, unsigned frames) {
    static fx_buffer dry;
    int b, k;
    unsigned i;
    for (b = 0; b < fx_bus_count; b++) {
        fx_bus* bus = &fx_buses[b];
        int last = b + 1 == fx_bus_count;
        const float gain = bus->gain;
        float* x = block;
        if (!last) {
            if (bus->mix.fed) bus->tail = FX_TAIL;
            else if (bus->tail == 0) continue;     /* silent, and its effects have died away */
            else bus->tail = bus->tail > frames ? bus->tail - frames : 0;
            x = fx_voice((unsigned)b, NULL, frames);
            if (x == NULL) continue;
        }
        for (k = 0; k < fx_unit_count; k++) {
            fx_unit* u = &fx_units[k];
            if (u->bus != b || !u->on) continue;
            if (u->type == FX_SEND) {
                fx_buffer* side = &fx_units[u->target].side;
                if (!side->fed) {
                    if (!fx_room(side, frames)) continue;
                    memset(side->data, 0, (size_t)frames * 2 * sizeof(float));
                    side->fed = 1;
                }
                for (i = 0; i < 2 * frames; i++) side->data[i] += x[i] * u->mix;
            } else if (u->mix < 0.9999f) {
                if (!fx_room(&dry, frames)) continue;
                memcpy(dry.data, x, (size_t)frames * 2 * sizeof(float));
                fx_unit_run(u, x, frames);
                for (i = 0; i < 2 * frames; i++) x[i] = dry.data[i] + (x[i] - dry.data[i]) * u->mix;
            } else fx_unit_run(u, x, frames);
        }
        if (last) {
            if (gain != 1.0f) for (i = 0; i < 2 * frames; i++) x[i] *= gain;
        } else {
            float* to = fx_voice((unsigned)bus->parent, block, frames);
            for (i = 0; i < 2 * frames; i++) to[i] += x[i] * gain;
            bus->mix.fed = 0;
            if (bus->tail == 0) for (k = 0; k < fx_unit_count; k++) if (fx_units[k].bus == b) fx_quiet(&fx_units[k]);
        }
    }
    for (k = 0; k < fx_unit_count; k++) fx_units[k].side.fed = 0;
    if (fx_direct.fed) for (i = 0; i < 2 * frames; i++) block[i] += fx_direct.data[i];
    fx_direct.fed = 0;
}
