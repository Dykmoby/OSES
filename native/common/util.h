/* Small helpers shared by oses-statusd and oses-supervisor. */
#ifndef OSES_UTIL_H
#define OSES_UTIL_H

#include <stddef.h>
#include <sys/types.h>
#include <time.h>

#define LOG_ERR_P  3
#define LOG_WARN_P 4
#define LOG_INFO_P 6

/* Messages go to stderr. Under systemd (JOURNAL_STREAM set) they carry a
 * "<N>" priority prefix that the journal understands. */
void logmsg(int prio, const char *fmt, ...) __attribute__((format(printf, 2, 3)));
#define log_err(...)  logmsg(LOG_ERR_P, __VA_ARGS__)
#define log_warn(...) logmsg(LOG_WARN_P, __VA_ARGS__)
#define log_info(...) logmsg(LOG_INFO_P, __VA_ARGS__)

/* $OSES_DATA_DIR (default /data) and $OSES_RUN_DIR (default /run/oses). */
const char *oses_data_dir(void);
const char *oses_run_dir(void);

/* snprintf that fails (-1) instead of truncating. */
int fmt_path(char *out, size_t n, const char *fmt, ...) __attribute__((format(printf, 3, 4)));

/* Reads a whole small file into buf (NUL-terminated). Returns length or -1. */
ssize_t read_small_file(const char *path, char *buf, size_t n);

/* Atomic replace: <path>.tmp -> write -> (fsync) -> rename -> (fsync dir). */
int write_file_atomic(const char *path, const char *data, size_t len, int durable);

/* fsync the directory that contains path. */
int fsync_parent_dir(const char *path);

/* mkdir -p, mode for created directories. */
int mkdir_p(const char *path, mode_t mode);

/* Local time as ISO 8601 with a colon in the offset: 2026-12-17T17:53:00+07:00 */
void iso_local_time(char *buf, size_t n, time_t t);

/* CLOCK_MONOTONIC in seconds. */
double mono_now(void);

/* Appends s to buf (JSON string body, without quotes), escaping as needed.
 * Invalid UTF-8 bytes become U+FFFD. Returns 0, or -1 if buf is too small. */
int json_escape(char *buf, size_t n, const char *s);

#endif
