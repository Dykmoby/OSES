# OSES native parts: oses-statusd, oses-supervisor, oses-idle and the test helper.
#   make                 build into build/
#   make test            run the test harness (on the console, Linux only)
#   make test-nohw      same without the tests that need sudo and /dev/uinput (CI)
#   make CC=aarch64-linux-gnu-gcc   cross-compile
CFLAGS ?= -O2
CFLAGS += -std=c11 -Wall -Wextra -Wno-unused-result
LDFLAGS ?= -s
BUILD ?= build

COMMON := common/util.c common/util.h

all: $(BUILD)/oses-statusd $(BUILD)/oses-supervisor $(BUILD)/oses-idle $(BUILD)/uinput-pad

$(BUILD):
	mkdir -p $@

$(BUILD)/oses-statusd: statusd/statusd.c $(COMMON) | $(BUILD)
	$(CC) $(CFLAGS) $(LDFLAGS) -o $@ statusd/statusd.c common/util.c

$(BUILD)/oses-supervisor: supervisor/supervisor.c common/json.c common/json.h $(COMMON) | $(BUILD)
	$(CC) $(CFLAGS) $(LDFLAGS) -o $@ supervisor/supervisor.c common/json.c common/util.c

# DRM through the kernel headers only (linux-libc-dev), no libdrm.
$(BUILD)/oses-idle: idle/idle.c idle/drm.c idle/drm.h idle/savers.c idle/savers.h idle/glyphs.h common/json.c common/json.h $(COMMON) | $(BUILD)
	$(CC) $(CFLAGS) $(LDFLAGS) -o $@ idle/idle.c idle/drm.c idle/savers.c common/json.c common/util.c -lm

$(BUILD)/uinput-pad: tests/uinput-pad.c | $(BUILD)
	$(CC) $(CFLAGS) $(LDFLAGS) -o $@ tests/uinput-pad.c

statusd: $(BUILD)/oses-statusd
supervisor: $(BUILD)/oses-supervisor
idle: $(BUILD)/oses-idle

test: all
	sh tests/run-tests.sh $(BUILD)

test-nohw: all
	sh tests/run-tests.sh --no-uinput $(BUILD)

clean:
	rm -rf $(BUILD)

.PHONY: all statusd supervisor idle test test-nohw clean
