/* SPDX-License-Identifier: LicenseRef-Confluxor-Public-1.1 */
/* A normal transfer never asks libcurl for a second connection, so this makes it ask. The bridge's own two socket
 * callbacks are given to a real libcurl handle, which then performs two transfers that each need a fresh connection.
 * Plain HTTP over a local socket pair: only the handover is under test here. */
#include "../../../../deploy/crypto/hybrid-curl.c"
#include <pthread.h>
#include <stdio.h>

static void *answer_once(void *state)
{
    char request[4096];
    int peer = *(int *)state;
    static const char reply[] = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
    if (read(peer, request, sizeof(request)) > 0 && write(peer, reply, sizeof(reply) - 1) < 0)
        perror("write");
    return NULL;
}

int main(void)
{
    int pair[2];
    pthread_t thread;
    if (ox_curl_initialize() != 1 || socketpair(AF_UNIX, SOCK_STREAM, 0, pair) ||
        pthread_create(&thread, NULL, answer_once, &pair[1]))
        return 2;
    struct connected_socket connected = { pair[0], 0 };
    struct curl_slist *address = curl_slist_append(NULL, CONNECTED_ADDRESS);
    CURL *easy = curl_easy_init();
    curl_easy_setopt(easy, CURLOPT_URL, "http://api.openai.com:443/");
    curl_easy_setopt(easy, CURLOPT_PROXY, "");
    curl_easy_setopt(easy, CURLOPT_RESOLVE, address);
    curl_easy_setopt(easy, CURLOPT_FRESH_CONNECT, 1L);
    curl_easy_setopt(easy, CURLOPT_FORBID_REUSE, 1L);
    curl_easy_setopt(easy, CURLOPT_TIMEOUT_MS, 5000L);
    curl_easy_setopt(easy, CURLOPT_OPENSOCKETFUNCTION, hand_over_socket);
    curl_easy_setopt(easy, CURLOPT_OPENSOCKETDATA, &connected);
    curl_easy_setopt(easy, CURLOPT_SOCKOPTFUNCTION, already_connected);
    CURLcode first = curl_easy_perform(easy);
    pthread_join(thread, NULL);
    /* Put another file at the same number: a second handover would now use a descriptor that is not ours. */
    int stranger = dup(pair[1]);
    CURLcode second = curl_easy_perform(easy);
    int untouched = stranger == pair[0] && fcntl(stranger, F_GETFD) != -1;
    curl_easy_cleanup(easy);
    curl_slist_free_all(address);
    printf("first=%d second=%d stranger_untouched=%d\n", first, second, untouched);
    return first == CURLE_OK && second == CURLE_COULDNT_CONNECT && untouched ? 0 : 1;
}
