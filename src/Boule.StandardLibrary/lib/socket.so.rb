# What CRuby has in ext/socket/*.c. The system calls are in Sockets.cs, and the Ruby part of the library is CRuby's own socket.rb.
class BasicSocket < IO; end
class IPSocket < BasicSocket; end
class TCPSocket < IPSocket; end
class TCPServer < TCPSocket; end
class UDPSocket < IPSocket; end
class UNIXSocket < BasicSocket; end
class UNIXServer < UNIXSocket; end
class SocketError < StandardError; end

class Socket < BasicSocket
  class ResolutionError < SocketError
    def error_code = @error_code
  end

  # Those of Linux. Of several names for one number, inspect shows the first.
  module Constants
    {
      AF_UNIX: 1, AF_INET: 2, AF_UNSPEC: 0, AF_AX25: 3, AF_IPX: 4, AF_APPLETALK: 5, AF_LOCAL: 1, AF_SNA: 22, AF_DECnet: 12, AF_ROUTE: 16,
      AF_ISDN: 34, AF_MAX: 46, AF_PACKET: 17, AF_KEY: 15, AF_NETLINK: 16, AF_RDS: 21, AF_PPPOX: 24, AF_LLC: 26, AF_IB: 27, AF_MPLS: 28,
      AF_CAN: 29, AF_TIPC: 30, AF_BLUETOOTH: 31, AF_ALG: 38, AF_VSOCK: 40, AF_KCM: 41, AF_XDP: 44, AF_INET6: 10, PF_UNIX: 1, PF_INET: 2,
      PF_UNSPEC: 0, PF_INET6: 10, PF_AX25: 3, PF_IPX: 4, PF_APPLETALK: 5, PF_LOCAL: 1, PF_SNA: 22, PF_DECnet: 12, PF_ROUTE: 16, PF_ISDN: 34,
      PF_MAX: 46, PF_PACKET: 17, PF_KEY: 15, PF_NETLINK: 16, PF_RDS: 21, PF_PPPOX: 24, PF_LLC: 26, PF_IB: 27, PF_MPLS: 28, PF_CAN: 29,
      PF_TIPC: 30, PF_BLUETOOTH: 31, PF_ALG: 38, PF_VSOCK: 40, PF_KCM: 41, PF_XDP: 44, IPPROTO_IP: 0, IPPROTO_ICMP: 1, IPPROTO_IGMP: 2,
      IPPROTO_TCP: 6, IPPROTO_EGP: 8, IPPROTO_PUP: 12, IPPROTO_UDP: 17, IPPROTO_IDP: 22, IPPROTO_TP: 29, IPPROTO_AH: 51, IPPROTO_DSTOPTS: 60,
      IPPROTO_ESP: 50, IPPROTO_FRAGMENT: 44, IPPROTO_HOPOPTS: 0, IPPROTO_ICMPV6: 58, IPPROTO_IPV6: 41, IPPROTO_NONE: 59, IPPROTO_ROUTING: 43,
      IPPROTO_RAW: 255, IP_TTL: 2, IP_OPTIONS: 4, IP_HDRINCL: 3, IP_TOS: 1, IP_RECVOPTS: 6, IP_RECVRETOPTS: 7, IP_RETOPTS: 7, IP_MINTTL: 21,
      IP_RECVTTL: 12, IP_MULTICAST_IF: 32, IP_MULTICAST_TTL: 33, IP_MULTICAST_LOOP: 34, IP_ADD_MEMBERSHIP: 35, IP_DROP_MEMBERSHIP: 36,
      IP_DEFAULT_MULTICAST_TTL: 1, IP_DEFAULT_MULTICAST_LOOP: 1, IP_MAX_MEMBERSHIPS: 20, IP_ROUTER_ALERT: 5, IP_PKTINFO: 8, IP_PKTOPTIONS: 9,
      IP_MTU_DISCOVER: 10, IP_RECVERR: 11, IP_RECVTOS: 13, IP_MTU: 14, IP_FREEBIND: 15, IP_IPSEC_POLICY: 16, IP_XFRM_POLICY: 17,
      IP_PASSSEC: 18, IP_TRANSPARENT: 19, IP_PMTUDISC_DONT: 0, IP_PMTUDISC_WANT: 1, IP_PMTUDISC_DO: 2, IP_UNBLOCK_SOURCE: 37,
      IP_BLOCK_SOURCE: 38, IP_ADD_SOURCE_MEMBERSHIP: 39, IP_DROP_SOURCE_MEMBERSHIP: 40, IP_MSFILTER: 41, AI_PASSIVE: 1, AI_CANONNAME: 2,
      AI_NUMERICHOST: 4, AI_NUMERICSERV: 1024, AI_ALL: 16, AI_ADDRCONFIG: 32, AI_V4MAPPED: 8, IPV6_RECVPKTINFO: 49, IPV6_PKTINFO: 50,
      IPV6_JOIN_GROUP: 20, IPV6_LEAVE_GROUP: 21, IPV6_MTU_DISCOVER: 23, IPV6_MULTICAST_HOPS: 18, IPV6_UNICAST_HOPS: 16, IPV6_CHECKSUM: 7,
      IPV6_MULTICAST_IF: 17, IPV6_MULTICAST_LOOP: 19, IPV6_HOPLIMIT: 52, IPV6_HOPOPTS: 54, IPV6_DONTFRAG: 62, IPV6_DSTOPTS: 59,
      IPV6_RECVDSTOPTS: 58, IPV6_RECVERR: 25, IPV6_NEXTHOP: 9, IPV6_PATHMTU: 61, IPV6_RECVRTHDR: 56, IPV6_RECVTCLASS: 66,
      IPV6_RECVHOPLIMIT: 51, IPV6_RECVHOPOPTS: 53, IPV6_RTHDR_TYPE_0: 0, IPV6_RECVPATHMTU: 60, IPV6_RTHDR: 57, IPV6_TCLASS: 67,
      IPV6_RTHDRDSTOPTS: 55, IPV6_V6ONLY: 26, MSG_DONTWAIT: 64, MSG_OOB: 1, MSG_PEEK: 2, MSG_DONTROUTE: 4, MSG_EOR: 128, MSG_TRUNC: 32,
      MSG_CTRUNC: 8, MSG_WAITALL: 256, MSG_PROXY: 16, MSG_FIN: 512, MSG_SYN: 1024, MSG_CONFIRM: 2048, MSG_RST: 4096, MSG_ERRQUEUE: 8192,
      MSG_NOSIGNAL: 16384, MSG_MORE: 32768, MSG_FASTOPEN: 536870912, SOCK_STREAM: 1, SOCK_DGRAM: 2, SOCK_RAW: 3, SOCK_RDM: 4,
      SOCK_SEQPACKET: 5, SOCK_PACKET: 10, SOCK_NONBLOCK: 2048, SOCK_CLOEXEC: 524288, SOL_IP: 0, SOL_TCP: 6, SOL_UDP: 17, SOL_SOCKET: 1,
      IPPORT_RESERVED: 1024, IPPORT_USERRESERVED: 5000, INADDR_ANY: 0, INADDR_BROADCAST: 4294967295, INADDR_LOOPBACK: 2130706433,
      INADDR_UNSPEC_GROUP: 3758096384, INADDR_ALLHOSTS_GROUP: 3758096385, INADDR_MAX_LOCAL_GROUP: 3758096639, INADDR_NONE: 4294967295,
      MCAST_JOIN_GROUP: 42, MCAST_BLOCK_SOURCE: 43, MCAST_UNBLOCK_SOURCE: 44, MCAST_LEAVE_GROUP: 45, MCAST_JOIN_SOURCE_GROUP: 46,
      MCAST_LEAVE_SOURCE_GROUP: 47, MCAST_MSFILTER: 48, MCAST_EXCLUDE: 0, MCAST_INCLUDE: 1, SO_DEBUG: 1, SO_REUSEADDR: 2, SO_REUSEPORT: 15,
      SO_TYPE: 3, SO_DONTROUTE: 5, SO_BROADCAST: 6, SO_SNDBUF: 7, SO_RCVBUF: 8, SO_SNDBUFFORCE: 32, SO_RCVBUFFORCE: 33, SO_KEEPALIVE: 9,
      SO_OOBINLINE: 10, SO_NO_CHECK: 11, SO_PRIORITY: 12, SO_LINGER: 13, SO_PASSCRED: 16, SO_PEERCRED: 17, SO_RCVLOWAT: 18, SO_SNDLOWAT: 19,
      SO_RCVTIMEO: 20, SO_SNDTIMEO: 21, SO_ACCEPTCONN: 30, SO_SECURITY_AUTHENTICATION: 22, SO_SECURITY_ENCRYPTION_TRANSPORT: 23,
      SO_SECURITY_ENCRYPTION_NETWORK: 24, SO_BINDTODEVICE: 25, SO_ATTACH_FILTER: 26, SO_DETACH_FILTER: 27, SO_GET_FILTER: 26, SO_PEERNAME: 28,
      SO_TIMESTAMP: 29, SO_TIMESTAMPNS: 35, SO_PEERSEC: 31, SO_PASSSEC: 34, SO_MARK: 36, SO_TIMESTAMPING: 37, SO_PROTOCOL: 38, SO_DOMAIN: 39,
      SO_RXQ_OVFL: 40, SO_WIFI_STATUS: 41, SO_PEEK_OFF: 42, SO_NOFCS: 43, SO_LOCK_FILTER: 44, SO_SELECT_ERR_QUEUE: 45, SO_BUSY_POLL: 46,
      SO_MAX_PACING_RATE: 47, SO_BPF_EXTENSIONS: 48, SO_INCOMING_CPU: 49, SO_INCOMING_NAPI_ID: 56, SO_ERROR: 4, TCP_NODELAY: 1, TCP_MAXSEG: 2,
      TCP_CORK: 3, TCP_DEFER_ACCEPT: 9, TCP_INFO: 11, TCP_KEEPCNT: 6, TCP_KEEPIDLE: 4, TCP_KEEPINTVL: 5, TCP_LINGER2: 8, TCP_MD5SIG: 14,
      TCP_QUICKACK: 12, TCP_SYNCNT: 7, TCP_WINDOW_CLAMP: 10, TCP_FASTOPEN: 23, TCP_CONGESTION: 13, TCP_COOKIE_TRANSACTIONS: 15,
      TCP_QUEUE_SEQ: 21, TCP_REPAIR: 19, TCP_REPAIR_OPTIONS: 22, TCP_REPAIR_QUEUE: 20, TCP_THIN_DUPACK: 17, TCP_THIN_LINEAR_TIMEOUTS: 16,
      TCP_TIMESTAMP: 24, TCP_USER_TIMEOUT: 18, UDP_CORK: 1, EAI_AGAIN: -3, EAI_BADFLAGS: -1, EAI_FAIL: -4, EAI_FAMILY: -6, EAI_MEMORY: -10,
      EAI_NODATA: -5, EAI_NONAME: -2, EAI_OVERFLOW: -12, EAI_SERVICE: -8, EAI_SOCKTYPE: -7, EAI_SYSTEM: -11, EAI_ADDRFAMILY: -9,
      NI_MAXHOST: 1025, NI_MAXSERV: 32, NI_NOFQDN: 4, NI_NUMERICHOST: 1, NI_NAMEREQD: 8, NI_NUMERICSERV: 2, NI_DGRAM: 16, SHUT_RD: 0,
      SHUT_WR: 1, SHUT_RDWR: 2, INET6_ADDRSTRLEN: 46, IFNAMSIZ: 16, INET_ADDRSTRLEN: 16, SCM_TIMESTAMPNS: 35, SCM_RIGHTS: 1,
      SCM_TIMESTAMP: 29, SCM_CREDENTIALS: 2, SCM_WIFI_STATUS: 41, SCM_TIMESTAMPING: 37, IF_NAMESIZE: 16, IFF_ALLMULTI: 512,
      IFF_DYNAMIC: 32768, IFF_AUTOMEDIA: 16384, IFF_DEBUG: 4, IFF_NOARP: 128, IFF_LOOPBACK: 8, IFF_BROADCAST: 2, IFF_PROMISC: 256,
      IFF_NOTRAILERS: 32, IFF_POINTOPOINT: 16, IFF_MASTER: 1024, IFF_MULTICAST: 4096, IFF_RUNNING: 64, IFF_SLAVE: 2048, IFF_UP: 1,
      IFF_PORTSEL: 8192, SOMAXCONN: 4096
    }.each do |name, value|
      const_set(name, value)
      Socket.const_set(name, value)
    end
  end
