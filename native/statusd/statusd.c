/*
 * oses-statusd: the OSES status daemon.
 *
 *  - Serves a line protocol on $OSES_RUN_DIR/status.sock: "status\n" ->
 *    one line of JSON (time, time zone, Wi-Fi, battery).
 *  - Probes a MAX17048 fuel gauge at 0x36 on /dev/i2c-1 once at start; if it
 *    answers, polls it every 60 s and powers off below 3 % (two reads in a row).
 *  - Watches every evdev device that has BTN_START and BTN_SELECT (no grab).
 *    Both held for 1.5 s while $OSES_RUN_DIR/game.pid names a live process ->
 *    writes $OSES_RUN_DIR/home and sends SIGTERM to the game's process group.
 *    The supervisor sends SIGKILL if the game is still alive 5 s later.
 *
 * Wi-Fi is read from the kernel only (sysfs, /proc/net/wireless and the
 * SIOCGIWESSID ioctl): no fork of nmcli, no D-Bus, no scans. The values are
 * cached for 10 s and refreshed only when a client asks, so an idle daemon
 * does not wake up for Wi-Fi at all.
 *
 * Single-threaded, poll() based, no dependencies beyond libc.
 */
#define _GNU_SOURCE
#include "../common/util.h"

#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <linux/i2c-dev.h>
#include <linux/i2c.h>
#include <linux/input.h>
#include <net/if.h>          /* before linux/wireless.h (libc-compat) */
#include <linux/wireless.h>
#include <poll.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/inotify.h>
#include <sys/ioctl.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <unistd.h>

#define MAX_CLIENTS     16
#define MAX_PADS        16
#define MAX_REJECTED    32
#define CLIENT_BUF      256
#define WIFI_MAX_AGE    10.0   /* seconds a Wi-Fi reading is reused */
#define HOUSEKEEP_EVERY 60.0   /* battery poll and input rescan */
#define HOME_HOLD       1.5    /* seconds Start+Select must be held */
#define LOW_BATTERY     3      /* percent */
#define I2C_BUS         "/dev/i2c-1"
#define MAX17048_ADDR   0x36
#define INPUT_DIR       "/dev/input"

#define BITS_PER_LONG   (sizeof(long) * 8)
#define NLONGS(x)       (((x) + BITS_PER_LONG - 1) / BITS_PER_LONG)
#define TEST_BIT(b, a)  (((a)[(b) / BITS_PER_LONG] >> ((b) % BITS_PER_LONG)) & 1UL)

static volatile sig_atomic_t g_stop;
static char g_sock_path[PATH_MAX];
static char g_pid_path[PATH_MAX];
static char g_home_path[PATH_MAX];

/* ---------------------------------------------------------------- clients */

struct client {
    int fd;
    size_t len;
    char buf[CLIENT_BUF];
};
static struct client g_clients[MAX_CLIENTS];
static int g_nclients;

/* ---------------------------------------------------------------- gamepads */

struct pad {
    int fd;
    dev_t rdev;
    char node[16];          /* "event3" */
    int start, select;
    double both_since;      /* monotonic time both went down, 0 = not both */
    int fired;              /* already triggered for this hold */
};
static struct pad g_pads[MAX_PADS];
static int g_npads;

/* Event nodes that are not gamepads, so rescans do not reopen them. */
struct rejected {
    char node[16];
    dev_t rdev;
};
static struct rejected g_rejected[MAX_REJECTED];
static int g_nrejected;

/* ---------------------------------------------------------------- Wi-Fi */

struct wifi {
    double at;              /* monotonic time of the reading, 0 = never */
    const char *state;      /* connected | disconnected | unavailable */
    char ssid[IW_ESSID_MAX_SIZE + 1];
    int signal;             /* percent, -1 = unknown */
};
static struct wifi g_wifi;

/* ---------------------------------------------------------------- battery */

static int g_i2c_fd = -1;   /* open only if the gauge answered the probe */
static int g_battery = -1;  /* last percent, -1 = no gauge or read failed */
static int g_low_count;
static int g_poweroff_sent;

/* ---------------------------------------------------------------- time zone */

static char g_tz_name[128];   /* "Asia/Novosibirsk", "" if unknown */
static char g_tz_target[PATH_MAX];

