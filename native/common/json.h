/* Tiny JSON reader: string values of a flat object (game.json, system.json). */
#ifndef OSES_JSON_H
#define OSES_JSON_H

#include <stddef.h>

/* String value of a top-level key of a JSON object. 0 = found, -1 = missing,
 * not a string, or malformed before the key was reached. */
int json_get_string(const char *json, const char *key, char *out, size_t n);

#endif
