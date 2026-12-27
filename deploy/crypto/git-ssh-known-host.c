/* SPDX-License-Identifier: LicenseRef-Confluxor-Public-1.1 */
/* OpenSSH KnownHostsCommand for one independently pinned Git peer. OpenSSH
 * performs signature verification and user authentication on this connection. */
#define _DARWIN_C_SOURCE
#define _POSIX_C_SOURCE 200809L
#include <fcntl.h>
#include <stdio.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

int main(int argc, char **argv)
{
    if (argc != 8) return 1;
    if (strcmp(argv[4], "ORDER") == 0) return 0;
    if (strcmp(argv[4], "HOSTNAME") != 0 || strcmp(argv[5], argv[1]) != 0 ||
        strcmp(argv[6], "ssh-ed25519") != 0 || strcmp(argv[7], argv[2]) != 0)
        return 1;

    int fd = open(argv[3], O_RDONLY | O_NOFOLLOW | O_NONBLOCK);
    if (fd < 0) return 1;
    struct stat st;
    if (fstat(fd, &st) < 0 || !S_ISREG(st.st_mode) || st.st_uid != geteuid() ||
        (st.st_mode & 07777) != 0600 || st.st_nlink != 1 ||
        st.st_size <= 0 || st.st_size > 131072) return 1;
    FILE *log = fdopen(fd, "r");
    if (!log) return 1;
    const char prefix[] = "debug1: kex: algorithm: ";
    const char approved[] = "mlkem768x25519-sha256";
    char line[4096];
    int found = 0;
    while (fgets(line, sizeof(line), log)) {
        if (!strchr(line, '\n')) return 1;
        line[strcspn(line, "\r\n")] = 0;
        if (strncmp(line, prefix, sizeof(prefix)-1) == 0) {
            if (strcmp(line + sizeof(prefix)-1, approved) != 0) return 1;
            found = 1;
        }
    }
    if (!found || ferror(log) || fclose(log)) return 1;
    return printf("%s ssh-ed25519 %s\n", argv[1], argv[2]) > 0 ? 0 : 1;
}
