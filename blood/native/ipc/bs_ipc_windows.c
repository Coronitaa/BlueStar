/* bs_ipc_windows.c - see bs_ipc.h. Mutex decides the primary;
 * the duplex named pipe carries lines to the primary's listener
 * thread, which queues them in memory and acks once queued.
 * Names are Blood's own, not the .NET mutex/pipe (see header). */
#include "bs_ipc.h"

#include <stdio.h>
#include <string.h>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#define BS_IPC_MAX_LINE 8192
#define BS_IPC_QUEUE_MAX 16
#define BS_IPC_MUTEX_NAME "Global\\BlueStar_Blood_SingleInstance"
#define BS_IPC_PIPE_NAME "\\\\.\\pipe\\BlueStar_Blood_Ipc"

static const char bs_ipc_primary[] = "1";
static const char bs_ipc_secondary[] = "0";
static const char bs_ipc_ok[] = "1";

static HANDLE bs_ipc_mutex = NULL;
static int bs_ipc_is_primary = 0;
static volatile LONG bs_ipc_stopping = 0;

static CRITICAL_SECTION bs_ipc_queue_lock;
static int bs_ipc_queue_lock_ready = 0;
static char bs_ipc_queue[BS_IPC_QUEUE_MAX][BS_IPC_MAX_LINE];
static int bs_ipc_queue_head = 0;
static int bs_ipc_queue_count = 0;

#if defined(_MSC_VER)
#define BS_IPC_THREAD_LOCAL __declspec(thread)
#else
#define BS_IPC_THREAD_LOCAL _Thread_local
#endif
static BS_IPC_THREAD_LOCAL char bs_ipc_poll_buffer[BS_IPC_MAX_LINE];

static int bs_ipc_queue_push(const char *line) {
    EnterCriticalSection(&bs_ipc_queue_lock);
    if (bs_ipc_queue_count >= BS_IPC_QUEUE_MAX) {
        LeaveCriticalSection(&bs_ipc_queue_lock);
        return 0;
    }
    int tail = (bs_ipc_queue_head + bs_ipc_queue_count) % BS_IPC_QUEUE_MAX;
    snprintf(bs_ipc_queue[tail], BS_IPC_MAX_LINE, "%s", line);
    bs_ipc_queue_count++;
    LeaveCriticalSection(&bs_ipc_queue_lock);
    return 1;
}

static DWORD WINAPI bs_ipc_listener(LPVOID unused) {
    (void)unused;
    while (!bs_ipc_stopping) {
        HANDLE pipe = CreateNamedPipeA(
            BS_IPC_PIPE_NAME, PIPE_ACCESS_DUPLEX,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT, 1,
            BS_IPC_MAX_LINE, BS_IPC_MAX_LINE, 0, NULL);
        if (pipe == INVALID_HANDLE_VALUE) {
            Sleep(250);
            continue;
        }
        BOOL connected = ConnectNamedPipe(pipe, NULL);
        if (!connected && GetLastError() != ERROR_PIPE_CONNECTED) {
            CloseHandle(pipe);
            continue;
        }
        char buffer[BS_IPC_MAX_LINE];
        DWORD used = 0;
        while (used + 1 < sizeof(buffer)) {
            DWORD got = 0;
            if (!ReadFile(pipe, buffer + used,
                          (DWORD)(sizeof(buffer) - 1 - used), &got,
                          NULL) ||
                got == 0) {
                break;
            }
            used += got;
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
            DWORD sent = 0;
            WriteFile(pipe, "ok\n", 3, &sent, NULL);
            FlushFileBuffers(pipe);
        }
        DisconnectNamedPipe(pipe);
        CloseHandle(pipe);
    }
    return 0;
}

const char *bs_ipc_try_acquire(const char *dir) {
    if (bs_ipc_is_primary) {
        return bs_ipc_primary;
    }
    if (!dir || dir[0] == '\0') {
        return NULL;
    }
    if (!bs_ipc_queue_lock_ready) {
        InitializeCriticalSection(&bs_ipc_queue_lock);
        bs_ipc_queue_lock_ready = 1;
    }
    HANDLE mutex = CreateMutexA(NULL, TRUE, BS_IPC_MUTEX_NAME);
    if (!mutex) {
        return NULL;
    }
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        CloseHandle(mutex);
        return bs_ipc_secondary;
    }
    bs_ipc_mutex = mutex;
    bs_ipc_stopping = 0;
    HANDLE thread = CreateThread(NULL, 0, bs_ipc_listener, NULL, 0, NULL);
    if (!thread) {
        ReleaseMutex(bs_ipc_mutex);
        CloseHandle(bs_ipc_mutex);
        bs_ipc_mutex = NULL;
        return NULL;
    }
    CloseHandle(thread);
    bs_ipc_is_primary = 1;
    return bs_ipc_primary;
}

const char *bs_ipc_send(const char *line) {
    if (!line || line[0] == '\0' || strlen(line) >= BS_IPC_MAX_LINE ||
        strchr(line, '\n') != NULL) {
        return NULL;
    }
    if (!WaitNamedPipeA(BS_IPC_PIPE_NAME, 2000)) {
        return NULL;
    }
    HANDLE pipe = CreateFileA(BS_IPC_PIPE_NAME,
                              GENERIC_READ | GENERIC_WRITE, 0, NULL,
                              OPEN_EXISTING, 0, NULL);
    if (pipe == INVALID_HANDLE_VALUE) {
        return NULL;
    }
    char buffer[BS_IPC_MAX_LINE + 2];
    int written = snprintf(buffer, sizeof(buffer), "%s\n", line);
    DWORD sent = 0;
    int ok = written > 0 &&
             WriteFile(pipe, buffer, (DWORD)written, &sent, NULL) &&
             sent == (DWORD)written;
    char ack[8];
    DWORD got = 0;
    if (ok) {
        ok = ReadFile(pipe, ack, sizeof(ack) - 1, &got, NULL) &&
             got >= 2 && ack[0] == 'o' && ack[1] == 'k';
    }
    CloseHandle(pipe);
    return ok ? bs_ipc_ok : NULL;
}

const char *bs_ipc_poll(void) {
    if (!bs_ipc_queue_lock_ready) {
        return NULL;
    }
    EnterCriticalSection(&bs_ipc_queue_lock);
    if (bs_ipc_queue_count == 0) {
        LeaveCriticalSection(&bs_ipc_queue_lock);
        return NULL;
    }
    snprintf(bs_ipc_poll_buffer, sizeof(bs_ipc_poll_buffer), "%s",
             bs_ipc_queue[bs_ipc_queue_head]);
    bs_ipc_queue_head = (bs_ipc_queue_head + 1) % BS_IPC_QUEUE_MAX;
    bs_ipc_queue_count--;
    LeaveCriticalSection(&bs_ipc_queue_lock);
    return bs_ipc_poll_buffer;
}

const char *bs_ipc_release(void) {
    if (!bs_ipc_is_primary) {
        return NULL;
    }
    bs_ipc_stopping = 1;
    bs_ipc_is_primary = 0;
    /* Wake the listener so it observes the stop flag. */
    HANDLE wake = CreateFileA(BS_IPC_PIPE_NAME, GENERIC_WRITE, 0, NULL,
                              OPEN_EXISTING, 0, NULL);
    if (wake != INVALID_HANDLE_VALUE) {
        CloseHandle(wake);
    }
    if (bs_ipc_mutex) {
        ReleaseMutex(bs_ipc_mutex);
        CloseHandle(bs_ipc_mutex);
        bs_ipc_mutex = NULL;
    }
    return bs_ipc_ok;
}
