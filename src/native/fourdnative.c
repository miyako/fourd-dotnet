/*
 * fourdnative - see fourdnative.h.
 *
 * Copyright (c) 2026 Keisuke Miyako
 * SPDX-License-Identifier: MIT
 */
#include "fourdnative.h"
#include "fourdnative_int.h"

#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
typedef SRWLOCK fdn_mutex;
#  define mutex_init(m) InitializeSRWLock(m)
#  define mutex_destroy(m) ((void)(m))
#  define mutex_lock(m) AcquireSRWLockExclusive(m)
#  define mutex_unlock(m) ReleaseSRWLockExclusive(m)
#else
#  include <poll.h>
#  include <pthread.h>
#  include <signal.h>
#  include <sys/time.h>
typedef pthread_mutex_t fdn_mutex;
#  define mutex_init(m) pthread_mutex_init(m, NULL)
#  define mutex_destroy(m) pthread_mutex_destroy(m)
#  define mutex_lock(m) pthread_mutex_lock(m)
#  define mutex_unlock(m) pthread_mutex_unlock(m)
#endif

struct fdn_connection {
	FOURD *server;
	FOURD_RESULT *result;
	int page_pending; /* the page in `result` has not been announced yet */
	int broken;       /* the reply stream can no longer be trusted */

	/* fdn_abort() runs while the library may be closing its socket, whose
	 * number could then already belong to somebody else. So it works on a
	 * duplicate that only this file closes. */
	fdn_mutex lock;
	SOCKET twin;
	int aborted;
};

/* ------------------------------------------------------------------------ */
/* Sockets                                                                  */
/* ------------------------------------------------------------------------ */

static SOCKET duplicate_socket(SOCKET s)
{
#ifdef _WIN32
	WSAPROTOCOL_INFOW info;

	if (WSADuplicateSocketW(s, GetCurrentProcessId(), &info) != 0) {
		return INVALID_SOCKET;
	}
	return WSASocketW(FROM_PROTOCOL_INFO, FROM_PROTOCOL_INFO, FROM_PROTOCOL_INFO, &info, 0, WSA_FLAG_OVERLAPPED);
#else
	return dup(s);
#endif
}

/* The lock is held. */
static void shut_twin(fdn_connection *c)
{
	if (c->twin == INVALID_SOCKET) {
		return;
	}
#ifdef _WIN32
	shutdown(c->twin, SD_BOTH);
	/* Unlike elsewhere, that does not wake up a thread that is waiting. */
	CancelIoEx((HANDLE)c->twin, NULL);
#else
	shutdown(c->twin, SHUT_RDWR);
#endif
}

static void close_twin(fdn_connection *c)
{
	mutex_lock(&c->lock);
	if (c->twin != INVALID_SOCKET) {
		closesocket(c->twin);
		c->twin = INVALID_SOCKET;
	}
	mutex_unlock(&c->lock);
}

static void set_timeout(SOCKET s, int option, uint32_t milliseconds)
{
#ifdef _WIN32
	DWORD timeout = milliseconds;
#else
	struct timeval timeout;

	timeout.tv_sec = (time_t)(milliseconds / 1000);
	timeout.tv_usec = (suseconds_t)(milliseconds % 1000 * 1000);
#endif
	setsockopt(s, SOL_SOCKET, option, (const char *)&timeout, sizeof(timeout));
}

/* ------------------------------------------------------------------------ */
/* Errors                                                                   */
/* ------------------------------------------------------------------------ */

static int32_t fail(fdn_connection *c, int64_t code, const char *message)
{
	c->server->error_code = code;
	snprintf(c->server->error_string, sizeof(c->server->error_string), "%s", message);
	return 1;
}

/* After these the bytes that follow are not a reply header any more. */
static int reply_stream_is_lost(const FOURD *server)
{
	FOURD_LONG8 code = server->error_code;

	/* -1 is the library's own code: network failures and malformed replies. */
	if (!server->connected || code == -1) {
		return 1;
	}
	/* The server refused the request before reading its parameters, and will
	 * take them for the next command. 3005 (unknown statement) is harmless. */
	if (code >= 3000 && code <= 3014 && code != 3005) {
		return 1;
	}
	/* A cell carried an error; the rest of the page was left unread. */
	return strncmp(server->error_string, "server reported an error for", 28) == 0;
}

