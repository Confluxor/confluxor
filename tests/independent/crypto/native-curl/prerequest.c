/* Synthetic HTTPS only. The peer independently counts protected request bytes. */
#include <arpa/inet.h>
#include <curl/curl.h>
#include <openssl/ssl.h>
#include <pthread.h>
#include <signal.h>
#include <stdio.h>
#include <string.h>
#include <strings.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <unistd.h>

struct peer {
    int listener;
    SSL_CTX *tls;
    int handshake;
    size_t bytes;
    int exact_request;
};

struct admission {
    CURL *request;
    int entered;
    int hybrid;
    int classical;
};

static int admit(void *context, char *remote, char *local, int remote_port, int local_port)
{
    (void)remote;
    (void)local;
    (void)remote_port;
    (void)local_port;
    struct admission *attempt = context;
    struct curl_tlssessioninfo *session = NULL;
    ++attempt->entered;
    if (curl_easy_getinfo(attempt->request, CURLINFO_TLS_SSL_PTR, &session) != CURLE_OK ||
        session == NULL || session->backend != CURLSSLBACKEND_OPENSSL || session->internals == NULL)
        return CURL_PREREQFUNC_ABORT;

    SSL *tls = session->internals;
    const char *group = SSL_group_to_name(tls, SSL_get_negotiated_group(tls));
    if (SSL_version(tls) != TLS1_3_VERSION || SSL_session_reused(tls) || group == NULL)
        return CURL_PREREQFUNC_ABORT;
    attempt->hybrid = !strcasecmp(group, "X25519MLKEM768");
    attempt->classical = !strcasecmp(group, "X25519");
    return attempt->hybrid ? CURL_PREREQFUNC_OK : CURL_PREREQFUNC_ABORT;
}

static void *receive(void *context)
{
    struct peer *server = context;
    int accepted = accept(server->listener, NULL, NULL);
    if (accepted < 0)
        return NULL;
    struct timeval deadline = {5, 0};
    setsockopt(accepted, SOL_SOCKET, SO_RCVTIMEO, &deadline, sizeof(deadline));
    setsockopt(accepted, SOL_SOCKET, SO_SNDTIMEO, &deadline, sizeof(deadline));
    SSL *tls = SSL_new(server->tls);
    if (tls != NULL && SSL_set_fd(tls, accepted) && SSL_accept(tls) == 1) {
        server->handshake = 1;
        char request[4096] = {0};
        size_t read = 0;
        while (server->bytes < sizeof(request) - 1 &&
            SSL_read_ex(tls, request + server->bytes, sizeof(request) - server->bytes - 1, &read)) {
            server->bytes += read;
            request[server->bytes] = '\0';
            char *body = strstr(request, "\r\n\r\n");
            if (body == NULL || strlen(body + 4) < strlen("synthetic-body"))
                continue;
            server->exact_request = !strncmp(request, "POST /fixture HTTP/1.1\r\n", 24) &&
                strstr(request, "\r\nAuthorization: Bearer synthetic-only\r\n") != NULL &&
                !strcmp(body + 4, "synthetic-body");
            const char response[] = "HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n";
            size_t written;
            (void)SSL_write_ex(tls, response, sizeof(response) - 1, &written);
            break;
        }
    }
    SSL_free(tls);
    close(accepted);
    return NULL;
}

