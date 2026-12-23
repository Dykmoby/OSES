/*
 * oses-idle: screensaver and sleep for the whole console.
 *
 * Watches every input device. After SAVER_SEC without input it stops the
 * program that owns the screen (the shell or a game, SIGSTOP), and draws a
 * screensaver over it (drm.c, savers.c). After SLEEP_SEC without input it
 * fades to black and turns the video output off: this is the console's sleep. The Zero 2 W has no
 * suspend-to-RAM, but with the program stopped and HDMI off almost nothing
 * runs. Any button, stick or touch puts the picture back and continues the
 * program exactly where it was. The input that woke the console is not seen by
 * the program (EVIOCGRAB while the saver is on, until everything is released).
 *
 * Files in $OSES_RUN_DIR:
 *   game.pid, shell.pid   who owns the screen (written by oses-supervisor)
 *   saver-inhibit         pid of a program that must not be stopped now (the
 *                         shell during an update); ignored once that pid is gone
 *   saver-request         a saver id (or "random"): show it now (preview)
 *   frozen                our note of the stopped process group, so that a
 *                         restarted oses-idle lets it run again
 * $OSES_DATA_DIR/config/system.json: "screensaver" = saver id or "random" (default).
 *
 * OSES_IDLE_SAVER_SEC, OSES_IDLE_SLEEP_SEC override the delays (tests).
 * oses-idle --blank <pid>: turns the video output of that program (not stopped,
 * it must not draw meanwhile) off until stdin closes, at most BLANK_MAX_SEC.
 * The shell does this while it looks for Wi-Fi networks: the HDMI signal
 * drowns weak 2.4 GHz stations (docs/stage2-spec.md).
 * oses-idle --render <id> <seconds> <out.ppm>: draws one frame to a file.
 */
#define _GNU_SOURCE
#include "../common/json.h"
#include "../common/util.h"
#include "drm.h"
#include "savers.h"

#include <ctype.h>
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <linux/input.h>
#include <poll.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/inotify.h>
#include <sys/ioctl.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <time.h>
#include <unistd.h>

#define SAVER_SEC       60.0
#define SLEEP_SEC       600.0
#define HELD_MAX_SEC    300.0  /* a button held longer than this is a stuck switch, not a player */
#define RETRY_SEC       10.0   /* the screen could not be taken, or saver-inhibit is set */
#define RELEASE_MAX_SEC 3.0    /* wait this long for the waking button to be released */
#define BLANK_MAX_SEC   20.0
#define FRAME_SEC       (1.0 / 30)
/* The panel keeps a ghost of the last picture it got before the signal went
 * away, so that picture must be black, and stay long enough to reach the panel. */
#define FADE_SEC        1.0
#define BLACK_SEC       1.0
#define INPUT_DIR       "/dev/input"
#define MAX_DEVS        24
#define MAX_PROCS       64

#define BITS_PER_LONG   (sizeof(long) * 8)
#define NLONGS(x)       (((x) + BITS_PER_LONG - 1) / BITS_PER_LONG)
#define TEST_BIT(b, a)  (((a)[(b) / BITS_PER_LONG] >> ((b) % BITS_PER_LONG)) & 1UL)

static volatile sig_atomic_t g_stop;
static const char *g_run;
static double g_last_input;     /* mono_now() of the last sign of a player */
static int g_last_saver = -1;

static void on_signal(int sig)
{
    (void)sig;
    g_stop = 1;
}

/* ---------------------------------------------------------------- input */

/* Stick axes: reported noise and slow drift must not count as a player. */
static const int STICK_AXES[] = { ABS_X, ABS_Y, ABS_RX, ABS_RY };
#define NAXES 4

struct dev {
    int fd;
    dev_t rdev;
    char node[16];
    int gamepad;
    int ref[NAXES];             /* position at the last counted movement */
    int mid[NAXES], range[NAXES];  /* range 0 = no such axis */
};
static struct dev g_devs[MAX_DEVS];
static int g_ndevs;
static int g_grabbed;

