/*
 * Screensavers. Rules for all of them: mostly dark, and nothing stays in one
 * place, otherwise the saver itself would leave a mark on the panel.
 * Plain integer/float code: at 800x480 a frame takes a few milliseconds of one
 * Cortex-A53 core.
 */
#define _GNU_SOURCE
#include "savers.h"
#include "glyphs.h"

#include <math.h>
#include <string.h>
#include <time.h>

#define PI2 6.2831853f

static uint32_t g_rng = 2463534242u;

void savers_seed(uint32_t seed)
{
    g_rng = seed ? seed : 1;
}

static uint32_t rnd(void)
{
    g_rng ^= g_rng << 13;
    g_rng ^= g_rng >> 17;
    g_rng ^= g_rng << 5;
    return g_rng;
}

static float rndf(float lo, float hi)
{
    return lo + (hi - lo) * (float)(rnd() >> 8) / 16777216.0f;
}

static float clampf(float v, float lo, float hi)
{
    return v < lo ? lo : v > hi ? hi : v;
}

static uint32_t rgb(float r, float g, float b)
{
    return (uint32_t)clampf(r, 0, 255) << 16 | (uint32_t)clampf(g, 0, 255) << 8 | (uint32_t)clampf(b, 0, 255);
}

/* Hue in turns (0..1), saturation and value 0..1. */
static uint32_t hsv(float h, float s, float v)
{
    h = (h - floorf(h)) * 6;
    float x[3];
    for (int i = 0; i < 3; i++) {
        float k = fmodf((float)(5 - 2 * i) + h, 6);  /* r: 5, g: 3, b: 1 */
        float m = clampf(k < 4 - k ? k : 4 - k, 0, 1);
        x[i] = 255 * v * (1 - s * m);
    }
    return rgb(x[0], x[1], x[2]);
}

/* Adds colour c scaled by a/256, saturating. */
static void add_px(struct canvas *c, int x, int y, uint32_t col, int a)
{
    if (x < 0 || y < 0 || x >= c->w || y >= c->h || a <= 0)
        return;
    uint32_t *p = &c->px[y * c->w + x];
    int r = (int)(*p >> 16 & 255) + ((int)(col >> 16 & 255) * a >> 8);
    int g = (int)(*p >> 8 & 255) + ((int)(col >> 8 & 255) * a >> 8);
    int b = (int)(*p & 255) + ((int)(col & 255) * a >> 8);
    *p = (uint32_t)(r > 255 ? 255 : r) << 16 | (uint32_t)(g > 255 ? 255 : g) << 8 | (uint32_t)(b > 255 ? 255 : b);
}

static void clear(struct canvas *c)
{
    memset(c->px, 0, (size_t)c->w * (size_t)c->h * 4);
}

static uint32_t scale_col(uint32_t c, int a)  /* a: 0..256 */
{
    return ((c >> 16 & 255) * (uint32_t)a >> 8) << 16 | ((c >> 8 & 255) * (uint32_t)a >> 8) << 8 | ((c & 255) * (uint32_t)a >> 8);
}