static void on_signal(int sig)
{
    (void)sig;
    g_stop = 1;
}

/* glibc reads /etc/localtime once and does not notice a later change made by
 * timedatectl. Follow the symlink ourselves and point TZ at the new file,
 * which makes tzset() load it. */
static void refresh_tz(void)
{
    char target[PATH_MAX];
    ssize_t n = readlink("/etc/localtime", target, sizeof target - 1);
    if (n <= 0) {
        if (g_tz_target[0]) {
            g_tz_target[0] = 0;
            g_tz_name[0] = 0;
            unsetenv("TZ");
            tzset();
        }
        return;
    }
    target[n] = 0;
    if (strcmp(target, g_tz_target) == 0)
        return;
    snprintf(g_tz_target, sizeof g_tz_target, "%s", target);
    const char *z = strstr(target, "zoneinfo/");
    snprintf(g_tz_name, sizeof g_tz_name, "%s", z ? z + 9 : "");
    char tz[PATH_MAX + 8];
    if (fmt_path(tz, sizeof tz, target[0] == '/' ? ":%s" : ":/etc/%s", target) < 0)
        return;
    setenv("TZ", tz, 1);
    tzset();
}

/* NetworkManager's mapping of dBm to percent (wifi-utils-nl80211.c), so the
 * value matches what nmcli shows in the Wi-Fi list. */
static int dbm_to_percent(int dbm)
{
    const int floor_dbm = -90, max_dbm = -20;
    if (dbm < floor_dbm) dbm = floor_dbm;
    if (dbm > max_dbm) dbm = max_dbm;
    return 100 - 70 * (max_dbm - dbm) / (max_dbm - floor_dbm);
}

#define MAX_WIFI_IFACES 8

static int cmp_name(const void *a, const void *b)
{
    return strcmp((const char *)a, (const char *)b);
}

/* Interfaces with a phy80211 entry in sysfs (no p2p-*), sorted by name.
 * Returns how many were found. */
static int list_wifi_ifaces(char names[][IFNAMSIZ + 1], int max)
{
    DIR *d = opendir("/sys/class/net");
    if (!d)
        return 0;
    struct dirent *e;
    int n = 0;
    while (n < max && (e = readdir(d))) {
        if (e->d_name[0] == '.' || strncmp(e->d_name, "p2p-", 4) == 0 || strlen(e->d_name) >= IFNAMSIZ)
            continue;
        char p[PATH_MAX];
        struct stat st;
        if (fmt_path(p, sizeof p, "/sys/class/net/%s/phy80211", e->d_name) == 0 && stat(p, &st) == 0)
            memcpy(names[n++], e->d_name, strlen(e->d_name) + 1);
    }
    closedir(d);
    qsort(names, (size_t)n, sizeof names[0], cmp_name);
    return n;
}

static int rfkill_blocked(const char *iface)
{
    char p[PATH_MAX];
    if (fmt_path(p, sizeof p, "/sys/class/net/%s/phy80211", iface) < 0)
        return 0;
    DIR *d = opendir(p);
    if (!d)
        return 0;
    struct dirent *e;
    int blocked = 0;
    while ((e = readdir(d))) {
        if (strncmp(e->d_name, "rfkill", 6) != 0)
            continue;
        const char *files[] = { "soft", "hard" };
        for (int i = 0; i < 2; i++) {
            char f[PATH_MAX], v[8];
            if (fmt_path(f, sizeof f, "%s/%s/%s", p, e->d_name, files[i]) == 0 &&
                read_small_file(f, v, sizeof v) > 0 && v[0] == '1')
                blocked = 1;
        }
    }
    closedir(d);
    return blocked;
}

/* Signal level in dBm from /proc/net/wireless, or 1 if not found. */
static int read_proc_wireless(const char *iface)
{
    char buf[1024];
    if (read_small_file("/proc/net/wireless", buf, sizeof buf) < 0)
        return 1;
    size_t il = strlen(iface);
    for (char *line = buf; line && *line; line = strchr(line, '\n') ? strchr(line, '\n') + 1 : NULL) {
        char *p = line;
        while (*p == ' ')
            p++;
        if (strncmp(p, iface, il) != 0 || p[il] != ':')
            continue;
        /* "wlan0: 0000   58.  -52.  -256 ..." : status, link, level */
        int status;
        float link, level;
        if (sscanf(p + il + 1, " %x %f %f", &status, &link, &level) == 3)
            return (int)level;
        return 1;
    }
    return 1;
}