static struct { char node[16]; dev_t rdev; } g_rejected[32];
static int g_nrejected;

static void dev_close(int i)
{
    log_info("input: %s closed", g_devs[i].node);
    close(g_devs[i].fd);
    g_devs[i] = g_devs[--g_ndevs];
}

static void dev_open(const char *node)
{
    if (strncmp(node, "event", 5) != 0 || g_ndevs >= MAX_DEVS)
        return;
    char path[64];
    struct stat st;
    snprintf(path, sizeof path, INPUT_DIR "/%s", node);
    if (stat(path, &st) < 0 || !S_ISCHR(st.st_mode))
        return;
    for (int i = 0; i < g_ndevs; i++)
        if (g_devs[i].rdev == st.st_rdev)
            return;
    for (int i = 0; i < g_nrejected; i++)
        if (g_rejected[i].rdev == st.st_rdev && strcmp(g_rejected[i].node, node) == 0)
            return;
    int fd = open(path, O_RDONLY | O_NONBLOCK | O_CLOEXEC);
    if (fd < 0)
        return;  /* EACCES until udev fixes the mode: retried on IN_ATTRIB */

    char name[128] = "?";
    unsigned long props[NLONGS(INPUT_PROP_CNT)] = { 0 }, keys[NLONGS(KEY_CNT)] = { 0 };
    ioctl(fd, EVIOCGNAME(sizeof name - 1), name);
    ioctl(fd, EVIOCGPROP(sizeof props), props);
    ioctl(fd, EVIOCGBIT(EV_KEY, sizeof keys), keys);
    int any_key = 0;
    for (size_t i = 0; i < NLONGS(KEY_CNT); i++)
        any_key |= keys[i] != 0;
    /* Motion sensors of a pad move by themselves; the HDMI jack and CEC of the panel are not a player. */
    if (!any_key || TEST_BIT(INPUT_PROP_ACCELEROMETER, props) || strncmp(name, "vc4-hdmi", 8) == 0) {
        close(fd);
        if (g_nrejected < 32) {
            snprintf(g_rejected[g_nrejected].node, sizeof g_rejected[0].node, "%s", node);
            g_rejected[g_nrejected++].rdev = st.st_rdev;
        }
        return;
    }
    struct dev *d = &g_devs[g_ndevs++];
    *d = (struct dev){ .fd = fd, .rdev = st.st_rdev, .gamepad = TEST_BIT(BTN_GAMEPAD, keys) };
    snprintf(d->node, sizeof d->node, "%s", node);
    for (int i = 0; d->gamepad && i < NAXES; i++) {
        struct input_absinfo a;
        if (ioctl(fd, EVIOCGABS(STICK_AXES[i]), &a) == 0 && a.maximum > a.minimum) {
            d->range[i] = a.maximum - a.minimum;
            d->mid[i] = a.minimum + (d->range[i] + 1) / 2;
            d->ref[i] = a.value;
        }
    }
    if (g_grabbed)
        ioctl(fd, EVIOCGRAB, 1);
    log_info("input: watching %s \"%s\"%s", node, name, d->gamepad ? " (gamepad)" : "");
}

static void rescan_devs(void)
{
    DIR *dir = opendir(INPUT_DIR);
    if (!dir)
        return;
    struct dirent *e;
    while ((e = readdir(dir)))
        dev_open(e->d_name);
    closedir(dir);
}

/* Is this event a sign of a player? */
static int is_activity(struct dev *d, const struct input_event *e)
{
    if (e->type == EV_KEY || e->type == EV_REL)
        return 1;
    if (e->type != EV_ABS)
        return 0;
    if (!d->gamepad)
        return 1;  /* touch */
    for (int i = 0; i < NAXES; i++)
        if (e->code == STICK_AXES[i]) {
            if (abs(e->value - d->ref[i]) * 8 < d->range[i])
                return 0;
            d->ref[i] = e->value;
            return 1;
        }
    return e->code >= ABS_HAT0X && e->code <= ABS_HAT3Y;  /* analog triggers also send a key */
}