/* Draws a mask (see gen-glyphs.py) at a fractional position, enlarged `zoom` times, bilinear. */
static void draw_mask(struct canvas *c, const char *mask, int mw, int mh, float x, float y, float zoom, uint32_t col)
{
    int x0 = (int)floorf(x), y0 = (int)floorf(y);
    int x1 = (int)ceilf(x + (float)mw * zoom), y1 = (int)ceilf(y + (float)mh * zoom);
    if (x0 < 0) x0 = 0;
    if (y0 < 0) y0 = 0;
    if (x1 > c->w) x1 = c->w;
    if (y1 > c->h) y1 = c->h;
    int step = (int)(65536 / zoom);
    for (int py = y0; py < y1; py++) {
        int v = (int)((((float)py + 0.5f - y) / zoom - 0.5f) * 65536);
        int iy = v >> 16, fy = v >> 8 & 255;
        const char *r0 = iy >= 0 && iy < mh ? mask + iy * mw : NULL;
        const char *r1 = iy + 1 >= 0 && iy + 1 < mh ? mask + (iy + 1) * mw : NULL;
        int u = (int)((((float)x0 + 0.5f - x) / zoom - 0.5f) * 65536);
        for (int px = x0; px < x1; px++, u += step) {
            int ix = u >> 16, fx = u >> 8 & 255;
            int in0 = ix >= 0 && ix < mw, in1 = ix + 1 >= 0 && ix + 1 < mw;
            int a = r0 ? (in0 ? (r0[ix] - 'A') * (256 - fx) : 0) + (in1 ? (r0[ix + 1] - 'A') * fx : 0) : 0;
            int b = r1 ? (in0 ? (r1[ix] - 'A') * (256 - fx) : 0) + (in1 ? (r1[ix + 1] - 'A') * fx : 0) : 0;
            int m = (a * (256 - fy) + b * fy) >> 8;   /* 0..15*256 */
            if (m > 0)
                c->px[py * c->w + px] = scale_col(col, m / 15);
        }
    }
}

/* ---------------------------------------------------------------- stars */

#define NSTARS 420
static struct star { float x, y, z; uint32_t col; } g_stars[NSTARS];

static void star_reset(struct star *s, int anywhere)
{
    static const uint32_t tints[] = { 0xFFFFFF, 0xCFE0FF, 0xFFE9C8, 0xA8C8FF, 0xFFD0C0 };
    s->x = rndf(-1, 1);
    s->y = rndf(-1, 1);
    s->z = anywhere ? rndf(0.05f, 1) : 1;
    s->col = tints[rnd() % 5];
}

static void stars_init(struct canvas *c)
{
    (void)c;
    for (int i = 0; i < NSTARS; i++)
        star_reset(&g_stars[i], 1);
}

static void stars_frame(struct canvas *c, float t, float dt)
{
    clear(c);
    /* The vanishing point wanders and the field slowly turns. */
    float cx = (float)c->w * (0.5f + 0.18f * sinf(t * 0.13f)), cy = (float)c->h * (0.5f + 0.18f * sinf(t * 0.17f + 1));
    float speed = 0.16f + 0.08f * sinf(t * 0.21f), scale = (float)c->w * 0.5f;
    float sa = sinf(t * 0.05f), ca = cosf(t * 0.05f);
    for (int i = 0; i < NSTARS; i++) {
        struct star *s = &g_stars[i];
        float z1 = s->z + speed * 0.05f;   /* tail end */
        s->z -= speed * dt;
        if (s->z < 0.02f) {
            star_reset(s, 0);
            continue;
        }
        float rx = s->x * ca - s->y * sa, ry = s->x * sa + s->y * ca;
        float x0 = cx + rx / s->z * scale * 0.5f, y0 = cy + ry / s->z * scale * 0.5f;
        float x1 = cx + rx / z1 * scale * 0.5f, y1 = cy + ry / z1 * scale * 0.5f;
        if (x0 < -40 || y0 < -40 || x0 > (float)c->w + 40 || y0 > (float)c->h + 40) {
            star_reset(s, 0);
            continue;
        }
        float bright = clampf((1 - s->z) * 1.3f, 0, 1);
        int a = (int)(256 * bright * bright);
        int size = s->z < 0.12f ? 3 : s->z < 0.35f ? 2 : 1;
        float len = fmaxf(fabsf(x1 - x0), fabsf(y1 - y0));
        int n = (int)len + 1;
        if (n > 60) n = 60;
        for (int k = n - 1; k >= 0; k--) {
            float f = (float)k / (float)n;
            int px = (int)(x0 + (x1 - x0) * f), py = (int)(y0 + (y1 - y0) * f);
            int ka = k == 0 ? a : (int)((float)a * (1 - f) * 0.35f);
            for (int dy = 0; dy < size; dy++)
                for (int dx = 0; dx < size; dx++)
                    add_px(c, px + dx, py + dy, s->col, ka);
        }
    }
}

