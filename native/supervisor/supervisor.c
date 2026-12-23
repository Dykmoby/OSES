/*
 * oses-supervisor: runs the OSES shell, then the game the shell picked, then
 * the shell again. Exactly one of them owns the screen at any time.
 *
 * Shell exit codes:
 *   0  -> if $RUN/launch exists, run that game, then the shell again;
 *         otherwise just restart the shell
 *   10 -> exit with 10 (systemd restarts the supervisor and oses-statusd,
 *         used after a system OTA update)
 *   11 -> poweroff already requested by the shell: wait for systemd to stop us
 *   other / killed -> restart the shell after a pause (1, 2, 5, 10, 30 s)
 *
 * Games run in their own session (setsid), so the whole process group can be
 * signalled. "Home" comes from oses-statusd: it writes $RUN/home (the game's
 * pid) and sends SIGTERM to the group; 5 s later we send SIGKILL if the game
 * is still alive. SIGTERM to the supervisor stops the game (or the shell) the
 * same way and exits 0.
 *
 * Rollback of a package (system or game) with a "pending" marker:
 *   system: the shell crashes 3 times in a row within 20 s of starting ->
 *           current := previous, remove pending and previous, log, exit 10.
 *           Confirmed (pending removed) once the shell has run 20 s.
 *   game:   exits non-zero, not by "home", within 20 s -> same switch, plus
 *           game.json is restored from the old version. Confirmed when the
 *           game has run 60 s or exited with 0.
 *
 * Paths: $OSES_DATA_DIR (default /data), $OSES_RUN_DIR (default /run/oses).
 */
#define _GNU_SOURCE
#include "../common/json.h"
#include "../common/util.h"

#include <ctype.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <linux/kd.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/prctl.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <termios.h>
#include <unistd.h>

#define EXIT_RESTART_SYSTEM 10
#define EXIT_POWEROFF       11
#define EARLY_SEC           20.0   /* crash within this -> counts for rollback */
#define SHELL_CONFIRM_SEC   20.0
#define GAME_CONFIRM_SEC    60.0
#define KILL_GRACE_SEC      5.0
#define SHELL_CRASH_LIMIT   3
#define POWEROFF_WAIT_SEC   60.0
#define TICK_SEC            0.2

static const double BACKOFF[] = { 1, 2, 5, 10, 30 };
#define NBACKOFF (sizeof BACKOFF / sizeof BACKOFF[0])

static const char *g_data, *g_run;
static char g_sock[PATH_MAX], g_launch[PATH_MAX], g_pidfile[PATH_MAX],
            g_home[PATH_MAX], g_lastexit[PATH_MAX], g_sysdir[PATH_MAX], g_shellpid[PATH_MAX];
static sigset_t g_sigs;
static int g_stop;          /* signal number that asked us to stop, 0 = none */

/* ---------------------------------------------------------------- tty */

/* Only if stdin is a virtual terminal: the shipped unit gives us tty1
 * (TTYPath=/dev/tty1, StandardInput=tty-force, Conflicts=getty@tty1). The VT
 * is cleared and put into graphics mode, so the text console (login prompt)
 * never shows between the shell and a game: when the DRM client exits, the
 * kernel shows the fbdev console buffer, which stays the cleared screen.
 * ISIG/ECHO go off so a keyboard cannot SIGINT us or echo on the screen.
 * Under ssh or in tests stdin is not a VT and this does nothing. Children get
 * /dev/null as stdin (see spawn). */
static int g_vt;
static struct termios g_vt_saved;

static void vt_setup(void)
{
    int mode;
    if (!isatty(STDIN_FILENO) || ioctl(STDIN_FILENO, KDGETMODE, &mode) < 0)
        return;  /* not a virtual terminal (ssh, tests): leave it alone */
    if (tcgetattr(STDIN_FILENO, &g_vt_saved) == 0) {
        struct termios t = g_vt_saved;
        t.c_lflag &= ~(ISIG | ICANON | ECHO | IEXTEN);
        tcsetattr(STDIN_FILENO, TCSANOW, &t);
    }
    static const char clear[] = "\033[2J\033[H\033[?25l";
    ssize_t w = write(STDIN_FILENO, clear, sizeof clear - 1);
    (void)w;
    if (ioctl(STDIN_FILENO, KDSETMODE, KD_GRAPHICS) < 0)
        log_warn("tty: KDSETMODE KD_GRAPHICS: %s", strerror(errno));
    g_vt = 1;
}

