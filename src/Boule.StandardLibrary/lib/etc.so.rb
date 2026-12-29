# Users and groups, from the files where Unix keeps them. Those of a directory service are missing. On macOS the system knows them, and on
# Windows there are none. The constants, sysconf, confstr and IO#pathconf are in Etc.cs.
module Etc
  Primitive.load_library "Etc"

  # that of the gem in use, if there is one. What is new in 1.5 is for Windows
  gem = Gem.loaded_specs["etc"] if !Object.autoload?(:Gem) && defined?(Gem) || !Primitive.packed_gems.empty?
  VERSION = (gem ? gem.version.to_s : "1.4.6").freeze
  Passwd = Struct.new(:name, :passwd, :uid, :gid, :gecos, :dir, :shell, *(%i[change uclass expire] if DotNet::System::OperatingSystem.is_mac_os))
  Group = Struct.new(:name, :passwd, :gid, :mem)

  class << Passwd
    include Enumerable

    def each
      return to_enum(:each) unless block_given?
      Etc.passwd { |user| yield user }
      self
    end
  end

  class << Group
    include Enumerable

    def each
      return to_enum(:each) unless block_given?
      Etc.group { |group| yield group }
      self
    end
  end

  NONE = Object.new.freeze
  LOCKS = { passwd: Thread::Mutex.new, group: Thread::Mutex.new }.freeze
  private_constant :NONE, :LOCKS

  class << self
    def nprocessors = DotNet::System::Environment.processor_count
    def systmpdir = windows? ? DotNet::System::IO::Path.get_temp_path.to_s.tr("\\", "/").chomp("/") : (mac? && Primitive.temporary_directory) || +"/tmp"
    def sysconfdir = windows? ? ENV["PROGRAMDATA"].to_s.tr("\\", "/") : +"/etc"

    def getlogin = windows? ? DotNet::System::Environment.user_name.to_s.dup : __login || ENV["USER"]

    def getpwnam(name)
      return if windows?
      name = __name(name)
      __user(name) || __unknown("can't find user for #{name}")
    end

    def getgrnam(name)
      return if windows?
      name = __name(name)
      __group(name) || __unknown("can't find group for #{name}")
    end

    # without an argument, the user that runs the program
    def getpwuid(uid = NONE)
      return if windows?
      uid = NONE.equal?(uid) ? Process.uid : __id(uid)
      __user(uid) || __unknown("can't find user for #{__signed(uid)}")
    end

    def getgrgid(gid = NONE)
      return if windows?
      gid = NONE.equal?(gid) ? Process.gid : __id(gid)
      __group(gid) || __unknown("can't find group for #{__signed(gid)}")
    end

    def passwd
      return getpwent unless block_given?
      __alone(:passwd) { __users.each { |u| yield u } }
    end

    def group
      return getgrent unless block_given?
      __alone(:group) { __groups.each { |g| yield g } }
    end

    def getpwent = (@users ||= __users.each).next rescue nil
    def getgrent = (@groups ||= __groups.each).next rescue nil
    def setpwent = @users = nil
    def endpwent = @users = nil
    def setgrent = @groups = nil
    def endgrent = @groups = nil

    def uname
      return %i[sysname nodename release version machine].zip(__uname).to_h unless windows?
      env = DotNet::System::Environment
      release = env.os_version.version.to_s[/\A\d+\.\d+\.\d+/]
      machine = { "x64" => "x64", "aarch64" => "ARM", "arm64" => "ARM" }.fetch(RUBY_PLATFORM[/\A[^-]+/], "unknown")
      { sysname: "Windows_NT", release:, version: "Windows_NT Version #{release}: ", nodename: env.machine_name.to_s, machine: }
    end

    private

    def windows? = DotNet::System::OperatingSystem.is_windows

    def mac? = DotNet::System::OperatingSystem.is_mac_os

    # the C library remembers one place in each list, so CRuby lets only one block go through it at a time
    def __alone(list)
      raise "parallel #{list} iteration" unless LOCKS[list].try_lock
      begin
        yield
        nil
      ensure
        LOCKS[list].unlock
      end
    end

    # CRuby shows large ones as negative numbers
    def __signed(id) = id >= 1 << 31 ? id - (1 << 32) : id

    # by name or number
    def __user(who)
      return (found = Primitive.find_user(who, false)) && Passwd.new(*found) if mac?
      __users.find { |u| who == (Integer === who ? u.uid : u.name) }
    end

    def __group(who)
      return (found = Primitive.find_user(who, true)) && Group.new(*found) if mac?
      __groups.find { |g| who == (Integer === who ? g.gid : g.name) }
    end

    def __users
      return Primitive.all_users(false).map { |parts| Passwd.new(*parts) } if mac?
      __lines("/etc/passwd").map do |name, passwd, uid, gid, gecos, dir, shell|
        Passwd.new(name, passwd, uid.to_i, gid.to_i, gecos, dir, shell)
      end
    end

    def __groups
      return Primitive.all_users(true).map { |parts| Group.new(*parts) } if mac?
      __lines("/etc/group").map { |name, passwd, gid, members| Group.new(name, passwd, gid.to_i, members.to_s.split(",")) }
    end

    # CRuby on Windows knows no users, and answers nil
    def __unknown(message) = windows? ? nil : raise(ArgumentError, message)

    def __lines(file)
      return [] if windows? || !File.exist?(file)
      File.read(file).lines(chomp: true).reject { |l| l.empty? || l.start_with?("#") }.map { |l| l.split(":", -1) }
    end
  end

  # also for programs that include Etc
  (singleton_methods(false) - %i[__uname __login __name __id]).each do |name|
    define_method(name) { |*args, &block| Etc.__send__(name, *args, &block) }
    private name
  end
end
