// For Process.daemon. .NET cannot fork, so a program that may call it has two processes from the start: this outer one, which the user started and
// waits for, and the inner one, which runs the program. When the program becomes a daemon, the inner one leaves the terminal and the outer one ends.
// Until then the two should look like one: the outer one passes on signals, stops when the inner one stops, and ends the way it ends.
//
// A pair of sockets connects them. The inner one writes a byte to it when it is a daemon, and notices there that the outer one is gone. The outer one
// writes there which signals it passes on. `kill` for a process group, `timeout`, and on macOS the terminal send theirs to both, so the inner one gets
// them twice, and leaves one out.
// See "Process.daemon" in docs/architecture.md.
#ifndef _WIN32
#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <poll.h>
#include <pthread.h>
#include <signal.h>
#include <stdint.h>
#include <spawn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/resource.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>
#ifdef __APPLE__
#include <crt_externs.h>
#include <mach-o/dyld.h>
#define environment (*_NSGetEnviron())
#else
extern char **environ;
#define environment environ
#endif

#define VARIABLE "BOULE_OUTER_PROCESS" // descriptor:outer process:its parent

// What the outer process writes for each signal: the number, and this if it does not pass it on because it is from the terminal, which sends it to both
enum { from_terminal = 0x80 };

enum { stopping = 100 }; // milliseconds in which the inner process stops by a signal that both got

static int64_t now(void) { // in milliseconds
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec * (int64_t)1000 + t.tv_nsec / 1000000;
}

// ---- the standard streams

// .NET makes a copy of each when it starts. Whoever reads from a pipe would wait for the copy, too
static int streams[16] = { 0, 1, 2 }, stream_count = 3;

// Before any Ruby code runs: a program can open the same file itself, and that is not a copy
static void find_copies(void) {
    struct stat all[3];
    for (int i = 0; i < 3; i++)
        if (fstat(i, &all[i]) != 0) all[i].st_ino = 0;
    DIR *files = opendir("/dev/fd");
    if (!files) return;
    for (struct dirent *file; (file = readdir(files));) {
        int number = atoi(file->d_name);
        struct stat it;
        int flags = number > 2 && number != dirfd(files) ? fcntl(number, F_GETFD) : -1;
        // what the user passes on to the program has no such flag
        if (flags < 0 || !(flags & FD_CLOEXEC) || fstat(number, &it) != 0) continue;
        for (int i = 0; i < 3; i++)
            if (all[i].st_ino && all[i].st_ino == it.st_ino && all[i].st_dev == it.st_dev && stream_count < 16) {
                streams[stream_count++] = number;
                break;
            }
    }
    closedir(files);
}

// They stay open: another file with such a number could be taken for one of them
static int leave_streams(void) {
    int null = open("/dev/null", O_RDWR | O_CLOEXEC);
    if (null < 0) return errno;
    for (int i = 0; i < stream_count; i++) {
        dup2(null, streams[i]);
        if (i > 2) fcntl(streams[i], F_SETFD, FD_CLOEXEC);
    }
    if (null > 2) close(null);
    return 0;
}

// ---- the outer process

static pid_t inner;
static int wake[2]; // the number of each signal, for the loop in accompany()

static void arrived(int number) {
    int saved = errno;
    unsigned char byte = number;
    (void)!write(wake[1], &byte, 1);
    errno = saved;
}

#ifdef __APPLE__
// .NET stops its own threads with SIGUSR1, see macos-signals.c
int boule_watch_usr1(void);
int boule_new_usr1(int queue);
#endif
static int usr1 = -1; // a file that can be read when some have come, on macOS

static void pass_on(int number, siginfo_t *info, void *context) {
#ifndef __APPLE__
    // Linux tells which ones are from the terminal. macOS names the program that shows the terminal, as if that had called kill
    if (info->si_code > 0) number |= from_terminal;
#endif
    arrived(number);
}

static void react(int number, void (*handler)(int), void (*passes_on)(int, siginfo_t *, void *)) {
    struct sigaction action = { .sa_flags = SA_RESTART };
    sigfillset(&action.sa_mask);
    if (passes_on) {
        action.sa_sigaction = passes_on;
        action.sa_flags |= SA_SIGINFO;
    } else {
        action.sa_handler = handler;
    }
    sigaction(number, &action, NULL);
}

// All that a program can handle, except for those of errors in the outer process itself, SIGCONT, which follows after a stop, and SIGPIPE
static const int passed_on[] = { SIGHUP, SIGINT, SIGQUIT, SIGTERM, SIGUSR2, SIGALRM, SIGVTALRM, SIGPROF, SIGTSTP, SIGWINCH, SIGURG, SIGIO, SIGSYS,
    SIGTRAP, SIGABRT, SIGXCPU, SIGXFSZ, SIGTTIN, SIGTTOU,
#ifdef __APPLE__
    SIGINFO, SIGEMT,
#else
    SIGPWR, SIGUSR1,
#endif
};

