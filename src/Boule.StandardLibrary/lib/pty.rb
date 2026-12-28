# What CRuby has in ext/pty/pty.c. The system calls are in Pty.cs.
raise LoadError.new("cannot load such file -- pty") if DotNet::System::OperatingSystem.is_windows

module PTY
  # What check raises if it is told to.
  class ChildExited < RuntimeError
    # A Process::Status.
    attr_reader :status

    def initialize(message = nil, status = nil)
      super(message)
      @status = status
      self
    end
  end

  Primitive.load_library "Pty"

  class << self
    def open
      number, other, path = __open
      master = IO.for_fd(number, "r+", path: "masterpty:#{path}".freeze)
      slave = File.for_fd(other, "r+", path: path.freeze)
      slave.chmod(0o600)
      master.sync = slave.sync = true
      ends = [master, slave]
      return ends unless block_given?

      begin
        yield ends
      ensure
        ends.each(&:close)
      end
    end

    def check(pid, raises = false)
      begin
        _, status = Process.wait2(pid, Process::WNOHANG | Process::WUNTRACED)
      rescue Errno::ECHILD
        return
      end
      return status unless status && raises

      raise ChildExited.new("pty - #{status.stopped? ? "stopped" : "exited"}: #{pid}", status)
    end

    private

    # For a terminal without a command.
    def __shell
      return ENV["SHELL"] if ENV["SHELL"]

      require "etc"
      name = ENV["USER"] || Etc.getlogin
      name && Etc.getpwnam(name).shell
    rescue ArgumentError # no such user
      nil
    end
  end

  module_function

  def spawn(*command)
    reads, writes, path, pid = PTY.__send__(:__spawn, *(command.empty? ? PTY.__send__(:__shell) || "/bin/sh" : command))
    path.freeze
    result = [File.for_fd(reads, "r", path: path), File.for_fd(writes, "w", path: path), pid]
    result[1].sync = true
    return result unless block_given?

    begin
      yield result
    ensure
      PTY.check(pid) # so that it does not stay a zombie if it has ended
    end
    nil
  end

  def getpty(...) = PTY.spawn(...)
end