static int32_t server_failed(fdn_connection *c)
{
	if (reply_stream_is_lost(c->server)) {
		c->broken = 1;
		mutex_lock(&c->lock);
		shut_twin(c);
		mutex_unlock(&c->lock);
	}
	return 1;
}

static int is_usable(fdn_connection *c)
{
	int aborted;

	mutex_lock(&c->lock);
	aborted = c->aborted;
	mutex_unlock(&c->lock);
	return c->server->connected && !c->broken && !aborted;
}

static int32_t not_connected(fdn_connection *c)
{
	return fail(c, -1, "the connection to the 4D SQL server is closed");
}

int64_t fdn_error_code(fdn_connection *c)
{
	return c->server->error_code;
}

const char *fdn_error_message(fdn_connection *c)
{
	return c->server->error_string;
}

/* ------------------------------------------------------------------------ */
/* Connection                                                               */
/* ------------------------------------------------------------------------ */

int32_t fdn_abi_version(void)
{
	return FDN_ABI_VERSION;
}

const char *fdn_library_version(void)
{
	return fourd_library_version();
}

fdn_connection *fdn_new(void)
{
	fdn_connection *c = calloc(1, sizeof(*c));

	if (!c) {
		return NULL;
	}
#ifndef _WIN32
	{
		/* .NET ignores this signal, but not under every kind of host. */
		struct sigaction action;

		if (sigaction(SIGPIPE, NULL, &action) == 0 && action.sa_handler == SIG_DFL) {
			signal(SIGPIPE, SIG_IGN);
		}
	}
#endif
	c->server = fourd_init();
	if (!c->server) {
		free(c);
		return NULL;
	}
	c->twin = INVALID_SOCKET;
	mutex_init(&c->lock);
	return c;
}

int32_t fdn_connect(fdn_connection *c, const char *host, uint32_t port, const char *user, const char *password,
	uint32_t connect_timeout_ms, uint32_t read_timeout_ms, uint32_t page_size, const char *image_types,
	int32_t tls_mode, const char *tls_ca, const char *tls_cert, const char *tls_key, const char *tls_hostname)
{
	FOURD_OPTIONS options;
	int status, aborted;

	fourd_options_init(&options);
	options.connect_timeout_ms = connect_timeout_ms;
	options.fetch_page_size = page_size;
	options.tls_mode = (FOURD_TLS_MODE)tls_mode;
	options.tls_ca_file = tls_ca;
	options.tls_cert_file = tls_cert;
	options.tls_key_file = tls_key;
	options.tls_hostname = tls_hostname;
	status = image_types && *image_types
		? fdn_connect_with_image_types(c->server, host, port, user, password, image_types, &options)
		: fourd_connect_ex(c->server, host, user, password, NULL, port, &options);
	if (status != FOURD_OK) {
		return 1;
	}
	set_timeout(c->server->socket, SO_RCVTIMEO, read_timeout_ms);

	mutex_lock(&c->lock);
	c->twin = duplicate_socket(c->server->socket);
	aborted = c->aborted;
	mutex_unlock(&c->lock);
	if (c->twin == INVALID_SOCKET) {
		return fail(c, -1, "cannot duplicate the socket");
	}
	return aborted ? not_connected(c) : 0;
}

int32_t fdn_is_alive(fdn_connection *c)
{
	/* The server only ever answers, so an idle connection has nothing to read.
	 * If it does, it was closed or has lost its place. */
	if (!is_usable(c)) {
		return 0;
	}
#ifdef _WIN32
	{
		WSAPOLLFD p = {c->server->socket, POLLRDNORM, 0};
		return WSAPoll(&p, 1, 0) == 0;
	}
#else
	{
		struct pollfd p = {c->server->socket, POLLIN, 0};
		return poll(&p, 1, 0) == 0;
	}
#endif
}

int32_t fdn_is_tls_active(fdn_connection *c)
{
	return fourd_is_tls_active(c->server) != 0;
}

void fdn_abort(fdn_connection *c)
{
	mutex_lock(&c->lock);
	c->aborted = 1;
	shut_twin(c);
	mutex_unlock(&c->lock);
}

