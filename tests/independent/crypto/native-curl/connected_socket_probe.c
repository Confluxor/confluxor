/* SPDX-License-Identifier: LicenseRef-Confluxor-Public-1.1 */
/* Test only, loaded with DYLD_INSERT_LIBRARIES. Counts what the transport library does while armed: name lookups, new
 * sockets, connections, closes of the caller's descriptor, and the private copy that the library makes of it. It can also move the clocks the way a sleeping Mac or a
 * changed date would. */
#include <errno.h>
#include <fcntl.h>
#include <netdb.h>
#include <stdarg.h>
#include <stdatomic.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <time.h>
#include <unistd.h>

static atomic_int armed, watched = -1, lookups, sockets, connects, closes, copy = -1, copies, copy_closes, failed_closes;
static atomic_long monotonic_offset, date_offset;

void probe_arm(int descriptor)
{
    lookups = sockets = connects = closes = copies = copy_closes = failed_closes = 0;
    watched = descriptor;
    copy = -1;
    armed = 1;
}

void probe_disarm(void) { armed = 0; }
void probe_read(int *values)
{
    values[0] = lookups;
    values[1] = sockets;
    values[2] = connects;
    values[3] = closes;
    values[4] = copies;
    values[5] = copy_closes;
    values[6] = failed_closes;
}
void probe_sleep(long seconds) { monotonic_offset = seconds; }
void probe_date(long seconds) { date_offset = seconds; }

static int count_lookup(const char *name, const char *service, const struct addrinfo *hints, struct addrinfo **result)
{
    if (armed) {
        ++lookups;
        return EAI_NONAME; /* No real lookup leaves this Mac during the check. */
    }
    return getaddrinfo(name, service, hints, result);
}

static int count_socket(int domain, int type, int protocol)
{
    /* libcurl opens and closes one unconnected IPv6 datagram socket per handle, only to see whether IPv6 exists. */
    if (armed && !(domain == AF_INET6 && type == SOCK_DGRAM)) ++sockets;
    return socket(domain, type, protocol);
}

static int count_connect(int descriptor, const struct sockaddr *address, socklen_t length)
{
    if (armed) ++connects;
    return connect(descriptor, address, length);
}

static int count_close(int descriptor)
{
    int result = close(descriptor);
    int error = errno;
    if (armed && result) ++failed_closes; /* Closing a number twice fails here. */
    if (armed && descriptor == watched) ++closes;
    if (armed && descriptor == copy && !result) {
        ++copy_closes;
        copy = -1;
    }
    errno = error;
    return result;
}

/* Only a copy that programs started by this process cannot inherit counts. Every command here has at most one argument. */
static int count_copy(int descriptor, int command, ...)
{
    va_list arguments;
    va_start(arguments, command);
    void *argument = va_arg(arguments, void *);
    va_end(arguments);
    int result = fcntl(descriptor, command, argument);
    if (armed && descriptor == watched && command == F_DUPFD_CLOEXEC && result >= 0) {
        ++copies;
        copy = result;
    }
    return result;
}

static int move_clock(clockid_t clock, struct timespec *value)
{
    int result = clock_gettime(clock, value);
    /* These two keep counting while a Mac sleeps. CLOCK_UPTIME_RAW does not, so it stays as it is. */
    if (!result && (clock == CLOCK_MONOTONIC_RAW || clock == CLOCK_MONOTONIC)) value->tv_sec += monotonic_offset;
    if (!result && clock == CLOCK_REALTIME) value->tv_sec += date_offset;
    return result;
}

static time_t move_time(time_t *value)
{
    time_t now = time(NULL) + date_offset;
    if (value) *value = now;
    return now;
}

static int move_date(struct timeval *value, void *zone)
{
    int result = gettimeofday(value, zone);
    if (!result && value) value->tv_sec += date_offset;
    return result;
}

#define INTERPOSE(replacement, original) \
    __attribute__((used, section("__DATA,__interpose"))) static const struct { const void *new_one, *old_one; } \
        interpose_##original = { (const void *)&replacement, (const void *)&original }
INTERPOSE(count_lookup, getaddrinfo);
INTERPOSE(count_socket, socket);
INTERPOSE(count_connect, connect);
INTERPOSE(count_close, close);
INTERPOSE(count_copy, fcntl);
INTERPOSE(move_clock, clock_gettime);
INTERPOSE(move_time, time);
INTERPOSE(move_date, gettimeofday);