static void vt_restore(void)
{
    if (!g_vt)
        return;
    ioctl(STDIN_FILENO, KDSETMODE, KD_TEXT);
    tcsetattr(STDIN_FILENO, TCSANOW, &g_vt_saved);
    static const char show[] = "\033[?25h";
    ssize_t w = write(STDIN_FILENO, show, sizeof show - 1);
    (void)w;
    g_vt = 0;
}

static void finish(int code)
{
    unlink(g_pidfile);
    unlink(g_shellpid);
    unlink(g_home);
    vt_restore();
    log_info("exiting with %d", code);
    exit(code);
}

/* ---------------------------------------------------------------- signals, children */

/* Waits up to `sec` for a signal. Records stop requests. */
static void wait_signal(double sec)
{
    if (sec < 0)
        sec = 0;
    struct timespec ts = { .tv_sec = (time_t)sec, .tv_nsec = (long)((sec - (time_t)sec) * 1e9) };
    siginfo_t si;
    int s = sigtimedwait(&g_sigs, &si, &ts);
    if (s == SIGTERM || s == SIGINT || s == SIGHUP) {
        if (!g_stop)
            log_info("got %s, stopping", strsignal(s));
        g_stop = s;
    }
}

/* Sleeps `sec` unless a stop is requested. */
static void pause_for(double sec)
{
    double end = mono_now() + sec;
    while (!g_stop) {
        double left = end - mono_now();
        if (left <= 0)
            break;
        wait_signal(left);
    }
}

struct child {
    pid_t pid;
    int done;
    int status;
    double started;
};

/* Reaps every exited child: ours and orphans re-parented to us (subreaper). */
static void reap(struct child *c)
{
    int st;
    pid_t p;
    while ((p = waitpid(-1, &st, WNOHANG)) > 0)
        if (c && p == c->pid) {
            c->done = 1;
            c->status = st;
        }
}

static void signal_group(pid_t pgid, int sig)
{
    if (kill(-pgid, sig) < 0 && errno == ESRCH)
        kill(pgid, sig);  /* not a group leader yet (setsid race) */
    if (sig == SIGTERM)
        kill(-pgid, SIGCONT);  /* oses-idle may have it frozen under a screensaver */
}

/* Publishes the pid of the program that owns the screen (for oses-statusd and oses-idle). */
static void write_pid_file(const char *path, pid_t pid)
{
    char buf[32];
    int n = snprintf(buf, sizeof buf, "%d\n", (int)pid);
    if (write_file_atomic(path, buf, (size_t)n, 0) < 0)
        log_err("%s: %s", path, strerror(errno));
}

/* After the main process of a group exited, other members may still run and
 * hold the screen. Terminate them the same way: SIGTERM, 5 s, SIGKILL. */
static void drain_group(pid_t pgid)
{
    if (kill(-pgid, 0) < 0)
        return;
    log_info("process group %d still has members, sending SIGTERM", (int)pgid);
    kill(-pgid, SIGTERM);
    double deadline = mono_now() + KILL_GRACE_SEC;
    int killed = 0;
    while (kill(-pgid, 0) == 0) {
        reap(NULL);
        if (kill(-pgid, 0) < 0)
            break;
        if (!killed && mono_now() >= deadline) {
            log_warn("process group %d still alive after %.0f s, SIGKILL", (int)pgid, KILL_GRACE_SEC);
            kill(-pgid, SIGKILL);
            killed = 1;
        }
        wait_signal(TICK_SEC);
    }
}

