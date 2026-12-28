# Users and groups, from the files where Unix keeps them. Those of a directory service are missing. On macOS the system knows them, and on
# Windows there are none.
module Etc
  # that of the gem in use, if there is one. What is new in 1.5 is for Windows
  gem = Gem.loaded_specs["etc"] if !Object.autoload?(:Gem) && defined?(Gem) || !Primitive.packed_gems.empty?
  VERSION = (gem ? gem.version.to_s : "1.4.6").freeze
  Passwd = Struct.new(:name, :passwd, :uid, :gid, :gecos, :dir, :shell)
  Group = Struct.new(:name, :passwd, :gid, :mem)

  class << self
    def nprocessors = DotNet::System::Environment.processor_count
    def systmpdir = windows? ? DotNet::System::IO::Path.get_temp_path.to_s.tr("\\", "/").chomp("/") : (mac? && Primitive.temporary_directory) || +"/tmp"
    def sysconfdir = windows? ? ENV["PROGRAMDATA"].to_s.tr("\\", "/") : +"/etc"

    def getlogin
      name = DotNet::System::Environment.user_name.to_s
      name.empty? ? ENV["USER"] : name.dup
    end

    def getpwnam(name)
      name = Primitive.str(name)
      __user(name) || __unknown("can't find user for #{name}")
    end

    def getgrnam(name)
      name = Primitive.str(name)
      __group(name) || __unknown("can't find group for #{name}")
    end

    # without an argument, the user that runs the program
    def getpwuid(uid = nil)
      return __user(mac? ? Process.uid : getlogin) unless uid
      uid = Primitive.int(uid)
      __user(uid) || __unknown("can't find user for #{uid}")
    end

    def getgrgid(gid = nil)
      gid = gid ? Primitive.int(gid) : getpwuid&.gid
      __group(gid) || __unknown("can't find group for #{gid}")
    end

    def passwd
      return getpwent unless block_given?
      __users.each { |u| yield u }
      nil
    end

    def group
      return getgrent unless block_given?
      __groups.each { |g| yield g }
      nil
    end

    def getpwent = (@users ||= __users.each).next rescue nil
    def getgrent = (@groups ||= __groups.each).next rescue nil
    def setpwent = @users = nil
    def endpwent = @users = nil
    def setgrent = @groups = nil
    def endgrent = @groups = nil

    def uname
      os = DotNet::System::OperatingSystem
      { sysname: os.is_windows ? "Windows" : os.is_mac_os ? "Darwin" : "Linux",
        nodename: DotNet::System::Environment.machine_name.to_s,
        release: DotNet::System::Environment.os_version.version.to_s,
        version: DotNet::System::Environment.os_version.version_string.to_s,
        machine: RUBY_PLATFORM[/\A[^-]+/] }
    end

    private

    def windows? = DotNet::System::OperatingSystem.is_windows

    def mac? = DotNet::System::OperatingSystem.is_mac_os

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
end
