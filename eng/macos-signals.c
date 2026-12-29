// SIGUSR1 on macOS. .NET sends it to its own threads there to stop them for the garbage collector, so a handler of .NET has to stay, and it cannot
// tell which ones are for the program: macOS notes the sender of a signal once for the whole process, so if several come at the same time, a handler
// sees none, or a wrong one. But .NET uses pthread_kill, and a kqueue only counts what is sent to the process.

#ifdef __APPLE__
#include <errno.h>
#include <fcntl.h>
#include <poll.h>
#include <signal.h>
#include <sys/event.h>
#include <unistd.h>

static struct sigaction of_net;

static void arrived(int signal, siginfo_t *info, void *context) {
    // One of .NET's own can look like one of another process. .NET would ignore it, not send another one and wait for the thread forever. One too many
    // does no harm
    if (info != NULL) info->si_pid = getpid();
    if (of_net.sa_flags & SA_SIGINFO) of_net.sa_sigaction(signal, info, context);
    else if (of_net.sa_handler != SIG_DFL && of_net.sa_handler != SIG_IGN) of_net.sa_handler(signal);
}

// From now on SIGUSR1 does nothing by itself. Returns the kqueue that counts it, or -1 and errno. Not for several threads at once.
int boule_watch_usr1(void) {
    static int queue = -1;
    if (queue >= 0) return queue;
    int made = kqueue();
    if (made < 0) return -1;
    fcntl(made, F_SETFD, FD_CLOEXEC);
    struct kevent event;
    EV_SET(&event, SIGUSR1, EVFILT_SIGNAL, EV_ADD, 0, 0, NULL);
    if (kevent(made, &event, 1, NULL, 0, NULL) == 0 && sigaction(SIGUSR1, NULL, &of_net) == 0) {
        struct sigaction now = of_net;
        now.sa_sigaction = arrived;
        now.sa_flags |= SA_SIGINFO | SA_RESTART;
        if (sigaction(SIGUSR1, &now, NULL) == 0) return queue = made;
    }
    int error = errno;
    close(made);
    errno = error;
    return -1;
}

// Waits until boule_new_usr1 has something to tell. Returns 0 if that is not possible.
int boule_wait_for_usr1(int queue) {
    struct pollfd file = { .fd = queue, .events = POLLIN };
    int ready;
    while ((ready = poll(&file, 1, -1)) < 0 && errno == EINTR) {}
    return ready > 0 && !(file.revents & (POLLERR | POLLNVAL));
}

// How many have come since the last call
int boule_new_usr1(int queue) {
    struct kevent event;
    struct timespec none = { 0, 0 };
    return kevent(queue, NULL, 0, &event, 1, &none) == 1 && !(event.flags & EV_ERROR) ? (int)event.data : 0;
}
#endif