/* ---------------------------------------------------------------- logo */

static struct { float x, y, vx, vy, hue, hue_to; } g_logo;
#define LOGO_ZOOM 1.15f

static void logo_init(struct canvas *c)
{
    g_logo.x = rndf(0, (float)c->w - LOGO_W * LOGO_ZOOM);
    g_logo.y = rndf(0, (float)c->h - LOGO_H * LOGO_ZOOM);
    g_logo.vx = rnd() & 1 ? 74 : -74;
    g_logo.vy = rnd() & 1 ? 58 : -58;
    g_logo.hue = g_logo.hue_to = rndf(0, 1);
}

static void logo_frame(struct canvas *c, float t, float dt)
{
    (void)t;
    clear(c);
    float mx = (float)c->w - LOGO_W * LOGO_ZOOM, my = (float)c->h - LOGO_H * LOGO_ZOOM;
    int hit = 0;
    g_logo.x += g_logo.vx * dt;
    g_logo.y += g_logo.vy * dt;
    if (g_logo.x < 0 || g_logo.x > mx) {
        g_logo.x = clampf(g_logo.x, 0, mx);
        g_logo.vx = -g_logo.vx;
        hit = 1;
    }
    if (g_logo.y < 0 || g_logo.y > my) {
        g_logo.y = clampf(g_logo.y, 0, my);
        g_logo.vy = -g_logo.vy;
        hit = 1;
    }
    if (hit)
        g_logo.hue_to += rndf(0.18f, 0.4f);
    g_logo.hue += (g_logo.hue_to - g_logo.hue) * clampf(dt * 5, 0, 1);
    draw_mask(c, LOGO, LOGO_W, LOGO_H, g_logo.x, g_logo.y, LOGO_ZOOM, hsv(g_logo.hue, 0.6f, 0.95f));
}

/* ---------------------------------------------------------------- clock */

static float g_clock_phase;

static void clock_init(struct canvas *c)
{
    (void)c;
    g_clock_phase = rndf(0, 100);
}

static void clock_frame(struct canvas *c, float t, float dt)
{
    (void)dt;
    clear(c);
    struct timespec ts;
    clock_gettime(CLOCK_REALTIME, &ts);
    struct tm tm;
    localtime_r(&ts.tv_sec, &tm);

    const float colon_w = 40, w = 4 * DIGIT_W + colon_w, h = DIGIT_H + 26;
    float p = t + g_clock_phase;
    float x = ((float)c->w - w) * (0.5f + 0.46f * sinf(p * 0.073f)) ;
    float y = ((float)c->h - h) * (0.5f + 0.46f * sinf(p * 0.101f + 1.3f));
    uint32_t col = hsv(p * 0.011f, 0.35f, 0.85f);
    int d[4] = { tm.tm_hour / 10, tm.tm_hour % 10, tm.tm_min / 10, tm.tm_min % 10 };
    float gx = x;
    for (int i = 0; i < 4; i++) {
        draw_mask(c, DIGITS + d[i] * DIGIT_W * DIGIT_H, DIGIT_W, DIGIT_H, gx, y, 1, col);
        gx += DIGIT_W;
        if (i == 1) {
            float blink = 0.35f + 0.65f * (0.5f + 0.5f * cosf((float)ts.tv_nsec * 1e-9f * PI2));
            draw_mask(c, DIGITS + 10 * DIGIT_W * DIGIT_H, DIGIT_W, DIGIT_H, gx - (DIGIT_W - colon_w) / 2, y, 1,
                      scale_col(col, (int)(256 * blink)));
            gx += colon_w;
        }
    }
    /* Seconds: a thin bar that fills up over the minute. */
    float sec = (float)tm.tm_sec + (float)ts.tv_nsec * 1e-9f;
    int bx = (int)(x + 6), by = (int)(y + DIGIT_H + 18), bw = (int)(w - 12), full = (int)((float)bw * sec / 60);
    for (int yy = by; yy < by + 3; yy++)
        for (int xx = 0; xx < bw; xx++)
            add_px(c, bx + xx, yy, col, xx < full ? 200 : 40);
}