static void drop_result(fdn_connection *c)
{
	if (c->result) {
		fourd_free_result(c->result);
		c->result = NULL;
	}
}

void fdn_logout(fdn_connection *c, uint32_t timeout_ms)
{
	if (is_usable(c)) {
		set_timeout(c->server->socket, SO_RCVTIMEO, timeout_ms);
		set_timeout(c->server->socket, SO_SNDTIMEO, timeout_ms);
		drop_result(c);
		(void)fourd_close(c->server);
	}
	close_twin(c);
}

void fdn_free(fdn_connection *c)
{
	if (!c) {
		return;
	}
	/* Whatever the library still wants to tell the server fails at once. */
	fdn_abort(c);
	drop_result(c);
	fourd_free(c->server);
	close_twin(c);
	mutex_destroy(&c->lock);
	free(c);
}

/* ------------------------------------------------------------------------ */
/* Statements                                                               */
/* ------------------------------------------------------------------------ */

static int64_t fixed_size(int32_t type)
{
	switch (type) {
		case VK_BOOLEAN:
		case VK_BYTE:
		case VK_WORD:
			return 2;
		case VK_LONG:
			return 4;
		case VK_LONG8:
		case VK_REAL:
		case VK_DURATION:
		case VK_TIME:
		case VK_TIMESTAMP:
			return 8;
		default:
			return 0;
	}
}

/* Returns the number of bytes used, or 0 if they make no sense. */
static int64_t bind_one(FOURD_STATEMENT *statement, int32_t index, const uint8_t *p, int64_t size)
{
	int32_t type, length;
	int64_t n;

	if (size < 4) {
		return 0;
	}
	memcpy(&type, p, 4);
	p += 4;
	size -= 4;
	n = fixed_size(type);
	if (n > 0) {
		int64_t value[1]; /* aligned for all of them */

		if (size < n) {
			return 0;
		}
		if (type == VK_TIME || type == VK_TIMESTAMP) {
			FOURD_TIMESTAMP ts;

			memcpy(&ts.year, p, 2);
			ts.mounth = (char)p[2];
			ts.day = (char)p[3];
			memcpy(&ts.milli, p + 4, 4);
			memcpy(value, &ts, 8);
		} else {
			memcpy(value, p, (size_t)n);
		}
		return fourd_bind_param(statement, (unsigned int)index, (FOURD_TYPE)type, value) == FOURD_OK ? 4 + n : 0;
	}

	if (size < 4) {
		return 0;
	}
	memcpy(&length, p, 4);
	p += 4;
	size -= 4;
	if (length < 0) {
		return 0;
	}
	if (type == VK_STRING || type == VK_TEXT) {
		FOURD_STRING text;

		text.length = length;
		text.data = (unsigned char *)p;
		n = (int64_t)length * 2;
		return n <= size && fourd_bind_param(statement, (unsigned int)index, (FOURD_TYPE)type, &text) == FOURD_OK
			? 8 + n : 0;
	}
	if (type == VK_BLOB) {
		FOURD_BLOB blob;

		blob.length = length;
		blob.data = (void *)p;
		n = length;
		return n <= size && fourd_bind_param(statement, (unsigned int)index, VK_BLOB, &blob) == FOURD_OK ? 8 + n : 0;
	}
	return 0;
}

int32_t fdn_close_result(fdn_connection *c)
{
	int32_t status = 0;

	if (c->result) {
		if (is_usable(c) && fourd_close_statement(c->result) != FOURD_OK && reply_stream_is_lost(c->server)) {
			status = server_failed(c);
		}
		c->result->id_statement = 0;
		drop_result(c);
	}
	return status;
}

int32_t fdn_execute(fdn_connection *c, const char *sql, int32_t param_count, const uint8_t *params,
	int64_t params_size, fdn_result_info *info)
{
	FOURD_STATEMENT *statement;
	int32_t i;

	memset(info, 0, sizeof(*info));
	info->affected = -1;
	if (!is_usable(c)) {
		return not_connected(c);
	}
	if (c->result) {
		return fail(c, 0, "a result is still open");
	}
	statement = fourd_prepare_statement(c->server, sql);
	if (!statement) {
		return fail(c, 0, "out of memory");
	}
	for (i = 0; i < param_count; i++) {
		int64_t used = bind_one(statement, i, params, params_size);

		if (used == 0) {
			fourd_free_statement(statement);
			return fail(c, 0, "a parameter value cannot be sent");
		}
		params += used;
		params_size -= used;
	}
	c->result = fourd_exec_statement(statement);
	fourd_free_statement(statement);
	if (!c->result) {
		return server_failed(c);
	}
	if (c->result->resultType != RESULT_SET) {
		info->affected = fourd_affected_rows(c->server);
		return fdn_close_result(c);
	}
	info->rows = fourd_num_rows(c->result);
	info->columns = fourd_num_columns(c->result);
	c->page_pending = 1;
	return 0;
}

