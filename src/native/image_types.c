/*
 * fourdnative - connecting with a list of preferred image types.
 *
 * The only file that uses SQLlib_4D's private header: the picture formats are
 * part of the login, and fourd_connect_ex() has no option for them. This does
 * what that function does and passes them on.
 *
 * Copyright (c) 2026 Keisuke Miyako
 * SPDX-License-Identifier: MIT
 */
#include "fourdnative_int.h"
#include "fourd_int.h"

static char *copy_string(const char *s)
{
	size_t size = strlen(s) + 1;
	char *copy = malloc(size);

	return copy ? memcpy(copy, s, size) : NULL;
}

int fdn_connect_with_image_types(FOURD *server, const char *host, unsigned int port, const char *user,
	const char *password, const char *image_types, const FOURD_OPTIONS *options)
{
	FOURD_INTERNAL *internal = fourd_internal(server);
	int status;

	/* A connection object is used once, so there is nothing to replace. */
	internal->host = copy_string(host);
	internal->tls_hostname = options->tls_hostname ? copy_string(options->tls_hostname) : NULL;
	if (!internal->host || (options->tls_hostname && !internal->tls_hostname)) {
		fourd_set_error(server, -1, "out of memory");
		return FOURD_ERROR;
	}
	internal->port = port;
	internal->options = *options;
	snprintf(internal->protocol_version, sizeof(internal->protocol_version), "%s", options->protocol_version);
	internal->options.protocol_version = internal->protocol_version;
	internal->options.tls_hostname = internal->tls_hostname;

	status = fourd_socket_connect(server, host, port, options->connect_timeout_ms);
	if (status == FOURD_OK && options->tls_mode != FOURD_TLS_DISABLED) {
		status = fourd_tls_start(server, options->tls_mode);
		if (status != FOURD_OK && options->tls_mode == FOURD_TLS_PREFERRED) {
			fourd_socket_disconnect(server);
			status = fourd_socket_connect(server, host, port, options->connect_timeout_ms);
			if (status == FOURD_OK) {
				fourd_set_error(server, 0, "");
			}
		}
	}
	if (status == FOURD_OK) {
		status = fourd_protocol_login(server, user, password, image_types);
	}
	if (status != FOURD_OK) {
		fourd_socket_disconnect(server);
	}
	/* These are the caller's, and only needed for the handshake. */
	internal->options.tls_ca_file = NULL;
	internal->options.tls_cert_file = NULL;
	internal->options.tls_key_file = NULL;
	return status;
}
