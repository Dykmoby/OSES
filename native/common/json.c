/* Tiny JSON reader shared by oses-supervisor and oses-idle. */
#include "json.h"

#include <string.h>

static const char *skip_ws(const char *p)
{
    while (*p == ' ' || *p == '\t' || *p == '\n' || *p == '\r')
        p++;
    return p;
}

static int hex4(const char *p, unsigned *v)
{
    *v = 0;
    for (int i = 0; i < 4; i++) {
        int c = p[i];
        *v <<= 4;
        if (c >= '0' && c <= '9') *v |= (unsigned)(c - '0');
        else if (c >= 'a' && c <= 'f') *v |= (unsigned)(c - 'a' + 10);
        else if (c >= 'A' && c <= 'F') *v |= (unsigned)(c - 'A' + 10);
        else return -1;
    }
    return 0;
}

/* Parses the JSON string at p (on its opening quote), decoding it into out
 * when out != NULL. Returns the position after the closing quote, or NULL. */
static const char *parse_string(const char *p, char *out, size_t n)
{
    if (*p != '"')
        return NULL;
    p++;
    size_t len = 0;
    while (*p != '"') {
        unsigned c = (unsigned char)*p;
        char tmp[4];
        size_t tl = 1;
        if (c < 0x20)
            return NULL;  /* includes the terminating NUL */
        if (c != '\\') {
            tmp[0] = (char)c;
            p++;
        } else {
            p++;
            switch (*p) {
            case '"': tmp[0] = '"'; break;
            case '\\': tmp[0] = '\\'; break;
            case '/': tmp[0] = '/'; break;
            case 'b': tmp[0] = '\b'; break;
            case 'f': tmp[0] = '\f'; break;
            case 'n': tmp[0] = '\n'; break;
            case 'r': tmp[0] = '\r'; break;
            case 't': tmp[0] = '\t'; break;
            case 'u': {
                unsigned cp, lo;
                if (hex4(p + 1, &cp) < 0)
                    return NULL;
                p += 4;
                if (cp >= 0xD800 && cp <= 0xDBFF) {
                    if (p[1] != '\\' || p[2] != 'u' || hex4(p + 3, &lo) < 0 || lo < 0xDC00 || lo > 0xDFFF)
                        return NULL;
                    p += 6;
                    cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00);
                } else if ((cp >= 0xDC00 && cp <= 0xDFFF) || cp == 0) {
                    return NULL;
                }
                if (cp < 0x80) {
                    tmp[0] = (char)cp;
                } else if (cp < 0x800) {
                    tmp[0] = (char)(0xC0 | (cp >> 6));
                    tmp[1] = (char)(0x80 | (cp & 0x3F));
                    tl = 2;
                } else if (cp < 0x10000) {
                    tmp[0] = (char)(0xE0 | (cp >> 12));
                    tmp[1] = (char)(0x80 | ((cp >> 6) & 0x3F));
                    tmp[2] = (char)(0x80 | (cp & 0x3F));
                    tl = 3;
                } else {
                    tmp[0] = (char)(0xF0 | (cp >> 18));
                    tmp[1] = (char)(0x80 | ((cp >> 12) & 0x3F));
                    tmp[2] = (char)(0x80 | ((cp >> 6) & 0x3F));
                    tmp[3] = (char)(0x80 | (cp & 0x3F));
                    tl = 4;
                }
                break;
            }
            default:
                return NULL;
            }
            p++;
        }
        if (out) {
            if (len + tl >= n)
                return NULL;
            memcpy(out + len, tmp, tl);
        }
        len += tl;
    }
    if (out)
        out[len] = 0;
    return p + 1;
}

static const char *skip_value(const char *p, int depth)
{
    p = skip_ws(p);
    if (*p == '"')
        return parse_string(p, NULL, 0);
    if (*p == '{' || *p == '[') {
        if (depth > 32)
            return NULL;
        int obj = *p == '{';
        char close = obj ? '}' : ']';
        p = skip_ws(p + 1);
        if (*p == close)
            return p + 1;
        for (;;) {
            if (obj) {
                p = parse_string(skip_ws(p), NULL, 0);
                if (!p)
                    return NULL;
                p = skip_ws(p);
                if (*p++ != ':')
                    return NULL;
            }
            p = skip_value(p, depth + 1);
            if (!p)
                return NULL;
            p = skip_ws(p);
            if (*p == ',') {
                p++;
                continue;
            }
            return *p == close ? p + 1 : NULL;
        }
    }
    const char *s = p;
    while (*p && strchr("+-0123456789.eEtruefalsn", *p))
        p++;
    return p == s ? NULL : p;
}

int json_get_string(const char *json, const char *key, char *out, size_t n)
{
    const char *p = json;
    if ((unsigned char)p[0] == 0xEF && (unsigned char)p[1] == 0xBB && (unsigned char)p[2] == 0xBF)
        p += 3;
    p = skip_ws(p);
    if (*p != '{')
        return -1;
    p = skip_ws(p + 1);
    if (*p == '}')
        return -1;
    for (;;) {
        char k[256];
        p = parse_string(skip_ws(p), k, sizeof k);
        if (!p)
            return -1;
        p = skip_ws(p);
        if (*p++ != ':')
            return -1;
        p = skip_ws(p);
        if (strcmp(k, key) == 0)
            return (*p == '"' && parse_string(p, out, n)) ? 0 : -1;
        p = skip_value(p, 0);
        if (!p)
            return -1;
        p = skip_ws(p);
        if (*p++ != ',')
            return -1;
    }
}
