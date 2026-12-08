#ifndef WRITING_ENGINE_H
#define WRITING_ENGINE_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct Checker Checker;
typedef struct {
    uint8_t *data;
    size_t len;
} CheckerBytes;

enum CheckerStatus {
    CHECKER_OK = 0,
    CHECKER_INVALID_ARGUMENT = 1,
    CHECKER_INVALID_REQUEST = 2,
    CHECKER_UNSUPPORTED_SCHEMA = 3,
    CHECKER_INTERNAL_ERROR = 4
};

uint32_t checker_abi_version(void);
int32_t checker_create(Checker **out);

/* Input stays valid for the call. Use one in-flight call per live handle.
 * Output starts empty and transfers ownership on success. */
int32_t checker_analyze(Checker *checker, const uint8_t *request, size_t len, CheckerBytes *out);
void checker_bytes_free(CheckerBytes bytes);
void checker_destroy(Checker *checker);

#ifdef __cplusplus
}
#endif

#endif