/* ---------------------------------------------------------------- code rain */

#define MAX_COLS 128
#define MAX_ROWS 64
static struct { float y, speed; int len; } g_drop[MAX_COLS];
static unsigned char g_cell[MAX_COLS][MAX_ROWS];

static void drop_reset(int i, int rows, int anywhere)
{
    g_drop[i].len = 6 + (int)(rnd() % 16);
    g_drop[i].speed = rndf(5, 17);
    g_drop[i].y = anywhere ? rndf(-(float)rows, (float)rows) : rndf(-14, 0);
}

static void rain_init(struct canvas *c)
{
    for (int i = 0; i < MAX_COLS; i++) {
        drop_reset(i, c->h / RAIN_H, 1);
        for (int k = 0; k < MAX_ROWS; k++)
            g_cell[i][k] = (unsigned char)(rnd() % RAIN_COUNT);
    }
}

static void rain_frame(struct canvas *c, float t, float dt)
{
    clear(c);
    int cols = c->w / RAIN_W + 1, rows = c->h / RAIN_H + 1;
    if (cols > MAX_COLS) cols = MAX_COLS;
    if (rows > MAX_ROWS) rows = MAX_ROWS;
    for (int k = 0; k < 14; k++)
        g_cell[rnd() % (unsigned)cols][rnd() % (unsigned)rows] = (unsigned char)(rnd() % RAIN_COUNT);
    /* The grid itself creeps sideways so columns never sit on the same pixels. */
    int shift = (int)(8 * sinf(t * 0.07f)) - 8;
    for (int i = 0; i < cols; i++) {
        g_drop[i].y += g_drop[i].speed * dt;
        int head = (int)floorf(g_drop[i].y);
        if (head - g_drop[i].len > rows)
            drop_reset(i, rows, 0);
        for (int k = 0; k <= g_drop[i].len; k++) {
            int row = head - k;
            if (row < 0 || row >= rows)
                continue;
            float f = 1 - (float)k / (float)(g_drop[i].len + 1);
            uint32_t col = k == 0 ? 0xD8FFE4 : rgb(20 * f, 60 + 170 * f * f, 40 + 50 * f);
            if (k > 0)
                col = scale_col(col, (int)(256 * clampf(f * 1.4f, 0, 1)));
            const char *m = RAIN + g_cell[i][row] * RAIN_W * RAIN_H;
            int ox = i * RAIN_W + shift, oy = row * RAIN_H;
            for (int y = 0; y < RAIN_H && oy + y < c->h; y++)
                for (int x = 0; x < RAIN_W; x++) {
                    int a = m[y * RAIN_W + x] - 'A', px = ox + x;
                    if (a && px >= 0 && px < c->w)
                        c->px[(oy + y) * c->w + px] = scale_col(col, a * 256 / 15);
                }
        }
    }
}

/* ---------------------------------------------------------------- lava lamp */

#define NBALLS 8
#define LAVA_CELL 8
#define LAVA_MAXW 256
static struct { float px, py, fx, fy, r; } g_ball[NBALLS];
static uint32_t g_lava_pal[1024];

static void lava_init(struct canvas *c)
{
    (void)c;
    for (int i = 0; i < NBALLS; i++) {
        g_ball[i].px = rndf(0, PI2);
        g_ball[i].py = rndf(0, PI2);
        g_ball[i].fx = rndf(0.10f, 0.24f);
        g_ball[i].fy = rndf(0.13f, 0.32f);
        g_ball[i].r = rndf(0.05f, 0.1f);
    }
}

