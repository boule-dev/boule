/* What ruby/win32.h declares, for extensions that are machine code on Windows. Part of boule.c. The macros there replace a few functions of the C library with these.
   Files have the numbers of the C library, ucrtbase, which Boule uses as well. A socket has one, too, but it is that of NUL: only Boule knows which socket that is. */

/* These have to call what they replace */
#undef clock_gettime
#undef clock_getres
#undef stat
#undef fstat
#undef lstat
#undef access
#undef stati128
#undef FD_SET
#undef mmap
#undef munmap
#undef mprotect
#undef errno
#define errno (*_errno())
#include <sys/file.h>
#include <io.h>
#include <windows.h>

/* This file names some functions of the system itself, at its end. So here it looks up the system's own */
static FARPROC own(const char *library, const char *name) { return GetProcAddress(LoadLibraryA(library), name); }
#define WINSOCK(name) ((__typeof__(&name))own("ws2_32.dll", #name))
#undef accept
#define accept(...) WINSOCK(accept)(__VA_ARGS__)
#undef bind
#define bind(...) WINSOCK(bind)(__VA_ARGS__)
#undef connect
#define connect(...) WINSOCK(connect)(__VA_ARGS__)
#undef getpeername
#define getpeername(...) WINSOCK(getpeername)(__VA_ARGS__)
#undef getsockname
#define getsockname(...) WINSOCK(getsockname)(__VA_ARGS__)
#undef getsockopt
#define getsockopt(...) WINSOCK(getsockopt)(__VA_ARGS__)
#undef ioctlsocket
#define ioctlsocket(...) WINSOCK(ioctlsocket)(__VA_ARGS__)
#undef listen
#define listen(...) WINSOCK(listen)(__VA_ARGS__)
#undef recv
#define recv(...) WINSOCK(recv)(__VA_ARGS__)
#undef recvfrom
#define recvfrom(...) WINSOCK(recvfrom)(__VA_ARGS__)
#undef select
#define select(...) WINSOCK(select)(__VA_ARGS__)
#undef send
#define send(...) WINSOCK(send)(__VA_ARGS__)
#undef sendto
#define sendto(...) WINSOCK(sendto)(__VA_ARGS__)
#undef setsockopt
#define setsockopt(...) WINSOCK(setsockopt)(__VA_ARGS__)
#undef shutdown
#define shutdown(...) WINSOCK(shutdown)(__VA_ARGS__)
#undef socket
#define socket(...) WINSOCK(socket)(__VA_ARGS__)
#undef gethostbyaddr
#define gethostbyaddr(...) WINSOCK(gethostbyaddr)(__VA_ARGS__)
#undef gethostbyname
#define gethostbyname(...) WINSOCK(gethostbyname)(__VA_ARGS__)
#undef gethostname
#define gethostname(...) WINSOCK(gethostname)(__VA_ARGS__)
#undef getprotobyname
#define getprotobyname(...) WINSOCK(getprotobyname)(__VA_ARGS__)
#undef getprotobynumber
#define getprotobynumber(...) WINSOCK(getprotobynumber)(__VA_ARGS__)
#undef getservbyname
#define getservbyname(...) WINSOCK(getservbyname)(__VA_ARGS__)
#undef getservbyport
#define getservbyport(...) WINSOCK(getservbyport)(__VA_ARGS__)
#undef inet_ntop
#define inet_ntop(...) WINSOCK(inet_ntop)(__VA_ARGS__)
#undef inet_pton
#define inet_pton(...) WINSOCK(inet_pton)(__VA_ARGS__)
#undef _get_osfhandle
#define _get_osfhandle(file) ((__typeof__(&_get_osfhandle))own("ucrtbase.dll", "_get_osfhandle"))(file)

long long boule_socket_of(int file); /* the system's handle, or -1 */
int boule_socket_number(long long socket);
int boule_socket_forget(int file);

/* Otherwise the C library ends the program, for example for the number of a file that is not open. Ruby has the same */
static void ignore(const wchar_t *text, const wchar_t *function, const wchar_t *file, unsigned int line, uintptr_t reserved) {}
static void start_windows(void) { _set_invalid_parameter_handler(ignore); }

static int fail(int error) { errno = error; return -1; }

