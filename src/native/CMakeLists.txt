cmake_minimum_required(VERSION 3.20)

# One library that holds SQLlib_4D and OpenSSL, and exports fdn_* only.
#   OPENSSL_ROOT_DIR   a prefix with static OpenSSL libraries
#   FOURD_SANITIZE=ON  ASan and UBSan, and the test program
if(POLICY CMP0091)
	cmake_policy(SET CMP0091 NEW)
endif()
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
project(fourdnative LANGUAGES C)

option(FOURD_SANITIZE "Build with ASan and UBSan" OFF)
if(NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
	set(CMAKE_BUILD_TYPE RelWithDebInfo)
endif()

set(OPENSSL_USE_STATIC_LIBS TRUE)
set(OPENSSL_MSVC_STATIC_RT TRUE)
find_package(OpenSSL 3 REQUIRED)
find_package(Threads REQUIRED)

set(library ${CMAKE_CURRENT_SOURCE_DIR}/../../third_party/SQLlib_4D/lib4d_sql)
if(NOT EXISTS ${library}/fourd.h)
	message(FATAL_ERROR "SQLlib_4D is missing: git submodule update --init")
endif()
add_library(lib4d_sql OBJECT
	${library}/base64.c ${library}/communication.c ${library}/fourd.c ${library}/fourd_interne.c
	${library}/fourd_type.c ${library}/sqlstate.c ${library}/utils.c)
target_compile_definitions(lib4d_sql PRIVATE FOURD_WITH_TLS _CRT_SECURE_NO_WARNINGS)
target_link_libraries(lib4d_sql PRIVATE OpenSSL::SSL)
target_include_directories(lib4d_sql PUBLIC ${library})

add_library(fourdnative SHARED fourdnative.c image_types.c $<TARGET_OBJECTS:lib4d_sql>)
target_include_directories(fourdnative PRIVATE ${library})
target_link_libraries(fourdnative PRIVATE OpenSSL::SSL OpenSSL::Crypto Threads::Threads)

foreach(target lib4d_sql fourdnative)
	set_target_properties(${target} PROPERTIES
		C_STANDARD 11 C_EXTENSIONS ON C_VISIBILITY_PRESET hidden POSITION_INDEPENDENT_CODE ON)
	if(FOURD_SANITIZE)
		target_compile_options(${target} PRIVATE -fsanitize=address,undefined -fno-omit-frame-pointer)
	endif()
endforeach()
if(MSVC)
	target_compile_options(fourdnative PRIVATE /W4 /WX)
	target_link_libraries(fourdnative PRIVATE ws2_32 crypt32)
else()
	target_compile_options(fourdnative PRIVATE -Wall -Wextra -Werror)
endif()
if(FOURD_SANITIZE)
	target_link_options(fourdnative PRIVATE -fsanitize=address,undefined)
endif()

if(APPLE)
	target_link_options(fourdnative PRIVATE -Wl,-exported_symbol,_fdn_* -Wl,-dead_strip)
	set_target_properties(fourdnative PROPERTIES INSTALL_NAME_DIR @rpath)
elseif(UNIX)
	target_link_options(fourdnative PRIVATE
		-Wl,--version-script=${CMAKE_CURRENT_SOURCE_DIR}/fourdnative.map -Wl,--no-undefined -Wl,-z,relro,-z,now)
	set_target_properties(fourdnative PROPERTIES LINK_DEPENDS ${CMAKE_CURRENT_SOURCE_DIR}/fourdnative.map)
endif()
