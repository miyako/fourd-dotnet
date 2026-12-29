/*
 * fourdnative - the flat C interface between Fourd.Data and SQLlib_4D.
 *
 * One object, the connection, which owns at most one open result. Functions
 * return 0 on success. Only fdn_abort() may be called while another call on the
 * same connection is running.
 *
 * Copyright (c) 2026 Keisuke Miyako
 * SPDX-License-Identifier: MIT
 */
#ifndef FOURDNATIVE_H
#define FOURDNATIVE_H

#include <stdint.h>

#ifdef _WIN32
#  define FDN_API __declspec(dllexport)
#else
#  define FDN_API __attribute__((visibility("default")))
#endif

/* Raised whenever a signature or a layout below changes. */
#define FDN_ABI_VERSION 1

typedef struct fdn_connection fdn_connection;

typedef struct {
	int64_t rows;     /* of a result set */
	int64_t affected; /* by anything else; -1 if unknown */
	int32_t columns;  /* 0 unless there is a result set */
	int32_t reserved;
} fdn_result_info;

typedef struct {
	int64_t bytes; /* what fdn_page_read() needs */
	int32_t rows;  /* 0 at the end of the result */
	int32_t reserved;
} fdn_page_info;

FDN_API int32_t fdn_abi_version(void);
FDN_API const char *fdn_library_version(void);

FDN_API fdn_connection *fdn_new(void);
/* Strings are UTF-8 and only borrowed. tls_mode is a FOURD_TLS_MODE. */
FDN_API int32_t fdn_connect(fdn_connection *c, const char *host, uint32_t port, const char *user, const char *password,
	uint32_t connect_timeout_ms, uint32_t read_timeout_ms, uint32_t page_size, const char *image_types,
	int32_t tls_mode, const char *tls_ca, const char *tls_cert, const char *tls_key, const char *tls_hostname);
/* Whether an idle connection can still be used, without asking the server. */
FDN_API int32_t fdn_is_alive(fdn_connection *c);
FDN_API int32_t fdn_is_tls_active(fdn_connection *c);
/* Makes the running call, or else the next one, fail. From any thread. */
FDN_API void fdn_abort(fdn_connection *c);
/* Says goodbye to the server, waiting at most timeout_ms for each step. */
FDN_API void fdn_logout(fdn_connection *c, uint32_t timeout_ms);
/* Never waits for the server. */
FDN_API void fdn_free(fdn_connection *c);

/* The last failure. The text is valid until the next call. */
FDN_API int64_t fdn_error_code(fdn_connection *c);
FDN_API const char *fdn_error_message(fdn_connection *c);

/*
 * Runs one statement. `params` holds for each "?" an int32 FOURD_TYPE and the
 * value: 2, 4 or 8 bytes; for VK_TIME an int16 year, a byte each for month and
 * day and a uint32 of milliseconds; for text an int32 number of UTF-16 units
 * and the text; for a BLOB an int32 length and the bytes. Everything is little
 * endian and packed.
 */
FDN_API int32_t fdn_execute(fdn_connection *c, const char *sql, int32_t param_count, const uint8_t *params,
	int64_t params_size, fdn_result_info *info);
/* NULL if there is no such column. The name is valid until the result closes. */
FDN_API const char *fdn_column(fdn_connection *c, int32_t index, int32_t *type);
/* Describes the first page, and on later calls fetches and describes the next. */
FDN_API int32_t fdn_page_next(fdn_connection *c, fdn_page_info *info);
/*
 * Copies the page into `buffer`, laid out like parameters without their types,
 * and the position of each cell, row by row, into `offsets`; -1 is NULL.
 */
FDN_API int32_t fdn_page_read(fdn_connection *c, uint8_t *buffer, int64_t size, int32_t *offsets, int64_t offset_count);
FDN_API int32_t fdn_close_result(fdn_connection *c);

#endif /* FOURDNATIVE_H */