end

module Boule
  # The system calls, and what the classes share.
  module Sock
    Primitive.load_library "Sockets"

    NAMES = Hash.new do |all, prefix|
      all[prefix] = Socket::Constants.constants.each_with_object({}) do |name, found|
        found[Socket::Constants.const_get(name)] ||= name.name if name.start_with?(prefix)
      end
    end
    OPTION_PREFIXES = { 0 => "IP_", 41 => "IPV6_", 6 => "TCP_", 17 => "UDP_" }.freeze
    OPTION_KINDS = { 0 => "IP", 41 => "IPv6", 6 => "TCP", 17 => "UDP" }.freeze
    private_constant :NAMES

    class << self
      # ---- numbers and names

      # The name of a number, among the constants with this prefix, or nil
      def name(prefix, number) = NAMES[prefix][number]
      def short_name(prefix, number) = NAMES[prefix][number]&.delete_prefix(prefix)

      # The number that a program gives directly, or as a name with or without one of the prefixes
      def number(given, prefixes, problem)
        name = Symbol === given ? given.name : String.try_convert(given)
        return Primitive.int(given) unless name
        named(name, prefixes) || raise(SocketError, "#{problem}: #{name}")
      end

      def named(name, prefixes)
        prefixes.each do |prefix|
          full = name.start_with?(prefix) ? name : prefix + name
          return Socket::Constants.const_get(full, false) if full.match?(/\A[A-Z]\w*\z/) && Socket::Constants.const_defined?(full, false)
        end
        nil
      end

      FAMILIES = %w[AF_ PF_].freeze
      def family_named(name) = named(name, FAMILIES)
      def family(given) = number(given, FAMILIES, "unknown socket domain")
      def type(given) = number(given, ["SOCK_"], "unknown socket type")
      def ip?(family) = family == 2 || family == 10

      def level(family, given)
        name = Symbol === given ? given.name : String.try_convert(given)
        return Primitive.int(given) unless name
        return 1 if name == "SOL_SOCKET" || name == "SOCKET"
        ip?(family) && named(name, ["IPPROTO_"]) || raise(SocketError, "unknown protocol level: #{name}")
      end

      def option(family, level, given)
        return number(given, ["SO_"], "unknown socket level option name") if level == 1
        prefix = ip?(family) && OPTION_PREFIXES[level] or return Primitive.int(given)
        number(given, [prefix], "unknown #{OPTION_KINDS[level]} level option name")
      end

      def control_type(family, level, given)
        return number(given, ["SCM_"], "unknown UNIX control message") if level == 1
        prefix = ip?(family) && OPTION_PREFIXES[level] or return Primitive.int(given)
        number(given, [prefix], "unknown #{OPTION_KINDS[level]} control message")
      end

      # How inspect of an option or a control message starts
      def describe(object, family, level, number, prefix, kind)
        text = "#<#{object.class}: #{short_name("AF_", family) || "family:#{family}"}"
        name = short_name(prefix, number) if level == 1
        name = short_name(OPTION_PREFIXES[level], number) if level != 1 && ip?(family) && OPTION_PREFIXES[level]
        if level == 1
          text << " SOCKET"
        else
          text << " " << (ip?(family) && short_name("IPPROTO_", level) || "#{"cmsg_" if kind == "cmsg_type"}level:#{level}")
        end
        text << " " << (name || "#{kind}:#{number}")
      end

      # ---- errors

      def check(result, what)
        fail_with(-result, what) if Integer === result && result < 0
        result
      end

      def fail_with(error, what) = raise(SystemCallError.new(what, error))

      def fail_to_resolve(what, code, error)
        fail_with(error, what) if code == Socket::EAI_SYSTEM && error != 0
        problem = Socket::ResolutionError.new("#{what}: #{gai_strerror(code)}")
        problem.instance_variable_set(:@error_code, code)
        raise problem
      end

      def fail_at(error, what, host, port)
        what = "#{what} for #{host.inspect} port #{port}"
        raise IO::TimeoutError, what if error == Errno::ETIMEDOUT::Errno
        fail_with(error, what)
      end

      def timed_out(address) = raise(IO::TimeoutError, "user specified timeout for #{describe_address(address)}")

      # ---- addresses

      # The String for a struct sockaddr that a program gives, perhaps as an Addrinfo
      def address(given) = Addrinfo === given ? given.to_sockaddr : Primitive.str(given)

      def family_of(address) = address.bytesize < 2 ? 0 : address.unpack1("S")

      def text(string, limit, kind)
        string = Primitive.str(string)
        raise ArgumentError, "string contains null byte" if string.include?("\0")
        raise ArgumentError, "#{kind} too long (#{string.bytesize})" if string.bytesize >= limit
        string
      end

      SPECIAL_HOSTS = { "" => "0.0.0.0", "<any>" => "0.0.0.0", "<broadcast>" => "255.255.255.255" }.freeze

      # Asks for the addresses of a host and a service. Returns family, type, protocol, address and canonical name of each.
      # guess: takes only one type for a port number if none is given
      def resolve(host, port, family = 0, type = 0, protocol = 0, flags = 0, timeout: nil, guess: false, what: "getaddrinfo")
        case host
        when nil
        when Integer
          name = [host].pack("N").unpack("C4").join(".")
          flags |= Socket::AI_NUMERICHOST
        else
          name = text(host, Socket::NI_MAXHOST, "hostname")
          if (special = SPECIAL_HOSTS[name])
            name = special
            flags |= Socket::AI_NUMERICHOST
          end
        end
        case port
        when nil
        when Integer
          service = port.to_s
          flags |= Socket::AI_NUMERICSERV
        else
          service = text(port, Socket::NI_MAXSERV, "service name")
        end
        type = Socket::SOCK_DGRAM if guess && type == 0 && service&.match?(/\A\s*[-+]?\d+\z/)
        raise ArgumentError, "timeout must not be negative" if timeout && timeout < 0
        if type == Socket::SOCK_RAW && service&.match?(/\A\d{1,5}\z/) && name&.match?(/\A[\h:.]+\z/)
          raw = [service.to_i & 0xffff].pack("n") # the C library knows no ports for this type
          service = nil
        end
        found = getaddrinfo(name, service, family, type, protocol, flags, timeout)
        raise IO::TimeoutError, "user specified timeout for #{host} port #{port}" unless found
        if Array === found[0]
          found.each { |parts| parts[3].bytesplice(2, 2, raw) } if raw
          return found
        end
        raise SocketError, "newline at the end of hostname" if name&.end_with?("\n")
        fail_to_resolve(what, *found)
      end

      # Host and service of an address
      def names_of(address, flags)
        found = getnameinfo(address, flags)
        Integer === found[0] ? fail_to_resolve("getnameinfo", *found) : found
      end

      def ip_of(address) = names_of(address, 3)[0]

      # As IPSocket#addr has it
      def ip_array(address, numeric)
        family = family_of(address)
        host, port = names_of(address, 3)
        name = getnameinfo(address, 0)[0] unless numeric
        name = host unless String === name
        [(name("AF_", family) || "unknown:#{family}").dup, port.to_i, name, host]
      end

      # Whether a program wants numbers rather than names; nil if it does not say
      def numeric(given)
        case given
        when nil then nil
        when true, :hostname then false
        when false, :numeric then true
        when Symbol then raise ArgumentError, "invalid reverse_lookup flag: #{given.inspect}"
        else raise TypeError, "wrong argument type #{given.class} (expected true, false, :hostname, or :numeric)"
        end
      end

      def unix_address(path)
        path = Primitive.str(path)
        if path.bytesize > 108
          raise ArgumentError, "too long unix socket path (#{path.bytesize} bytes given but 108 bytes max)"
        end
        # an abstract name, which starts with a zero, has a length; that of a file ends with a zero
        path.empty? ? [1].pack("S") : path.start_with?("\0") ? [1].pack("S") + path.b : [1, path].pack("Sa108")
      end

      # Without the zeros at the end
      def unix_path(address) = address.byteslice(2..)&.b&.sub(/\0+\z/n, "") || "".b

      def unix_array(address) = ["AF_UNIX", unix_path(address)]

      def describe_address(address)
        size = address.bytesize
        return "empty-sockaddr" if size == 0
        return "too-short-sockaddr" if size < 2
        case family = family_of(address)
        when 0 then "UNSPEC"
        when 2
          bytes = address.byteslice(4, 4).to_s.unpack("C*")
          text = Array.new(4) { |i| bytes[i] || "?" }.join(".")
          port = address.byteslice(2, 2).unpack1("n")
          text << ":#{size > 4 ? port : "?"}" unless size > 4 && port == 0
          text << " (#{size} bytes for 16 bytes sockaddr_in)" if size != 16
          text
        when 10
          return "too-short-AF_INET6-sockaddr #{size} bytes" if size < 28
          text = ip_of(address)
          port = address.byteslice(2, 2).unpack1("n")
          text = "[#{text}]:#{port}" if port != 0
          text += "(sockaddr #{size - 28} bytes too long)" if size > 28
          text
        when 1
          path = unix_path(address)
          return "empty-path-AF_UNIX-sockaddr" if path.empty?
          return "UNIX" + path.bytes.map { |b| ":%02x" % b }.join if path.match?(/[^!-~]/n)
          path.start_with?("/") ? path : "UNIX " + path
        when 17 then describe_hardware(address)
        else (name = name("AF_", family)) ? "#{name} address format unknown" : "unknown address family #{family}"
        end
      end

      # struct sockaddr_ll
      def describe_hardware(address)
        size = address.bytesize
        parts = []
        parts << "protocol=#{address.unpack1("@2n")}" if size >= 4
        if size >= 8
          index = address.unpack1("@4i")
          parts << (interface_name(index) || "ifindex=#{index}")
        end
        parts << "hatype=#{address.unpack1("@8S")}" if size >= 10
        if size >= 11
          kind = address.getbyte(10)
          parts << (%w[HOST BROADCAST MULTICAST OTHERHOST OUTGOING][kind] || "pkttype=#{kind}")
        end
        length = address.getbyte(11)
        parts << "halen=#{length}" if length && size != 12 + length
        parts << "hwaddr" + (length > 0 ? "=" : "") + address.byteslice(12, length).bytes.map { |b| "%02x" % b }.join(":") if size > 12
        parts << "(#{size} bytes for 20 bytes sockaddr_ll)" if !length || size != 12 + length
        "PACKET[#{parts.join(" ")}]"
      end

      # ---- sockets

      def prepared(socket)
        socket.instance_variable_set(:@__numeric, BasicSocket.do_not_reverse_lookup)
        socket
      end

      def create(socket, family, type, protocol, what = "socket(2)", path = nil)
        check(open(prepared(socket), family, type, protocol, path), what)
      end

      def accepted(listener, type, exception, waits = true)
        file, address = accepted = accept(listener, waits, type && prepared(type.allocate))
        if !address
          if !waits && [11, 71, 103].include?(-file) # EAGAIN, EPROTO, ECONNABORTED
            return :wait_readable if exception == false
            raise IO::EAGAINWaitReadable, "accept(2) would block" if file == -11
            raise SystemCallError.new("accept(2) would block", -file).extend(IO::WaitReadable)
          end
          fail_with(-file, "accept(2)")
        end
        accepted
      end

      # Addrinfo for the other end, or for where a message came from
      def info(socket, address)
        type = getsockopt(socket, 1, Socket::SO_TYPE, 4)
        check(type, "getsockopt(SO_TYPE)")
        Addrinfo.new(address, family_of(address), type.unpack1("i"))
      end

      def datagrams?(socket) = check(getsockopt(socket, 1, Socket::SO_TYPE, 4), "getsockopt(SO_TYPE)").unpack1("i") == Socket::SOCK_DGRAM

      # Yields the address to make what recvfrom returns with the data. Returns nil at the end.
      def receive(socket, length, flags, buffer, waits, exception = true)
        raise IOError, "#{waits ? "recv" : "recvfrom"} for buffered IO" if unread?(socket)
        buffer = Primitive.str(buffer) unless buffer.nil?
        data, address = recvfrom(socket, Primitive.int(length), flags.nil? ? 0 : Primitive.int(flags), waits)
        if Integer === data
          if !waits && data == -11
            return :wait_readable if exception == false
            raise IO::EAGAINWaitReadable, "recvfrom(2) would block"
          end
          fail_with(-data, "recvfrom(2)")
        end
        return nil if data.empty? && !datagrams?(socket)
        if buffer
          encoding = buffer.encoding
          data = buffer.replace(data).force_encoding(encoding)
        end
        block_given? ? [data, yield(address)] : data
      end

      # TCPSocket.new
      def open_tcp(socket, host, port, local_host, local_port, resolving, connecting, all, fallback)
        if all && (resolving || connecting)
          raise ArgumentError, "Cannot specify open_timeout along with connect_timeout or resolv_timeout"
        end
        start = Process.clock_gettime(Process::CLOCK_MONOTONIC)
        limit = all || resolving
        given = Integer === host || host && (SPECIAL_HOSTS.key?(host) || address?(host))
        fallback &&= !given && local_port.to_s.to_i <= 0 # two connections cannot have the same port
        find_locals = -> { resolve(local_host, local_port, 0, Socket::SOCK_STREAM, timeout: limit) if local_host || local_port }
        locals = find_locals.() if fallback
        families = locals ? locals.map(&:first).uniq : []
        family = fallback && families.size == 1 ? families[0] : 0
        what = fallback && family == 0 ? "getaddrinfo(3)" : "getaddrinfo"
        goals = resolve(host, port, family, Socket::SOCK_STREAM, timeout: limit, what:)
        locals = find_locals.() unless fallback
        if fallback # the families take turns. IPv6 is first, so that without it the error is that of IPv4
          first, second = goals.partition { |goal| goal[0] == Socket::AF_INET6 }
          first, second = second, first if first.empty?
          goals = first.zip(second).flatten(1).compact + (second[first.size..] || [])
        end
        goals = goals.filter_map do |family, type, protocol, address|
          local = locals&.find { |x| x[0] == family }
          [family, type, protocol, address, local && local[3]] if local || !locals
        end
        fail_at(Errno::EAFNOSUPPORT::Errno, "bind(2)", local_host, local_port) if goals.empty?
        if all
          connecting = all - (Process.clock_gettime(Process::CLOCK_MONOTONIC) - start)
          raise IO::TimeoutError, "user specified timeout for #{host} port #{port}" if connecting < 0
        end
        result, at, what = connect_first(prepared(socket), goals, fallback ? 0.25 : nil, connecting)
        unless result
          raise IO::TimeoutError, "user specified timeout for #{host} port #{port}" if goals.size > 1
          timed_out(goals[0][3])
        end
        if result < 0
          host, port = local_host, local_port if what == "bind(2)"
          fail_at(-result, what, host, port)
        end
      end

      # TCPServer.new
      def open_server(socket, host, port)
        result, what = nil
        resolve(host, port, 0, Socket::SOCK_STREAM, 0, Socket::AI_PASSIVE).each do |family, type, protocol, address|
          result = open(prepared(socket), family, type, protocol, nil)
          what = "socket(2)"
          next if result < 0
          setsockopt(socket, 1, Socket::SO_REUSEADDR, [1].pack("i"))
          result = bind(socket, address)
          what = "bind(2)"
          break if result >= 0
          socket.close
        end
        fail_at(-result, what, host, port) if result < 0
        check(listen(socket, Socket::SOMAXCONN), "listen(2)")
      end

      # UNIXSocket.new and UNIXServer.new
      def open_unix(socket, path, server)
        path = File.path(path) unless String === path && (path.empty? || path.start_with?("\0"))
        if path.bytesize > 108
          raise ArgumentError, "too long unix socket path (#{path.bytesize}bytes given but 108bytes max)"
        end
        address = unix_address(path)
        create(socket, 1, Socket::SOCK_STREAM, 0, "socket(2) for #{path}", server ? path : nil)
        begin
          result = server ? bind(socket, address) : connect(socket, address, socket.timeout, true)
          timed_out(address) unless result
          check(result, "connect(2) for #{path}")
          check(listen(socket, Socket::SOMAXCONN), "listen(2) for #{path}") if server
          done = true
        ensure
          socket.close unless done
        end
        socket.instance_variable_set(:@__path, path.dup.freeze) if server
      end

      def pair(type, family, kind, protocol)
        both = [prepared(type.allocate), prepared(type.allocate)]
        check(open_pair(*both, family, kind, protocol), "socketpair(2)")
        return both unless block_given?
        begin
          yield both
        ensure
          both.each { |socket| socket.close rescue nil }
        end
      end

      def interface(number, before, otherwise) = (name = interface_name(number)) ? before + name : "#{otherwise}#{number}"
      def ipv4(bytes) = bytes.unpack("C4").join(".")
      def ipv6(bytes) = ip_of([10, bytes, 0].pack("Sx6a16L"))
    end
  end
  private_constant :Sock
