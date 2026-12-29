/*
 * fourdnative - internal declarations.
 *
 * Copyright (c) 2026 Keisuke Miyako
 * SPDX-License-Identifier: MIT
 */
#ifndef FOURDNATIVE_INT_H
#define FOURDNATIVE_INT_H

#include <stdio.h>

#include "fourd.h"

int fdn_connect_with_image_types(FOURD *server, const char *host, unsigned int port, const char *user,
	const char *password, const char *image_types, const FOURD_OPTIONS *options);

#endif /* FOURDNATIVE_INT_H */
