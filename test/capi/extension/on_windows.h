/* What the C library of Windows lacks and the tests use, for them only */
#include <fcntl.h>
#define F_GETFL 3
#define O_CLOEXEC 0x80 /* _O_NOINHERIT */
#define WEXITSTATUS(status) ((status) >> 8 & 0xff)
