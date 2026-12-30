# The numbers for IO#fcntl, as Linux has them on x64 and arm64, as macOS has them, and as CRuby has them on Windows.
module Fcntl
  VERSION = "1.3.0"

  F_DUPFD = 0
  F_GETFD = 1
  F_SETFD = 2
  F_GETFL = 3 unless RUBY_PLATFORM.include?("mingw")
  F_SETFL = 4
  FD_CLOEXEC = 1

  O_RDONLY = 0
  O_WRONLY = 1
  O_RDWR = 2
  O_ACCMODE = RUBY_PLATFORM.include?("musl") ? 0x200003 : 3

  if RUBY_PLATFORM.include?("darwin")
    F_GETLK = 7
    F_SETLK = 8
    F_SETLKW = 9

    F_RDLCK = 1
    F_UNLCK = 2
    F_WRLCK = 3

    O_NONBLOCK = 4
    O_APPEND = 8
    O_CREAT = 0x200
    O_TRUNC = 0x400
    O_EXCL = 0x800
    O_NOCTTY = 0x20000
  elsif RUBY_PLATFORM.include?("mingw")
    O_NONBLOCK = 1
    O_APPEND = 8
    O_CREAT = 0x100
    O_TRUNC = 0x200
    O_EXCL = 0x400
  else
    F_GETLK = 5
    F_SETLK = 6
    F_SETLKW = 7
    F_SETPIPE_SZ = 1031
    F_GETPIPE_SZ = 1032

    F_RDLCK = 0
    F_WRLCK = 1
    F_UNLCK = 2

    O_CREAT = 0x40
    O_EXCL = 0x80
    O_NOCTTY = 0x100
    O_TRUNC = 0x200
    O_APPEND = 0x400
    O_NONBLOCK = 0x800
  end
  O_NDELAY = O_NONBLOCK unless RUBY_PLATFORM.include?("mingw")
end
