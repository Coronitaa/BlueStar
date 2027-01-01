/* bs_ipc_linux.c - see bs_ipc.h. flock on ipc.lock decides the
 * primary (the kernel releases it when the process dies, so a
 * crash never leaves a stale lock); the unix socket ipc.sock
 * carries lines to the primary's listener thread, which queues
 * them in memory and acks once queued. */
#define _POSIX_C_SOURCE 200809L
#include "bs_ipc.h"

#include <errno.h>
#include <fcntl.h>
#include <pthread.h>
#include <stddef.h>
#include <stdio.h>
#include <string.h>
#include <sys/file.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/time.h>
#include <sys/types.h>
#include <sys/un.h>
#include <unistd.h>

#define BS_IPC_MAX_LINE 8192
#define BS_IPC_QUEUE_MAX 16

static const char bs_ipc_primary[] = "1";
static const char bs_ipc_secondary[] = "0";
static const char bs_ipc_ok[] = "1";

static char bs_ipc_dir[512];
static char bs_ipc_sock_path[sizeof(((struct sockaddr_un *)0)->sun_path)];
static int bs_ipc_lock_fd = -1;
static int bs_ipc_listen_fd = -1;
static int bs_ipc_is_primary = 0;
static volatile int bs_ipc_stopping = 0;

static pthread_mutex_t bs_ipc_queue_lock = PTHREAD_MUTEX_INITIALIZER;
static char bs_ipc_queue[BS_IPC_QUEUE_MAX][BS_IPC_MAX_LINE];
static int bs_ipc_queue_head = 0;
static int bs_ipc_queue_count = 0;

static _Thread_local char bs_ipc_poll_buffer[BS_IPC_MAX_LINE];

static int bs_ipc_queue_push(const char *line) {
    pthread_mutex_lock(&bs_ipc_queue_lock);
    if (bs_ipc_queue_count >= BS_IPC_QUEUE_MAX) {
        pthread_mutex_unlock(&bs_ipc_queue_lock);
        return 0;
    }
    int tail = (bs_ipc_queue_head + bs_ipc_queue_count) % BS_IPC_QUEUE_MAX;
    snprintf(bs_ipc_queue[tail], BS_IPC_MAX_LINE, "%s", line);
    bs_ipc_queue_count++;
    pthread_mutex_unlock(&bs_ipc_queue_lock);
    return 1;
}

static void *bs_ipc_listener(void *unused) {
    (void)unused;
    while (!bs_ipc_stopping) {
        int conn = accept(bs_ipc_listen_fd, NULL, NULL);
        if (conn < 0) {
            if (errno == EINTR && !bs_ipc_stopping) {
                continue;
            }
            break;
        }
        char buffer[BS_IPC_MAX_LINE];
        size_t used = 0;
        while (used + 1 < sizeof(buffer)) {
            ssize_t got = read(conn, buffer + used,
                               sizeof(buffer) - 1 - used);
            if (got <= 0) {
                break;
            }
            used += (size_t)got;
            if (memchr(buffer, '\n', used) != NULL) {
                break;
            }
        }
        buffer[used] = '\0';
        char *newline = strchr(buffer, '\n');
        if (newline) {
            *newline = '\0';
        }
        if (buffer[0] != '\0' && bs_ipc_queue_push(buffer)) {
            const char ack[] = "ok\n";
            ssize_t sent = write(conn, ack, sizeof(ack) - 1);
            (void)sent;
        }
        close(conn);
    }
    return NULL;
}

static int bs_ipc_set_paths(const char *dir) {
    if (!dir || dir[0] == '\0' || strlen(dir) >= sizeof(bs_ipc_dir)) {
        return 0;
    }
    snprintf(bs_ipc_dir, sizeof(bs_ipc_dir), "%s", dir);
    int written = snprintf(bs_ipc_sock_path, sizeof(bs_ipc_sock_path),
                           "%s/ipc.sock", dir);
    return written > 0 && written < (int)sizeof(bs_ipc_sock_path);
}