/* SSID of iface if it is up and associated as a station (not an access
 * point), else "". */
static void station_ssid(const char *iface, char *essid)
{
    essid[0] = 0;
    char p[PATH_MAX], oper[32] = "";
    if (fmt_path(p, sizeof p, "/sys/class/net/%s/operstate", iface) == 0)
        read_small_file(p, oper, sizeof oper);
    if (strncmp(oper, "up", 2) != 0)
        return;
    int s = socket(AF_INET, SOCK_DGRAM | SOCK_CLOEXEC, 0);
    if (s < 0)
        return;
    struct iwreq wrq;
    memset(&wrq, 0, sizeof wrq);
    memcpy(wrq.ifr_name, iface, strlen(iface));  /* < IFNAMSIZ, zero-filled */
    if (ioctl(s, SIOCGIWMODE, &wrq) == 0 && wrq.u.mode != IW_MODE_INFRA) {
        close(s);
        return;  /* AP, ad-hoc, monitor: not "connected to Wi-Fi" */
    }
    memset(&wrq, 0, sizeof wrq);
    memcpy(wrq.ifr_name, iface, strlen(iface));
    wrq.u.essid.pointer = essid;
    wrq.u.essid.length = IW_ESSID_MAX_SIZE;
    if (ioctl(s, SIOCGIWESSID, &wrq) == 0 && wrq.u.essid.length <= IW_ESSID_MAX_SIZE)
        essid[wrq.u.essid.length] = 0;
    else
        essid[0] = 0;
    close(s);
}

/* Checks every Wi-Fi interface: the first station that is connected wins
 * (a USB adapter or a virtual radio next to wlan0 must not hide it). */
static void refresh_wifi(void)
{
    double now = mono_now();
    if (g_wifi.at > 0 && now - g_wifi.at < WIFI_MAX_AGE)
        return;
    g_wifi.at = now;
    g_wifi.ssid[0] = 0;
    g_wifi.signal = -1;

    char names[MAX_WIFI_IFACES][IFNAMSIZ + 1];
    int n = list_wifi_ifaces(names, MAX_WIFI_IFACES);
    int usable = 0;
    for (int i = 0; i < n; i++) {
        if (rfkill_blocked(names[i]))
            continue;
        usable = 1;
        char essid[IW_ESSID_MAX_SIZE + 1];
        station_ssid(names[i], essid);
        if (essid[0] == 0)
            continue;
        g_wifi.state = "connected";
        memcpy(g_wifi.ssid, essid, sizeof essid);
        int dbm = read_proc_wireless(names[i]);
        if (dbm <= 0)
            g_wifi.signal = dbm_to_percent(dbm);
        return;
    }
    g_wifi.state = usable ? "disconnected" : "unavailable";
}

/* ---------------------------------------------------------------- battery */

static int max17048_read(int fd, unsigned char reg, unsigned *value)
{
    unsigned char out = reg, in[2];
    struct i2c_msg msgs[2] = {
        { .addr = MAX17048_ADDR, .flags = 0, .len = 1, .buf = &out },
        { .addr = MAX17048_ADDR, .flags = I2C_M_RD, .len = 2, .buf = in },
    };
    struct i2c_rdwr_ioctl_data data = { .msgs = msgs, .nmsgs = 2 };
    if (ioctl(fd, I2C_RDWR, &data) < 0)
        return -1;
    *value = ((unsigned)in[0] << 8) | in[1];
    return 0;
}

static void probe_battery(void)
{
    int fd = open(I2C_BUS, O_RDWR | O_CLOEXEC);
    if (fd < 0) {
        log_info("battery: %s: %s, no gauge", I2C_BUS, strerror(errno));
        return;
    }
    unsigned version;
    /* VERSION register (0x08) of MAX17048/49 reads 0x001x. */
    if (max17048_read(fd, 0x08, &version) < 0 || (version & 0xFFF0) != 0x0010) {
        log_info("battery: no MAX17048 at 0x%02x on %s", MAX17048_ADDR, I2C_BUS);
        close(fd);
        return;
    }
    log_info("battery: MAX17048 found (version 0x%04x)", version);
    g_i2c_fd = fd;
}

