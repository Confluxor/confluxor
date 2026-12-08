/* Disposable OpenSSL peer. Actual protected bytes are checked by the driver. */
#include <openssl/ssl.h>
#include <errno.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <unistd.h>

int main(int argc, char **argv)
{
    if (argc != 5)
        return 2;
    signal(SIGPIPE, SIG_IGN);
    SSL_CTX *context = SSL_CTX_new(TLS_server_method());
    if (!context || !SSL_CTX_set_min_proto_version(context, TLS1_3_VERSION) ||
        !SSL_CTX_set1_groups_list(context, argv[4]) ||
        SSL_CTX_use_certificate_file(context, argv[2], SSL_FILETYPE_PEM) != 1 ||
        SSL_CTX_use_PrivateKey_file(context, argv[3], SSL_FILETYPE_PEM) != 1)
        return 2;
    int client = accept(atoi(argv[1]), NULL, NULL);
    if (client < 0)
        return 2;
    struct timeval deadline = { 7, 0 };
    setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, &deadline, sizeof(deadline));
    setsockopt(client, SOL_SOCKET, SO_SNDTIMEO, &deadline, sizeof(deadline));
    SSL *tls = SSL_new(context);
    if (!tls || !SSL_set_fd(tls, client))
        return 2;
    if (SSL_accept(tls) == 1) {
        char buffer[4096] = { 0 };
        size_t used = 0, count = 0;
        while (used < sizeof(buffer) - 1 && SSL_read_ex(tls, buffer + used, sizeof(buffer) - 1 - used, &count)) {
            used += count;
            const char *body = strstr(buffer, "\r\n\r\n");
            if (body && used - (size_t)(body + 4 - buffer) >= strlen("{\"fixture\":true}")) {
                const char response[] = "HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nexact";
                SSL_write_ex(tls, response, sizeof(response) - 1, &count);
                break;
            }
        }
        fwrite(buffer, 1, used, stdout);
    }
    SSL_free(tls);
    SSL_CTX_free(context);
    close(client);
    return 0;
}