/* Reads everything pending. Returns 1 on activity. */
static int dev_read(int i)
{
    struct dev *d = &g_devs[i];
    struct input_event ev[32];
    int active = 0;
    for (;;) {
        ssize_t r = read(d->fd, ev, sizeof ev);
        if (r < 0 && errno == EINTR)
            continue;
        if (r < 0 && errno == EAGAIN)
            return active;
        if (r <= 0) {
            dev_close(i);
            return active;
        }
        for (size_t k = 0; k < (size_t)r / sizeof ev[0]; k++)
            active |= is_activity(d, &ev[k]);
    }
}

/* A button is down or a stick is held away from the centre: no events come, but someone is playing. */
static int anything_held(void)
{
    for (int i = 0; i < g_ndevs; i++) {
        struct dev *d = &g_devs[i];
        unsigned long keys[NLONGS(KEY_CNT)] = { 0 };
        if (ioctl(d->fd, EVIOCGKEY(sizeof keys), keys) >= 0)
            for (size_t k = 0; k < NLONGS(KEY_CNT); k++)
                if (keys[k])
                    return 1;
        /* All axes exactly 0: the kernel has had no report yet. GP2040-CE sends one
         * only when something changes, and it stays powered when the Pi reboots. */
        int away = 0, reported = 0;
        for (int a = 0; a < NAXES; a++) {
            struct input_absinfo abs_;
            if (!d->range[a] || ioctl(d->fd, EVIOCGABS(STICK_AXES[a]), &abs_) < 0)
                continue;
            reported |= abs_.value != 0;
            away |= abs(abs_.value - d->mid[a]) * 4 > d->range[a];
        }
        if (away && reported)
            return 1;
    }
    return 0;
}

static void grab(int on)
{
    if (g_grabbed == on)
        return;
    g_grabbed = on;
    for (int i = 0; i < g_ndevs; i++)
        if (ioctl(g_devs[i].fd, EVIOCGRAB, on) < 0)
            log_warn("input: grab %d %s: %s", on, g_devs[i].node, strerror(errno));
}

/* ---------------------------------------------------------------- the program on the screen */

struct proc_info { char state; pid_t pgrp, session; };

static int read_proc(pid_t pid, struct proc_info *pi)
{
    char path[64], buf[1024];
    snprintf(path, sizeof path, "/proc/%d/stat", (int)pid);
    if (read_small_file(path, buf, sizeof buf) <= 0)
        return -1;
    char *p = strrchr(buf, ')');  /* the name may contain anything */
    int ppid, pgrp, session;
    if (!p || sscanf(p + 1, " %c %d %d %d", &pi->state, &ppid, &pgrp, &session) != 4)
        return -1;
    pi->pgrp = pgrp;
    pi->session = session;
    return 0;
}

static pid_t read_pid(const char *name)
{
    char path[PATH_MAX], buf[32];
    if (fmt_path(path, sizeof path, "%s/%s", g_run, name) < 0 || read_small_file(path, buf, sizeof buf) <= 0)
        return 0;
    pid_t pid = (pid_t)strtol(buf, NULL, 10);
    return pid > 1 && (kill(pid, 0) == 0 || errno == EPERM) ? pid : 0;
}

/* All processes of the session the supervisor created for the program. */
static int list_session(pid_t leader, pid_t *out, int max)
{
    DIR *dir = opendir("/proc");
    if (!dir)
        return 0;
    struct dirent *e;
    int n = 0;
    while (n < max && (e = readdir(dir))) {
        struct proc_info pi;
        if (!isdigit((unsigned char)e->d_name[0]))
            continue;
        pid_t pid = (pid_t)atoi(e->d_name);
        if (read_proc(pid, &pi) == 0 && (pi.session == leader || pi.pgrp == leader))
            out[n++] = pid;
    }
    closedir(dir);
    return n;
}