static void pass_on_signals(void) {
#ifdef __APPLE__
    usr1 = boule_watch_usr1();
#endif
    for (size_t i = 0; i < sizeof passed_on / sizeof *passed_on; i++) react(passed_on[i], NULL, pass_on);
}

static void do_as_by_default(int number) {
    sigset_t only;
    sigemptyset(&only);
    sigaddset(&only, number);
    react(number, SIG_DFL, NULL);
    pthread_sigmask(SIG_UNBLOCK, &only, NULL);
    raise(number);
}

// Whoever waits for the end of a pipe or a connection must not wait for this process, so only .NET's own files stay open. Those are not for other programs
static void close_files(void) {
    leave_streams();
    DIR *files = opendir("/dev/fd");
    if (!files) return;
    for (struct dirent *file; (file = readdir(files));) {
        int number = atoi(file->d_name);
        int flags = number > 2 && number != dirfd(files) ? fcntl(number, F_GETFD) : -1;
        if (flags >= 0 && !(flags & FD_CLOEXEC)) close(number);
    }
    closedir(files);
}

static void end_like(int status) {
    if (WIFEXITED(status)) _exit(WEXITSTATUS(status));
    struct rlimit none = { 0, 0 }; // the inner one has already written what there is to say
    setrlimit(RLIMIT_CORE, &none);
    do_as_by_default(WTERMSIG(status));
    _exit(128 + WTERMSIG(status));
}

// Waits a moment for the inner process to stop, go on or end. Returns 0 if it does not
static pid_t next_change(int *status, int milliseconds) {
    for (pid_t found;; milliseconds--) {
        found = waitpid(inner, status, WNOHANG | WUNTRACED | WCONTINUED);
        if (found != 0 || milliseconds == 0) return found;
        nanosleep(&(struct timespec) { .tv_nsec = 1000000 }, NULL);
    }
}

static int in_foreground(void) {
    int terminal = open("/dev/tty", O_RDONLY | O_CLOEXEC | O_NOCTTY);
    int right = terminal >= 0 && tcgetpgrp(terminal) == getpgrp();
    if (terminal >= 0) close(terminal);
    return right;
}

// Stops as the inner one did, until this process goes on
static void stop_like(int status) {
    while (WIFSTOPPED(status)) {
        int number = WSTOPSIG(status);
        // Shells wake both, but one after the other. If this process has already been woken, it must not stop now: nobody would wake it again
        pid_t found = next_change(&status, 10);
        if (found < 0) return;
        if (found > 0) continue;
        // The inner one used the terminal just before the shell gave it to them, as after `kill %1; fg`. The shell saw this process running and does
        // not wake anyone
        if ((number == SIGTTOU || number == SIGTTIN) && in_foreground()) {
            kill(inner, SIGCONT);
            found = next_change(&status, 100);
            if (found <= 0) return;
            continue;
        }
        do_as_by_default(number);
        if (number != SIGSTOP) react(number, NULL, pass_on);
        // SIGCONT may have been for this process only. A second one could undo a Ctrl-Z that comes right after the first, so not at once
        found = next_change(&status, 100);
        if (found == 0) kill(inner, SIGCONT);
        if (found <= 0) return;
    }
    if (!WIFCONTINUED(status)) end_like(status);
}

static void pass(int connection, int number) {
    unsigned char byte = number;
    // First this, so that the inner one knows it when the signal comes. After exec nobody reads it
    if (connection >= 0) (void)!send(connection, &byte, 1, MSG_DONTWAIT);
    if (!(number & from_terminal)) kill(inner, number);
}

// Those that stop a process by default wait. If the inner one got them, too, it stops now, and must not stop again when it goes on
static struct { int signal; int64_t until; } held[32];
static int held_count;

static void pass_held(int connection, int all) {
    int count = 0;
    while (count < held_count && (all || held[count].until <= now())) pass(connection, held[count++].signal);
    memmove(held, held + count, (held_count -= count) * sizeof *held);
}

static void pass_new(int connection) {
#ifdef __APPLE__
    for (int count = usr1 < 0 ? 0 : boule_new_usr1(usr1); count > 0; count--) pass(connection, SIGUSR1);
#endif
    unsigned char numbers[64];
    for (ssize_t count; (count = read(wake[0], numbers, sizeof numbers)) > 0;)
        for (ssize_t i = 0; i < count; i++) {
            int number = numbers[i];
            if (number == SIGTSTP || number == SIGTTIN || number == SIGTTOU) {
                if (held_count == sizeof held / sizeof *held) pass_held(connection, 1);
                held[held_count].signal = number;
                held[held_count++].until = now() + stopping;
            } else if (number != SIGCHLD) {
                pass(connection, number);
            }
        }
}