static void poweroff(void)
{
    if (g_poweroff_sent)
        return;
    g_poweroff_sent = 1;
    log_err("battery: below %d %% twice in a row, powering off", LOW_BATTERY);
    pid_t pid = fork();
    if (pid == 0) {
        signal(SIGCHLD, SIG_DFL);   /* SIG_IGN would survive exec and break sudo */
        execl("/usr/bin/sudo", "sudo", "-n", "/usr/bin/systemctl", "poweroff", (char *)NULL);
        _exit(127);
    }
    if (pid < 0)
        log_err("battery: fork: %s", strerror(errno));
}

static void poll_battery(void)
{
    if (g_i2c_fd < 0)
        return;
    unsigned soc;
    if (max17048_read(g_i2c_fd, 0x04, &soc) < 0) {
        log_warn("battery: read failed: %s", strerror(errno));
        g_battery = -1;
        return;
    }
    int pct = (int)(soc >> 8);  /* high byte = whole percent */
    if (pct > 100)
        pct = 100;
    g_battery = pct;
    if (pct < LOW_BATTERY) {
        if (++g_low_count >= 2)
            poweroff();
    } else {
        g_low_count = 0;
    }
}

/* ---------------------------------------------------------------- status JSON */

static int build_status(char *out, size_t n)
{
    refresh_tz();
    refresh_wifi();
    char t[40];
    iso_local_time(t, sizeof t, time(NULL));

    out[0] = 0;
    char tz[300] = "null";
    if (g_tz_name[0]) {
        strcpy(tz, "\"");
        if (json_escape(tz, sizeof tz - 1, g_tz_name) < 0)
            strcpy(tz, "\"");
        strcat(tz, "\"");
    }
    char wifi[256];
    if (strcmp(g_wifi.state, "connected") == 0) {
        char ssid[200] = "";
        json_escape(ssid, sizeof ssid, g_wifi.ssid);
        char sig[16] = "null";
        if (g_wifi.signal >= 0)
            snprintf(sig, sizeof sig, "%d", g_wifi.signal);
        snprintf(wifi, sizeof wifi, "{\"state\":\"connected\",\"ssid\":\"%s\",\"signal\":%s}", ssid, sig);
    } else {
        snprintf(wifi, sizeof wifi, "{\"state\":\"%s\",\"ssid\":null,\"signal\":null}", g_wifi.state);
    }
    char battery[64] = "null";
    if (g_i2c_fd >= 0 && g_battery >= 0)
        snprintf(battery, sizeof battery, "{\"percent\":%d,\"charging\":null}", g_battery);
    int r = snprintf(out, n, "{\"time\":\"%s\",\"tz\":%s,\"wifi\":%s,\"battery\":%s}\n", t, tz, wifi, battery);
    return (r < 0 || (size_t)r >= n) ? -1 : r;
}

/* ---------------------------------------------------------------- socket */

static int open_socket(void)
{
    int fd = socket(AF_UNIX, SOCK_STREAM | SOCK_NONBLOCK | SOCK_CLOEXEC, 0);
    if (fd < 0)
        return -1;
    struct sockaddr_un a = { .sun_family = AF_UNIX };
    if (strlen(g_sock_path) >= sizeof a.sun_path) {
        errno = ENAMETOOLONG;
        close(fd);
        return -1;
    }
    strcpy(a.sun_path, g_sock_path);
    unlink(g_sock_path);
    mode_t old = umask(0117);   /* socket 0660 */
    int r = bind(fd, (struct sockaddr *)&a, sizeof a);
    umask(old);
    if (r < 0 || listen(fd, 8) < 0) {
        int e = errno;
        close(fd);
        errno = e;
        return -1;
    }
    return fd;
}

static void drop_client(int i)
{
    close(g_clients[i].fd);
    g_clients[i] = g_clients[--g_nclients];
}

static int send_all(int fd, const char *s, size_t len)
{
    ssize_t w = send(fd, s, len, MSG_NOSIGNAL | MSG_DONTWAIT);
    return (w == (ssize_t)len) ? 0 : -1;  /* replies are tiny: partial = slow client */
}