/* Duplicate of the DRM descriptor of pid that owns the screen, or -1. */
static int dup_master_fd(pid_t pid)
{
    char dirname[64];
    snprintf(dirname, sizeof dirname, "/proc/%d/fd", (int)pid);
    DIR *dir = opendir(dirname);
    if (!dir)
        return -1;
    int pidfd = (int)syscall(SYS_pidfd_open, pid, 0), found = -1;
    struct dirent *e;
    while (pidfd >= 0 && found < 0 && (e = readdir(dir))) {
        char link[320], target[64];
        snprintf(link, sizeof link, "%s/%s", dirname, e->d_name);
        ssize_t n = readlink(link, target, sizeof target - 1);
        if (n <= 0)
            continue;
        target[n] = 0;
        if (strncmp(target, "/dev/dri/card", 13) != 0)
            continue;
        int fd = (int)syscall(SYS_pidfd_getfd, pidfd, atoi(e->d_name), 0);
        if (fd < 0) {
            log_warn("pidfd_getfd %d/%s: %s", (int)pid, e->d_name, strerror(errno));
            continue;
        }
        if (drm_is_master(fd))
            found = fd;
        else
            close(fd);
    }
    if (pidfd >= 0)
        close(pidfd);
    closedir(dir);
    return found;
}

static void frozen_path(char *out, size_t n)
{
    fmt_path(out, n, "%s/frozen", g_run);
}

/* Stops the session and waits until the owner of the screen really stands still. */
static int freeze(pid_t leader, const pid_t *procs, int n, pid_t owner)
{
    char path[PATH_MAX], buf[32];
    frozen_path(path, sizeof path);
    int len = snprintf(buf, sizeof buf, "%d\n", (int)leader);
    write_file_atomic(path, buf, (size_t)len, 0);
    for (int i = 0; i < n; i++)
        kill(procs[i], SIGSTOP);
    for (int i = 0; i < 100; i++) {
        struct proc_info pi;
        if (read_proc(owner, &pi) < 0)
            return -1;
        if (pi.state == 'T')
            return 0;
        usleep(20000);
    }
    return -1;
}

static void unfreeze(pid_t leader)
{
    pid_t procs[MAX_PROCS];
    int n = list_session(leader, procs, MAX_PROCS);
    for (int i = 0; i < n; i++)
        kill(procs[i], SIGCONT);
    char path[PATH_MAX];
    frozen_path(path, sizeof path);
    unlink(path);
}

/* ---------------------------------------------------------------- choosing a saver */

static int pick(const char *id)
{
    int i = saver_find(id);
    return i >= 0 ? i : saver_random(g_last_saver);  /* "random", missing or unknown */
}

static int pick_configured(void)
{
    char path[PATH_MAX], json[16384], id[32] = "";
    if (fmt_path(path, sizeof path, "%s/config/system.json", oses_data_dir()) == 0 &&
        read_small_file(path, json, sizeof json) > 0)
        json_get_string(json, "screensaver", id, sizeof id);
    return pick(id);
}

/* Takes saver-request. Returns a saver index or -1. */
static int take_request(void)
{
    char path[PATH_MAX], id[32];
    if (fmt_path(path, sizeof path, "%s/saver-request", g_run) < 0)
        return -1;
    ssize_t n = read_small_file(path, id, sizeof id);
    if (n < 0)
        return -1;
    unlink(path);
    while (n > 0 && isspace((unsigned char)id[n - 1]))
        id[--n] = 0;
    return pick(id);
}

/* glibc keeps the zone it read first; the user can change it in the settings. */
static void reload_timezone(void)
{
    setenv("TZ", "UTC", 1);
    tzset();
    unsetenv("TZ");
    tzset();
}

/* ---------------------------------------------------------------- the saver itself */