static _Noreturn void accompany(int connection) {
    struct pollfd files[] = { { .fd = connection, .events = POLLIN }, { .fd = wake[0], .events = POLLIN }, { .fd = usr1, .events = POLLIN } };
    for (;;) {
        int status;
        pid_t found;
        while ((found = waitpid(inner, &status, WNOHANG | WUNTRACED)) > 0) {
            if (WIFSTOPPED(status)) {
                pass_new(files[0].fd);
                held_count = 0;
                stop_like(status);
                continue;
            }
            char daemon;
            // it can have ended just after it became one
            if (files[0].fd >= 0 && recv(connection, &daemon, 1, MSG_DONTWAIT) == 1) _exit(0);
            end_like(status);
        }
        if (found < 0 && errno == ECHILD) _exit(1);
        pass_held(files[0].fd, 0);
        int64_t left = held_count ? held[0].until - now() : -1;
        if (poll(files, sizeof files / sizeof *files, held_count && left < 0 ? 0 : (int)left) < 0) continue;
        pass_new(files[0].fd);
        if (files[0].revents) {
            char daemon;
            ssize_t size = read(connection, &daemon, 1);
            if (size == 1) {
                pass_held(connection, 1);
                _exit(0);
            }
            if (size == 0 || errno == ECONNRESET) files[0].fd = -1; // it runs another program now, because of exec
        }
    }
}

static char *program(void) {
    static char path[PATH_MAX];
#ifdef __APPLE__
    uint32_t size = sizeof path;
    return _NSGetExecutablePath(path, &size) == 0 ? path : NULL;
#else
    ssize_t size = readlink("/proc/self/exe", path, sizeof path - 1);
    if (size <= 0) return NULL;
    path[size] = 0;
    return access(path, X_OK) == 0 ? path : "/proc/self/exe"; // it can be replaced by now
#endif
}

// What this process was started with, byte for byte, which .NET does not tell
static char **arguments(void) {
#ifdef __APPLE__
    return *_NSGetArgv();
#else
    size_t size = 0, room = 4096;
    char *text = malloc(room);
    int file = open("/proc/self/cmdline", O_RDONLY | O_CLOEXEC);
    for (ssize_t part; text && file >= 0 && (part = read(file, text + size, room - size)) != 0;) {
        if (part < 0 && errno != EINTR) break;
        if (part > 0 && (size += part) == room) text = realloc(text, room *= 2);
    }
    if (file >= 0) close(file);
    if (!text || size == 0) return NULL;
    size_t count = 0;
    for (size_t i = 0; i < size; i++) count += text[i] == 0;
    char **all = calloc(count + 1, sizeof *all);
    for (size_t i = 0; all && i < count; i++) {
        all[i] = text;
        text += strlen(text) + 1;
    }
    return all;
#endif
}

// Starts this program once more and becomes its outer process. Returns only if that is not possible: the errno.
int boule_become_outer(void) {
    char *path = program(), **args = arguments();
    int ends[2];
    if (!path || !args) return ENOENT;
    find_copies();
    if (socketpair(AF_UNIX, SOCK_STREAM, 0, ends) != 0 || pipe(wake) != 0) return errno;
    for (int i = 0; i < 2; i++) {
        fcntl(wake[i], F_SETFD, FD_CLOEXEC);
        fcntl(wake[i], F_SETFL, O_NONBLOCK);
    }
    fcntl(ends[0], F_SETFD, FD_CLOEXEC);
    char value[64];
    snprintf(value, sizeof value, "%d:%d:%d", ends[1], (int)getpid(), (int)getppid());
    setenv(VARIABLE, value, 1);
    posix_spawnattr_t attributes;
    posix_spawnattr_init(&attributes);
    sigset_t broken_pipe; // which .NET ignores
    sigemptyset(&broken_pipe);
    sigaddset(&broken_pipe, SIGPIPE);
    posix_spawnattr_setsigdefault(&attributes, &broken_pipe);
    posix_spawnattr_setflags(&attributes, POSIX_SPAWN_SETSIGDEF);
    // The handlers come after this, so that the program still sees which signals it has to ignore. If one ends this process before that, the inner one notices.
    react(SIGCHLD, arrived, NULL);
    pid_t made;
    int error = posix_spawn(&made, path, NULL, &attributes, args, environment);
    posix_spawnattr_destroy(&attributes);
    if (error) {
        react(SIGCHLD, SIG_DFL, NULL);
        unsetenv(VARIABLE);
        for (int i = 0; i < 2; i++) close(ends[i]), close(wake[i]);
        return error;
    }
    inner = made;
    pass_on_signals();
    close(ends[1]);
    close_files();
    accompany(ends[0]);
}