static int exercise(const char *cert, const char *key, const char *root, const char *hostname,
    const char *group, int expected)
{
    const char *post = "synthetic-body";
    struct sockaddr_in address = {.sin_family = AF_INET, .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
    socklen_t address_length = sizeof(address);
    struct peer server = {.listener = socket(AF_INET, SOCK_STREAM, 0), .tls = SSL_CTX_new(TLS_server_method())};
    CURL *request = curl_easy_init();
    struct curl_slist *headers = NULL, *resolved = NULL;
    pthread_t reader;
    int passed = 0;
    if (request == NULL || server.listener < 0 || server.tls == NULL ||
        !SSL_CTX_set_min_proto_version(server.tls, TLS1_3_VERSION) ||
        !SSL_CTX_set1_groups_list(server.tls, group) ||
        SSL_CTX_use_certificate_file(server.tls, cert, SSL_FILETYPE_PEM) != 1 ||
        SSL_CTX_use_PrivateKey_file(server.tls, key, SSL_FILETYPE_PEM) != 1 ||
        bind(server.listener, (struct sockaddr *)&address, sizeof(address)) != 0 ||
        listen(server.listener, 1) != 0 ||
        getsockname(server.listener, (struct sockaddr *)&address, &address_length) != 0)
        goto cleanup;

    char origin[128], url[128];
    snprintf(origin, sizeof(origin), "%s:%u:127.0.0.1", hostname, ntohs(address.sin_port));
    snprintf(url, sizeof(url), "https://%s:%u/fixture", hostname, ntohs(address.sin_port));
    resolved = curl_slist_append(NULL, origin);
    headers = curl_slist_append(NULL, "Authorization: Bearer synthetic-only");
    struct admission attempt = {.request = request};
#define SET(setting, value) if (curl_easy_setopt(request, setting, value) != CURLE_OK) goto cleanup
    if (headers == NULL || resolved == NULL)
        goto cleanup;
    SET(CURLOPT_URL, url);
    SET(CURLOPT_RESOLVE, resolved);
    SET(CURLOPT_CAINFO, root);
    SET(CURLOPT_SSL_VERIFYPEER, 1L);
    SET(CURLOPT_SSL_VERIFYHOST, 2L);
    SET(CURLOPT_SSLVERSION, CURL_SSLVERSION_TLSv1_3 | CURL_SSLVERSION_MAX_TLSv1_3);
    SET(CURLOPT_SSL_EC_CURVES, "X25519MLKEM768:X25519");
    SET(CURLOPT_HTTP_VERSION, CURL_HTTP_VERSION_1_1);
    SET(CURLOPT_PROXY, "");
    SET(CURLOPT_FOLLOWLOCATION, 0L);
    SET(CURLOPT_FRESH_CONNECT, 1L);
    SET(CURLOPT_FORBID_REUSE, 1L);
    SET(CURLOPT_SSL_SESSIONID_CACHE, 0L);
    SET(CURLOPT_TIMEOUT_MS, 5000L);
    SET(CURLOPT_HTTPHEADER, headers);
    SET(CURLOPT_POSTFIELDS, post);
    SET(CURLOPT_PREREQFUNCTION, admit);
    SET(CURLOPT_PREREQDATA, &attempt);
#undef SET
    if (pthread_create(&reader, NULL, receive, &server) != 0)
        goto cleanup;
    CURLcode result = curl_easy_perform(request);
    shutdown(server.listener, SHUT_RDWR);
    pthread_join(reader, NULL);
    if (expected == 1)
        passed = result == CURLE_OK && attempt.entered == 1 && attempt.hybrid &&
            server.handshake && server.exact_request;
    else if (expected == 0)
        passed = result == CURLE_ABORTED_BY_CALLBACK && attempt.entered == 1 && attempt.classical &&
            server.handshake && server.bytes == 0;
    else
        passed = result == CURLE_PEER_FAILED_VERIFICATION && attempt.entered == 0 && server.bytes == 0;

cleanup:
    curl_easy_cleanup(request);
    curl_slist_free_all(headers);
    curl_slist_free_all(resolved);
    SSL_CTX_free(server.tls);
    if (server.listener >= 0)
        close(server.listener);
    return passed;
}

int main(int argc, char **argv)
{
    if (argc != 4 || curl_global_init(CURL_GLOBAL_DEFAULT) != CURLE_OK)
        return 2;
    signal(SIGPIPE, SIG_IGN);
    int okay = exercise(argv[1], argv[2], argv[1], "fixture.invalid", "X25519MLKEM768", 1) &&
        exercise(argv[1], argv[2], argv[1], "fixture.invalid", "X25519", 0) &&
        exercise(argv[1], argv[2], argv[1], "wrong.invalid", "X25519MLKEM768", -1) &&
        exercise(argv[1], argv[2], argv[3], "fixture.invalid", "X25519MLKEM768", -1);
    curl_global_cleanup();
    if (!okay) {
        fputs("HTTPS prerequest authority assertion failed.\n", stderr);
        return 1;
    }
    puts("HTTPS prerequest authority: 4 passed, 0 failed, 0 skipped.");
    return 0;
}