/* Polls input for up to `sec`. Returns 1 on activity, -1 if pidfd fired (the program is gone). */
static int poll_input(int ifd, int pidfd, double sec)
{
    struct pollfd p[MAX_DEVS + 2];
    p[0] = (struct pollfd){ .fd = ifd, .events = POLLIN };
    p[1] = (struct pollfd){ .fd = pidfd, .events = POLLIN };
    int n = g_ndevs;
    for (int i = 0; i < n; i++)
        p[2 + i] = (struct pollfd){ .fd = g_devs[i].fd, .events = POLLIN };
    int r = poll(p, (nfds_t)(n + 2), sec <= 0 ? 0 : (int)(sec * 1000) + 1);
    if (r <= 0)
        return 0;
    int active = 0;
    /* Backwards: dev_close moves the last entry into i. */
    for (int i = n - 1; i >= 0; i--) {
        if (!p[2 + i].revents)
            continue;
        if (p[2 + i].revents & (POLLERR | POLLHUP | POLLNVAL))
            dev_close(i);
        else
            active |= dev_read(i);
    }
    if (p[0].revents & POLLIN) {
        char buf[4096] __attribute__((aligned(__alignof__(struct inotify_event))));
        ssize_t len;
        int rescan = 0;
        while ((len = read(ifd, buf, sizeof buf)) > 0)
            for (char *q = buf; q < buf + len;) {
                struct inotify_event *e = (struct inotify_event *)q;
                if (e->len && (e->mask & IN_DELETE)) {
                    for (int i = 0; i < g_nrejected; i++)
                        if (strcmp(g_rejected[i].node, e->name) == 0)
                            g_rejected[i--] = g_rejected[--g_nrejected];
                } else {
                    rescan = 1;
                }
                q += sizeof *e + e->len;
            }
        if (rescan)
            rescan_devs();
    }
    if (p[1].revents)
        return -1;
    return active;
}

/* Scales the whole picture by a/256. */
static void dim(struct canvas *c, int a)
{
    uint32_t k = (uint32_t)(a < 0 ? 0 : a > 256 ? 256 : a);
    for (int i = 0; i < c->w * c->h; i++) {
        uint32_t p = c->px[i];
        c->px[i] = ((p & 0xFF00FF) * k >> 8 & 0xFF00FF) | ((p & 0x00FF00) * k >> 8 & 0x00FF00);
    }
}

