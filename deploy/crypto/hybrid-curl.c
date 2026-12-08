/* SPDX-License-Identifier: Apache-2.0 */
#include <curl/curl.h>
#include <openssl/ssl.h>
#include <openssl/x509.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#if defined(_WIN32)
#define EXPORT __declspec(dllexport)
#else
#define EXPORT __attribute__((visibility("default")))
#endif

typedef int (*receive_fn)(const void *, size_t, int);
typedef int (*cancel_fn)(void);

struct transfer {
    CURL *easy;
    const unsigned char *pin;
    receive_fn receive;
    cancel_fn cancel;
    int admitted;
};

EXPORT int ox_curl_initialize(void)
{
    const curl_version_info_data *version = curl_version_info(CURLVERSION_NOW);
    if (!version || version->version_num != 0x081700 || !version->ssl_version ||
        strcmp(version->ssl_version, "OpenSSL/4.1.1"))
        return 0;
    /* Compare the loaded OpenSSL library as well as curl's reported backend. */
    return OpenSSL_version_num() == 0x40100010L &&
        (version->features & CURL_VERSION_ASYNCHDNS) &&
        curl_global_init(CURL_GLOBAL_DEFAULT) == CURLE_OK;
}

static int before_request(void *state, char *peer, char *local, int port, int local_port)
{
    (void)peer;
    (void)local;
    (void)port;
    (void)local_port;
    struct transfer *transfer = state;
    struct curl_tlssessioninfo *session = NULL;
    if (transfer->admitted || transfer->cancel() ||
        curl_easy_getinfo(transfer->easy, CURLINFO_TLS_SSL_PTR, &session) != CURLE_OK ||
        !session || session->backend != CURLSSLBACKEND_OPENSSL || !session->internals)
        return CURL_PREREQFUNC_ABORT;
    SSL *ssl = session->internals;
    const char *group = SSL_group_to_name(ssl, SSL_get_negotiated_group(ssl));
    if (SSL_version(ssl) != TLS1_3_VERSION || SSL_session_reused(ssl) ||
        SSL_get_verify_result(ssl) != X509_V_OK || !group || strcmp(group, "X25519MLKEM768"))
        return CURL_PREREQFUNC_ABORT;
    if (transfer->pin) {
        unsigned char observed[EVP_MAX_MD_SIZE];
        unsigned int length = 0;
        X509 *leaf = SSL_get0_peer_certificate(ssl);
        if (!leaf || !X509_digest(leaf, EVP_sha256(), observed, &length) || length != 32 ||
            CRYPTO_memcmp(observed, transfer->pin, 32))
            return CURL_PREREQFUNC_ABORT;
    }
    transfer->admitted = 1;
    return CURL_PREREQFUNC_OK;
}

static size_t receive_body(char *bytes, size_t size, size_t count, void *state)
{
    struct transfer *transfer = state;
    size_t length = size * count;
    return transfer->admitted && transfer->receive(bytes, length, 0) ? length : 0;
}

static size_t receive_header(char *bytes, size_t size, size_t count, void *state)
{
    struct transfer *transfer = state;
    size_t length = size * count;
    return transfer->admitted && transfer->receive(bytes, length, 1) ? length : 0;
}

static int check_cancel(void *state, curl_off_t a, curl_off_t b, curl_off_t c, curl_off_t d)
{
    (void)a;
    (void)b;
    (void)c;
    (void)d;
    struct transfer *transfer = state;
    return transfer->cancel();
}

/* The managed caller bounds all buffers. The easy handle owns exactly one transfer. */
EXPORT int ox_curl_transfer(const char *url, const char *method, char *headers,
    const unsigned char *body, int body_length, const unsigned char *root, int root_length,
    const unsigned char *pin, receive_fn receive, cancel_fn cancel, int *status)
{
    if (getenv("SSLKEYLOGFILE"))
        return CURLE_SSL_CONNECT_ERROR;
    CURL *easy = curl_easy_init();
    if (!easy)
        return CURLE_FAILED_INIT;
    struct transfer transfer = { easy, pin, receive, cancel, 0 };
    struct curl_blob ca = { (void *)root, (size_t)root_length, CURL_BLOB_NOCOPY };
    struct curl_slist *list = NULL;
    CURLcode result;
    char *line = headers;
    while (*line) {
        char *end = strchr(line, '\n');
        if (!end) {
            result = CURLE_BAD_FUNCTION_ARGUMENT;
            goto done;
        }
        *end = '\0';
        struct curl_slist *next = curl_slist_append(list, line);
        if (!next) {
            result = CURLE_OUT_OF_MEMORY;
            goto done;
        }
        list = next;
        line = end + 1;
    }
#define SET(option, value) do { result = curl_easy_setopt(easy, option, value); if (result) goto done; } while (0)
    SET(CURLOPT_URL, url);
    SET(CURLOPT_PROTOCOLS_STR, "https");
    SET(CURLOPT_HTTP_VERSION, CURL_HTTP_VERSION_1_1);
    SET(CURLOPT_SSLVERSION, CURL_SSLVERSION_TLSv1_3 | CURL_SSLVERSION_MAX_TLSv1_3);
    SET(CURLOPT_SSL_EC_CURVES, "X25519MLKEM768");
    SET(CURLOPT_SSL_VERIFYPEER, 1L);
    SET(CURLOPT_SSL_VERIFYHOST, 2L);
    if (root_length)
        SET(CURLOPT_CAINFO_BLOB, &ca);
    SET(CURLOPT_SSL_SESSIONID_CACHE, 0L);
    SET(CURLOPT_FRESH_CONNECT, 1L);
    SET(CURLOPT_FORBID_REUSE, 1L);
    SET(CURLOPT_FOLLOWLOCATION, 0L);
    SET(CURLOPT_PROXY, "");
    SET(CURLOPT_HTTP_CONTENT_DECODING, 0L);
    SET(CURLOPT_PATH_AS_IS, 1L);
    SET(CURLOPT_NETRC, CURL_NETRC_IGNORED);
    SET(CURLOPT_NOSIGNAL, 1L);
    SET(CURLOPT_CONNECTTIMEOUT_MS, 5000L);
    SET(CURLOPT_TIMEOUT_MS, 300000L);
    SET(CURLOPT_HTTPHEADER, list);
    if (body_length >= 0) {
        SET(CURLOPT_POSTFIELDS, body_length ? (const char *)body : "");
        SET(CURLOPT_POSTFIELDSIZE_LARGE, (curl_off_t)body_length);
    }
    SET(CURLOPT_CUSTOMREQUEST, method);
    SET(CURLOPT_PREREQFUNCTION, before_request);
    SET(CURLOPT_PREREQDATA, &transfer);
    SET(CURLOPT_WRITEFUNCTION, receive_body);
    SET(CURLOPT_WRITEDATA, &transfer);
    SET(CURLOPT_HEADERFUNCTION, receive_header);
    SET(CURLOPT_HEADERDATA, &transfer);
    SET(CURLOPT_NOPROGRESS, 0L);
    SET(CURLOPT_XFERINFOFUNCTION, check_cancel);
    SET(CURLOPT_XFERINFODATA, &transfer);
    result = curl_easy_perform(easy);
    if (!result) {
        long code = 0;
        result = curl_easy_getinfo(easy, CURLINFO_RESPONSE_CODE, &code);
        if (!transfer.admitted || code < 200 || code > 599)
            result = CURLE_WEIRD_SERVER_REPLY;
        if (!result)
            *status = (int)code;
    }
done:
    curl_easy_cleanup(easy);
    curl_slist_free_all(list);
    return result;
}
