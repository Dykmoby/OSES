#define _GNU_SOURCE
#include "util.h"

#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

void logmsg(int prio, const char *fmt, ...)
{
    static int journal = -1;
    char line[1024];
    int off = 0;
    if (journal < 0)
        journal = getenv("JOURNAL_STREAM") != NULL;
    if (journal)
        off = snprintf(line, sizeof line, "<%d>", prio);
    va_list ap;
    va_start(ap, fmt);
    int n = vsnprintf(line + off, sizeof line - off - 1, fmt, ap);
    va_end(ap);
    if (n < 0)
        return;
    size_t len = strlen(line);
    line[len++] = '\n';
    ssize_t w = write(STDERR_FILENO, line, len);
    (void)w;
}

static const char *env_or(const char *name, const char *def)
{
    const char *v = getenv(name);
    return (v && *v) ? v : def;
}

const char *oses_data_dir(void) { return env_or("OSES_DATA_DIR", "/data"); }
const char *oses_run_dir(void) { return env_or("OSES_RUN_DIR", "/run/oses"); }

int fmt_path(char *out, size_t n, const char *fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    int r = vsnprintf(out, n, fmt, ap);
    va_end(ap);
    if (r < 0 || (size_t)r >= n) {
        if (n)
            out[0] = 0;
        errno = ENAMETOOLONG;
        return -1;
    }
    return 0;
}

ssize_t read_small_file(const char *path, char *buf, size_t n)
{
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd < 0)
        return -1;
    size_t len = 0;
    while (len + 1 < n) {
        ssize_t r = read(fd, buf + len, n - 1 - len);
        if (r < 0) {
            if (errno == EINTR)
                continue;
            close(fd);
            return -1;
        }
        if (r == 0)
            break;
        len += (size_t)r;
    }
    close(fd);
    buf[len] = 0;
    return (ssize_t)len;
}

int fsync_parent_dir(const char *path)
{
    char dir[PATH_MAX];
    if (fmt_path(dir, sizeof dir, "%s", path) < 0)
        return -1;
    char *slash = strrchr(dir, '/');
    if (!slash)
        strcpy(dir, ".");
    else if (slash == dir)
        dir[1] = 0;
    else
        *slash = 0;
    int fd = open(dir, O_RDONLY | O_DIRECTORY | O_CLOEXEC);
    if (fd < 0)
        return -1;
    int r = fsync(fd);
    close(fd);
    return r;
}

int write_file_atomic(const char *path, const char *data, size_t len, int durable)
{
    char tmp[PATH_MAX];
    if (fmt_path(tmp, sizeof tmp, "%s.tmp", path) < 0)
        return -1;
    int fd = open(tmp, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0644);
    if (fd < 0)
        return -1;
    size_t off = 0;
    while (off < len) {
        ssize_t w = write(fd, data + off, len - off);
        if (w < 0) {
            if (errno == EINTR)
                continue;
            goto fail;
        }
        off += (size_t)w;
    }
    if (durable && fsync(fd) < 0)
        goto fail;
    if (close(fd) < 0) {
        fd = -1;
        goto fail;
    }
    fd = -1;
    if (rename(tmp, path) < 0)
        goto fail;
    if (durable)
        fsync_parent_dir(path);
    return 0;
fail:;
    int e = errno;
    if (fd >= 0)
        close(fd);
    unlink(tmp);
    errno = e;
    return -1;
}

int mkdir_p(const char *path, mode_t mode)
{
    char p[PATH_MAX];
    if (fmt_path(p, sizeof p, "%s", path) < 0)
        return -1;
    for (char *s = p + 1; *s; s++) {
        if (*s != '/')
            continue;
        *s = 0;
        if (mkdir(p, mode) < 0 && errno != EEXIST)
            return -1;
        *s = '/';
    }
    if (mkdir(p, mode) < 0 && errno != EEXIST)
        return -1;
    return 0;
}

void iso_local_time(char *buf, size_t n, time_t t)
{
    struct tm tm;
    localtime_r(&t, &tm);
    char tmp[40];
    size_t len = strftime(tmp, sizeof tmp, "%Y-%m-%dT%H:%M:%S%z", &tm);
    /* "+0700" -> "+07:00" */
    if (len >= 5 && (tmp[len - 5] == '+' || tmp[len - 5] == '-')) {
        tmp[len + 1] = 0;
        tmp[len] = tmp[len - 1];
        tmp[len - 1] = tmp[len - 2];
        tmp[len - 2] = ':';
    }
    snprintf(buf, n, "%s", tmp);
}

double mono_now(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (double)ts.tv_sec + ts.tv_nsec / 1e9;
}

/* Length of a valid UTF-8 sequence at s, or 0 if invalid. */
static int utf8_len(const unsigned char *s)
{
    unsigned c = s[0];
    int n;
    unsigned min;
    if (c < 0x80)
        return 1;
    if (c >= 0xC2 && c <= 0xDF) { n = 2; min = 0x80; }
    else if (c >= 0xE0 && c <= 0xEF) { n = 3; min = 0x800; }
    else if (c >= 0xF0 && c <= 0xF4) { n = 4; min = 0x10000; }
    else return 0;
    unsigned cp = c & (0x7F >> n);
    for (int i = 1; i < n; i++) {
        if ((s[i] & 0xC0) != 0x80)
            return 0;
        cp = (cp << 6) | (s[i] & 0x3F);
    }
    if (cp < min || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF))
        return 0;
    return n;
}

int json_escape(char *buf, size_t n, const char *str)
{
    size_t len = strlen(buf);
    const unsigned char *s = (const unsigned char *)str;
    while (*s) {
        char tmp[8];
        const char *out = tmp;
        size_t olen;
        int u = utf8_len(s);
        if (u == 0) {
            out = "\\ufffd";
            olen = 6;
            s++;
        } else if (u > 1) {
            out = (const char *)s;
            olen = (size_t)u;
            s += u;
        } else {
            unsigned char c = *s++;
            if (c == '"' || c == '\\') {
                tmp[0] = '\\'; tmp[1] = (char)c; olen = 2;
            } else if (c == '\n') {
                out = "\\n"; olen = 2;
            } else if (c < 0x20 || c == 0x7F) {
                snprintf(tmp, sizeof tmp, "\\u%04x", c); olen = 6;
            } else {
                tmp[0] = (char)c; olen = 1;
            }
        }
        if (len + olen + 1 > n)
            return -1;
        memcpy(buf + len, out, olen);
        len += olen;
    }
    buf[len] = 0;
    return 0;
}