/* Errors of Windows as those of C */
int rb_w32_map_errno(DWORD error)
{
  static const struct { unsigned short windows, c; } all[] = {
    {ERROR_INVALID_FUNCTION, EINVAL}, {ERROR_FILE_NOT_FOUND, ENOENT}, {ERROR_PATH_NOT_FOUND, ENOENT}, {ERROR_TOO_MANY_OPEN_FILES, EMFILE}, {ERROR_ACCESS_DENIED, EACCES},
    {ERROR_INVALID_HANDLE, EBADF}, {ERROR_NOT_ENOUGH_MEMORY, ENOMEM}, {ERROR_OUTOFMEMORY, ENOMEM}, {ERROR_INVALID_DRIVE, ENOENT}, {ERROR_CURRENT_DIRECTORY, EACCES},
    {ERROR_NOT_SAME_DEVICE, EXDEV}, {ERROR_NO_MORE_FILES, ENOENT}, {ERROR_WRITE_PROTECT, EROFS}, {ERROR_NOT_READY, EAGAIN}, {ERROR_SHARING_VIOLATION, EACCES},
    {ERROR_LOCK_VIOLATION, EACCES}, {ERROR_HANDLE_DISK_FULL, ENOSPC}, {ERROR_BAD_NETPATH, ENOENT}, {ERROR_BAD_NET_NAME, ENOENT}, {ERROR_FILE_EXISTS, EEXIST},
    {ERROR_CANNOT_MAKE, EACCES}, {ERROR_INVALID_PARAMETER, EINVAL}, {ERROR_NO_PROC_SLOTS, EAGAIN}, {ERROR_BROKEN_PIPE, EPIPE}, {ERROR_DISK_FULL, ENOSPC},
    {ERROR_INVALID_NAME, ENOENT}, {ERROR_DIR_NOT_EMPTY, ENOTEMPTY}, {ERROR_BAD_PATHNAME, ENOENT}, {ERROR_ALREADY_EXISTS, EEXIST}, {ERROR_NOT_SUPPORTED, ENOSYS},
    {ERROR_PIPE_BUSY, EAGAIN}, {ERROR_NO_DATA, EPIPE}, {ERROR_PIPE_NOT_CONNECTED, EPIPE}, {ERROR_OPERATION_ABORTED, EINTR}, {ERROR_DIRECTORY, ENOTDIR},
    {ERROR_NOT_A_REPARSE_POINT, EINVAL}, {ERROR_PRIVILEGE_NOT_HELD, EPERM}, {ERROR_BAD_EXE_FORMAT, ENOEXEC}, {ERROR_FILENAME_EXCED_RANGE, ENAMETOOLONG},
    {WSAEINTR, EINTR}, {WSAEBADF, EBADF}, {WSAEACCES, EACCES}, {WSAEFAULT, EFAULT}, {WSAEINVAL, EINVAL}, {WSAEMFILE, EMFILE},
    {WSAEWOULDBLOCK, EWOULDBLOCK}, {WSAEINPROGRESS, EINPROGRESS}, {WSAEALREADY, EALREADY}, {WSAENOTSOCK, ENOTSOCK}, {WSAEDESTADDRREQ, EDESTADDRREQ},
    {WSAEMSGSIZE, EMSGSIZE}, {WSAEPROTOTYPE, EPROTOTYPE}, {WSAENOPROTOOPT, ENOPROTOOPT}, {WSAEPROTONOSUPPORT, EPROTONOSUPPORT}, {WSAEOPNOTSUPP, EOPNOTSUPP},
    {WSAEAFNOSUPPORT, EAFNOSUPPORT}, {WSAEADDRINUSE, EADDRINUSE}, {WSAEADDRNOTAVAIL, EADDRNOTAVAIL}, {WSAENETDOWN, ENETDOWN}, {WSAENETUNREACH, ENETUNREACH},
    {WSAENETRESET, ENETRESET}, {WSAECONNABORTED, ECONNABORTED}, {WSAECONNRESET, ECONNRESET}, {WSAENOBUFS, ENOBUFS}, {WSAEISCONN, EISCONN}, {WSAENOTCONN, ENOTCONN},
    {WSAETIMEDOUT, ETIMEDOUT}, {WSAECONNREFUSED, ECONNREFUSED}, {WSAELOOP, ELOOP}, {WSAENAMETOOLONG, ENAMETOOLONG}, {WSAEHOSTUNREACH, EHOSTUNREACH},
    {WSAENOTEMPTY, ENOTEMPTY},
  };
  if (!error) return 0;
  for (size_t i = 0; i < sizeof all / sizeof *all; i++)
    if (all[i].windows == error) return all[i].c;
  return error >= WSABASEERR ? (int)error : EINVAL;
}
static int failed(void) { return fail(rb_w32_map_errno(GetLastError())); }
static int socket_result(int result) { return result == SOCKET_ERROR ? fail(rb_w32_map_errno(WSAGetLastError())) : result; }
char *rb_w32_strerror(int error) { return strerror(error); }

/* ---- texts. Those that these return belong to who calls */

WCHAR *rb_w32_mbstr_to_wstr(UINT page, const char *text, int length, long *used)
{
  int n = MultiByteToWideChar(page, 0, text, length, NULL, 0);
  WCHAR *w = malloc((n + 1) * sizeof(WCHAR));
  if (!w) return NULL;
  MultiByteToWideChar(page, 0, text, length, w, n);
  w[n] = 0;
  if (used) *used = length == -1 && n ? n - 1 : n; /* without the 0 */
  return w;
}
char *rb_w32_wstr_to_mbstr(UINT page, const WCHAR *w, int length, long *used)
{
  int n = WideCharToMultiByte(page, 0, w, length, NULL, 0, NULL, NULL);
  char *text = malloc(n + 1);
  if (!text) return NULL;
  WideCharToMultiByte(page, 0, w, length, text, n, NULL, NULL);
  text[n] = 0;
  if (used) *used = length == -1 && n ? n - 1 : n;
  return text;
}
static WCHAR *wide(const char *path) { return rb_w32_mbstr_to_wstr(CP_UTF8, path, -1, NULL); }

/* A function of the C library for a path in UTF-8 */
#define WITH_PATH(path, call) \
  WCHAR *w = wide(path); \
  if (!w) return fail(ENOMEM); \
  int result = call; \
  int error = errno; \
  free(w); \
  errno = error; \
  return result;

/* ---- files */