/* Returns -1 if the client must be dropped. */
static int handle_line(struct client *c, char *line)
{
    size_t len = strlen(line);
    while (len && (line[len - 1] == '\r' || line[len - 1] == ' ' || line[len - 1] == '\t'))
        line[--len] = 0;
    while (*line == ' ' || *line == '\t')
        line++;
    if (*line == 0)
        return 0;
    if (strcmp(line, "status") == 0) {
        char out[1024];
        if (build_status(out, sizeof out) < 0)
            return send_all(c->fd, "{\"error\":\"internal\"}\n", 21);
        return send_all(c->fd, out, strlen(out));
    }
    static const char unknown[] = "{\"error\":\"unknown command\"}\n";
    return send_all(c->fd, unknown, sizeof unknown - 1);
}

static void client_readable(int i)
{
    struct client *c = &g_clients[i];
    ssize_t r = read(c->fd, c->buf + c->len, sizeof c->buf - 1 - c->len);
    if (r < 0 && (errno == EAGAIN || errno == EINTR))
        return;
    if (r <= 0) {
        drop_client(i);
        return;
    }
    c->len += (size_t)r;
    c->buf[c->len] = 0;
    char *start = c->buf, *nl;
    while ((nl = memchr(start, '\n', c->len - (size_t)(start - c->buf)))) {
        *nl = 0;
        if (handle_line(c, start) < 0) {
            drop_client(i);
            return;
        }
        start = nl + 1;
    }
    size_t rest = c->len - (size_t)(start - c->buf);
    memmove(c->buf, start, rest);
    c->len = rest;
    if (c->len >= sizeof c->buf - 1) {
        static const char too_long[] = "{\"error\":\"line too long\"}\n";
        send_all(c->fd, too_long, sizeof too_long - 1);
        drop_client(i);
    }
}

static void accept_clients(int lfd)
{
    for (;;) {
        int fd = accept4(lfd, NULL, NULL, SOCK_NONBLOCK | SOCK_CLOEXEC);
        if (fd < 0)
            return;
        if (g_nclients >= MAX_CLIENTS) {
            close(fd);
            continue;
        }
        g_clients[g_nclients++] = (struct client){ .fd = fd };
    }
}

/* ---------------------------------------------------------------- home combo */

static void home_trigger(void)
{
    char buf[32];
    if (read_small_file(g_pid_path, buf, sizeof buf) <= 0) {
        log_info("home: combo held, no game running");
        return;
    }
    char *end;
    long pid = strtol(buf, &end, 10);
    if (pid <= 1 || (*end && *end != '\n')) {
        log_warn("home: bad game.pid \"%s\"", buf);
        return;
    }
    if (kill((pid_t)pid, 0) < 0) {
        log_info("home: game pid %ld is not running (%s)", pid, strerror(errno));
        return;
    }
    char flag[32];
    int n = snprintf(flag, sizeof flag, "%ld\n", pid);
    if (write_file_atomic(g_home_path, flag, (size_t)n, 0) < 0)
        log_warn("home: cannot write %s: %s", g_home_path, strerror(errno));
    if (kill(-(pid_t)pid, SIGTERM) < 0 && kill((pid_t)pid, SIGTERM) < 0) {
        log_warn("home: kill %ld: %s", pid, strerror(errno));
        return;
    }
    log_info("home: SIGTERM sent to game %ld", pid);
}

static void pad_update(struct pad *p, double now)
{
    if (p->start && p->select) {
        if (p->both_since == 0)
            p->both_since = now;
    } else {
        p->both_since = 0;
        p->fired = 0;
    }
}

static void pad_sync_keys(struct pad *p)
{
    unsigned long keys[NLONGS(KEY_CNT)];
    memset(keys, 0, sizeof keys);
    if (ioctl(p->fd, EVIOCGKEY(sizeof keys), keys) >= 0) {
        p->start = TEST_BIT(BTN_START, keys);
        p->select = TEST_BIT(BTN_SELECT, keys);
    }
    pad_update(p, mono_now());
}