static void lava_frame(struct canvas *c, float t, float dt)
{
    (void)dt;
    static float field[2][LAVA_MAXW + 2];
    float hue = 0.93f + t * 0.006f;
    /* Field value 0..4 -> colour: nothing below 0.55, a glow up to 1, then the body from dark to light. */
    for (int i = 0; i < 1024; i++) {
        float f = (float)i / 256;
        if (f < 0.55f)
            g_lava_pal[i] = 0;
        else if (f < 1)
            g_lava_pal[i] = hsv(hue - 0.04f, 0.95f, 0.30f * (f - 0.55f) / 0.45f * (f - 0.55f) / 0.45f);
        else
            g_lava_pal[i] = hsv(hue + 0.055f * clampf(f - 1, 0, 2), 0.92f - 0.12f * clampf(f - 1, 0, 2),
                                clampf(0.30f + (f - 1) * 2.2f, 0, 0.62f) + 0.12f * clampf(f - 1.2f, 0, 2));
    }
    float bx[NBALLS], by[NBALLS], br[NBALLS];
    for (int i = 0; i < NBALLS; i++) {
        bx[i] = (float)c->w * (0.5f + 0.42f * sinf(t * g_ball[i].fx + g_ball[i].px));
        by[i] = (float)c->h * (0.5f + 0.50f * sinf(t * g_ball[i].fy + g_ball[i].py));
        float r = g_ball[i].r * (float)c->w;
        br[i] = r * r;
    }
    int gw = c->w / LAVA_CELL + 1;
    if (gw > LAVA_MAXW) gw = LAVA_MAXW;
    for (int gy = 0; gy * LAVA_CELL <= c->h; gy++) {
        float *row = field[gy & 1], *prev = field[~gy & 1];
        for (int gx = 0; gx <= gw; gx++) {
            float f = 0, x = (float)(gx * LAVA_CELL), y = (float)(gy * LAVA_CELL);
            for (int i = 0; i < NBALLS; i++) {
                float dx = x - bx[i], dy = y - by[i];
                f += br[i] / (dx * dx + dy * dy + 60);
            }
            /* Compress the peaks so the bilinear steps stay smooth inside the blobs. */
            row[gx] = f < 1 ? f : 1 + 2.9f * (f - 1) / (f + 1.5f);
        }
        if (gy == 0)
            continue;
        for (int sy = 0; sy < LAVA_CELL; sy++) {
            int py = (gy - 1) * LAVA_CELL + sy;
            if (py >= c->h)
                break;
            float fy = (float)sy / LAVA_CELL;
            uint32_t *out = &c->px[py * c->w];
            for (int gx = 0; gx < gw; gx++) {
                float a = prev[gx] + (row[gx] - prev[gx]) * fy, b = prev[gx + 1] + (row[gx + 1] - prev[gx + 1]) * fy;
                int v = (int)(a * 65536), dv = (int)((b - a) * (65536 / LAVA_CELL));
                for (int sx = 0; sx < LAVA_CELL; sx++, v += dv) {
                    int px = gx * LAVA_CELL + sx;
                    if (px >= c->w)
                        break;
                    int idx = v >> 8;
                    out[px] = g_lava_pal[idx < 0 ? 0 : idx > 1023 ? 1023 : idx];
                }
            }
        }
    }
}

/* ---------------------------------------------------------------- list */

/* The ids are stored in system.json and known to the shell (ScreensaverConfig.cs). */
const struct saver SAVERS[] = {
    { "stars", stars_init, stars_frame },
    { "logo", logo_init, logo_frame },
    { "clock", clock_init, clock_frame },
    { "rain", rain_init, rain_frame },
    { "lava", lava_init, lava_frame },
};
const int NSAVERS = sizeof SAVERS / sizeof SAVERS[0];

int saver_find(const char *id)
{
    for (int i = 0; i < NSAVERS; i++)
        if (strcmp(SAVERS[i].id, id) == 0)
            return i;
    return -1;
}

int saver_random(int last)
{
    int i = (int)(rnd() % (unsigned)(last >= 0 ? NSAVERS - 1 : NSAVERS));
    return last >= 0 && i >= last ? i + 1 : i;
}