int rb_w32_wopen(const WCHAR *path, int flags, ...)
{
  va_list l;
  va_start(l, flags);
  int mode = flags & O_CREAT ? va_arg(l, int) : 0;
  va_end(l);
  if (!(flags & O_SHARE_DELETE)) return _wopen(path, flags, mode);
  int access = flags & 3, write = access != O_RDONLY;
  HANDLE h = CreateFileW(path, access == O_WRONLY ? GENERIC_WRITE : GENERIC_READ | (write ? GENERIC_WRITE : 0), FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL,
    flags & O_CREAT ? flags & O_EXCL ? CREATE_NEW : flags & O_TRUNC ? CREATE_ALWAYS : OPEN_ALWAYS : flags & O_TRUNC ? TRUNCATE_EXISTING : OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
  if (h == INVALID_HANDLE_VALUE) return failed();
  int file = _open_osfhandle((intptr_t)h, flags & (O_APPEND | O_TEXT | O_NOINHERIT));
  if (file < 0) CloseHandle(h);
  return file;
}
int rb_w32_uopen(const char *path, int flags, ...)
{
  va_list l;
  va_start(l, flags);
  int mode = flags & O_CREAT ? va_arg(l, int) : 0;
  va_end(l);
  WITH_PATH(path, rb_w32_wopen(w, flags, mode))
}
int rb_w32_open(const char *path, int flags, ...)
{
  va_list l;
  va_start(l, flags);
  int mode = flags & O_CREAT ? va_arg(l, int) : 0;
  va_end(l);
  return rb_w32_uopen(path, flags, mode);
}
int rb_w32_is_socket(int file) { return boule_socket_of(file) != -1; }
int rb_w32_close(int file)
{
  long long s = boule_socket_of(file);
  if (s == -1) return _close(file);
  boule_socket_forget(file);
  return socket_result(closesocket(s));
}
int rb_w32_fclose(FILE *f) { return fclose(f); }
int rb_w32_pipe(int files[2]) { return _pipe(files, 65536, _O_BINARY | _O_NOINHERIT); }
ssize_t rb_w32_read(int file, void *to, size_t n)
{
  long long s = boule_socket_of(file);
  int most = n > INT_MAX ? INT_MAX : (int)n;
  return s == -1 ? _read(file, to, most) : socket_result(recv(s, to, most, 0));
}
ssize_t rb_w32_write(int file, const void *from, size_t n)
{
  long long s = boule_socket_of(file);
  int most = n > INT_MAX ? INT_MAX : (int)n;
  return s == -1 ? _write(file, from, most) : socket_result(send(s, from, most, 0));
}
rb_off_t rb_w32_lseek(int file, rb_off_t at, int whence) { return _lseeki64(file, at, whence); }
static ssize_t at_place(int file, void *p, size_t n, rb_off_t at, int writes)
{
  HANDLE h = (HANDLE)_get_osfhandle(file);
  OVERLAPPED o = {.Offset = (DWORD)at, .OffsetHigh = (DWORD)((unsigned long long)at >> 32)};
  LARGE_INTEGER zero = {.QuadPart = 0}, before;
  DWORD done = 0;
  SetFilePointerEx(h, zero, &before, FILE_CURRENT); /* reading moves it */
  BOOL ok = writes ? WriteFile(h, p, n, &done, &o) : ReadFile(h, p, n, &done, &o);
  DWORD error = GetLastError();
  SetFilePointerEx(h, before, NULL, FILE_BEGIN);
  return ok || error == ERROR_HANDLE_EOF ? (ssize_t)done : fail(rb_w32_map_errno(error));
}
ssize_t rb_w32_pread(int file, void *to, size_t n, rb_off_t at) { return at_place(file, to, n, at, 0); }
ssize_t rb_w32_pwrite(int file, const void *from, size_t n, rb_off_t at) { return at_place(file, (void *)from, n, at, 1); }
int rb_w32_isatty(int file) { return _isatty(file); }
int rb_w32_dup2(int file, int to) { return _dup2(file, to) < 0 ? -1 : to; }
char rb_w32_fd_is_text(int file)
{
  int mode = _setmode(file, _O_BINARY);
  if (mode != -1) _setmode(file, mode);
  return mode != -1 && !(mode & _O_BINARY);
}
int rb_w32_ftruncate(int file, rb_off_t length) { int error = _chsize_s(file, length); return error ? fail(error) : 0; }
int rb_w32_utruncate(const char *path, rb_off_t length)
{
  int file = rb_w32_uopen(path, O_WRONLY | O_BINARY);
  if (file < 0) return -1;
  int result = rb_w32_ftruncate(file, length), error = errno;
  _close(file);
  errno = error;
  return result;
}
int rb_w32_truncate(const char *path, rb_off_t length) { return rb_w32_utruncate(path, length); }
int fcntl(int file, int what, ...)
{
  va_list l;
  va_start(l, what);
  int argument = what == F_GETFD ? 0 : va_arg(l, int);
  va_end(l);
  if (what == F_SETFL) return argument & O_NONBLOCK ? rb_w32_set_nonblock(file) : 0;
  HANDLE h = (HANDLE)_get_osfhandle(file);
  if (h == INVALID_HANDLE_VALUE) return fail(EBADF);
  DWORD flags;
  switch (what) {
    case F_GETFD: return GetHandleInformation(h, &flags) ? !(flags & HANDLE_FLAG_INHERIT) * FD_CLOEXEC : failed();
    case F_SETFD: return SetHandleInformation(h, HANDLE_FLAG_INHERIT, argument & FD_CLOEXEC ? 0 : HANDLE_FLAG_INHERIT) ? 0 : failed();
    case F_DUPFD: case F_DUPFD_CLOEXEC: {
      int made[2048], count = 0, file2; /* the C library takes the lowest number that is free */
      while ((file2 = _dup(file)) >= 0 && file2 < argument && count < 2048) made[count++] = file2;
      int error = errno;
      while (count) _close(made[--count]);
      if (file2 >= 0) SetHandleInformation((HANDLE)_get_osfhandle(file2), HANDLE_FLAG_INHERIT, what == F_DUPFD ? HANDLE_FLAG_INHERIT : 0);
      errno = error;
      return file2;
    }
  }
  return fail(EINVAL);
}
int ioctl(int file, int what, ...)
{
  va_list l;
  va_start(l, what);
  u_long *argument = va_arg(l, u_long *);
  va_end(l);
  return rb_w32_ioctlsocket(file, what, argument);
}
int flock(int file, int how)
{
  HANDLE h = (HANDLE)_get_osfhandle(file);
  OVERLAPPED o = {0};
  if (h == INVALID_HANDLE_VALUE) return fail(EBADF);
  if (how & LOCK_UN) return UnlockFileEx(h, 0, ~0u, ~0u, &o) ? 0 : failed();
  if (LockFileEx(h, (how & LOCK_EX ? LOCKFILE_EXCLUSIVE_LOCK : 0) | (how & LOCK_NB ? LOCKFILE_FAIL_IMMEDIATELY : 0), 0, ~0u, ~0u, &o)) return 0;
  return GetLastError() == ERROR_LOCK_VIOLATION ? fail(EWOULDBLOCK) : failed();
}

/* Sets what the C library's stat does not have as well: the number of the file and parts of seconds */
static long long time_of(FILETIME t, long *rest)
{
  long long n = (long long)t.dwHighDateTime << 32 | t.dwLowDateTime;
  n -= 116444736000000000LL; /* 1601 to 1970, in 100 ns */
  *rest = n % 10000000 * 100;
  return n / 10000000;
}
static int status_of(HANDLE h, struct stati128 *to)
{
  BY_HANDLE_FILE_INFORMATION i;
  memset(to, 0, sizeof *to);
  DWORD kind = GetFileType(h);
  if (kind != FILE_TYPE_DISK || !GetFileInformationByHandle(h, &i)) {
    if (kind == FILE_TYPE_UNKNOWN) return failed();
    to->st_mode = (kind == FILE_TYPE_CHAR ? S_IFCHR : S_IFIFO) | 0666;
    to->st_nlink = 1;
    return 0;
  }
  int directory = i.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY;
  to->st_mode = (directory ? S_IFDIR | 0755 : S_IFREG | 0644) & (i.dwFileAttributes & FILE_ATTRIBUTE_READONLY ? ~0222 : ~0);
  to->st_dev = to->st_rdev = i.dwVolumeSerialNumber;
  to->st_ino = (unsigned long long)i.nFileIndexHigh << 32 | i.nFileIndexLow;
  to->st_nlink = i.nNumberOfLinks;
  to->st_size = directory ? 0 : (long long)i.nFileSizeHigh << 32 | i.nFileSizeLow;
  to->st_atime = time_of(i.ftLastAccessTime, &to->st_atimensec);
  to->st_mtime = time_of(i.ftLastWriteTime, &to->st_mtimensec);
  to->st_ctime = time_of(i.ftCreationTime, &to->st_ctimensec);
  return 0;
}
int rb_w32_fstati128(int file, struct stati128 *to)
{
  HANDLE h = (HANDLE)_get_osfhandle(file);
  if (h == INVALID_HANDLE_VALUE) return fail(EBADF);
  int result = status_of(h, to);
  if (!result && rb_w32_is_socket(file)) to->st_mode = S_IFSOCK | 0666;
  return result;
}
static int executable(const char *path)
{
  const char *dot = strrchr(path, '.');
  static const char *const all[] = {".exe", ".com", ".bat", ".cmd"};
  for (int i = 0; dot && i < 4; i++)
    if (!_stricmp(dot, all[i])) return 1;
  return 0;
}
static int status_at(const char *path, struct stati128 *to, int link)
{
  WCHAR *w = wide(path);
  if (!w) return fail(ENOMEM);
  HANDLE h = CreateFileW(w, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING,
    FILE_FLAG_BACKUP_SEMANTICS | (link ? FILE_FLAG_OPEN_REPARSE_POINT : 0), NULL);
  free(w);
  if (h == INVALID_HANDLE_VALUE) return failed();
  int result = status_of(h, to), error = errno;
  FILE_ATTRIBUTE_TAG_INFO tag;
  if (link && GetFileInformationByHandleEx(h, FileAttributeTagInfo, &tag, sizeof tag) && tag.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT && tag.ReparseTag == IO_REPARSE_TAG_SYMLINK)
    to->st_mode = S_IFLNK | 0777;
  else if (!result && (to->st_mode & S_IFMT) == S_IFREG && executable(path))
    to->st_mode |= 0111;
  CloseHandle(h);
  errno = error;
  return result;
}
int rb_w32_ustati128(const char *path, struct stati128 *to) { return status_at(path, to, 0); }
int rb_w32_ulstati128(const char *path, struct stati128 *to) { return status_at(path, to, 1); }
int rb_w32_stati128(const char *path, struct stati128 *to) { return status_at(path, to, 0); }
int rb_w32_lstati128(const char *path, struct stati128 *to) { return status_at(path, to, 1); }
int rb_w32_uaccess(const char *path, int mode)
{
  struct stati128 s;
  if (status_at(path, &s, 0)) return -1;
  WITH_PATH(path, mode & 1 && !(s.st_mode & 0111) ? fail(EACCES) : _waccess(w, mode & 6)) /* the C library ends the program for 1 */
}
int rb_w32_access(const char *path, int mode) { return rb_w32_uaccess(path, mode); }

int rb_w32_uchdir(const char *path) { WITH_PATH(path, _wchdir(w)) }
int rb_w32_umkdir(const char *path, int mode) { WITH_PATH(path, _wmkdir(w)) }
int rb_w32_urmdir(const char *path) { WITH_PATH(path, _wrmdir(w)) }
int rb_w32_uunlink(const char *path) { WITH_PATH(path, _wunlink(w)) }
int rb_w32_uchmod(const char *path, int mode) { WITH_PATH(path, _wchmod(w, mode)) }
int rb_w32_mkdir(const char *path, int mode) { return rb_w32_umkdir(path, mode); }
int rb_w32_rmdir(const char *path) { return rb_w32_urmdir(path); }
int rb_w32_unlink(const char *path) { return rb_w32_uunlink(path); }
int rb_w32_urename(const char *from, const char *to)
{
  WCHAR *target = wide(to);
  if (!target) return fail(ENOMEM);
  WCHAR *source = wide(from);
  BOOL ok = source && MoveFileExW(source, target, MOVEFILE_REPLACE_EXISTING | MOVEFILE_COPY_ALLOWED);
  DWORD error = GetLastError();
  free(source);
  free(target);
  return ok ? 0 : fail(rb_w32_map_errno(error));
}
int rb_w32_rename(const char *from, const char *to) { return rb_w32_urename(from, to); }
int rb_w32_ulink(const char *from, const char *to)
{
  WCHAR *target = wide(to);
  if (!target) return fail(ENOMEM);
  WCHAR *source = wide(from);
  BOOL ok = source && CreateHardLinkW(target, source, NULL);
  DWORD error = GetLastError();
  free(source);
  free(target);
  return ok ? 0 : fail(rb_w32_map_errno(error));
}
int link(const char *from, const char *to) { return rb_w32_ulink(from, to); }
int rb_w32_uchown(const char *path, int user, int group) { return 0; }
int chown(const char *path, int user, int group) { return 0; }
char *rb_w32_ugetcwd(char *to, int size)
{
  WCHAR *w = _wgetcwd(NULL, 0);
  if (!w) return NULL;
  char *path = rb_w32_wstr_to_mbstr(CP_UTF8, w, -1, NULL);
  free(w);
  if (!path) return NULL;
  for (char *p = path; *p; p++)
    if (*p == '\\') *p = '/';
  if (!to) return path;
  int fits = (int)strlen(path) < size;
  if (fits) strcpy(to, path);
  free(path);
  if (!fits) fail(ERANGE);
  return fits ? to : NULL;
}
char *rb_w32_getcwd(char *to, int size) { return rb_w32_ugetcwd(to, size); }

static int set_times(const char *path, const struct timespec *t)
{
  FILETIME both[2];
  if (!t) GetSystemTimeAsFileTime(&both[0]), both[1] = both[0];
  for (int i = 0; t && i < 2; i++) {
    unsigned long long n = (t[i].tv_sec * 10000000LL + t[i].tv_nsec / 100) + 116444736000000000LL;
    both[i] = (FILETIME){(DWORD)n, (DWORD)(n >> 32)};
  }
  WCHAR *w = wide(path);
  if (!w) return fail(ENOMEM);
  HANDLE h = CreateFileW(w, FILE_WRITE_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, NULL, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, NULL);
  free(w);
  if (h == INVALID_HANDLE_VALUE) return failed();
  BOOL ok = SetFileTime(h, NULL, &both[0], &both[1]);
  DWORD error = GetLastError();
  CloseHandle(h);
  return ok ? 0 : fail(rb_w32_map_errno(error));
}
int rb_w32_uutimensat(int directory, const char *path, const struct timespec *t, int flags) { return set_times(path, t); }
int rb_w32_utimensat(int directory, const char *path, const struct timespec *t, int flags) { return set_times(path, t); }
int rb_w32_uutimes(const char *path, const struct timeval *t)
{
  if (!t) return set_times(path, NULL);
  struct timespec s[2] = {{t[0].tv_sec, t[0].tv_usec * 1000}, {t[1].tv_sec, t[1].tv_usec * 1000}};
  return set_times(path, s);
}
int rb_w32_utimes(const char *path, const struct timeval *t) { return rb_w32_uutimes(path, t); }
int rb_w32_uutime(const char *path, const struct utimbuf *t)
{
  if (!t) return set_times(path, NULL);
  struct timespec s[2] = {{t->actime, 0}, {t->modtime, 0}};
  return set_times(path, s);
}
int rb_w32_utime(const char *path, const struct utimbuf *t) { return rb_w32_uutime(path, t); }

/* ---- memory */

static DWORD protection(int allowed)
{
  if (allowed & PROT_EXEC) return allowed & PROT_WRITE ? PAGE_EXECUTE_READWRITE : PAGE_EXECUTE_READ;
  return allowed & PROT_WRITE ? PAGE_READWRITE : allowed & PROT_READ ? PAGE_READONLY : PAGE_NOACCESS;
}
void *rb_w32_mmap(void *at, size_t n, int allowed, int flags, int file, rb_off_t from)
{
  void *p = VirtualAlloc(at, n, MEM_RESERVE | MEM_COMMIT, protection(allowed));
  if (p) return p;
  failed();
  return MAP_FAILED;
}
int rb_w32_munmap(void *p, size_t n) { return VirtualFree(p, 0, MEM_RELEASE) ? 0 : failed(); }
int rb_w32_mprotect(void *p, size_t n, int allowed) { DWORD before; return VirtualProtect(p, n, protection(allowed), &before) ? 0 : failed(); }

/* ---- time */

int rb_w32_clock_gettime(clockid_t clock, struct timespec *to)
{
  FILETIME t, unused, system;
  if (clock == CLOCK_REALTIME || clock == CLOCK_REALTIME_COARSE) {
    long rest;
    if (clock == CLOCK_REALTIME) GetSystemTimePreciseAsFileTime(&t);
    else GetSystemTimeAsFileTime(&t);
    to->tv_sec = time_of(t, &rest);
    to->tv_nsec = rest;
    return 0;
  }
  if (clock == CLOCK_MONOTONIC) {
    LARGE_INTEGER now, each;
    QueryPerformanceCounter(&now);
    QueryPerformanceFrequency(&each);
    to->tv_sec = now.QuadPart / each.QuadPart;
    to->tv_nsec = now.QuadPart % each.QuadPart * 1000000000 / each.QuadPart;
    return 0;
  }
  BOOL ok = clock == CLOCK_PROCESS_CPUTIME_ID ? GetProcessTimes(GetCurrentProcess(), &unused, &unused, &system, &t)
    : clock == CLOCK_THREAD_CPUTIME_ID && GetThreadTimes(GetCurrentThread(), &unused, &unused, &system, &t);
  if (!ok) return fail(EINVAL);
  unsigned long long n = ((unsigned long long)t.dwHighDateTime << 32 | t.dwLowDateTime) + ((unsigned long long)system.dwHighDateTime << 32 | system.dwLowDateTime);
  to->tv_sec = n / 10000000;
  to->tv_nsec = n % 10000000 * 100;
  return 0;
}
int rb_w32_clock_getres(clockid_t clock, struct timespec *to)
{
  if (clock < 0 || clock > CLOCK_REALTIME_COARSE) return fail(EINVAL);
  *to = (struct timespec){0, clock == CLOCK_REALTIME_COARSE ? 15625000 : 100};
  return 0;
}
int rb_w32_times(struct tms *to)
{
  FILETIME unused, user, system;
  if (!GetProcessTimes(GetCurrentProcess(), &unused, &unused, &system, &user)) return failed();
  *to = (struct tms){(long)(((unsigned long long)user.dwHighDateTime << 32 | user.dwLowDateTime) / 10000), (long)(((unsigned long long)system.dwHighDateTime << 32 | system.dwLowDateTime) / 10000)};
  return 0;
}
#undef gmtime_r
#undef localtime_r
struct tm *gmtime_r(const time_t *t, struct tm *to) { return _gmtime64_s(to, t) ? NULL : to; }
struct tm *localtime_r(const time_t *t, struct tm *to) { return _localtime64_s(to, t) ? NULL : to; }
int rb_w32_time_subtract(struct timeval *rest, const struct timeval *wait)
{
  if (rest->tv_sec < wait->tv_sec || (rest->tv_sec == wait->tv_sec && rest->tv_usec <= wait->tv_usec)) return 0;
  rest->tv_sec -= wait->tv_sec;
  if ((rest->tv_usec -= wait->tv_usec) < 0) rest->tv_usec += 1000000, rest->tv_sec--;
  return 1;
}
#undef Sleep
int WINAPI rb_w32_Sleep(unsigned long ms) { Sleep(ms); return 0; }
int rb_w32_sleep(unsigned long ms) { Sleep(ms); return 0; }
int rb_w32_wait_events_blocking(HANDLE *events, int n, DWORD ms) { return WaitForMultipleObjects(n, events, FALSE, ms); }

struct waiting { HANDLE events[MAXIMUM_WAIT_OBJECTS]; int n; DWORD ms; int result; };
static void *wait_events(void *p)
{
  struct waiting *w = p;
  w->result = (int)WaitForMultipleObjects(w->n, w->events, FALSE, w->ms);
  return NULL;
}
static void end_wait(void *event) { SetEvent(event); }
/* Lets other threads run. If one wants something of this thread, the result is the number after the last event. In no header, but pg uses it */
int rb_w32_wait_events(HANDLE *events, int n, DWORD ms)
{
  struct waiting w = {.n = n, .ms = ms, .result = WAIT_OBJECT_0 + n};
  if (n < 0 || n >= MAXIMUM_WAIT_OBJECTS) {
    SetLastError(ERROR_INVALID_PARAMETER);
    return (int)WAIT_FAILED;
  }
  memcpy(w.events, events, n * sizeof *events);
  if (!(w.events[w.n++] = CreateEventW(NULL, TRUE, FALSE, NULL))) return (int)WAIT_FAILED;
  rb_thread_call_without_gvl2(wait_events, &w, end_wait, w.events[n]);
  DWORD error = GetLastError();
  CloseHandle(w.events[n]);
  SetLastError(error);
  return w.result;
}

/* ---- the program */

rb_pid_t rb_w32_getpid(void) { return _getpid(); }
rb_pid_t rb_w32_getppid(void) { return NUM2INT(CALL(rb_mProcess, "ppid", 0)); }
rb_uid_t getuid(void) { return 0; }
rb_uid_t geteuid(void) { return 0; }
rb_gid_t getgid(void) { return 0; }
rb_gid_t getegid(void) { return 0; }
int setuid(rb_uid_t user) { return fail(EPERM); }
int setgid(rb_gid_t group) { return fail(EPERM); }
/* Ruby's handlers are not those of the C library */
static VALUE kill_own(VALUE signal) { return rb_funcall(rb_mProcess, rb_intern("kill"), 2, INT2NUM((int)signal), INT2NUM(GetCurrentProcessId())); }
int kill(rb_pid_t process, int signal)
{
  if (process < 0 || (!process && signal != SIGINT)) return fail(EINVAL);
  if ((DWORD)process == GetCurrentProcessId() && signal && signal != SIGKILL) {
    int failed = 0;
    rb_protect(kill_own, signal, &failed);
    if (!failed) return 0;
    if (!rb_obj_is_kind_of(rb_errinfo(), rb_eStandardError)) rb_jump_tag(failed); /* Interrupt, for example: the signal has done what it does */
    rb_set_errinfo(Qnil);
    return fail(EINVAL);
  }
  if (signal == SIGINT) return GenerateConsoleCtrlEvent(process ? CTRL_BREAK_EVENT : CTRL_C_EVENT, process) ? 0 : fail(EPERM);
  if (signal && signal != SIGKILL) return fail(EINVAL);
  HANDLE h = OpenProcess(signal ? PROCESS_TERMINATE : PROCESS_QUERY_LIMITED_INFORMATION, FALSE, process);
  if (!h) return fail(GetLastError() == ERROR_INVALID_PARAMETER ? ESRCH : EPERM);
  BOOL ok = !signal || TerminateProcess(h, 0);
  CloseHandle(h);
  return ok ? 0 : fail(EPERM);
}
rb_pid_t waitpid(rb_pid_t process, int *status, int flags) { return rb_waitpid(process, status, flags); }
rb_pid_t wait(int *status) { return rb_waitpid(-1, status, 0); }
/* The value stays until the same thread asks again */
char *rb_w32_ugetenv(const char *name)
{
  static __thread char *last;
  WCHAR *w = wide(name);
  const WCHAR *value = w ? _wgetenv(w) : NULL;
  free(w);
  if (!value) return NULL;
  free(last);
  return last = rb_w32_wstr_to_mbstr(CP_UTF8, value, -1, NULL);
}
char *rb_w32_getenv(const char *name) { return rb_w32_ugetenv(name); }
char **rb_w32_get_environ(void)
{
  WCHAR *all = GetEnvironmentStringsW();
  size_t n = 0;
  for (WCHAR *p = all; *p; p += wcslen(p) + 1) n++;
  char **list = calloc(n + 1, sizeof(char *));
  n = 0;
  for (WCHAR *p = all; list && *p; p += wcslen(p) + 1)
    if (*p != '=') list[n++] = rb_w32_wstr_to_mbstr(CP_UTF8, p, -1, NULL); /* the others are directories of drives */
  FreeEnvironmentStringsW(all);
  return list;
}
void rb_w32_free_environ(char **list)
{
  for (char **p = list; *p; p++) free(*p);
  free(list);
}

/* ---- sockets */

SOCKET rb_w32_get_osfhandle(int file)
{
  long long s = boule_socket_of(file);
  return s == -1 ? (SOCKET)_get_osfhandle(file) : (SOCKET)s;
}
int rb_w32_wrap_io_handle(HANDLE h, int flags)
{
  int type, n = sizeof type;
  if (!getsockopt((SOCKET)h, SOL_SOCKET, SO_TYPE, (char *)&type, &n)) return boule_socket_number((intptr_t)h);
  return _open_osfhandle((intptr_t)h, flags);
}
/* The handle stays open */
int rb_w32_unwrap_io_handle(int file)
{
  if (rb_w32_is_socket(file)) return boule_socket_forget(file);
  HANDLE h = (HANDLE)_get_osfhandle(file);
  if (h == INVALID_HANDLE_VALUE) return fail(EBADF);
  /* The C library cannot give up a number alone. It does so although it cannot close the handle now, and then says that this failed */
  SetHandleInformation(h, HANDLE_FLAG_PROTECT_FROM_CLOSE, HANDLE_FLAG_PROTECT_FROM_CLOSE);
  _close(file);
  SetHandleInformation(h, HANDLE_FLAG_PROTECT_FROM_CLOSE, 0);
  return 0;
}
int rb_w32_io_cancelable_p(int file) { return rb_w32_is_socket(file); }
int rb_w32_set_nonblock(int file)
{
  long long s = boule_socket_of(file);
  u_long yes = 1;
  if (s != -1) return socket_result(ioctlsocket(s, FIONBIO, &yes));
  return _get_osfhandle(file) == -1 ? fail(EBADF) : fail(ENOSYS);
}
void rb_w32_fdset(int file, fd_set *set)
{
  SOCKET s = rb_w32_get_osfhandle(file);
  for (unsigned i = 0; i < set->fd_count; i++)
    if (set->fd_array[i] == s) return;
  if (set->fd_count < FD_SETSIZE) set->fd_array[set->fd_count++] = s;
}
void rb_w32_fdclr(int file, fd_set *set)
{
  SOCKET s = rb_w32_get_osfhandle(file);
  for (unsigned i = 0; i < set->fd_count; i++)
    if (set->fd_array[i] == s) {
      memmove(set->fd_array + i, set->fd_array + i + 1, (--set->fd_count - i) * sizeof(SOCKET));
      return;
    }
}
int rb_w32_fdisset(int file, fd_set *set)
{
  SOCKET s = rb_w32_get_osfhandle(file);
  for (unsigned i = 0; i < set->fd_count; i++)
    if (set->fd_array[i] == s) return 1;
  return 0;
}
static int nobody(const fd_set *set) { return !set || !set->fd_count; }
int WSAAPI rb_w32_select(int files, fd_set *r, fd_set *w, fd_set *e, struct timeval *timeout)
{
  if (!nobody(r) || !nobody(w) || !nobody(e)) return socket_result(select(files, r, w, e, timeout));
  Sleep(timeout ? timeout->tv_sec * 1000 + timeout->tv_usec / 1000 : INFINITE); /* Windows refuses that */
  return 0;
}
static int number_for(SOCKET s)
{
  if (s == INVALID_SOCKET) return socket_result(SOCKET_ERROR);
  int file = boule_socket_number(s);
  if (file < 0) closesocket(s);
  return file;
}
#define S(file) rb_w32_get_osfhandle(file)
int WSAAPI rb_w32_socket(int family, int type, int protocol) { return number_for(socket(family, type, protocol)); }
int WSAAPI rb_w32_accept(int file, struct sockaddr *a, int *n) { return number_for(accept(S(file), a, n)); }
int WSAAPI rb_w32_bind(int file, const struct sockaddr *a, int n) { return socket_result(bind(S(file), a, n)); }
int WSAAPI rb_w32_connect(int file, const struct sockaddr *a, int n) { return socket_result(connect(S(file), a, n)); }
int WSAAPI rb_w32_getpeername(int file, struct sockaddr *a, int *n) { return socket_result(getpeername(S(file), a, n)); }
int WSAAPI rb_w32_getsockname(int file, struct sockaddr *a, int *n) { return socket_result(getsockname(S(file), a, n)); }
int WSAAPI rb_w32_getsockopt(int file, int level, int name, char *to, int *n) { return socket_result(getsockopt(S(file), level, name, to, n)); }
int WSAAPI rb_w32_setsockopt(int file, int level, int name, const char *value, int n) { return socket_result(setsockopt(S(file), level, name, value, n)); }
int WSAAPI rb_w32_ioctlsocket(int file, long what, u_long *argument) { return socket_result(ioctlsocket(S(file), what, argument)); }
int WSAAPI rb_w32_listen(int file, int n) { return socket_result(listen(S(file), n)); }
int WSAAPI rb_w32_recv(int file, char *to, int n, int flags) { return socket_result(recv(S(file), to, n, flags)); }
int WSAAPI rb_w32_recvfrom(int file, char *to, int n, int flags, struct sockaddr *a, int *size) { return socket_result(recvfrom(S(file), to, n, flags, a, size)); }
int WSAAPI rb_w32_send(int file, const char *p, int n, int flags) { return socket_result(send(S(file), p, n, flags)); }
int WSAAPI rb_w32_sendto(int file, const char *p, int n, int flags, const struct sockaddr *a, int size) { return socket_result(sendto(S(file), p, n, flags, a, size)); }
int WSAAPI rb_w32_shutdown(int file, int how) { return socket_result(shutdown(S(file), how)); }
#undef S
struct hostent *WSAAPI rb_w32_gethostbyaddr(const char *a, int n, int type) { return gethostbyaddr(a, n, type); }
struct hostent *WSAAPI rb_w32_gethostbyname(const char *name) { return gethostbyname(name); }
int WSAAPI rb_w32_gethostname(char *to, int n) { return socket_result(gethostname(to, n)); }
struct protoent *WSAAPI rb_w32_getprotobyname(const char *name) { return getprotobyname(name); }
struct protoent *WSAAPI rb_w32_getprotobynumber(int n) { return getprotobynumber(n); }
struct servent *WSAAPI rb_w32_getservbyname(const char *name, const char *protocol) { return getservbyname(name, protocol); }
struct servent *WSAAPI rb_w32_getservbyport(int port, const char *protocol) { return getservbyport(port, protocol); }
const char *WSAAPI rb_w32_inet_ntop(int family, const void *a, char *to, size_t n) { return inet_ntop(family, a, to, n); }
int WSAAPI rb_w32_inet_pton(int family, const char *text, void *to) { return inet_pton(family, text, to); }

/* ---- numbers. A `long` is short here */

VALUE boule_rb_num2long(VALUE v);
VALUE boule_rb_num2ulong(VALUE v);
#undef rb_num2long
#undef rb_num2ulong
long rb_num2long(VALUE v)
{
  long long n = (long long)boule_rb_num2long(v);
  if (n < LONG_MIN || n > LONG_MAX) {
    if (RB_FLOAT_TYPE_P(v)) rb_raise(rb_eRangeError, "float %.10g out of range of integer", RFLOAT_VALUE(v));
    rb_raise(rb_eRangeError, "bignum too big to convert into 'long'");
  }
  return (long)n;
}
unsigned long rb_num2ulong(VALUE v)
{
  if (RB_TYPE_P(v, T_BIGNUM) && rb_absint_size(v, NULL) > sizeof(long)) rb_raise(rb_eRangeError, "bignum too big to convert into 'unsigned long'");
  long long n = (long long)boule_rb_num2ulong(v);
  if (n < LONG_MIN || n > ULONG_MAX) {
    if (RB_FLOAT_TYPE_P(v)) rb_raise(rb_eRangeError, "float %.10g out of range of integer", RFLOAT_VALUE(v));
    rb_raise(rb_eRangeError, "bignum out of range of unsigned long");
  }
  return (unsigned long)n;
}

/* ---- functions of the system that Ruby's library has as well. An extension names that library first, so it gets these, with or without ruby.h */

static int read_file(int file, void *to, unsigned int n) { return (int)rb_w32_read(file, to, n); }
static int write_file(int file, const void *from, unsigned int n) { return (int)rb_w32_write(file, from, n); }
void *const boule_kept[] = {(void *)read_file, (void *)write_file}; /* the compiler does not see that they are used */

/* Both ways in which the compiler calls a function of a DLL */
#define IS(name, function) __asm__(".globl " #name "\n.set " #name ", " #function "\n.section .data\n.balign 8\n.globl __imp_" #name "\n__imp_" #name ": .quad " #function "\n.text");
IS(accept, rb_w32_accept)
IS(bind, rb_w32_bind)
IS(connect, rb_w32_connect)
IS(getpeername, rb_w32_getpeername)
IS(getsockname, rb_w32_getsockname)
IS(getsockopt, rb_w32_getsockopt)
IS(ioctlsocket, rb_w32_ioctlsocket)
IS(listen, rb_w32_listen)
IS(recv, rb_w32_recv)
IS(recvfrom, rb_w32_recvfrom)
IS(select, rb_w32_select)
IS(send, rb_w32_send)
IS(sendto, rb_w32_sendto)
IS(setsockopt, rb_w32_setsockopt)
IS(shutdown, rb_w32_shutdown)
IS(socket, rb_w32_socket)
IS(gethostbyaddr, rb_w32_gethostbyaddr)
IS(gethostbyname, rb_w32_gethostbyname)
IS(gethostname, rb_w32_gethostname)
IS(getprotobyname, rb_w32_getprotobyname)
IS(getprotobynumber, rb_w32_getprotobynumber)
IS(getservbyname, rb_w32_getservbyname)
IS(getservbyport, rb_w32_getservbyport)
IS(inet_ntop, rb_w32_inet_ntop)
IS(inet_pton, rb_w32_inet_pton)
IS(get_osfhandle, rb_w32_get_osfhandle)
IS(_get_osfhandle, rb_w32_get_osfhandle)
IS(read, read_file)
IS(write, write_file)
IS(close, rb_w32_close)
IS(pread, rb_w32_pread)
IS(pwrite, rb_w32_pwrite)
IS(pipe, rb_w32_pipe)
IS(isatty, rb_w32_isatty)
IS(dup2, rb_w32_dup2)
IS(getpid, rb_w32_getpid)
IS(getppid, rb_w32_getppid)
IS(utimensat, rb_w32_utimensat)
IS(utimes, rb_w32_utimes)
IS(getenv, rb_w32_ugetenv)
IS(getcwd, rb_w32_ugetcwd)
IS(access, rb_w32_uaccess)
IS(mkdir, rb_w32_umkdir)
IS(rmdir, rb_w32_urmdir)
IS(unlink, rb_w32_uunlink)
IS(rename, rb_w32_urename)
