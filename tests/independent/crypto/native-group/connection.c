/* Test the selected group on the same OpenSSL connection that sends synthetic bytes.
 * The peer uses in-memory BIOs so the test does not open a socket or use a host trust store. */
#include <stdio.h>
#include <string.h>
#include <openssl/ssl.h>

static int exercise(const char *certificate, const char *key, const char *root,
                    const char *host, const char *peer_group, int expected)
{
    SSL_CTX *client_ctx = SSL_CTX_new(TLS_client_method());
    SSL_CTX *server_ctx = SSL_CTX_new(TLS_server_method());
    SSL *client = NULL, *server = NULL;
    BIO *client_bio = NULL, *server_bio = NULL;
    int result = 0;
    if (!client_ctx || !server_ctx ||
        !SSL_CTX_set_min_proto_version(client_ctx, TLS1_3_VERSION) ||
        !SSL_CTX_set_min_proto_version(server_ctx, TLS1_3_VERSION) ||
        !SSL_CTX_load_verify_locations(client_ctx, root, NULL) ||
        !SSL_CTX_use_certificate_file(server_ctx, certificate, SSL_FILETYPE_PEM) ||
        !SSL_CTX_use_PrivateKey_file(server_ctx, key, SSL_FILETYPE_PEM) ||
        !SSL_CTX_check_private_key(server_ctx) ||
        !SSL_CTX_set1_groups_list(client_ctx, "X25519MLKEM768:X25519") ||
        !SSL_CTX_set1_groups_list(server_ctx, peer_group))
        goto done;

    SSL_CTX_set_verify(client_ctx, SSL_VERIFY_PEER, NULL);
    SSL_CTX_set_options(server_ctx, SSL_OP_NO_TICKET);
    client = SSL_new(client_ctx);
    server = SSL_new(server_ctx);
    if (!client || !server || !X509_VERIFY_PARAM_set1_host(SSL_get0_param(client), host, 0) ||
        !SSL_set_tlsext_host_name(client, host) ||
        !BIO_new_bio_pair(&client_bio, 0, &server_bio, 0))
        goto done;

    SSL_set_bio(client, client_bio, client_bio);
    SSL_set_bio(server, server_bio, server_bio);
    client_bio = server_bio = NULL;
    SSL_set_connect_state(client);
    SSL_set_accept_state(server);

    for (int i = 0; i < 16 && !SSL_is_init_finished(client); ++i) {
        int status = SSL_do_handshake(client);
        if (status != 1 && SSL_get_error(client, status) != SSL_ERROR_WANT_READ) {
            result = expected == -1 && SSL_get_verify_result(client) != X509_V_OK;
            goto done;
        }
        status = SSL_do_handshake(server);
        if (status != 1 && SSL_get_error(server, status) != SSL_ERROR_WANT_READ)
            goto done;
    }

    if (!SSL_is_init_finished(client) || !SSL_is_init_finished(server) ||
        SSL_get_verify_result(client) != X509_V_OK)
        goto done;
    const char *selected = SSL_group_to_name(client, SSL_get_negotiated_group(client));
    const char *observed = SSL_group_to_name(server, SSL_get_negotiated_group(server));
    if (!selected || !observed || strcmp(selected, observed))
        goto done;

    if (strcmp(selected, "X25519MLKEM768")) {
        /* An authenticated classical peer is still refused before sending application bytes. */
        result = expected == 0 && (!strcmp(selected, "x25519") || !strcmp(selected, "X25519")) &&
            !SSL_pending(server);
        goto done;
    }
    const char request[] = "GET /fixture HTTP/1.1\r\nHost: fixture.invalid\r\n\r\n";
    char received[sizeof(request)];
    size_t written, read;
    result = expected == 1 && SSL_write_ex(client, request, sizeof(request) - 1, &written) &&
        written == sizeof(request) - 1 && SSL_read_ex(server, received, sizeof(received), &read) &&
        read == written && !memcmp(received, request, read);
done:
    BIO_free(client_bio);
    BIO_free(server_bio);
    SSL_free(client);
    SSL_free(server);
    SSL_CTX_free(client_ctx);
    SSL_CTX_free(server_ctx);
    return result;
}

int main(int argc, char **argv)
{
    if (argc != 4)
        return 2;
    const char *cert = argv[1], *key = argv[2], *other_root = argv[3];
    if (!exercise(cert, key, cert, "fixture.invalid", "X25519MLKEM768", 1) ||
        !exercise(cert, key, cert, "fixture.invalid", "X25519", 0) ||
        !exercise(cert, key, cert, "other.invalid", "X25519MLKEM768", -1) ||
        !exercise(cert, key, other_root, "fixture.invalid", "X25519MLKEM768", -1)) {
        fprintf(stderr, "OpenSSL connection group check failed.\n");
        return 1;
    }
    puts("OpenSSL connection group: 4 passed, 0 failed, 0 skipped.");
    return 0;
}
