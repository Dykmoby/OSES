/*
 * The screen has one owner at a time (DRM master): the shell or a game. To
 * show a screensaver over any of them without their help, oses-idle stops the
 * program and works through a duplicate of the program's own descriptor
 * (pidfd_getfd): it is the same open file for the kernel, so it is master too.
 * We add our framebuffers, point the CRTC at them, and at the end point it
 * back at the framebuffer the program was showing.
 *
 * Kernel uapi headers only, no libdrm.
 */
#define _GNU_SOURCE
#include "drm.h"

#include <drm/drm.h>
#include <drm/drm_mode.h>
#include <errno.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/mman.h>
#include <unistd.h>

#define MAX_IDS 16

struct buffer {
    uint32_t handle, fb, pitch;
    uint64_t size;
    uint32_t *map;
};

struct screen {
    int fd;
    struct drm_mode_crtc old;     /* the program's CRTC state */
    uint32_t conns[4];
    int nconns;
    uint32_t dpms_prop;           /* of conns[0], 0 = none */
    struct buffer buf[2];
    int back;                     /* buffer to draw next */
    int shown;                    /* the CRTC already shows one of ours */
};

static int xioctl(int fd, unsigned long req, void *arg)
{
    int r;
    do
        r = ioctl(fd, req, arg);
    while (r < 0 && (errno == EINTR || errno == EAGAIN));
    return r;
}

#define PTR(p) ((uint64_t)(uintptr_t)(p))

int drm_is_master(int fd)
{
    /* Magic 0 is never valid: EINVAL for the master, EACCES for others (libdrm's drmIsMaster). */
    struct drm_auth a = { 0 };
    return ioctl(fd, DRM_IOCTL_AUTH_MAGIC, &a) == 0 || errno != EACCES;
}

static int buffer_create(struct screen *s, struct buffer *b, uint32_t w, uint32_t h)
{
    struct drm_mode_create_dumb c = { .width = w, .height = h, .bpp = 32 };
    if (xioctl(s->fd, DRM_IOCTL_MODE_CREATE_DUMB, &c) < 0)
        return -1;
    b->handle = c.handle;
    b->pitch = c.pitch;
    b->size = c.size;
    struct drm_mode_fb_cmd f = { .width = w, .height = h, .pitch = c.pitch, .bpp = 32, .depth = 24, .handle = c.handle };
    if (xioctl(s->fd, DRM_IOCTL_MODE_ADDFB, &f) < 0)
        return -1;
    b->fb = f.fb_id;
    struct drm_mode_map_dumb m = { .handle = c.handle };
    if (xioctl(s->fd, DRM_IOCTL_MODE_MAP_DUMB, &m) < 0)
        return -1;
    void *p = mmap(NULL, b->size, PROT_READ | PROT_WRITE, MAP_SHARED, s->fd, (off_t)m.offset);
    if (p == MAP_FAILED)
        return -1;
    b->map = p;
    memset(p, 0, b->size);
    return 0;
}

static void buffer_free(struct screen *s, struct buffer *b)
{
    if (b->map)
        munmap(b->map, b->size);
    if (b->fb)
        ioctl(s->fd, DRM_IOCTL_MODE_RMFB, &b->fb);
    if (b->handle) {
        struct drm_mode_destroy_dumb d = { .handle = b->handle };
        ioctl(s->fd, DRM_IOCTL_MODE_DESTROY_DUMB, &d);
    }
    memset(b, 0, sizeof *b);
}

/* The CRTC that is on and shows a framebuffer. */
static int find_crtc(struct screen *s, const uint32_t *crtcs, uint32_t n)
{
    for (uint32_t i = 0; i < n; i++) {
        struct drm_mode_crtc c = { .crtc_id = crtcs[i] };
        if (xioctl(s->fd, DRM_IOCTL_MODE_GETCRTC, &c) == 0 && c.mode_valid && c.fb_id) {
            s->old = c;
            return 0;
        }
    }
    errno = ENOENT;
    return -1;
}

static void find_connectors(struct screen *s, const uint32_t *conns, uint32_t n)
{
    for (uint32_t i = 0; i < n && s->nconns < 4; i++) {
        /* count_modes = 1: return the cached state, do not probe the panel (as drmModeGetConnectorCurrent). */
        struct drm_mode_modeinfo mode;
        struct drm_mode_get_connector c = { .connector_id = conns[i], .count_modes = 1, .modes_ptr = PTR(&mode) };
        if (xioctl(s->fd, DRM_IOCTL_MODE_GETCONNECTOR, &c) < 0 || !c.encoder_id)
            continue;
        struct drm_mode_get_encoder e = { .encoder_id = c.encoder_id };
        if (xioctl(s->fd, DRM_IOCTL_MODE_GETENCODER, &e) == 0 && e.crtc_id == s->old.crtc_id)
            s->conns[s->nconns++] = conns[i];
    }
}

