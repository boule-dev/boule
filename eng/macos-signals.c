// SIGUSR1 on macOS. .NET sends it to its own threads there to stop them for the garbage collector, so its handler has to stay. What other
// processes send is told apart by the sender, which a handler in .NET does not see, and goes to a pipe.

#ifdef __APPLE__
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <unistd.h>

enum { by_default, ignore, catch };

static struct sigaction before;
static int ends[2] = { -1, -1 };
static volatile sig_atomic_t reaction;

static void arrived(int signal, siginfo_t *info, void *context) {
    // 0: the system does not always know the sender if several signals come at once. .NET takes these for its own as well
    if (info == NULL || info->si_pid == getpid() || info->si_pid == 0) {
        if (before.sa_flags & SA_SIGINFO) before.sa_sigaction(signal, info, context);
        else if (before.sa_handler != SIG_DFL && before.sa_handler != SIG_IGN) before.sa_handler(signal);
        return;
    }
    int saved = errno;
    if (reaction == catch) {
        write(ends[1], "!", 1);
    } else if (reaction == by_default) {
        struct sigaction ends_it = { .sa_handler = SIG_DFL };
        sigaction(signal, &ends_it, NULL);
        kill(getpid(), signal);
    }
    errno = saved;
}

// Not for several threads at once. Returns the descriptor to read a byte from for each signal, or -1 and errno.
int boule_react_to_usr1(int how) {
    reaction = how;
    if (ends[0] >= 0) return ends[0];
    int made[2];
    if (pipe(made) != 0) return -1;
    for (int i = 0; i < 2; i++) fcntl(made[i], F_SETFD, FD_CLOEXEC);
    fcntl(made[1], F_SETFL, O_NONBLOCK); // a handler must not wait
    ends[1] = made[1];
    if (sigaction(SIGUSR1, NULL, &before) != 0) return -1;
    struct sigaction now = before;
    now.sa_sigaction = arrived;
    now.sa_flags |= SA_SIGINFO | SA_RESTART;
    if (sigaction(SIGUSR1, &now, NULL) != 0) return -1;
    return ends[0] = made[0];
}
#endif