/* Starts path in a new session with the extra environment (NAME=VALUE list). */
static pid_t spawn(const char *path, const char *cwd, char *const env[])
{
    pid_t pid = fork();
    if (pid < 0) {
        log_err("fork: %s", strerror(errno));
        return -1;
    }
    if (pid > 0)
        return pid;
    setsid();
    /* Not our tty: the shell and games need no stdin, and a game must not
     * read the keyboard through tty1 or change its modes. */
    int devnull = open("/dev/null", O_RDONLY | O_CLOEXEC);
    if (devnull >= 0 && devnull != STDIN_FILENO) {
        dup2(devnull, STDIN_FILENO);
        close(devnull);
    }
    sigset_t none;
    sigemptyset(&none);
    sigprocmask(SIG_SETMASK, &none, NULL);
    for (int i = 0; env[i]; i++)
        putenv(env[i]);
    if (cwd && chdir(cwd) < 0) {
        log_err("chdir %s: %s", cwd, strerror(errno));
        _exit(127);
    }
    execl(path, path, (char *)NULL);
    log_err("exec %s: %s", path, strerror(errno));
    _exit(127);
}

static int exists(const char *path)
{
    struct stat st;
    return lstat(path, &st) == 0;
}

static void describe_status(char *buf, size_t n, int st)
{
    if (WIFEXITED(st))
        snprintf(buf, n, "exit code %d", WEXITSTATUS(st));
    else if (WIFSIGNALED(st))
        snprintf(buf, n, "signal %d (%s)", WTERMSIG(st), strsignal(WTERMSIG(st)));
    else
        snprintf(buf, n, "status 0x%x", st);
}

/* ---------------------------------------------------------------- packages */

static void rollback_log(const char *line)
{
    char path[PATH_MAX], t[40], buf[PATH_MAX * 3];
    if (fmt_path(path, sizeof path, "%s/rollback.log", g_sysdir) < 0)
        return;
    mkdir_p(g_sysdir, 0755);
    iso_local_time(t, sizeof t, time(NULL));
    int n = snprintf(buf, sizeof buf, "%s %s\n", t, line);
    if (n < 0)
        return;
    if ((size_t)n >= sizeof buf)
        n = sizeof buf - 1;
    int fd = open(path, O_WRONLY | O_CREAT | O_APPEND | O_CLOEXEC, 0644);
    if (fd < 0) {
        log_err("rollback.log: %s", strerror(errno));
        return;
    }
    ssize_t w = write(fd, buf, (size_t)n);
    (void)w;
    fsync(fd);
    close(fd);
}

/* Removes the package's pending marker: the update is confirmed. */
static void confirm(const char *dir, const char *what)
{
    char p[PATH_MAX];
    if (fmt_path(p, sizeof p, "%s/pending", dir) < 0 || unlink(p) < 0)
        return;
    fsync_parent_dir(p);
    log_info("%s: update confirmed (pending removed)", what);
}

static int copy_file_atomic(const char *from, const char *to)
{
    char buf[65536];
    ssize_t n = read_small_file(from, buf, sizeof buf);
    if (n < 0)
        return -1;
    return write_file_atomic(to, buf, (size_t)n, 1);
}

/* current := previous for the package in dir. With game != 0 also restores
 * dir/game.json from the restored version. Returns 0 if switched. */
static int rollback(const char *dir, const char *what, int game, const char *reason)
{
    char cur[PATH_MAX], prev[PATH_MAX], tmp[PATH_MAX], pending[PATH_MAX],
         from[PATH_MAX] = "?", to[PATH_MAX], line[PATH_MAX * 2 + 256];
    if (fmt_path(cur, sizeof cur, "%s/current", dir) < 0 ||
        fmt_path(prev, sizeof prev, "%s/previous", dir) < 0 ||
        fmt_path(tmp, sizeof tmp, "%s/current.rollback", dir) < 0 ||
        fmt_path(pending, sizeof pending, "%s/pending", dir) < 0)
        return -1;
    ssize_t n = readlink(cur, from, sizeof from - 1);
    from[n > 0 ? n : 1] = 0;
    n = readlink(prev, to, sizeof to - 1);
    struct stat st;
    if (n <= 0 || stat(prev, &st) < 0 || !S_ISDIR(st.st_mode)) {
        snprintf(line, sizeof line, "%s: %s; cannot roll back: no usable previous version", what, reason);
        log_err("%s", line);
        rollback_log(line);
        unlink(pending);  /* do not try again on every start */
        fsync_parent_dir(pending);
        return -1;
    }
    to[n] = 0;
    unlink(tmp);
    if (symlink(to, tmp) < 0 || rename(tmp, cur) < 0) {
        snprintf(line, sizeof line, "%s: %s; rollback to %s failed: %s", what, reason, to, strerror(errno));
        log_err("%s", line);
        rollback_log(line);
        unlink(tmp);
        return -1;
    }
    if (game) {
        char gj_from[PATH_MAX], gj_to[PATH_MAX];
        if (fmt_path(gj_from, sizeof gj_from, "%s/current/game.json", dir) == 0 &&
            fmt_path(gj_to, sizeof gj_to, "%s/game.json", dir) == 0 &&
            exists(gj_from) && copy_file_atomic(gj_from, gj_to) < 0)
            log_warn("%s: cannot restore game.json: %s", what, strerror(errno));
    }
    unlink(pending);
    unlink(prev);  /* previous now equals current; nothing older to go back to */
    fsync_parent_dir(cur);
    snprintf(line, sizeof line, "%s: %s; rolled back from %s to %s", what, reason, from, to);
    log_err("%s", line);
    rollback_log(line);
    return 0;
}