static uint32_t find_dpms(struct screen *s)
{
    uint32_t props[64];
    uint64_t values[64];
    struct drm_mode_obj_get_properties g = {
        .props_ptr = PTR(props), .prop_values_ptr = PTR(values), .count_props = 64,
        .obj_id = s->conns[0], .obj_type = DRM_MODE_OBJECT_CONNECTOR,
    };
    if (xioctl(s->fd, DRM_IOCTL_MODE_OBJ_GETPROPERTIES, &g) < 0)
        return 0;
    for (uint32_t i = 0; i < g.count_props && i < 64; i++) {
        struct drm_mode_get_property p = { .prop_id = props[i] };
        if (xioctl(s->fd, DRM_IOCTL_MODE_GETPROPERTY, &p) == 0 && strcmp(p.name, "DPMS") == 0)
            return props[i];
    }
    return 0;
}

struct screen *screen_take(int fd, const char **what)
{
    struct screen *s = calloc(1, sizeof *s);
    if (!s) {
        *what = "calloc";
        close(fd);
        return NULL;
    }
    s->fd = fd;
    uint32_t crtcs[MAX_IDS], conns[MAX_IDS];
    struct drm_mode_card_res res = {
        .crtc_id_ptr = PTR(crtcs), .count_crtcs = MAX_IDS,
        .connector_id_ptr = PTR(conns), .count_connectors = MAX_IDS,
    };
    *what = "resources";
    if (xioctl(fd, DRM_IOCTL_MODE_GETRESOURCES, &res) < 0)
        goto fail;
    *what = "no active CRTC";
    if (find_crtc(s, crtcs, res.count_crtcs < MAX_IDS ? res.count_crtcs : MAX_IDS) < 0)
        goto fail;
    *what = "no connector on the CRTC";
    find_connectors(s, conns, res.count_connectors < MAX_IDS ? res.count_connectors : MAX_IDS);
    if (!s->nconns) {
        errno = ENOENT;
        goto fail;
    }
    s->dpms_prop = find_dpms(s);
    *what = "buffers";
    for (int i = 0; i < 2; i++)
        if (buffer_create(s, &s->buf[i], s->old.mode.hdisplay, s->old.mode.vdisplay) < 0)
            goto fail;
    *what = NULL;
    return s;
fail:;
    int e = errno;
    screen_release(s, 0);
    errno = e;
    return NULL;
}

int screen_width(const struct screen *s) { return s->old.mode.hdisplay; }
int screen_height(const struct screen *s) { return s->old.mode.vdisplay; }

static int set_crtc(struct screen *s, uint32_t fb, uint32_t x, uint32_t y)
{
    struct drm_mode_crtc c = s->old;
    c.fb_id = fb;
    c.x = x;
    c.y = y;
    c.set_connectors_ptr = PTR(s->conns);
    c.count_connectors = (uint32_t)s->nconns;
    return xioctl(s->fd, DRM_IOCTL_MODE_SETCRTC, &c);
}

int screen_show(struct screen *s, const uint32_t *px)
{
    struct buffer *b = &s->buf[s->back];
    int w = screen_width(s), h = screen_height(s);
    if (b->pitch == (uint32_t)w * 4)
        memcpy(b->map, px, (size_t)w * (size_t)h * 4);
    else
        for (int y = 0; y < h; y++)
            memcpy((char *)b->map + (size_t)y * b->pitch, px + (size_t)y * (size_t)w, (size_t)w * 4);
    if (!s->shown) {
        if (set_crtc(s, b->fb, 0, 0) < 0)
            return -1;
        s->shown = 1;
    } else {
        /* No event: events would land in the program's own queue. */
        struct drm_mode_crtc_page_flip f = { .crtc_id = s->old.crtc_id, .fb_id = b->fb };
        if (xioctl(s->fd, DRM_IOCTL_MODE_PAGE_FLIP, &f) < 0)
            return errno == EBUSY ? 0 : -1;  /* the previous flip is still pending: skip this frame */
    }
    s->back ^= 1;
    return 0;
}

int screen_power(struct screen *s, int on)
{
    if (!s->dpms_prop) {
        errno = ENOTSUP;
        return -1;
    }
    struct drm_mode_connector_set_property p = {
        .value = on ? DRM_MODE_DPMS_ON : DRM_MODE_DPMS_OFF, .prop_id = s->dpms_prop, .connector_id = s->conns[0],
    };
    return xioctl(s->fd, DRM_IOCTL_MODE_SETPROPERTY, &p);
}

void screen_release(struct screen *s, int restore)
{
    if (restore && s->shown)
        for (int i = 0; i < 5 && set_crtc(s, s->old.fb_id, s->old.x, s->old.y) < 0; i++)
            usleep(50000);
    buffer_free(s, &s->buf[0]);
    buffer_free(s, &s->buf[1]);
    close(s->fd);
    free(s);
}