const char *fdn_column(fdn_connection *c, int32_t index, int32_t *type)
{
	*type = VK_UNKNOW;
	if (!c->result || index < 0 || index >= fourd_num_columns(c->result)) {
		return NULL;
	}
	*type = fourd_get_column_type(c->result, (unsigned int)index);
	return fourd_get_column_name(c->result, (unsigned int)index);
}

static size_t page_cells(const FOURD_RESULT *result)
{
	return result->elmt ? (size_t)result->row_count_sent * result->row_type.nbColumn : 0;
}

static int64_t cell_size(const FOURD_ELEMENT *cell)
{
	if (cell->null || !cell->pValue) {
		return 0;
	}
	switch (cell->type) {
		case VK_STRING:
		case VK_TEXT:
			return 4 + (int64_t)((const FOURD_STRING *)cell->pValue)->length * 2;
		case VK_BLOB:
		case VK_IMAGE:
		case VK_BLOB_OBJ:
			return 4 + (int64_t)((const FOURD_BLOB *)cell->pValue)->length;
		default:
			return fixed_size(cell->type);
	}
}

int32_t fdn_page_next(fdn_connection *c, fdn_page_info *info)
{
	FOURD_RESULT *result = c->result;
	size_t i;

	memset(info, 0, sizeof(*info));
	if (!result) {
		return fail(c, 0, "no result is open");
	}
	if (!c->page_pending) {
		uint64_t next = (uint64_t)result->first_row + result->row_count_sent;

		if (next >= result->row_count) {
			return 0;
		}
		if (!is_usable(c)) {
			return not_connected(c);
		}
		/* Stepping past the last row that is here fetches those that follow. */
		result->numRow = (int)(next - 1);
		if (fourd_next_row(result) != 1) {
			(void)server_failed(c);
			drop_result(c); /* closes it on the server and keeps the error */
			return 1;
		}
	}
	c->page_pending = 0;
	info->rows = result->elmt ? (int32_t)result->row_count_sent : 0;
	for (i = 0; i < page_cells(result); i++) {
		info->bytes += cell_size(&result->elmt[i]);
	}
	return 0;
}

int32_t fdn_page_read(fdn_connection *c, uint8_t *buffer, int64_t size, int32_t *offsets, int64_t offset_count)
{
	size_t i, count = c->result ? page_cells(c->result) : 0;
	int64_t used = 0;

	if (offset_count < 0 || (uint64_t)offset_count < count) {
		return fail(c, 0, "the page does not fit");
	}
	for (i = 0; i < count; i++) {
		const FOURD_ELEMENT *cell = &c->result->elmt[i];
		int64_t n = cell_size(cell);

		if (cell->null || !cell->pValue) {
			offsets[i] = -1;
			continue;
		}
		if (n > size - used || used > INT32_MAX - n) {
			return fail(c, 0, "the page does not fit");
		}
		offsets[i] = (int32_t)used;
		switch (cell->type) {
			case VK_STRING:
			case VK_TEXT: {
				const FOURD_STRING *text = cell->pValue;

				memcpy(buffer + used, &text->length, 4);
				memcpy(buffer + used + 4, text->data, (size_t)n - 4);
				break;
			}
			case VK_BLOB:
			case VK_IMAGE:
			case VK_BLOB_OBJ: {
				const FOURD_BLOB *blob = cell->pValue;

				memcpy(buffer + used, &blob->length, 4);
				memcpy(buffer + used + 4, blob->data, (size_t)n - 4);
				break;
			}
			default:
				memcpy(buffer + used, cell->pValue, (size_t)n);
		}
		used += n;
	}
	return 0;
}