/* Shows a saver over the program on the screen until input. Returns 0 if it was shown. */
static int run_saver(int ifd, int saver, double sleep_sec)
{
    pid_t leader = read_pid("game.pid");
    if (!leader)
        leader = read_pid("shell.pid");
    if (!leader)
        return -1;
    pid_t procs[MAX_PROCS], owner = 0;
    int n = list_session(leader, procs, MAX_PROCS), fd = -1;
    for (int i = 0; i < n && fd < 0; i++)
        if ((fd = dup_master_fd(procs[i])) >= 0)
            owner = procs[i];
    if (fd < 0) {
        log_info("saver: process group %d does not own the screen", (int)leader);
        return -1;
    }
    int pidfd = (int)syscall(SYS_pidfd_open, owner, 0);
    if (pidfd < 0) {
        close(fd);
        return -1;
    }

    struct screen *scr = NULL;
    uint32_t *px = NULL;
    const char *what = "stop";
    int rc = -1, gone = 0, asleep = 0;
    if (freeze(leader, procs, n, owner) < 0) {
        close(fd);
        goto out;
    }
    scr = screen_take(fd, &what);
    if (!scr)
        goto out;
    struct canvas c = { .w = screen_width(scr), .h = screen_height(scr) };
    px = calloc((size_t)c.w * (size_t)c.h, 4);
    if (!px)
        goto out;
    c.px = px;
    rc = 0;
    what = NULL;
    g_last_saver = saver;
    log_info("saver: %s over pid %d", SAVERS[saver].id, (int)owner);
    grab(1);
    reload_timezone();
    savers_seed((uint32_t)time(NULL) ^ (uint32_t)(mono_now() * 1000));
    SAVERS[saver].init(&c);

    double start = mono_now(), prev = start;
    while (!g_stop) {
        double now = mono_now();
        double fade = now - g_last_input - sleep_sec;  /* > 0: falling asleep */
        if (!asleep && fade >= FADE_SEC + BLACK_SEC) {
            if (screen_power(scr, 0) == 0)
                log_info("sleep: video output off");
            else
                log_warn("sleep: DPMS: %s", strerror(errno));
            asleep = 1;
        }
        if (!asleep) {
            double dt = now - prev;
            prev = now;
            SAVERS[saver].frame(&c, (float)(now - start), dt > 0.1 ? 0.1f : (float)dt);
            if (fade > 0)
                dim(&c, (int)(256 * (1 - fade / FADE_SEC)));
            if (screen_show(scr, px) < 0) {
                log_warn("saver: lost the screen: %s", strerror(errno));
                break;
            }
        }
        /* At least one poll per frame, also when drawing takes longer than a frame. */
        int r = 0;
        do {
            double left = asleep ? 60 : now + FRAME_SEC - mono_now();
            r = poll_input(ifd, pidfd, left);
        } while (r == 0 && !g_stop && !asleep && mono_now() < now + FRAME_SEC);
        if (r < 0) {
            gone = 1;
            log_info("saver: the program exited");
            break;
        }
        if (r > 0)
            break;
    }
    if (asleep && !gone && screen_power(scr, 1) < 0)
        log_warn("wake: DPMS: %s", strerror(errno));
    log_info(asleep ? "sleep: over" : "saver: over");
out:
    if (what)
        log_warn("saver: cannot take the screen: %s: %s", what, strerror(errno));
    if (scr)
        screen_release(scr, !gone);
    unfreeze(leader);
    close(pidfd);
    free(px);
    return rc;
}

/* ---------------------------------------------------------------- main */

static int render_to_file(const char *id, double sec, const char *out)
{
    int i = saver_find(id);
    if (i < 0) {
        fprintf(stderr, "unknown saver %s\n", id);
        return 2;
    }
    struct canvas c = { .w = 800, .h = 480 };
    c.px = calloc((size_t)c.w * (size_t)c.h, 4);
    savers_seed(12345);
    SAVERS[i].init(&c);
    int frames = 0;
    double cpu0 = (double)clock() / CLOCKS_PER_SEC;
    for (double t = 0; t <= sec; t += FRAME_SEC, frames++)
        SAVERS[i].frame(&c, (float)t, (float)FRAME_SEC);
    double ms = ((double)clock() / CLOCKS_PER_SEC - cpu0) * 1000 / frames;
    FILE *f = fopen(out, "wb");
    if (!f) {
        perror(out);
        return 1;
    }
    fprintf(f, "P6\n%d %d\n255\n", c.w, c.h);
    for (int k = 0; k < c.w * c.h; k++) {
        unsigned char p[3] = { (unsigned char)(c.px[k] >> 16), (unsigned char)(c.px[k] >> 8), (unsigned char)c.px[k] };
        fwrite(p, 1, 3, f);
    }
    fclose(f);
    printf("%s: %d frames, %.2f ms per frame\n", id, frames, ms);
    return 0;
}

static int blank(pid_t pid)
{
    const char *what = "no DRM master descriptor";
    int fd = pid > 1 ? dup_master_fd(pid) : -1;
    struct screen *scr = fd >= 0 ? screen_take(fd, &what) : NULL;
    if (!scr || screen_power(scr, 0) < 0) {
        log_warn("blank: %s: %s", scr ? "DPMS" : what, strerror(errno));
        if (scr)
            screen_release(scr, 0);
        return 1;
    }
    puts("off");
    fflush(stdout);
    double end = mono_now() + BLANK_MAX_SEC;
    struct pollfd p = { .fd = STDIN_FILENO, .events = POLLIN };
    while (!g_stop && mono_now() < end) {
        char buf[64];
        if (poll(&p, 1, 500) > 0 && read(STDIN_FILENO, buf, sizeof buf) <= 0)
            break;
    }
    int r = screen_power(scr, 1);
    if (r < 0)
        log_warn("blank: DPMS on: %s", strerror(errno));
    screen_release(scr, 0);
    return r < 0;
}

