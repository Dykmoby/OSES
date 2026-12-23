/* Borrowing the screen of a stopped program (see drm.c). */
#ifndef OSES_IDLE_DRM_H
#define OSES_IDLE_DRM_H

#include <stdint.h>
#include <sys/types.h>

struct screen;

/* fd: a duplicate of the program's own DRM descriptor that is DRM master
 * (drm_is_master). The program must be stopped. Takes over fd in all cases.
 * NULL with errno and *what set on failure; the picture is then unchanged. */
struct screen *screen_take(int fd, const char **what);

int screen_width(const struct screen *s);
int screen_height(const struct screen *s);

/* Shows a frame of width*height XRGB8888 pixels. 0, or -1 if the screen is no longer ours. */
int screen_show(struct screen *s, const uint32_t *px);

/* Turns the video output off or on (DPMS). */
int screen_power(struct screen *s, int on);

/* Puts the program's own picture back and frees everything, including fd.
 * restore = 0: the program is gone, there is nothing to put back. */
void screen_release(struct screen *s, int restore);

int drm_is_master(int fd);

#endif