/* ---------------------------------------------------------------- game */

static int valid_id(const char *id)
{
    if (!*id || strlen(id) > 64)
        return 0;
    for (const char *p = id; *p; p++)
        if (!(islower((unsigned char)*p) || isdigit((unsigned char)*p) || *p == '-'))
            return 0;
    return 1;
}

/* exec must be a relative path without ".." components. */
static int valid_exec(const char *e)
{
    if (!*e || e[0] == '/')
        return 0;
    for (const char *p = e; *p; ) {
        const char *s = strchr(p, '/');
        size_t len = s ? (size_t)(s - p) : strlen(p);
        if (len == 2 && p[0] == '.' && p[1] == '.')
            return 0;
        if (!s)
            break;
        p = s + 1;
    }
    return 1;
}

static void write_last_exit(const char *id, const char *version, int have_status, int st,
                            double seconds, int home, const char *error)
{
    char eid[160] = "", ever[300] = "", eerr[300] = "", code[16] = "null", sig[16] = "null",
         ver[310] = "null", err[320] = "", buf[1200];
    json_escape(eid, sizeof eid, id);
    if (version) {
        json_escape(ever, sizeof ever, version);
        snprintf(ver, sizeof ver, "\"%s\"", ever);
    }
    if (have_status && WIFEXITED(st))
        snprintf(code, sizeof code, "%d", WEXITSTATUS(st));
    else if (have_status && WIFSIGNALED(st))
        snprintf(sig, sizeof sig, "%d", WTERMSIG(st));
    else if (!have_status)
        snprintf(code, sizeof code, "127");
    if (error) {
        json_escape(eerr, sizeof eerr, error);
        snprintf(err, sizeof err, ",\"error\":\"%s\"", eerr);
    }
    int n = snprintf(buf, sizeof buf,
                     "{\"id\":\"%s\",\"version\":%s,\"code\":%s,\"signal\":%s,\"seconds\":%.1f,\"home\":%s%s}\n",
                     eid, ver, code, sig, seconds, home ? "true" : "false", err);
    if (n > 0 && (size_t)n < sizeof buf && write_file_atomic(g_lastexit, buf, (size_t)n, 0) < 0)
        log_err("last-exit: %s", strerror(errno));
}

/* Reads the home flag; returns the pid in it or 0. */
static pid_t read_home_flag(void)
{
    char b[32];
    if (read_small_file(g_home, b, sizeof b) <= 0)
        return 0;
    return (pid_t)strtol(b, NULL, 10);
}

