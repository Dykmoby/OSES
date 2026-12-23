/* The screensavers of oses-idle: software rendering into an XRGB8888 buffer. */
#ifndef OSES_SAVERS_H
#define OSES_SAVERS_H

#include <stdint.h>

struct canvas {
    int w, h;           /* pixels, no padding between rows */
    uint32_t *px;       /* kept between frames */
};

struct saver {
    const char *id;     /* value of "screensaver" in system.json */
    void (*init)(struct canvas *c);
    /* Draws the next frame. t: seconds since init, dt: since the last frame. */
    void (*frame)(struct canvas *c, float t, float dt);
};

extern const struct saver SAVERS[];
extern const int NSAVERS;

/* Index of a saver by id, or -1. */
int saver_find(const char *id);

/* Random index, different from `last` (-1: any). */
int saver_random(int last);

void savers_seed(uint32_t seed);

#endif