// ---- the inner process

static int outer = -1; // the connection to it
static volatile int leaving;
static pthread_t watcher;

// Of each signal, since it was quiet for a moment: how many came to this process, how many of these the outer one has passed on, and how many were
// for this one alone. The others can be the same as those that were passed on
static struct { int all, passed, alone, taken; int64_t last; } counts[128];
static pthread_mutex_t counting = PTHREAD_MUTEX_INITIALIZER;

static void look_at(int number) {
    int64_t time = now(), quiet = time - counts[number].last;
    // On a busy machine they can come much later than the outer process has said
    if (quiet > (counts[number].all < counts[number].passed ? 2000 : 3 * stopping)) memset(&counts[number], 0, sizeof counts[number]);
    counts[number].last = time;
}

// Returns 0 if the outer process is gone
static int read_passed(void) {
    unsigned char numbers[64];
    ssize_t size;
    while ((size = recv(outer, numbers, sizeof numbers, MSG_DONTWAIT)) > 0)
        for (ssize_t i = 0; i < size; i++) {
            int number = numbers[i] & ~from_terminal;
            look_at(number);
            if (numbers[i] & from_terminal) counts[number].alone++;
            else counts[number].passed++;
        }
    return size < 0 && (errno == EAGAIN || errno == EWOULDBLOCK || errno == EINTR);
}

// For each signal that Boule reacts to. All others do nothing, or end or stop the process anyway. Returns 1 if it is one that has already come.
int boule_signal_came_twice(int number) {
    if (number <= 0 || number >= 128) return 0;
    pthread_mutex_lock(&counting);
    if (outer >= 0) read_passed();
    look_at(number);
    int direct = ++counts[number].all - counts[number].passed - counts[number].alone;
    int different = (direct > counts[number].passed ? direct : counts[number].passed) + counts[number].alone;
    int twice = counts[number].taken >= different;
    if (!twice) counts[number].taken++;
    pthread_mutex_unlock(&counting);
    return twice;
}

// Before this process sends one to itself
void boule_signal_to_self(int number) {
    if (number <= 0 || number >= 128) return;
    pthread_mutex_lock(&counting);
    look_at(number);
    counts[number].alone++;
    pthread_mutex_unlock(&counting);
}

static void *watch(void *unused) {
    struct pollfd connection = { .fd = outer, .events = POLLIN };
    for (int there = 1; there;) {
        if (poll(&connection, 1, -1) <= 0) continue;
        pthread_mutex_lock(&counting);
        there = read_passed();
        pthread_mutex_unlock(&counting);
    }
    // as if there were only one process
    if (!leaving) kill(getpid(), SIGKILL);
    return NULL;
}

// Returns the parent of the outer process if this is the inner one, and otherwise 0. Call it once, at the start.
int boule_become_inner(void) {
    const char *value = getenv(VARIABLE);
    int file, process, parent;
    if (!value || sscanf(value, "%d:%d:%d", &file, &process, &parent) != 3) return 0;
    unsetenv(VARIABLE); // not for the programs that this one starts
    // It was killed before this one came so far. Only the outer process sets the variable, and only for this one
    if (process != getppid()) kill(getpid(), SIGKILL);
    if (fcntl(file, F_SETFD, FD_CLOEXEC) != 0) return 0;
    outer = file;
    find_copies();
    sigset_t all, before;
    sigfillset(&all);
    pthread_sigmask(SIG_SETMASK, &all, &before);
    if (pthread_create(&watcher, NULL, watch, NULL) != 0) outer = -1;
    pthread_sigmask(SIG_SETMASK, &before, NULL);
    return parent > 0 ? parent : 1;
}

static int become_daemon(int keep_directory, int keep_streams) {
    // the leader of a group cannot make a session
    if (getpgrp() == getpid() && getsid(0) != getpid()) setpgid(0, getpgid(getppid()));
    if (setsid() < 0 && getsid(0) != getpid()) return errno;
    if (!keep_directory && chdir("/") != 0) return errno;
    if (!keep_streams) {
        int error = leave_streams();
        if (error) return error;
    }
    if (outer >= 0) {
        leaving = 1;
        if (write(outer, "!", 1) != 1) return errno;
        pthread_join(watcher, NULL);
        pthread_mutex_lock(&counting);
        close(outer);
        outer = -1;
        pthread_mutex_unlock(&counting);
    }
    return 0;
}

// Returns when the outer process has ended: 0, or an errno.
int boule_become_daemon(int keep_directory, int keep_streams) {
    static pthread_mutex_t one = PTHREAD_MUTEX_INITIALIZER; // several threads can call it
    pthread_mutex_lock(&one);
    int error = become_daemon(keep_directory, keep_streams);
    pthread_mutex_unlock(&one);
    return error;
}
#endif