/* Returns -1 if the game could not be started at all. */
static int run_game(const char *id)
{
    char dir[PATH_MAX], gj[PATH_MAX], cur[PATH_MAX], path[PATH_MAX], saves[PATH_MAX],
         pending[PATH_MAX], json[65536], exec_rel[PATH_MAX], version[256];
    const char *ver = NULL;

    if (!valid_id(id)) {
        log_err("launch: invalid game id \"%s\"", id);
        write_last_exit(id, NULL, 0, 0, 0, 0, "invalid game id");
        return -1;
    }
    if (fmt_path(dir, sizeof dir, "%s/games/%s", g_data, id) < 0 ||
        fmt_path(gj, sizeof gj, "%s/game.json", dir) < 0 ||
        fmt_path(cur, sizeof cur, "%s/current", dir) < 0 ||
        fmt_path(pending, sizeof pending, "%s/pending", dir) < 0 ||
        fmt_path(saves, sizeof saves, "%s/saves/%s", g_data, id) < 0)
        return -1;
    /* The manifest inside the package (current/game.json) is authoritative;
     * the root game.json is a copy for the shell and only a fallback here. */
    char gj_cur[PATH_MAX];
    if (fmt_path(gj_cur, sizeof gj_cur, "%s/game.json", cur) == 0 &&
        read_small_file(gj_cur, json, sizeof json) >= 0)
        snprintf(gj, sizeof gj, "%s", gj_cur);
    else if (read_small_file(gj, json, sizeof json) < 0) {
        log_err("launch %s: %s: %s", id, gj, strerror(errno));
        write_last_exit(id, NULL, 0, 0, 0, 0, "game.json not found");
        return -1;
    }
    if (json_get_string(json, "version", version, sizeof version) == 0)
        ver = version;
    if (json_get_string(json, "exec", exec_rel, sizeof exec_rel) < 0 || !valid_exec(exec_rel) ||
        fmt_path(path, sizeof path, "%s/%s", cur, exec_rel) < 0) {
        log_err("launch %s: no valid \"exec\" in %s", id, gj);
        write_last_exit(id, ver, 0, 0, 0, 0, "bad exec in game.json");
        return -1;
    }
    if (mkdir_p(saves, 0755) < 0)
        log_warn("launch %s: mkdir %s: %s", id, saves, strerror(errno));

    char e_save[PATH_MAX + 32], e_sock[PATH_MAX + 32], e_id[128], e_data[PATH_MAX + 32], e_run[PATH_MAX + 32];
    snprintf(e_save, sizeof e_save, "OSES_SAVE_DIR=%s", saves);
    snprintf(e_sock, sizeof e_sock, "OSES_STATUS_SOCKET=%s", g_sock);
    snprintf(e_id, sizeof e_id, "OSES_GAME_ID=%s", id);
    snprintf(e_data, sizeof e_data, "OSES_DATA_DIR=%s", g_data);
    snprintf(e_run, sizeof e_run, "OSES_RUN_DIR=%s", g_run);
    char *env[] = { e_save, e_sock, e_id, e_data, e_run, NULL };

    int had_pending = exists(pending);
    unlink(g_home);
    struct child c = { .started = mono_now() };
    c.pid = spawn(path, cur, env);
    if (c.pid < 0) {
        write_last_exit(id, ver, 0, 0, 0, 0, "fork failed");
        return -1;
    }
    write_pid_file(g_pidfile, c.pid);
    log_info("game %s %s started, pid %d", id, ver ? ver : "?", (int)c.pid);

    int home = 0, killed = 0;
    double term_at = 0;  /* when SIGTERM went to the game (home or our stop) */
    while (!c.done) {
        wait_signal(TICK_SEC);
        reap(&c);
        if (c.done)
            break;
        double now = mono_now();
        if (!home && read_home_flag() == c.pid) {
            home = 1;
            if (!term_at)
                term_at = now;
            log_info("game %s: home requested", id);
        }
        if (g_stop && !term_at) {
            term_at = now;
            signal_group(c.pid, SIGTERM);
        }
        if (term_at && !killed && now - term_at >= KILL_GRACE_SEC) {
            log_warn("game %s still running %.0f s after SIGTERM, SIGKILL", id, KILL_GRACE_SEC);
            signal_group(c.pid, SIGKILL);
            killed = 1;
        }
        if (had_pending && now - c.started >= GAME_CONFIRM_SEC && exists(pending)) {
            confirm(dir, id);
            had_pending = 0;
        }
    }
    double ran = mono_now() - c.started;
    unlink(g_pidfile);
    drain_group(c.pid);
    if (!home && read_home_flag() == c.pid)
        home = 1;
    unlink(g_home);

    int st = c.status;
    int sigterm_exit = (WIFEXITED(st) && WEXITSTATUS(st) == 128 + SIGTERM) ||
                       (WIFSIGNALED(st) && WTERMSIG(st) == SIGTERM);
    int by_home = home || sigterm_exit || term_at > 0;
    char desc[64];
    describe_status(desc, sizeof desc, st);
    log_info("game %s ended after %.1f s: %s%s", id, ran, desc, by_home ? " (home/stop)" : "");
    write_last_exit(id, ver, 1, st, ran, by_home, NULL);

    if (exists(pending)) {
        if (WIFEXITED(st) && WEXITSTATUS(st) == 0) {
            confirm(dir, id);
        } else if (!by_home && ran < EARLY_SEC) {
            char reason[128];
            snprintf(reason, sizeof reason, "game failed after %.1f s (%s)", ran, desc);
            char what[96];
            snprintf(what, sizeof what, "game %s", id);
            rollback(dir, what, 1, reason);
        }
    }
    return 0;
}

