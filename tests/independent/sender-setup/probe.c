/* One network or program step, so that the checks can try macOS's limit on it. The exit code is errno, and 0 means that it worked. */
#include <arpa/inet.h>
#include <errno.h>
#include <fcntl.h>
#include <netdb.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <unistd.h>

static int code(int result) { return result == 0 || errno == EINPROGRESS ? 0 : errno; }

int main(int count, char **words) {
    if (count == 1) return 0;
    if (count == 3 && !strcmp(words[1], "exec")) { execl(words[2], words[2], (char *)0); return errno; }
    if (count == 3) {
        struct sockaddr_un path = {.sun_family = AF_UNIX};
        strlcpy(path.sun_path, words[2], sizeof path.sun_path);
        int s = socket(AF_UNIX, SOCK_STREAM, 0);
        return code(strcmp(words[1], "bind") ? connect(s, (void *)&path, sizeof path) : bind(s, (void *)&path, sizeof path));
    }
    if (count != 4) return 64;
    if (!strcmp(words[1], "name")) { struct addrinfo *found; return getaddrinfo(words[2], "1", 0, &found) ? 1 : 0; }
    struct sockaddr_in at = {.sin_family = AF_INET, .sin_port = htons(atoi(words[3]))};
    inet_pton(AF_INET, words[2], &at.sin_addr);
    if (!strcmp(words[1], "udp")) {
        int s = socket(AF_INET, SOCK_DGRAM, 0);
        return sendto(s, "x", 1, 0, (void *)&at, sizeof at) == 1 ? 0 : errno;
    }
    int s = socket(AF_INET, SOCK_STREAM, 0);
    fcntl(s, F_SETFL, O_NONBLOCK);
    if (strcmp(words[1], "listen")) return code(connect(s, (void *)&at, sizeof at));
    return code(bind(s, (void *)&at, sizeof at)) ?: code(listen(s, 1));
}