const char *bs_ipc_try_acquire(const char *dir) {
    if (bs_ipc_is_primary) {
        return bs_ipc_primary;
    }
    if (!bs_ipc_set_paths(dir)) {
        return NULL;
    }
    if (mkdir(bs_ipc_dir, 0700) != 0 && errno != EEXIST) {
        return NULL;
    }
    char lock_path[560];
    if (snprintf(lock_path, sizeof(lock_path), "%s/ipc.lock",
                 bs_ipc_dir) >= (int)sizeof(lock_path)) {
        return NULL;
    }
    int fd = open(lock_path, O_CREAT | O_RDWR, 0600);
    if (fd < 0) {
        return NULL;
    }
    if (flock(fd, LOCK_EX | LOCK_NB) != 0) {
        close(fd);
        return errno == EWOULDBLOCK ? bs_ipc_secondary : NULL;
    }
    /* Primary: any socket file left is from a dead process (the
     * flock proves no live primary), so unlink + bind is safe. */
    unlink(bs_ipc_sock_path);
    int listen_fd = socket(AF_UNIX, SOCK_STREAM, 0);
    if (listen_fd < 0) {
        close(fd);
        return NULL;
    }
    struct sockaddr_un address;
    memset(&address, 0, sizeof(address));
    address.sun_family = AF_UNIX;
    snprintf(address.sun_path, sizeof(address.sun_path), "%s",
             bs_ipc_sock_path);
    if (bind(listen_fd, (struct sockaddr *)&address,
             sizeof(address)) != 0 ||
        listen(listen_fd, 8) != 0) {
        close(listen_fd);
        close(fd);
        return NULL;
    }
    chmod(bs_ipc_sock_path, 0600);
    bs_ipc_lock_fd = fd;
    bs_ipc_listen_fd = listen_fd;
    bs_ipc_stopping = 0;
    pthread_t thread;
    if (pthread_create(&thread, NULL, bs_ipc_listener, NULL) != 0) {
        close(listen_fd);
        unlink(bs_ipc_sock_path);
        close(fd);
        bs_ipc_lock_fd = -1;
        bs_ipc_listen_fd = -1;
        return NULL;
    }
    pthread_detach(thread);
    bs_ipc_is_primary = 1;
    return bs_ipc_primary;
}

const char *bs_ipc_send(const char *line) {
    if (!line || line[0] == '\0' || strlen(line) >= BS_IPC_MAX_LINE ||
        strchr(line, '\n') != NULL || bs_ipc_sock_path[0] == '\0') {
        return NULL;
    }
    int fd = socket(AF_UNIX, SOCK_STREAM, 0);
    if (fd < 0) {
        return NULL;
    }
    struct timeval timeout;
    timeout.tv_sec = 2;
    timeout.tv_usec = 0;
    setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &timeout, sizeof(timeout));
    setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &timeout, sizeof(timeout));
    struct sockaddr_un address;
    memset(&address, 0, sizeof(address));
    address.sun_family = AF_UNIX;
    snprintf(address.sun_path, sizeof(address.sun_path), "%s",
             bs_ipc_sock_path);
    if (connect(fd, (struct sockaddr *)&address, sizeof(address)) != 0) {
        close(fd);
        return NULL;
    }
    char buffer[BS_IPC_MAX_LINE + 2];
    int written = snprintf(buffer, sizeof(buffer), "%s\n", line);
    if (written <= 0 || write(fd, buffer, (size_t)written) != written) {
        close(fd);
        return NULL;
    }
    char ack[8];
    ssize_t got = read(fd, ack, sizeof(ack) - 1);
    close(fd);
    if (got >= 2 && ack[0] == 'o' && ack[1] == 'k') {
        return bs_ipc_ok;
    }
    return NULL;
}

const char *bs_ipc_poll(void) {
    pthread_mutex_lock(&bs_ipc_queue_lock);
    if (bs_ipc_queue_count == 0) {
        pthread_mutex_unlock(&bs_ipc_queue_lock);
        return NULL;
    }
    snprintf(bs_ipc_poll_buffer, sizeof(bs_ipc_poll_buffer), "%s",
             bs_ipc_queue[bs_ipc_queue_head]);
    bs_ipc_queue_head = (bs_ipc_queue_head + 1) % BS_IPC_QUEUE_MAX;
    bs_ipc_queue_count--;
    pthread_mutex_unlock(&bs_ipc_queue_lock);
    return bs_ipc_poll_buffer;
}

const char *bs_ipc_release(void) {
    if (!bs_ipc_is_primary) {
        return NULL;
    }
    bs_ipc_stopping = 1;
    bs_ipc_is_primary = 0;
    if (bs_ipc_listen_fd >= 0) {
        /* Wake the listener so it observes the stop flag. */
        int wake = socket(AF_UNIX, SOCK_STREAM, 0);
        if (wake >= 0) {
            struct sockaddr_un address;
            memset(&address, 0, sizeof(address));
            address.sun_family = AF_UNIX;
            snprintf(address.sun_path, sizeof(address.sun_path), "%s",
                     bs_ipc_sock_path);
            int ignored = connect(wake, (struct sockaddr *)&address,
                                  sizeof(address));
            (void)ignored;
            close(wake);
        }
        close(bs_ipc_listen_fd);
        bs_ipc_listen_fd = -1;
    }
    unlink(bs_ipc_sock_path);
    if (bs_ipc_lock_fd >= 0) {
        close(bs_ipc_lock_fd);
        bs_ipc_lock_fd = -1;
    }
    return bs_ipc_ok;
}
