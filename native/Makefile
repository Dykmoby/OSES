# OSES native parts: oses-statusd, oses-supervisor and the test helper.
#   make                 build into build/
#   make test            run the test harness (on the console, Linux only)
#   make test-nohw      same without the tests that need sudo and /dev/uinput (CI)
#   make CC=aarch64-linux-gnu-gcc   cross-compile
CFLAGS ?= -O2
CFLAGS += -std=c11 -Wall -Wextra -Wno-unused-result
LDFLAGS ?= -s
BUILD ?= build

COMMON := common/util.c common/util.h

all: $(BUILD)/oses-statusd $(BUILD)/oses-supervisor $(BUILD)/uinput-pad

$(BUILD):
	mkdir -p $@

$(BUILD)/oses-statusd: statusd/statusd.c $(COMMON) | $(BUILD)
	$(CC) $(CFLAGS) $(LDFLAGS) -o $@ statusd/statusd.c common/util.c

$(BUILD)/oses-supervisor: supervisor/supervisor.c $(COMMON) | $(BUILD)
	$(CC) $(CFLAGS) $(LDFLAGS) -o $@ supervisor/supervisor.c common/util.c

$(BUILD)/uinput-pad: tests/uinput-pad.c | $(BUILD)
	$(CC) $(CFLAGS) $(LDFLAGS) -o $@ tests/uinput-pad.c

statusd: $(BUILD)/oses-statusd
supervisor: $(BUILD)/oses-supervisor

test: all
	sh tests/run-tests.sh $(BUILD)

test-nohw: all
	sh tests/run-tests.sh --no-uinput $(BUILD)

clean:
	rm -rf $(BUILD)

.PHONY: all statusd supervisor test test-nohw clean
