/*
 * uinput-pad: a virtual gamepad for testing the "home" combo of oses-statusd
 * and for driving the shell end to end (raylib DRM sees it as a gamepad; it
 * scans devices only at start, so restart the shell after creating the pad).
 * Needs write access to /dev/uinput (root). Commands on stdin, one per line:
 *   down <button>              press a button
 *   up <button>                release it
 *   press <button> [ms]        press, hold ms (default 80), release
 *     buttons: south east north west (= cross circle triangle square),
 *     tl tr tl2 tr2 select start mode thumbl thumbr dpup dpdown dpleft dpright
 *   sleep <ms>                 wait
 *   recreate                   destroy the device and create it again
 *                              (like a pad dropping off a reset USB hub)
 *   quit                       destroy the device and exit (also on EOF)
 */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <linux/uinput.h>
#include <stdio.h>
#include <string.h>
#include <sys/ioctl.h>
#include <time.h>
#include <unistd.h>

static const struct { const char *name; int code; } BUTTONS[] = {
    { "south", BTN_SOUTH }, { "cross", BTN_SOUTH }, { "east", BTN_EAST }, { "circle", BTN_EAST },
    { "north", BTN_NORTH }, { "triangle", BTN_NORTH }, { "west", BTN_WEST }, { "square", BTN_WEST },
    { "tl", BTN_TL }, { "tr", BTN_TR }, { "tl2", BTN_TL2 }, { "tr2", BTN_TR2 },
    { "select", BTN_SELECT }, { "start", BTN_START }, { "mode", BTN_MODE },
    { "thumbl", BTN_THUMBL }, { "thumbr", BTN_THUMBR },
    { "dpup", BTN_DPAD_UP }, { "dpdown", BTN_DPAD_DOWN }, { "dpleft", BTN_DPAD_LEFT }, { "dpright", BTN_DPAD_RIGHT },
};

static int create(void)
{
    int fd = open("/dev/uinput", O_WRONLY | O_NONBLOCK | O_CLOEXEC);
    if (fd < 0) {
        perror("open /dev/uinput");
        return -1;
    }
    ioctl(fd, UI_SET_EVBIT, EV_KEY);
    for (size_t i = 0; i < sizeof BUTTONS / sizeof BUTTONS[0]; i++)
        ioctl(fd, UI_SET_KEYBIT, BUTTONS[i].code);
    struct uinput_setup us;
    memset(&us, 0, sizeof us);
    us.id.bustype = BUS_VIRTUAL;
    us.id.vendor = 0x1209;
    us.id.product = 0x0001;
    snprintf(us.name, sizeof us.name, "OSES test pad");
    if (ioctl(fd, UI_DEV_SETUP, &us) < 0 || ioctl(fd, UI_DEV_CREATE) < 0) {
        perror("uinput setup");
        close(fd);
        return -1;
    }
    char sys[64] = "";
    ioctl(fd, UI_GET_SYSNAME(sizeof sys), sys);
    printf("created %s\n", sys);
    fflush(stdout);
    return fd;
}

static void emit(int fd, int type, int code, int value)
{
    struct input_event ev;
    memset(&ev, 0, sizeof ev);
    ev.type = (unsigned short)type;
    ev.code = (unsigned short)code;
    ev.value = value;
    if (write(fd, &ev, sizeof ev) != sizeof ev)
        perror("write");
}

static int button(const char *name)
{
    for (size_t i = 0; i < sizeof BUTTONS / sizeof BUTTONS[0]; i++)
        if (strcmp(name, BUTTONS[i].name) == 0)
            return BUTTONS[i].code;
    return -1;
}

static void sleep_ms(long ms)
{
    struct timespec ts = { ms / 1000, (ms % 1000) * 1000000L };
    while (nanosleep(&ts, &ts) < 0 && errno == EINTR) {}
}

int main(void)
{
    int fd = create();
    if (fd < 0)
        return 1;
    char line[128];
    while (fgets(line, sizeof line, stdin)) {
        char cmd[32], arg[32] = "";
        long hold = 80;
        if (sscanf(line, "%31s %31s %ld", cmd, arg, &hold) < 1)
            continue;
        if (strcmp(cmd, "press") == 0) {
            int b = button(arg);
            if (b < 0) {
                fprintf(stderr, "unknown button %s\n", arg);
                continue;
            }
            emit(fd, EV_KEY, b, 1);
            emit(fd, EV_SYN, SYN_REPORT, 0);
            sleep_ms(hold);
            emit(fd, EV_KEY, b, 0);
            emit(fd, EV_SYN, SYN_REPORT, 0);
        } else if (strcmp(cmd, "down") == 0 || strcmp(cmd, "up") == 0) {
            int b = button(arg);
            if (b < 0) {
                fprintf(stderr, "unknown button %s\n", arg);
                continue;
            }
            emit(fd, EV_KEY, b, cmd[0] == 'd');
            emit(fd, EV_SYN, SYN_REPORT, 0);
        } else if (strcmp(cmd, "sleep") == 0) {
            long ms = 0;
            sscanf(arg, "%ld", &ms);
            sleep_ms(ms);
        } else if (strcmp(cmd, "recreate") == 0) {
            ioctl(fd, UI_DEV_DESTROY);
            close(fd);
            printf("destroyed\n");
            fflush(stdout);
            sleep(1);
            fd = create();
            if (fd < 0)
                return 1;
        } else if (strcmp(cmd, "quit") == 0) {
            break;
        }
    }
    ioctl(fd, UI_DEV_DESTROY);
    close(fd);
    return 0;
}