static int is_rejected(const char *node, dev_t rdev)
{
    for (int i = 0; i < g_nrejected; i++)
        if (g_rejected[i].rdev == rdev && strcmp(g_rejected[i].node, node) == 0)
            return 1;
    return 0;
}

static void forget_node(const char *node)
{
    for (int i = 0; i < g_nrejected; i++)
        if (strcmp(g_rejected[i].node, node) == 0)
            g_rejected[i--] = g_rejected[--g_nrejected];
}

static void close_pad(int i, const char *why)
{
    log_info("input: %s closed (%s)", g_pads[i].node, why);
    close(g_pads[i].fd);
    g_pads[i] = g_pads[--g_npads];
}

static void try_open_input(const char *node)
{
    if (strncmp(node, "event", 5) != 0 || g_npads >= MAX_PADS)
        return;
    char path[64];
    snprintf(path, sizeof path, INPUT_DIR "/%s", node);
    struct stat st;
    if (stat(path, &st) < 0 || !S_ISCHR(st.st_mode))
        return;
    for (int i = 0; i < g_npads; i++)
        if (g_pads[i].rdev == st.st_rdev)
            return;
    if (is_rejected(node, st.st_rdev))
        return;
    int fd = open(path, O_RDONLY | O_NONBLOCK | O_CLOEXEC);
    if (fd < 0)
        return;  /* EACCES until udev fixes the mode: retried on IN_ATTRIB */
    unsigned long keys[NLONGS(KEY_CNT)];
    memset(keys, 0, sizeof keys);
    if (ioctl(fd, EVIOCGBIT(EV_KEY, sizeof keys), keys) < 0 ||
        !TEST_BIT(BTN_START, keys) || !TEST_BIT(BTN_SELECT, keys)) {
        close(fd);
        if (g_nrejected < MAX_REJECTED) {
            snprintf(g_rejected[g_nrejected].node, sizeof g_rejected[0].node, "%s", node);
            g_rejected[g_nrejected++].rdev = st.st_rdev;
        }
        return;
    }
    char name[128] = "?";
    ioctl(fd, EVIOCGNAME(sizeof name - 1), name);
    struct pad *p = &g_pads[g_npads++];
    *p = (struct pad){ .fd = fd, .rdev = st.st_rdev };
    snprintf(p->node, sizeof p->node, "%s", node);
    pad_sync_keys(p);
    log_info("input: watching %s \"%s\"", node, name);
}

static void rescan_inputs(void)
{
    DIR *d = opendir(INPUT_DIR);
    if (!d)
        return;
    struct dirent *e;
    while ((e = readdir(d)))
        try_open_input(e->d_name);
    closedir(d);
}

static void pad_readable(int i)
{
    struct pad *p = &g_pads[i];
    struct input_event ev[32];
    for (;;) {
        ssize_t r = read(p->fd, ev, sizeof ev);
        if (r < 0) {
            if (errno == EAGAIN || errno == EINTR)
                break;
            close_pad(i, strerror(errno));
            return;
        }
        if (r == 0) {
            close_pad(i, "end of file");
            return;
        }
        size_t n = (size_t)r / sizeof ev[0];
        for (size_t k = 0; k < n; k++) {
            if (ev[k].type == EV_SYN && ev[k].code == SYN_DROPPED) {
                pad_sync_keys(p);
            } else if (ev[k].type == EV_KEY) {
                int down = ev[k].value != 0;
                if (ev[k].code == BTN_START)
                    p->start = down;
                else if (ev[k].code == BTN_SELECT)
                    p->select = down;
            }
        }
    }
    pad_update(p, mono_now());
}

static void inotify_readable(int fd)
{
    char buf[4096] __attribute__((aligned(__alignof__(struct inotify_event))));
    for (;;) {
        ssize_t r = read(fd, buf, sizeof buf);
        if (r <= 0)
            return;
        for (char *p = buf; p < buf + r;) {
            struct inotify_event *e = (struct inotify_event *)p;
            if (e->mask & IN_Q_OVERFLOW) {
                rescan_inputs();
            } else if (e->len) {
                if (e->mask & IN_DELETE)
                    forget_node(e->name);
                else
                    try_open_input(e->name);
            }
            p += sizeof *e + e->len;
        }
    }
}

/* ---------------------------------------------------------------- main */