/* Reads and removes $RUN/launch. Returns 1 with the id in out. */
static int take_launch(char *out, size_t n)
{
    ssize_t len = read_small_file(g_launch, out, n);
    unlink(g_launch);
    if (len <= 0)
        return 0;
    while (len > 0 && (out[len - 1] == '\n' || out[len - 1] == '\r' || out[len - 1] == ' '))
        out[--len] = 0;
    return len > 0;
}

/* ---------------------------------------------------------------- shell */

struct shell_result {
    int status;
    double ran;
};

/* Runs the shell until it exits. Returns -1 if we were asked to stop. */
static int run_shell(struct shell_result *res)
{
    char path[PATH_MAX], cwd[PATH_MAX], pending[PATH_MAX];
    if (fmt_path(path, sizeof path, "%s/current/shell/Oses.Shell", g_sysdir) < 0 ||
        fmt_path(cwd, sizeof cwd, "%s/current/shell", g_sysdir) < 0 ||
        fmt_path(pending, sizeof pending, "%s/pending", g_sysdir) < 0)
        return -1;
    char e_sock[PATH_MAX + 32], e_data[PATH_MAX + 32], e_run[PATH_MAX + 32];
    snprintf(e_sock, sizeof e_sock, "OSES_STATUS_SOCKET=%s", g_sock);
    snprintf(e_data, sizeof e_data, "OSES_DATA_DIR=%s", g_data);
    snprintf(e_run, sizeof e_run, "OSES_RUN_DIR=%s", g_run);
    char *env[] = { e_sock, e_data, e_run, NULL };

    unlink(g_launch);
    struct child c = { .started = mono_now() };
    c.pid = spawn(path, cwd, env);
    if (c.pid < 0)
        return -1;
    write_pid_file(g_shellpid, c.pid);
    int had_pending = exists(pending);
    int killed = 0;
    double term_at = 0;
    while (!c.done) {
        wait_signal(TICK_SEC);
        reap(&c);
        if (c.done)
            break;
        double now = mono_now();
        if (had_pending && now - c.started >= SHELL_CONFIRM_SEC && exists(pending)) {
            confirm(g_sysdir, "system");
            had_pending = 0;
        }
        if (g_stop && !term_at) {
            term_at = now;
            signal_group(c.pid, SIGTERM);
        }
        if (term_at && !killed && now - term_at >= KILL_GRACE_SEC) {
            log_warn("shell still running %.0f s after SIGTERM, SIGKILL", KILL_GRACE_SEC);
            signal_group(c.pid, SIGKILL);
            killed = 1;
        }
    }
    res->status = c.status;
    res->ran = mono_now() - c.started;
    unlink(g_shellpid);
    drain_group(c.pid);
    return g_stop ? -1 : 0;
}

/* ---------------------------------------------------------------- main */