end

class Addrinfo; end

# also for their singleton methods, which do not see the constants of a parent
[BasicSocket, IPSocket, TCPSocket, TCPServer, UDPSocket, UNIXSocket, UNIXServer, Socket, Addrinfo].each do |type|
  type.const_set(:Sock, Boule.const_get(:Sock))
  type.private_constant :Sock
end

class BasicSocket
  @numeric = true

  class << self
    def do_not_reverse_lookup = BasicSocket.instance_variable_get(:@numeric)
    def do_not_reverse_lookup=(value)
      BasicSocket.instance_variable_set(:@numeric, value ? true : false)
    end

    def for_fd(file)
      file = Primitive.int(file)
      type = Sock.type_of(file)
      Sock.fail_with(9, "fstat(2)") if type == -9
      Sock.fail_with(9, "not a socket file descriptor") if type < 0
      Sock.attach(Sock.prepared(allocate), file)
    end
  end
  undef_method :initialize

  def do_not_reverse_lookup
    fileno
    @__numeric
  end

  def do_not_reverse_lookup=(value)
    fileno
    @__numeric = value ? true : false
  end

  def close_read
    fileno
    Sock.close_one(self, 0)
    Sock.writes?(self) ? nil : close
  end

  def close_write
    fileno
    return close unless Sock.reads?(self)
    Sock.close_one(self, 1)
  end

  def shutdown(how = nil)
    how = how.nil? ? 2 : Sock.number(how, ["SHUT_"], "unknown shutdown argument")
    raise ArgumentError, "`how' should be either :SHUT_RD, :SHUT_WR, :SHUT_RDWR" unless how.between?(0, 2)
    Sock.check(Sock.shutdown(self, how), "shutdown(2)")
  end

  def setsockopt(level, name = (none = true; nil), value = (short = true; nil))
    level, name, value = level.level, level.optname, level.data if none
    raise ArgumentError, "wrong number of arguments (given 2, expected 3)" if short && !none
    family = __family
    level = Sock.level(family, level)
    name = Sock.option(family, level, name)
    value = [value == true ? 1 : value || 0].pack("i") if Integer === value || value == true || value == false
    Sock.check(Sock.setsockopt(self, level, name, Primitive.str(value)), "setsockopt(2)")
  end

  def getsockopt(level, name)
    family = __family
    level = Sock.level(family, level)
    name = Sock.option(family, level, name)
    data = Sock.getsockopt(self, level, name, [1, 2, 9, 5, 6, 10].include?(name) ? 4 : 256)
    Socket::Option.new(family, level, name, Sock.check(data, "getsockopt(2)"))
  end

  def getsockname = Sock.check(Sock.getsockname(self), "getsockname(2)")
  def getpeername = Sock.check(Sock.getpeername(self), "getpeername(2)")
  def local_address = Sock.info(self, getsockname)
  def remote_address = Sock.info(self, getpeername)

  def send(message, flags, address = nil)
    message = Primitive.str(message)
    address = Sock.address(address) unless address.nil?
    Sock.check(Sock.sendto(self, message, Primitive.int(flags), address, true), address ? "sendto(2)" : "send(2)")
  end

  def recv(length, flags = nil, buffer = nil) = Sock.receive(self, length, flags, buffer, true)

  private

  def __family
    address = Sock.getsockname(self)
    String === address ? Sock.family_of(address) : 0
  end

  def __recv_nonblock(length, flags, buffer, exception) = Sock.receive(self, length, flags, buffer, false, exception)

  def __read_nonblock(length, buffer, exception)
    IO.instance_method(:read_nonblock).bind_call(self, length, buffer, exception: exception != false)
  end

  def __write_nonblock(text, exception) = IO.instance_method(:write_nonblock).bind_call(self, text, exception: exception != false)

  def __sendmsg(message, flags, address, controls, waits = true, exception = true)
    message = Primitive.str(message)
    family = __family
    control = "".b
    (Array === controls ? controls : []).each do |one|
      if (parts = Array.try_convert(one))
        raise ArgumentError, "an element of controls should be 3-elements array" if parts.size != 3
        level, type, data = parts
      else
        level, type, data = one.level, one.type, one.data
      end
      level = Sock.level(family, level)
      type = Sock.control_type(family, level, type)
      data = Primitive.str(data)
      control << [16 + data.bytesize, level, type].pack("Qii") << data.b << "\0" * (-data.bytesize % 8)
    end
    address = Sock.address(address) unless address.nil?
    sent = Sock.sendmsg(self, message, flags.nil? ? 0 : Primitive.int(flags), address, control, waits)
    if !waits && sent == -11
      return :wait_writable if exception == false
      raise IO::EAGAINWaitWritable, "sendmsg(2) would block"
    end
    Sock.check(sent, "sendmsg(2)")
  end

  def __sendmsg_nonblock(message, flags, address, controls, exception) = __sendmsg(message, flags, address, controls, false, exception)

  def __recvmsg(length, flags, control_length, rights, waits = true, exception = true)
    raise IOError, "recvmsg for buffered IO" if Sock.unread?(self)
    data, address, flags, controls = Sock.recvmsg(self, length, control_length, Primitive.int(flags), waits)
    if Integer === data
      if !waits && data == -11
        return :wait_readable if exception == false
        raise IO::EAGAINWaitReadable, "recvmsg(2) would block"
      end
      Sock.fail_with(-data, "recvmsg(2)")
    end
    return nil if data.empty? && !Sock.datagrams?(self)
    family = __family
    controls.map! do |level, type, bytes|
      control = Socket::AncillaryData.new(family, level, type, bytes)
      if level == 1 && type == 1
        rights ? control.instance_variable_set(:@unix_rights, __received(bytes)) : Sock.close_received(bytes)
      end
      control
    end
    [data, Sock.info(self, address), flags, *controls]
  end

  def __received(bytes)
    bytes.unpack("i*").map { |file| Sock.type_of(file) < 0 ? IO.for_fd(file) : Socket.for_fd(file) }.freeze
  end

  def __recvmsg_nonblock(length, flags, control_length, rights, exception)
    __recvmsg(length, flags, control_length, rights, false, exception)
  end