static double env_seconds(const char *name, double def)
{
    const char *v = getenv(name);
    double d = v ? atof(v) : 0;
    return d > 0 ? d : def;
}

int main(int argc, char **argv)
{
    if (argc == 5 && strcmp(argv[1], "--render") == 0)
        return render_to_file(argv[2], atof(argv[3]), argv[4]);
    struct sigaction sa = { .sa_handler = on_signal };
    sigaction(SIGTERM, &sa, NULL);
    sigaction(SIGINT, &sa, NULL);
    if (argc == 3 && strcmp(argv[1], "--blank") == 0)
        return blank((pid_t)atoi(argv[2]));
    if (argc != 1) {
        fprintf(stderr, "usage: oses-idle [--blank <pid> | --render <id> <seconds> <out.ppm>]\n");
        return 2;
    }
    g_run = oses_run_dir();
    double saver_sec = env_seconds("OSES_IDLE_SAVER_SEC", SAVER_SEC), sleep_sec = env_seconds("OSES_IDLE_SLEEP_SEC", SLEEP_SEC);
    mkdir_p(g_run, 0755);

    pid_t left = read_pid("frozen");  /* we died while a program was stopped */
    if (left) {
        log_warn("process group %d was left stopped, continuing it", (int)left);
        unfreeze(left);
    }

    int ifd = inotify_init1(IN_NONBLOCK | IN_CLOEXEC);
    if (ifd < 0 || inotify_add_watch(ifd, INPUT_DIR, IN_CREATE | IN_ATTRIB | IN_DELETE) < 0)
        log_warn("inotify on %s: %s", INPUT_DIR, strerror(errno));
    if (ifd >= 0 && inotify_add_watch(ifd, g_run, IN_MOVED_TO | IN_CLOSE_WRITE) < 0)
        log_warn("inotify on %s: %s", g_run, strerror(errno));
    rescan_devs();
    savers_seed((uint32_t)time(NULL) ^ (uint32_t)getpid());
    log_info("screensaver after %.0f s, sleep after %.0f s", saver_sec, sleep_sec);

    g_last_input = mono_now();
    double next = g_last_input + saver_sec, release_by = 0, request_by = 0;
    int request = -1;
    while (!g_stop) {
        double now = mono_now(), wake = next;
        if ((g_grabbed || request >= 0) && now + 0.05 < wake)
            wake = now + 0.05;
        if (poll_input(ifd, -1, wake - now) > 0) {
            g_last_input = mono_now();
            next = g_last_input + saver_sec;
        }
        now = mono_now();
        if (g_grabbed && (now >= release_by || !anything_held()))
            grab(0);

        int saver = take_request();
        if (saver >= 0) {
            request = saver;
            request_by = now + RELEASE_MAX_SEC;
        }
        /* The button that asked for the preview is still down: its release must
         * reach the program and must not end the saver. */
        if (request >= 0 && now < request_by && anything_held())
            continue;
        saver = request;
        request = -1;
        if (saver >= 0)
            g_last_input = now;  /* sleep counts from the preview */
        else if (now < next)
            continue;
        else if (anything_held() && now - g_last_input < HELD_MAX_SEC) {
            next = now + 2;
            continue;
        } else if (read_pid("saver-inhibit")) {
            next = now + RETRY_SEC;
            continue;
        } else
            saver = pick_configured();

        if (run_saver(ifd, saver, sleep_sec) == 0) {
            g_last_input = mono_now();
            next = g_last_input + saver_sec;
            release_by = g_last_input + RELEASE_MAX_SEC;
        } else {
            next = mono_now() + RETRY_SEC;
        }
    }
    grab(0);
    log_info("stopping");
    return 0;
}