int main(void)
{
    g_data = oses_data_dir();
    g_run = oses_run_dir();
    if (fmt_path(g_sock, sizeof g_sock, "%s/status.sock", g_run) < 0 ||
        fmt_path(g_launch, sizeof g_launch, "%s/launch", g_run) < 0 ||
        fmt_path(g_pidfile, sizeof g_pidfile, "%s/game.pid", g_run) < 0 ||
        fmt_path(g_shellpid, sizeof g_shellpid, "%s/shell.pid", g_run) < 0 ||
        fmt_path(g_home, sizeof g_home, "%s/home", g_run) < 0 ||
        fmt_path(g_lastexit, sizeof g_lastexit, "%s/last-exit", g_run) < 0 ||
        fmt_path(g_sysdir, sizeof g_sysdir, "%s/system", g_data) < 0) {
        log_err("path too long");
        return 1;
    }
    if (mkdir_p(g_run, 0755) < 0)
        log_warn("mkdir %s: %s", g_run, strerror(errno));

    /* Orphaned grandchildren (a game's helpers) are re-parented to us, so we
     * can reap them and see when a process group is really gone. */
    prctl(PR_SET_CHILD_SUBREAPER, 1);
    sigemptyset(&g_sigs);
    sigaddset(&g_sigs, SIGCHLD);
    sigaddset(&g_sigs, SIGTERM);
    sigaddset(&g_sigs, SIGINT);
    sigaddset(&g_sigs, SIGHUP);
    sigprocmask(SIG_BLOCK, &g_sigs, NULL);
    signal(SIGPIPE, SIG_IGN);

    /* Stale files from a previous run. */
    unlink(g_launch);
    unlink(g_pidfile);
    unlink(g_shellpid);
    unlink(g_home);

    vt_setup();
    log_info("started (data %s, run %s)", g_data, g_run);

    int crashes = 0;      /* early shell crashes in a row */
    size_t backoff = 0;   /* index into BACKOFF */
    while (!g_stop) {
        struct shell_result r;
        if (run_shell(&r) < 0)
            break;
        int st = r.status;
        char desc[64];
        describe_status(desc, sizeof desc, st);

        if (WIFEXITED(st) && WEXITSTATUS(st) == 0) {
            crashes = 0;
            backoff = 0;
            char id[128];
            if (take_launch(id, sizeof id)) {
                log_info("shell exited, launching \"%s\"", id);
                if (run_game(id) < 0)
                    pause_for(1);  /* a shell stuck on a bad launch must not spin */
            } else {
                /* The shell exits like this on input hot-plug (raylib DRM
                 * cannot pick up new devices): restart it at once, only
                 * guarding against a tight loop. */
                log_info("shell exited with 0 after %.1f s, no launch: restarting it", r.ran);
                if (r.ran < 1)
                    pause_for(0.5);
            }
            continue;
        }
        unlink(g_launch);
        if (WIFEXITED(st) && WEXITSTATUS(st) == EXIT_RESTART_SYSTEM) {
            log_info("shell asked for a system restart");
            finish(EXIT_RESTART_SYSTEM);
        }
        if (WIFEXITED(st) && WEXITSTATUS(st) == EXIT_POWEROFF) {
            log_info("shell requested poweroff, waiting for systemd");
            pause_for(POWEROFF_WAIT_SEC);
            if (!g_stop)
                log_warn("no poweroff after %.0f s, restarting the shell", POWEROFF_WAIT_SEC);
            continue;
        }

        /* A crash. */
        if (r.ran < EARLY_SEC) {
            crashes++;
        } else {
            crashes = 0;
            backoff = 0;
        }
        log_warn("shell failed after %.1f s: %s (%d early crash(es) in a row)", r.ran, desc, crashes);
        char pending[PATH_MAX];
        if (crashes >= SHELL_CRASH_LIMIT &&
            fmt_path(pending, sizeof pending, "%s/pending", g_sysdir) == 0 && exists(pending)) {
            char reason[128];
            snprintf(reason, sizeof reason, "shell failed %d times within %.0f s (last: %s)",
                     crashes, EARLY_SEC, desc);
            if (rollback(g_sysdir, "system", 0, reason) == 0)
                finish(EXIT_RESTART_SYSTEM);  /* restart on the old binaries */
            crashes = 0;
        }
        double d = BACKOFF[backoff < NBACKOFF ? backoff : NBACKOFF - 1];
        if (backoff < NBACKOFF)
            backoff++;
        log_info("restarting the shell in %.0f s", d);
        pause_for(d);
    }
    finish(0);
    return 0;
}