int main(void)
{
    const char *run = oses_run_dir();
    if (fmt_path(g_sock_path, sizeof g_sock_path, "%s/status.sock", run) < 0 ||
        fmt_path(g_pid_path, sizeof g_pid_path, "%s/game.pid", run) < 0 ||
        fmt_path(g_home_path, sizeof g_home_path, "%s/home", run) < 0) {
        log_err("run dir path too long");
        return 1;
    }
    mkdir_p(run, 0755);

    struct sigaction sa = { .sa_handler = on_signal };
    sigaction(SIGTERM, &sa, NULL);
    sigaction(SIGINT, &sa, NULL);
    signal(SIGPIPE, SIG_IGN);
    signal(SIGCHLD, SIG_IGN);   /* the poweroff child is never waited for */

    int lfd = open_socket();
    if (lfd < 0) {
        log_err("socket %s: %s", g_sock_path, strerror(errno));
        return 1;
    }
    int ifd = inotify_init1(IN_NONBLOCK | IN_CLOEXEC);
    if (ifd < 0 || inotify_add_watch(ifd, INPUT_DIR, IN_CREATE | IN_ATTRIB | IN_DELETE) < 0)
        log_warn("inotify on %s: %s; relying on periodic rescans", INPUT_DIR, strerror(errno));

    refresh_tz();
    probe_battery();
    poll_battery();
    rescan_inputs();
    log_info("listening on %s", g_sock_path);

    double next_housekeep = mono_now() + HOUSEKEEP_EVERY;
    struct pollfd pfd[2 + MAX_PADS + MAX_CLIENTS];
    while (!g_stop) {
        int n = 0;
        pfd[n++] = (struct pollfd){ .fd = lfd, .events = POLLIN };
        pfd[n++] = (struct pollfd){ .fd = ifd, .events = POLLIN };
        int pad0 = n;
        for (int i = 0; i < g_npads; i++)
            pfd[n++] = (struct pollfd){ .fd = g_pads[i].fd, .events = POLLIN };
        int cl0 = n;
        for (int i = 0; i < g_nclients; i++)
            pfd[n++] = (struct pollfd){ .fd = g_clients[i].fd, .events = POLLIN };
        int npads = g_npads, ncl = g_nclients;

        double now = mono_now();
        double wake = next_housekeep;
        for (int i = 0; i < g_npads; i++)
            if (g_pads[i].both_since > 0 && !g_pads[i].fired && g_pads[i].both_since + HOME_HOLD < wake)
                wake = g_pads[i].both_since + HOME_HOLD;
        int timeout = wake <= now ? 0 : (int)((wake - now) * 1000) + 1;

        int r = poll(pfd, (nfds_t)n, timeout);
        if (r < 0 && errno != EINTR) {
            log_err("poll: %s", strerror(errno));
            break;
        }
        if (r > 0) {
            if (pfd[0].revents & POLLIN)
                accept_clients(lfd);
            if (pfd[1].revents & POLLIN)
                inotify_readable(ifd);
            /* Walk backwards: drop_client/close_pad move the last entry into i. */
            for (int i = ncl - 1; i >= 0; i--)
                if (pfd[cl0 + i].revents && i < g_nclients && g_clients[i].fd == pfd[cl0 + i].fd)
                    client_readable(i);
            for (int i = npads - 1; i >= 0; i--) {
                if (!pfd[pad0 + i].revents || i >= g_npads || g_pads[i].fd != pfd[pad0 + i].fd)
                    continue;
                if (pfd[pad0 + i].revents & (POLLERR | POLLHUP | POLLNVAL))
                    close_pad(i, "device gone");
                else
                    pad_readable(i);
            }
        }

        now = mono_now();
        for (int i = 0; i < g_npads; i++) {
            struct pad *p = &g_pads[i];
            if (p->both_since > 0 && !p->fired && now - p->both_since >= HOME_HOLD) {
                p->fired = 1;
                log_info("home: Start+Select held on %s", p->node);
                home_trigger();
            }
        }
        if (now >= next_housekeep) {
            next_housekeep = now + HOUSEKEEP_EVERY;
            poll_battery();
            rescan_inputs();
        }
    }

    log_info("stopping");
    unlink(g_sock_path);
    return 0;
}