end

class Socket
  @fallback = true

  class << self
    def tcp_fast_fallback = Socket.instance_variable_get(:@fallback)
    def tcp_fast_fallback=(value)
      Socket.instance_variable_set(:@fallback, value)
    end

    def socketpair(family, type, protocol = nil, &)
      Sock.pair(self, Sock.family(family), Sock.type(type), protocol.nil? ? 0 : Primitive.int(protocol), &)
    end
    alias pair socketpair

    def gethostname = Sock.check(Sock.gethostname, "gethostname(3)")

    def gethostbyname(name)
      warn("Socket.gethostbyname is deprecated; use Addrinfo.getaddrinfo instead.", uplevel: 1)
      __host(name) { |address| address.byteslice(*(Sock.family_of(address) == 2 ? [4, 4] : [8, 16])) }
    end

    # Name, other names, family and addresses
    private def __host(name)
      found = Sock.resolve(name, nil, 0, SOCK_STREAM, 0, AI_CANONNAME)
      canonical = found[0][4]
      others = canonical && Sock.host_named(canonical)&.at(1) || []
      [canonical || name, others, found[0][0], *found.map { |x| yield x[3] }]
    end

    def gethostbyaddr(address, family = nil)
      warn("Socket.gethostbyaddr is deprecated; use Addrinfo#getnameinfo instead.", uplevel: 1)
      address = Primitive.str(address)
      family = family.nil? ? (address.bytesize == 16 ? AF_INET6 : AF_INET) : Sock.family(family)
      name, others, family, addresses = Sock.host_at(address, family) || raise(SocketError, "host not found")
      [name, others, family, *addresses]
    end

    def getservbyname(name, protocol = nil)
      name = Primitive.str(name)
      protocol = protocol.nil? ? "tcp" : Primitive.str(protocol)
      port = Sock.service_named(name, protocol) and return port
      Integer(name, exception: false) || raise(SocketError, "no such service #{name}/#{protocol}")
    end

    def getservbyport(port, protocol = nil)
      port = Primitive.int(port)
      unless port.between?(0, 65535)
        raise RangeError, "integer #{port} too #{port > 0 ? "big" : "small"} to convert into `int16_t'"
      end
      protocol = protocol.nil? ? "tcp" : Primitive.str(protocol)
      Sock.service_at(port, protocol) || raise(SocketError, "no such service for port #{port}/#{protocol}")
    end

    def getaddrinfo(host, port, family = nil, type = nil, protocol = nil, flags = nil, reverse_lookup = nil)
      family = family.nil? ? 0 : Sock.family(family)
      type = type.nil? ? 0 : Sock.type(type)
      numeric = Sock.numeric(reverse_lookup)
      numeric = BasicSocket.do_not_reverse_lookup if numeric.nil?
      Sock.resolve(host, port, family, type, protocol || 0, flags || 0).map do |family, type, protocol, address, name|
        all = Sock.ip_array(address, numeric)
        all[2] = name if name
        all.push(family, type, protocol)
      end
    end

    def getnameinfo(address, flags = nil)
      flags = flags.nil? ? 0 : Primitive.int(flags)
      if (one = Addrinfo === address ? address.to_sockaddr : String.try_convert(address))
        return Sock.names_of(one, flags)
      end
      parts = Array.try_convert(address) or raise TypeError, "expecting String or Array"
      raise ArgumentError, "array size should be 3 or 4, #{parts.size} given" if parts.size < 3
      family, port, host, numeric = parts
      found = Sock.resolve(numeric || host, port, family.nil? ? 0 : Sock.family(family), flags & NI_DGRAM == 0 ? SOCK_STREAM : SOCK_DGRAM, 0,
                           numeric ? AI_NUMERICHOST : 0)
      names = found.map { |x| Sock.names_of(x[3], flags) }.uniq
      raise SocketError, "sockaddr resolved to multiple nodename" if names.size > 1
      names[0]
    end

    def sockaddr_in(port, host) = Sock.resolve(host, port, guess: true)[0][3]
    alias pack_sockaddr_in sockaddr_in

    def unpack_sockaddr_in(address)
      address = Sock.address(address)
      raise ArgumentError, "too short sockaddr" if address.bytesize < 2
      raise ArgumentError, "not an AF_INET/AF_INET6 sockaddr" unless Sock.ip?(Sock.family_of(address))
      host = Sock.ip_of(address)
      [address.unpack1("@2n"), host]
    end

    def sockaddr_un(path) = Sock.unix_address(path)
    alias pack_sockaddr_un sockaddr_un

    def unpack_sockaddr_un(address)
      address = Sock.address(address)
      raise ArgumentError, "too short sockaddr" if address.bytesize < 2
      raise ArgumentError, "not an AF_UNIX sockaddr" if Sock.family_of(address) != AF_UNIX
      raise TypeError, "too long sockaddr_un - #{address.bytesize} longer than 110" if address.bytesize > 110
      Sock.unix_path(address)
    end

    def ip_address_list
      Sock.check(Sock.interfaces, "getifaddrs").filter_map do |_, _, address|
        Addrinfo.new(address, Sock.family_of(address)) if address && Sock.ip?(Sock.family_of(address))
      end
    end

    def getifaddrs = Sock.check(Sock.interfaces, "getifaddrs").map { |parts| Ifaddr.__send__(:__make, parts) }
  end

  def initialize(family, type, protocol = nil)
    Sock.create(self, Sock.family(family), Sock.type(type), protocol.nil? ? 0 : Primitive.int(protocol))
  end

  def connect(address)
    address = Sock.address(given = address)
    result = Sock.connect(self, address, timeout, true)
    Sock.timed_out(address) unless result
    Sock.check(result, "connect(2) for #{__shown(given)}")
  end

  def bind(address)
    address = Sock.address(given = address)
    Sock.check(Sock.bind(self, address), "bind(2) for #{__shown(given)}")
  end

  def listen(waiting) = Sock.check(Sock.listen(self, Primitive.int(waiting)), "listen(2)")

  def accept
    socket, address = Sock.accepted(self, Socket, true)
    [socket, Sock.info(socket, address)]
  end

  def sysaccept
    file, address = Sock.accepted(self, nil, true)
    [file, Addrinfo.new(address, Sock.family_of(address), Sock.type_of(file))]
  end

  def recvfrom(length, flags = nil, buffer = nil) = Sock.receive(self, length, flags, buffer, true) { |address| Sock.info(self, address) }

  private

  def __shown(address) = Addrinfo === address ? address.inspect_sockaddr : Sock.describe_address(address)

  def __connect_nonblock(address, exception)
    address = Sock.address(given = address)
    result = Sock.connect(self, address, nil, false)
    if result == -115 # EINPROGRESS
      return :wait_writable if exception == false
      raise IO::EINPROGRESSWaitWritable, "connect(2) would block"
    end
    return 0 if result == -106 && exception == false # EISCONN
    Sock.check(result, "connect(2) for #{__shown(given)}")
  end

  def __accept_nonblock(exception)
    socket, address = Sock.accepted(self, Socket, exception, false)
    address ? [socket, Sock.info(socket, address)] : socket
  end

  def __recvfrom_nonblock(length, flags, buffer, exception)
    Sock.receive(self, length, flags, buffer, false, exception) { |address| Sock.info(self, address) }
  end

  # An option as getsockopt returns it
  class Option
    class << self
      def int(family, level, name, value) = new(family, level, name, [Primitive.int(value)].pack("i"))
      def byte(family, level, name, value) = new(family, level, name, [Primitive.int(value)].pack("C"))
      def bool(family, level, name, value) = new(family, level, name, [value ? 1 : 0].pack("i"))

      def linger(on, seconds)
        on = Integer.try_convert(on) || (on ? 1 : 0)
        new(AF_UNSPEC, SOL_SOCKET, SO_LINGER, [on, Primitive.int(seconds)].pack("ii"))
      end

      def ipv4_multicast_loop(value) = int(AF_INET, IPPROTO_IP, IP_MULTICAST_LOOP, value)
      def ipv4_multicast_ttl(value) = int(AF_INET, IPPROTO_IP, IP_MULTICAST_TTL, value)
    end

    def initialize(family, level, name, data)
      @family = Sock.family(family)
      @level = Sock.level(@family, level)
      @optname = Sock.option(@family, @level, name)
      @data = Primitive.str(data)
    end

    attr_reader :family, :level, :optname, :data
    alias to_s data

    def int = __sized(4, "int").unpack1("i")
    def byte = __sized(1, "char").unpack1("C")
    def bool = @data.bytesize == 1 ? @data != "\0" : int != 0
    def unpack(template) = @data.unpack(template)

    def linger
      raise TypeError, "linger socket option expected" unless @level == SOL_SOCKET && @optname == SO_LINGER
      on, seconds = __sized(8, "struct linger").unpack("ii")
      [on == 0 ? false : on == 1 ? true : on, seconds]
    end

    def ipv4_multicast_loop = __ipv4(IP_MULTICAST_LOOP, "loop")
    def ipv4_multicast_ttl = __ipv4(IP_MULTICAST_TTL, "ttl")

    def inspect
      "#{Sock.describe(self, @family, @level, @optname, "SO_", "optname")} #{__value || @data.dump}>"
    end

    private

    def __ipv4(name, kind)
      return int if @family == AF_INET && @level == IPPROTO_IP && @optname == name
      raise TypeError, "ipv4_multicast_#{kind} socket option expected"
    end

    def __sized(size, type)
      return @data if @data.bytesize == size
      raise TypeError, "size differ.  expected as sizeof(#{type})=#{size} but #{@data.bytesize}"
    end

    # In words, or nil
    def __value
      size = @data.bytesize
      number = @data.unpack1("i") if size == 4
      case @level
      when SOL_SOCKET
        case @optname
        when SO_DEBUG, SO_ACCEPTCONN, SO_BROADCAST, SO_REUSEADDR, SO_KEEPALIVE, SO_OOBINLINE, SO_SNDBUF, SO_RCVBUF, SO_DONTROUTE,
             SO_RCVLOWAT, SO_SNDLOWAT
          number
        when SO_ERROR then number && "#{SystemCallError.new(number).message} (#{number})"
        when SO_TYPE then number && (Sock.name("SOCK_", number) || number)
        when SO_LINGER
          return if size != 8
          on, seconds = @data.unpack("ii")
          "#{on == 0 ? "off" : on == 1 ? "on" : "on(#{on})"} #{seconds}sec"
        when SO_RCVTIMEO, SO_SNDTIMEO then size == 16 ? "%d.%06dsec" % @data.unpack("qq") : nil
        when SO_PEERCRED then size == 12 ? "pid=%d euid=%d egid=%d (ucred)" % @data.unpack("III") : nil
        end
      when IPPROTO_IP then Sock.ip?(@family) ? __ip_value(size, number) : nil
      when IPPROTO_IPV6 then Sock.ip?(@family) ? __ipv6_value(size, number) : nil
      when IPPROTO_TCP then Sock.ip?(@family) && @optname == TCP_NODELAY ? number : nil
      end
    end

    def __ip_value(size, number)
      case @optname
      when IP_MULTICAST_LOOP, IP_MULTICAST_TTL then return number
      when IP_MULTICAST_IF then return Sock.ipv4(@data) if size == 4
      when IP_ADD_MEMBERSHIP, IP_DROP_MEMBERSHIP then return "#{Sock.ipv4(@data)} #{Sock.ipv4(@data.byteslice(4, 4))}" if size == 8
      else return
      end
      return if size != 12
      "#{Sock.ipv4(@data)} #{Sock.ipv4(@data.byteslice(4, 4))} #{Sock.interface(@data.unpack1("@8i"), "", "ifindex:")}"
    end

    def __ipv6_value(size, number)
      case @optname
      when IPV6_MULTICAST_HOPS, IPV6_UNICAST_HOPS, IPV6_V6ONLY then number
      when IPV6_MULTICAST_LOOP then number && number & 0xffffffff
      when IPV6_MULTICAST_IF then number && Sock.interface(number, "", "")
      when IPV6_JOIN_GROUP, IPV6_LEAVE_GROUP
        "#{Sock.ipv6(@data)} #{Sock.interface(@data.unpack1("@16I"), "", "interface:")}" if size == 20
      end
    end
  end

  # A control message of sendmsg and recvmsg
  class AncillaryData
    class << self
      def int(family, level, type, value) = new(family, level, type, [Primitive.int(value)].pack("i"))

      def unix_rights(*files)
        files.each { |file| raise TypeError, "IO expected" unless IO === file }
        result = new(AF_UNIX, SOL_SOCKET, SCM_RIGHTS, files.map(&:fileno).pack("i*"))
        result.instance_variable_set(:@unix_rights, files)
        result
      end

      def ip_pktinfo(address, interface, local = address)
        local = address if local.nil?
        first, second = [[address, "addr", "addr"], [local, "spec_dat", "spec_dst"]].map do |given, kind, name|
          given = Sock.address(given)
          raise ArgumentError, "#{kind} size different to AF_INET sockaddr" if given.bytesize != 16
          raise ArgumentError, "#{name} is not AF_INET sockaddr" if Sock.family_of(given) != AF_INET
          given.byteslice(4, 4)
        end
        new(AF_INET, IPPROTO_IP, IP_PKTINFO, [Primitive.int(interface)].pack("i") + second + first)
      end

      def ipv6_pktinfo(address, interface)
        address = Sock.address(address)
        raise ArgumentError, "addr size different to AF_INET6 sockaddr" if address.bytesize != 28
        raise ArgumentError, "addr is not AF_INET6 sockaddr" if Sock.family_of(address) != AF_INET6
        new(AF_INET6, IPPROTO_IPV6, IPV6_PKTINFO, address.byteslice(8, 16) + [Primitive.int(interface)].pack("I"))
      end
    end

    def initialize(family, level, type, data)
      @family = Sock.family(family)
      @level = Sock.level(@family, level)
      @type = Sock.control_type(@family, @level, type)
      @data = Primitive.str(data)
    end

    attr_reader :family, :level, :type, :data

    def cmsg_is?(level, type)
      level = Sock.level(@family, level)
      type = Sock.control_type(@family, level, type)
      @level == level && @type == type
    end

    def int
      return @data.unpack1("i") if @data.bytesize == 4
      raise TypeError, "size differ.  expected as sizeof(int)=4 but #{@data.bytesize}"
    end

    def unix_rights
      raise TypeError, "SCM_RIGHTS ancillary data expected" unless @level == SOL_SOCKET && @type == SCM_RIGHTS
      @unix_rights
    end

    def timestamp
      if @level == SOL_SOCKET && @data.bytesize == 16
        return Time.at(*@data.unpack("qq")) if @type == SCM_TIMESTAMP
        return Time.at(*@data.unpack("qq"), :nsec) if @type == SCM_TIMESTAMPNS
      end
      raise TypeError, "timestamp ancillary data expected"
    end

    def ip_pktinfo
      unless @level == IPPROTO_IP && @type == IP_PKTINFO && @data.bytesize == 12
        raise TypeError, "IP_PKTINFO ancillary data expected"
      end
      interface, local, address = @data.unpack("ia4a4")
      local, address = [local, address].map { |x| Addrinfo.new([AF_INET, x].pack("Sx2a4x8"), PF_INET) }
      [address, interface, local]
    end

    def ipv6_pktinfo
      unless @level == IPPROTO_IPV6 && @type == IPV6_PKTINFO && @data.bytesize == 20
        raise TypeError, "IPV6_PKTINFO ancillary data expected"
      end
      address, interface = @data.unpack("a16I")
      near = address.getbyte(0) == 0xfe && address.getbyte(1) & 0xc0 == 0x80
      [Addrinfo.new([AF_INET6, address, near ? interface : 0].pack("Sx6a16L"), PF_INET6), interface]
    end

    def ipv6_pktinfo_addr = ipv6_pktinfo[0]
    def ipv6_pktinfo_ifindex = ipv6_pktinfo[1]

    def inspect
      "#{Sock.describe(self, @family, @level, @type, "SCM_", "cmsg_type")} #{__value || @data.dump}>"
    end

    private def __value
      size = @data.bytesize
      if @level == SOL_SOCKET
        case @type
        when SCM_TIMESTAMP then size == 16 ? timestamp.strftime("%F %T.%6N") : nil
        when SCM_TIMESTAMPNS then size == 16 ? timestamp.strftime("%F %T.%9N") : nil
        when SCM_RIGHTS then size > 0 && size % 4 == 0 ? @data.unpack("i*").join(" ") : nil
        when SCM_CREDENTIALS then size == 12 ? "pid=%d uid=%d gid=%d (ucred)" % @data.unpack("III") : nil
        end
      elsif @family == AF_INET && @level == IPPROTO_IP && @type == IP_PKTINFO && size == 12
        interface, local, address = @data.unpack("ia4a4")
        "#{Sock.ipv4(address)} #{Sock.interface(interface, "", "ifindex:")} spec_dst:#{Sock.ipv4(local)}"
      elsif Sock.ip?(@family) && @level == IPPROTO_IPV6 && @type == IPV6_PKTINFO && size == 20
        "#{Sock.ipv6(@data)} #{Sock.interface(@data.unpack1("@16I"), "", "ifindex:")}"
      end
    end
  end

  # A network interface with one of its addresses
  class Ifaddr
    class << self
      undef_method :new
      undef_method :allocate
      private def __make(parts)
        made = Class.instance_method(:allocate).bind_call(self)
        made.__send__(:__fill, *parts)
        made
      end
    end

    attr_reader :name, :flags, :addr, :netmask, :broadaddr, :dstaddr

    def ifindex
      number = Sock.interface_number(@name)
      number == 0 ? raise(ArgumentError, "invalid interface name: #{@name}") : number
    end

    FLAGS = %w[
      UP BROADCAST DEBUG LOOPBACK POINTOPOINT NOTRAILERS RUNNING NOARP PROMISC ALLMULTI MASTER SLAVE MULTICAST PORTSEL AUTOMEDIA DYNAMIC
    ].freeze
    SHOWN = %w[
      UP BROADCAST DEBUG LOOPBACK POINTOPOINT RUNNING NOARP PROMISC NOTRAILERS ALLMULTI MASTER SLAVE MULTICAST PORTSEL AUTOMEDIA DYNAMIC
    ].freeze
    private_constant :FLAGS, :SHOWN

    def inspect
      text = "#<#{self.class} #{@name}"
      if @flags != 0
        names = SHOWN.select { |name| @flags[FLAGS.index(name)] == 1 }
        rest = @flags >> FLAGS.size << FLAGS.size
        names << "0x#{rest.to_s(16)}" if rest != 0
        text << " " << names.join(",")
      end
      text << " #{@addr.inspect_sockaddr}" if @addr
      text << " netmask=#{@netmask.inspect_sockaddr}" if @netmask
      text << " broadcast=#{@broadaddr.inspect_sockaddr}" if @broadaddr
      text << " dstaddr=#{@dstaddr.inspect_sockaddr}" if @dstaddr
      text << ">"
    end

    private def __fill(name, flags, *addresses)
      @name, @flags = name, flags
      @addr, @netmask, other = addresses.map { |x| x && Addrinfo.new(x, Sock.family_of(x)) }
      @broadaddr = flags & IFF_BROADCAST != 0 ? other : nil
      @dstaddr = flags & IFF_POINTOPOINT != 0 ? other : nil
    end
  end
end

class IPSocket
  class << self
    def getaddress(host) = Sock.ip_of(Sock.resolve(host, nil, 0, Socket::SOCK_STREAM)[0][3])
  end

  def addr(reverse_lookup = nil) = Sock.ip_array(getsockname, __numeric(reverse_lookup))
  def peeraddr(reverse_lookup = nil) = Sock.ip_array(getpeername, __numeric(reverse_lookup))

  def recvfrom(length, flags = nil, buffer = nil)
    Sock.receive(self, length, flags, buffer, true) { |address| address.empty? ? nil : Sock.ip_array(address, @__numeric) }
  end

  def inspect
    text = super
    return text if closed? || !text.end_with?(">")
    address = Sock.getsockname(self)
    return text unless String === address && Sock.ip?(Sock.family_of(address))
    host, port = Sock.names_of(address, 3)
    "#{text.chop}, #{Sock.name("AF_", Sock.family_of(address))}, #{host}, #{port}>"
  end

  private def __numeric(given)
    numeric = Sock.numeric(given)
    numeric.nil? ? do_not_reverse_lookup : numeric
  end
end

class TCPSocket
  class << self
    def gethostbyname(name)
      warn("TCPSocket.gethostbyname is deprecated; use Addrinfo.getaddrinfo instead.", uplevel: 1)
      Socket.__send__(:__host, name) { |address| Sock.ip_of(address) }
    end
  end

  def initialize(host, port, local_host = nil, local_port = nil, resolv_timeout: nil, connect_timeout: nil, open_timeout: nil,
                 fast_fallback: nil, test_mode_settings: nil)
    fast_fallback = Socket.tcp_fast_fallback if fast_fallback.nil?
    Sock.open_tcp(self, host, port, local_host, local_port, resolv_timeout, connect_timeout, open_timeout, fast_fallback)
  end
end

class TCPServer
  def initialize(host = nil, port) = Sock.open_server(self, host, port)
  def accept = Sock.accepted(self, TCPSocket, true)[0]
  def sysaccept = Sock.accepted(self, nil, true)[0]
  def listen(waiting) = Sock.check(Sock.listen(self, Primitive.int(waiting)), "listen(2)")

  private def __accept_nonblock(exception)
    socket, = Sock.accepted(self, TCPSocket, exception, false)
    socket
  end
end

class UDPSocket
  def initialize(family = Socket::AF_INET) = Sock.create(self, Sock.family(family), Socket::SOCK_DGRAM, 0, "socket(2) - udp")

  def connect(host, port) = __each(host, port, "connect(2)") { |address| Sock.connect(self, address, timeout, true) || Sock.timed_out(address) }
  def bind(host, port) = __each(host, port, "bind(2)") { |address| Sock.bind(self, address) }

  def send(message, flags, host = nil, port = (none = true; nil))
    return super(message, flags, host) if none
    message = Primitive.str(message)
    flags = Primitive.int(flags)
    __each(host, port, "sendto(2)") { |address| Sock.sendto(self, message, flags, address, true) }
  end

  private

  # Tries one address after the other
  def __each(host, port, what)
    result = nil
    Sock.resolve(host, port, __family, Socket::SOCK_DGRAM).each do |_, _, _, address|
      result = yield address
      return result if result >= 0
    end
    Sock.fail_at(-result, what, host, port)
  end

  def __recvfrom_nonblock(length, flags, buffer, exception)
    Sock.receive(self, length, flags, buffer, false, exception) { |address| address.empty? ? nil : Sock.ip_array(address, @__numeric) }
  end
end

class UNIXSocket
  def getpeereid = Sock.check(Sock.getsockopt(self, 1, 17, 12), "getsockopt(SO_PEERCRED)").unpack("@4II")

  class << self
    def socketpair(type = Socket::SOCK_STREAM, protocol = 0, &)
      Sock.pair(self, Socket::AF_UNIX, Sock.type(type), Primitive.int(protocol), &)
    end
    alias pair socketpair
  end

  def initialize(path) = Sock.open_unix(self, path, false)

  def path
    fileno
    (@__path ||= Sock.unix_path(getsockname).freeze).dup
  end

  def addr = Sock.unix_array(getsockname)
  def peeraddr = Sock.unix_array(getpeername)

  def recvfrom(length, flags = nil, buffer = nil)
    Sock.receive(self, length, flags, buffer, true) { |address| Sock.unix_array(address) }
  end

  def send_io(file)
    file = file.fileno if IO === file
    raise TypeError, "neither IO nor file descriptor" unless Integer === file
    Sock.check(Sock.sendmsg(self, "\0", 0, nil, [20, 1, 1, file].pack("Qiiix4"), true), "sendmsg(2)")
    nil
  end

  def recv_io(type = IO, mode = nil)
    data, _, _, controls = Sock.recvmsg(self, 1, 24, 0, true)
    Sock.fail_with(-data, "recvmsg(2)") if Integer === data
    level, kind, bytes = controls[0]
    unless level
      raise SocketError, "file descriptor was not passed (msg_controllen=0 smaller than sizeof(struct cmsghdr)=16)"
    end
    raise SocketError, "file descriptor was not passed (cmsg_level=#{level}, 1 expected)" if level != 1
    raise SocketError, "file descriptor was not passed (cmsg_type=#{kind}, 1 expected)" if kind != 1
    if bytes.bytesize != 4
      Sock.close_received(bytes)
      raise SocketError, "file descriptor was not passed (cmsg_len=#{16 + bytes.bytesize}, 20 expected)"
    end
    file = bytes.unpack1("i")
    type.nil? ? file : mode.nil? ? type.for_fd(file) : type.for_fd(file, mode)
  end
end

class UNIXServer
  def initialize(path) = Sock.open_unix(self, path, true)
  def accept = Sock.accepted(self, UNIXSocket, true)[0]
  def sysaccept = Sock.accepted(self, nil, true)[0]
  def listen(waiting) = Sock.check(Sock.listen(self, Primitive.int(waiting)), "listen(2)")

  private def __accept_nonblock(exception)
    socket, = Sock.accepted(self, UNIXSocket, exception, false)
    socket
  end
end

# An address, with what is needed to make a socket for it
class Addrinfo
  class << self
    def getaddrinfo(host, port, family = nil, type = nil, protocol = nil, flags = nil, timeout: nil)
      family = family.nil? ? 0 : Sock.family(family)
      type = type.nil? ? 0 : Sock.type(type)
      __list(host, port, Sock.resolve(host, port, family, type, protocol || 0, flags || 0, timeout:))
    end

    def ip(host)
      found = Sock.resolve(host, nil)
      __list(host, nil, [[found[0][0], 0, 0, found[0][3], found[0][4]]])[0]
    end

    def tcp(host, port) = __list(host, port, Sock.resolve(host, port, 0, Socket::SOCK_STREAM, Socket::IPPROTO_TCP)[0, 1])[0]
    def udp(host, port) = __list(host, port, Sock.resolve(host, port, 0, Socket::SOCK_DGRAM, Socket::IPPROTO_UDP)[0, 1])[0]

    def unix(path, type = nil)
      type = type.nil? ? Socket::SOCK_STREAM : Sock.type(type)
      __make(Sock.unix_address(path), Socket::PF_UNIX, type, 0)
    end

    private

    def __make(...)
      made = allocate
      made.__send__(:__set, ...)
      made
    end

    def __list(host, port, found)
      asked = __asked(host, port, found[0][3])
      found.map { |family, type, protocol, address, name| __make(address, family, type, protocol, name&.freeze, asked) }
    end

    # What inspect shows after the address: what the program asked for, unless the address says the same
    def __asked(host, port, address)
      names = Sock.getnameinfo(address, 3)
      if String === names[0]
        host = nil if host == names[0]
        port = nil if port == (Integer === port ? names[1].to_i : names[1])
      end
      host = nil unless String === host
      port = nil unless String === port || Integer === port && port != 0
      host || port ? "#{host}#{":#{port}" if port}".freeze : nil
    end
  end

  def initialize(address, family = nil, type = nil, protocol = nil)
    raise TypeError, "already initialized socket address" if @__address
    family = family.nil? ? 0 : Sock.family(family)
    type = type.nil? ? 0 : Sock.type(type)
    protocol = protocol.nil? ? 0 : Primitive.int(protocol)
    parts = Array.try_convert(address)
    return __set(Primitive.str(address).b, family, type, protocol) unless parts
    name = Primitive.str(parts[0])
    case Sock.family_named(name) || raise(SocketError, "unknown address family: #{name}")
    when Socket::AF_INET, Socket::AF_INET6
      _, port, host, numeric = parts
      port = Primitive.int(port)
      host = Primitive.str(host) unless host.nil?
      numeric = Primitive.str(numeric)
      wanted = family == 0 ? Sock.family_named(name) : family
      flags = Socket::AI_NUMERICHOST | Socket::AI_NUMERICSERV
      found, = Sock.resolve(numeric, port, wanted, type, protocol, flags, guess: true)
      asked = Addrinfo.__send__(:__asked, host, port, found[3]) if numeric != host
      __set(found[3], wanted, type, protocol, found[4], asked)
    when Socket::AF_UNIX
      __set(Sock.unix_address(parts[1]), Socket::PF_UNIX, Socket::SOCK_STREAM, 0)
    else raise SocketError, "unexpected address family"
    end
  end

  def pfamily = (__address; @__family)
  def socktype = (__address; @__type)
  def protocol = (__address; @__protocol)
  def canonname = (__address; @__name)
  def afamily = Sock.family_of(__address)
  def to_sockaddr = __address.dup
  alias to_s to_sockaddr
  def inspect_sockaddr = Sock.describe_address(__address)

  def ipv4? = afamily == Socket::AF_INET
  def ipv6? = afamily == Socket::AF_INET6
  def unix? = afamily == Socket::AF_UNIX
  def ip? = Sock.ip?(afamily)

  def getnameinfo(flags = nil)
    flags = flags.nil? ? 0 : Primitive.int(flags)
    flags |= Socket::NI_DGRAM if socktype == Socket::SOCK_DGRAM
    Sock.names_of(__address, flags)
  end

  def ip_unpack
    host, port = __ip
    [host, port.to_i]
  end

  def ip_address = __ip[0]

  def ip_port
    raise SocketError, "need IPv4 or IPv6 address" unless ip?
    raise SocketError, "unexpected sockaddr size for IPv#{ipv4? ? 4 : 6}" if __address.bytesize != (ipv4? ? 16 : 28)
    @__address.unpack1("@2n")
  end

  def unix_path
    raise SocketError, "need AF_UNIX address" unless unix?
    path = Sock.unix_path(__address)
    return path if path.bytesize <= 108
    raise SocketError, "too long AF_UNIX path (#{path.bytesize} bytes given but 108 bytes max)"
  end

  def ipv4_private? = __ipv4 { |a| a >> 24 == 10 || a >> 20 == 0xac1 || a >> 16 == 0xc0a8 }
  def ipv4_loopback? = __ipv4 { |a| a >> 24 == 127 }
  def ipv4_multicast? = __ipv4 { |a| a >> 28 == 14 }
  def ipv6_unspecified? = __ipv6 { |a, b| a == 0 && b == 0 }
  def ipv6_loopback? = __ipv6 { |a, b| a == 0 && b == 1 }
  def ipv6_multicast? = __ipv6 { |a| a >> 56 == 0xff }
  def ipv6_linklocal? = __ipv6 { |a| a >> 54 == 0x3fa }
  def ipv6_sitelocal? = __ipv6 { |a| a >> 54 == 0x3fb }
  def ipv6_unique_local? = __ipv6 { |a| a >> 57 == 0x7e }
  def ipv6_v4mapped? = __ipv6 { |a, b| a == 0 && b >> 32 == 0xffff }
  def ipv6_v4compat? = __ipv6 { |a, b| a == 0 && b >> 32 == 0 && b > 1 }
  def ipv6_mc_nodelocal? = __ipv6 { |a| a >> 56 == 0xff && a >> 48 & 15 == 1 }
  def ipv6_mc_linklocal? = __ipv6 { |a| a >> 56 == 0xff && a >> 48 & 15 == 2 }
  def ipv6_mc_sitelocal? = __ipv6 { |a| a >> 56 == 0xff && a >> 48 & 15 == 5 }
  def ipv6_mc_orglocal? = __ipv6 { |a| a >> 56 == 0xff && a >> 48 & 15 == 8 }
  def ipv6_mc_global? = __ipv6 { |a| a >> 56 == 0xff && a >> 48 & 15 == 14 }

  def ipv6_to_ipv4
    return unless ipv6_v4mapped? || ipv6_v4compat?
    Addrinfo.__send__(:__make, [Socket::AF_INET, @__address.byteslice(20, 4)].pack("Sx2a4x8"), Socket::PF_INET, @__type, @__protocol, @__name,
                      @__asked)
  end

  def inspect
    text = "#<#{self.class}: #{inspect_sockaddr}"
    text << " " << (Sock.name("PF_", @__family) || "PF_???(#{@__family})") if @__family != 0 && @__family != afamily
    internet = Sock.ip?(@__family)
    if internet && @__type == Socket::SOCK_STREAM && [0, Socket::IPPROTO_TCP].include?(@__protocol)
      text << " TCP"
    elsif internet && @__type == Socket::SOCK_DGRAM && [0, Socket::IPPROTO_UDP].include?(@__protocol)
      text << " UDP"
    else
      text << " " << (Sock.name("SOCK_", @__type) || "SOCK_???(#{@__type})") if @__type != 0
      text << " " << (internet && Sock.name("IPPROTO_", @__protocol) || "UNKNOWN_PROTOCOL(#{@__protocol})") if @__protocol != 0
    end
    text << " #{@__name}" if @__name
    text << " (#{@__asked})" if @__asked
    text << ">"
  end

  def marshal_dump
    family = afamily
    names = [["protocol family", "PF_", @__family], ["socktype", "SOCK_", @__type], ["IP protocol", "IPPROTO_", @__protocol]]
    names.map! do |kind, prefix, number|
      next 0 if number == 0 && prefix != "PF_"
      raise SocketError, "unknown protocol: #{number}" if prefix == "IPPROTO_" && !ip?
      Sock.name(prefix, number) || raise(SocketError, "unknown #{kind}: #{number}")
    end
    name = Sock.name("AF_", family) || raise(SocketError, "unknown address family: #{family}")
    [name, unix? ? unix_path : Sock.names_of(@__address, 3), *names, @__name, @__asked]
  end

  def marshal_load(all)
    raise TypeError, "already initialized socket address" if @__address
    address_family, address, family, type, protocol, name, asked = Primitive.ary(all)
    address_family = Sock.family_named(Primitive.str(address_family)) || raise(TypeError, "unexpected address family")
    family = Sock.family_named(Primitive.str(family)) || raise(TypeError, "unexpected protocol family")
    type = Sock.named(Primitive.str(type), ["SOCK_"]) || raise(TypeError, "unexpected socktype") if type != 0
    if protocol != 0
      protocol = Sock.ip?(address_family) && Sock.named(Primitive.str(protocol), ["IPPROTO_"]) || raise(TypeError, "unexpected protocol")
    end
    if address_family == Socket::AF_UNIX
      address = Sock.unix_address(address)
    else
      host, port = Primitive.ary(address)
      flags = Socket::AI_NUMERICHOST | Socket::AI_NUMERICSERV
      address = Sock.resolve(host, port, family, type, protocol, flags, guess: true)[0][3]
    end
    __set(address, family, type, protocol, name, asked)
  end

  private

  def __set(address, family, type, protocol, name = nil, asked = nil)
    raise ArgumentError, "sockaddr string too big" if address.bytesize > 2048
    @__address, @__family, @__type, @__protocol, @__name, @__asked = address, family, type, protocol, name, asked
  end

  def __address = @__address || raise(TypeError, "uninitialized socket address")

  def __ip
    raise SocketError, "need IPv4 or IPv6 address" unless ip?
    getnameinfo(3)
  end

  def __ipv4 = ipv4? && yield(@__address.ljust(8, "\0").unpack1("@4N"))
  def __ipv6 = ipv6? && yield(*@__address.ljust(24, "\0").unpack("@8Q>Q>"))
end
