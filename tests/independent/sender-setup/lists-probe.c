/* One step on a file, or one question about macOS's limit. The exit code is errno, and 0 means that it worked. */
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

/* macOS's own question whether a limit forbids an operation. It also answers for what only root may do. */
extern int sandbox_check(pid_t process, const char *operation, int kind, ...);

int main(int count, char **words) {
    if (count == 2) return 0;
    if (count != 3) return 64;
    const char *step = words[1], *what = words[2];
    if (!strcmp(step, "may")) return sandbox_check(getpid(), what, 0) ? EPERM : 0;
    int result = -1;
    if (!strcmp(step, "read")) result = open(what, O_RDONLY);
    if (!strcmp(step, "write")) result = open(what, O_WRONLY | O_CREAT, 0600);
    if (!strcmp(step, "mode")) result = chmod(what, 0755);
    if (!strcmp(step, "setuid")) { /* macOS drops a forbidden bit without an error. */
        struct stat now;
        result = chmod(what, 04755) || stat(what, &now) ? -1 : 0;
        if (!result && !(now.st_mode & S_ISUID)) return EPERM;
    }
    if (!strcmp(step, "flags")) result = chflags(what, 0);
    if (!strcmp(step, "folder")) result = mkdir(what, 0700);
    if (!strcmp(step, "link")) result = symlink("/etc/hosts", what);
    if (!strcmp(step, "remove-folder")) result = rmdir(what);
    if (!strcmp(step, "remove")) result = unlink(what);
    if (!strcmp(step, "signal")) result = kill(atoi(what), 0);
    return result < 0 ? errno : 0;
}
