require "monitor"

# OpenSSL::SSL on .NET's SslStream. The connection itself is in Tls.cs, between two buffers; what is here moves the encrypted bytes.
module OpenSSL
  module SSL
    {
      OP_ALLOW_UNSAFE_LEGACY_RENEGOTIATION: 262144, OP_NO_ENCRYPT_THEN_MAC: 524288, OP_ENABLE_MIDDLEBOX_COMPAT: 1048576,
      OP_PRIORITIZE_CHACHA: 2097152, OP_NO_ANTI_REPLAY: 16777216, OP_NO_SSLv3: 33554432, OP_NO_TLSv1: 67108864, OP_NO_TLSv1_1: 268435456,
      OP_NO_TLSv1_2: 134217728, OP_NO_TLSv1_3: 536870912, OP_CIPHER_SERVER_PREFERENCE: 4194304, OP_TLS_ROLLBACK_BUG: 8388608,
      OP_NO_RENEGOTIATION: 1073741824, OP_CRYPTOPRO_TLSEXT_BUG: 2147483648, OP_MICROSOFT_SESS_ID_BUG: 0, OP_NETSCAPE_CHALLENGE_BUG: 0,
      OP_NETSCAPE_REUSE_CIPHER_CHANGE_BUG: 0, OP_SSLREF2_REUSE_CERT_TYPE_BUG: 0, OP_MICROSOFT_BIG_SSLV3_BUFFER: 0,
      OP_IGNORE_UNEXPECTED_EOF: 128, OP_SSLEAY_080_CLIENT_DH_BUG: 0, OP_MSIE_SSLV2_RSA_PADDING: 0, OP_TLS_BLOCK_PADDING_BUG: 0,
      OP_DONT_INSERT_EMPTY_FRAGMENTS: 2048, OP_NO_TICKET: 16384, OP_SINGLE_ECDH_USE: 0, OP_TLS_D5_BUG: 0, OP_EPHEMERAL_RSA: 0, OP_NO_SSLv2: 0,
      OP_SINGLE_DH_USE: 0, OP_PKCS1_CHECK_2: 0, OP_NETSCAPE_CA_DN_BUG: 0, OP_PKCS1_CHECK_1: 0, OP_ENABLE_KTLS: 8, SSL3_VERSION: 768,
      OP_NETSCAPE_DEMO_CIPHER_CHANGE_BUG: 0, SSL2_VERSION: 2, TLS1_2_VERSION: 771, TLS1_VERSION: 769, TLS1_1_VERSION: 770, TLS1_3_VERSION: 772,
      VERIFY_NONE: 0, VERIFY_PEER: 1, VERIFY_FAIL_IF_NO_PEER_CERT: 2, VERIFY_CLIENT_ONCE: 4, OP_TLSEXT_PADDING: 16,
      OP_SAFARI_ECDHE_ECDSA_BUG: 64, OP_ALL: 2147485776, OP_ALLOW_CLIENT_RENEGOTIATION: 256, OP_LEGACY_SERVER_CONNECT: 4,
      OP_DISABLE_TLSEXT_CA_NAMES: 512, OP_ALLOW_NO_DHE_KEX: 1024, OP_CLEANSE_PLAINTEXT: 2, OP_NO_SESSION_RESUMPTION_ON_RENEGOTIATION: 65536,
      OP_NO_COMPRESSION: 131072
    }.each { |name, value| const_set(name, value) }

    class SSLError < OpenSSLError; end
    class SSLErrorWaitReadable < SSLError
      include IO::WaitReadable
    end
    class SSLErrorWaitWritable < SSLError
      include IO::WaitWritable
    end

    # Every connection has a session of its own: .NET gives no access to them
    class Session
      class SessionError < OpenSSLError; end

      def initialize(*) = raise(SessionError, "sessions are not in Boule")
    end

    class SSLContext
      {
        SESSION_CACHE_OFF: 0, SESSION_CACHE_CLIENT: 1, SESSION_CACHE_SERVER: 2, SESSION_CACHE_BOTH: 3, SESSION_CACHE_NO_AUTO_CLEAR: 128,
        SESSION_CACHE_NO_INTERNAL_LOOKUP: 256, SESSION_CACHE_NO_INTERNAL_STORE: 512, SESSION_CACHE_NO_INTERNAL: 768
      }.each { |name, value| const_set(name, value) }
      DEFAULT_TMP_DH_CALLBACK = nil

      # What OpenSSL offers without being asked, by its names
      TLS13_CIPHERS = %w[TLS_AES_256_GCM_SHA384 TLS_CHACHA20_POLY1305_SHA256 TLS_AES_128_GCM_SHA256].freeze
      TLS12_CIPHERS = %w[
        ECDHE-ECDSA-AES256-GCM-SHA384 ECDHE-RSA-AES256-GCM-SHA384 DHE-RSA-AES256-GCM-SHA384 ECDHE-ECDSA-CHACHA20-POLY1305
        ECDHE-RSA-CHACHA20-POLY1305 DHE-RSA-CHACHA20-POLY1305 ECDHE-ECDSA-AES128-GCM-SHA256 ECDHE-RSA-AES128-GCM-SHA256
        DHE-RSA-AES128-GCM-SHA256 ECDHE-ECDSA-AES256-SHA384 ECDHE-RSA-AES256-SHA384 DHE-RSA-AES256-SHA256 ECDHE-ECDSA-AES128-SHA256
        ECDHE-RSA-AES128-SHA256 DHE-RSA-AES128-SHA256 ECDHE-ECDSA-AES256-SHA ECDHE-RSA-AES256-SHA DHE-RSA-AES256-SHA
        ECDHE-ECDSA-AES128-SHA ECDHE-RSA-AES128-SHA DHE-RSA-AES128-SHA AES256-GCM-SHA384 AES128-GCM-SHA256 AES256-SHA256 AES128-SHA256
        AES256-SHA AES128-SHA
      ].freeze
      # Words of OpenSSL's cipher lists for more than one cipher. They are taken as the usual selection, which has only strong ones.
      GROUPS = /\A(?:[!+-].*|@.*|ALL|COMPLEMENTOFDEFAULT|DEFAULT|HIGH|PROFILE=.*|(?:k?E?ECDHE?|k?E?DHE?|aRSA|RSA|aECDSA|ECDSA|AES\d*|AESGCM|CHACHA20|TLSv1\.\d)(?:\+[\w.]+)*)\z/
      private_constant :TLS13_CIPHERS, :TLS12_CIPHERS, :GROUPS

      # What a program may set and Boule would have to do, but cannot yet
      MISSING = %i[
        client_cert_cb tmp_dh_callback session_get_cb npn_protocols npn_select_cb alpn_select_cb keylog_cb servername_cb
      ].freeze
      private_constant :MISSING

      attr_accessor :cert, :key, :client_ca, :ca_file, :ca_path, :timeout, :verify_mode, :verify_depth, :verify_callback, :verify_hostname, :cert_store,
        :extra_chain_cert, :client_cert_cb, :tmp_dh_callback, :session_id_context, :session_get_cb, :session_new_cb, :session_remove_cb,
        :renegotiation_cb, :npn_protocols, :npn_select_cb, :alpn_protocols, :alpn_select_cb, :keylog_cb
      attr_writer :options, :session_cache_mode, :session_cache_size
      alias ssl_timeout timeout
      alias ssl_timeout= timeout=

      def options = @options || OP_ENABLE_MIDDLEBOX_COMPAT | OP_NO_COMPRESSION
      def session_cache_mode = @session_cache_mode || SESSION_CACHE_SERVER
      def session_cache_size = @session_cache_size || 20480
      def session_cache_stats = %i[cache_num connect connect_good connect_renegotiate accept accept_good accept_renegotiate cache_hits cb_hits cache_misses cache_full timeouts].to_h { |x| [x, 0] }
      def flush_sessions(_time = nil) = self
      def security_level = 2

      def security_level=(level)
        raise NotImplementedError, "another security level than 2 is not in Boule" if Primitive.int(level) != 2
        self
      end

      def min_version=(version)
        @__min = __version(version)
      end

      def max_version=(version)
        @__max = __version(version)
      end

      def ciphers=(list)
        raise FrozenError.new("can't modify frozen #{self.class}: #{inspect}", receiver: self) if frozen?
        return @__ciphers = nil if list.nil?
        names = __names(list)
        known = names.select { |name| Native.cipher?(name) }
        return @__ciphers = [] if names == ["aNULL"]
        if known.empty? && !names.any? { |name| GROUPS.match?(name) && !name.start_with?("!", "-", "+", "@") }
          raise SSLError, "SSL_CTX_set_cipher_list: no cipher match"
        end
        @__ciphers = known.empty? ? nil : known - TLS13_CIPHERS
      end

      def ciphersuites=(list)
        raise FrozenError.new("can't modify frozen #{self.class}: #{inspect}", receiver: self) if frozen?
        return @__suites = nil if list.nil?
        names = __names(list)
        raise SSLError, "SSL_CTX_set_ciphersuites: no cipher match" unless names.all? { |name| name.start_with?("TLS_") && Native.cipher?(name) }
        @__suites = names
      end

      def ciphers
        ((@__suites || TLS13_CIPHERS) + (@__ciphers || TLS12_CIPHERS)).map do |name|
          bits = name.match?(/256|CHACHA20/) && !name.match?(/AES_?128/) ? 256 : 128
          [name, name.start_with?("TLS_") ? "TLSv1.3" : name.match?(/GCM|POLY|SHA256|SHA384/) ? "TLSv1.2" : name.start_with?("ECDHE") ? "TLSv1.0" : "SSLv3", bits, bits]
        end
      end

      def add_certificate(certificate, key, chain = nil)
        raise TypeError, "wrong argument type #{certificate.class} (expected OpenSSL/X509)" unless X509::Certificate === certificate
        raise ArgumentError, "Private key is needed." unless key.private?
        raise ArgumentError, "public key mismatch" unless certificate.check_private_key(key)
        raise NotImplementedError, "more than one certificate for an SSLContext is not in Boule yet" if @cert
        @cert, @key, @extra_chain_cert = certificate, key, chain
        self
      end

      %i[sigalgs= client_sigalgs= tmp_dh= groups= ecdh_curves= enable_fallback_scsv session_add session_remove].each do |method|
        define_method(method) { |*| raise NotImplementedError, "OpenSSL::SSL::SSLContext##{method} is not in Boule yet" }
      end

      def setup
        return if frozen?
        MISSING.each do |name|
          next if instance_variable_get(:"@#{name}").nil?
          raise NotImplementedError, "OpenSSL::SSL::SSLContext##{name} is not in Boule yet"
        end
        if @cert && @key
          raise ArgumentError, "Private key is needed." unless @key.private?
          raise SSLError, "SSL_CTX_use_PrivateKey: key values mismatch" unless @cert.check_private_key(@key)
        end
        @__store = @cert_store || X509::Store.new
        begin
          @__store.add_file(@ca_file) if @ca_file
          @__store.add_path(@ca_path) if @ca_path
        rescue X509::StoreError => e
          raise SSLError, "SSL_CTX_load_verify_file: #{e.message}"
        end
        __freeze
        true
      end
      alias __freeze freeze
      private :__freeze
      alias freeze setup

      private

      def instance_variables_to_inspect = instance_variables

      def __names(list)
        list = String === list ? list.split(/[:, ]+/) : list.to_a.map { |x| Array === x ? x[0] : x }
        list.map { |x| Primitive.str(x) }
      end

      def __version(version)
        case version
        when nil, 0, false then nil
        when Integer then version
        else
          name = version.to_s
          raise ArgumentError, "unrecognized version \"#{name}\"" unless SSL.const_defined?("#{name}_VERSION")
          SSL.const_get("#{name}_VERSION")
        end
      end

      # One bit for each version from TLS 1.0 on. Without a wish, those from 1.2 on, as OpenSSL does it at its security level.
      def __versions
        least, most = @__min || TLS1_2_VERSION, @__max || TLS1_3_VERSION
        least = [least, most].min unless @__min
        refused = { TLS1_VERSION => OP_NO_TLSv1, TLS1_1_VERSION => OP_NO_TLSv1_1, TLS1_2_VERSION => OP_NO_TLSv1_2, TLS1_3_VERSION => OP_NO_TLSv1_3 }
        bits = refused.each_with_index.sum { |(version, flag), i| version.between?(least, most) && options & flag == 0 ? 1 << i : 0 }
        raise SSLError, "no protocols available" if bits == 0
        bits
      end

      def __connection(server, host)
        raise SSLError, "SSL_accept: no shared cipher" if server && !(@cert && @key)
        raise SSLError, "no ciphers available" if @__ciphers&.empty?
        own = [@cert.to_der, Native.key_kind(@key.public_to_der), @key.private_to_der, (@extra_chain_cert || []).map(&:to_der)] if @cert && @key
        ciphers = (@__suites || TLS13_CIPHERS) + (@__ciphers || TLS12_CIPHERS) if @__suites || @__ciphers
        Native.tls_new(server, host, __versions, @alpn_protocols&.map { |x| Primitive.str(x) }, @__store.instance_variable_get(:@__trusted), @verify_mode || 0,
          @__store.instance_variable_get(:@__time), @__store.instance_variable_get(:@__purpose), @verify_depth, own, ciphers,
          !!(@verify_callback || @__store.verify_callback))
      end
    end

    class SSLSocket
      attr_reader :hostname

      def initialize(io, context = nil, sync_close: (none = true; nil))
        raise SSLError, "SSL already initialized" if @io
        context = SSLContext.new if context.nil?
        raise TypeError, "wrong argument type #{context.class} (expected OpenSSL/SSL/CTX)" unless SSLContext === context
        @sync_close = sync_close unless none
        @context = context
        context.setup
        io.nonblock = true if io.respond_to?(:nonblock=)
        raise TypeError, "wrong argument type #{io.class} (expected File)" unless IO === io || SSLSocket === io
        @io = io
        @__writes = Thread::Mutex.new # for what is encrypted and sent
        @__buffer = Monitor.new
        @__reads = Thread::Mutex.new # what is received has to be decrypted in the same order
        @__out = "".b
        @__started = false
        super()
        self
      end

      def hostname=(name)
        raise SSLError, "hostname must be set before the handshake" if @__tls
        @hostname = name.nil? ? nil : Primitive.str(name)
      end

      def connect = __start(false, "SSL_connect", false, true)
      def accept = __start(true, "SSL_accept", false, true)
      def connect_nonblock(exception: true) = __start(false, "SSL_connect", true, exception)
      def accept_nonblock(exception: true) = __start(true, "SSL_accept", true, exception)

      def sysread(length, buffer = nil) = __read(length, buffer, false, true)
      private def sysread_nonblock(length, buffer = nil, exception: true) = __read(length, buffer, true, exception)
      def syswrite(text) = __write(text, false, true)
      private def syswrite_nonblock(text, exception: true) = __write(text, true, exception)

      def pending = @__tls ? Native.tls_pending(@__tls) : 0
      def ssl_version = @__started ? __facts[0] : "TLSv1.3"
      def cipher = @__started ? [__facts[1], __facts[1].start_with?("TLS_") ? "TLSv1.3" : __facts[1].match?(/GCM|POLY|SHA256|SHA384/) ? "TLSv1.2" : "TLSv1.0", __facts[2], __facts[2]] : nil
      def alpn_protocol = @__started ? __facts[3]&.dup : nil
      def npn_protocol = nil
      def state = @__started ? "SSLOK " : "PINIT "
      def session_reused? = false
      def client_ca = nil
      def cert = @context.cert

      def session=(session)
        raise TypeError, "wrong argument type #{session.class} (expected OpenSSL/SSL/Session)"
      end

      def peer_cert = @__started && __facts[4][0] ? X509::Certificate.new(__facts[4][0]) : nil

      # As in OpenSSL, that of a server does not have the client's own certificate.
      def peer_cert_chain
        return nil unless @__started
        chain = __facts[4].map { |der| X509::Certificate.new(der) }
        return chain.drop(1) if @__server && @context.verify_mode.to_i & VERIFY_PEER != 0
        chain unless chain.empty?
      end

      def verify_result = @__result || X509::V_OK

      %i[finished_message peer_finished_message tmp_key export_keying_material sigalg peer_sigalg group].each do |method|
        define_method(method) { |*| raise NotImplementedError, "OpenSSL::SSL::SSLSocket##{method} is not in Boule yet" }
      end

      private

      def instance_variables_to_inspect = instance_variables

      def stop
        return unless @__started
        @__stopped = true
        begin
          __sending(true) do
            Native.tls_shutdown(@__tls)
            __flush(true)
          end
        rescue SystemCallError, IOError
          nil # the other end is gone, which is what this would tell it
        end
        nil
      end

      def __facts = @__facts ||= Native.tls_describe(@__tls)

      # Of OpenSSL::Buffering, whose buffer only one thread can use. CRuby raises in the others: "can't modify string; temporarily locked".
      def do_write(text)
        return if text.empty? && @__buffer.mon_locked? && !@__buffer.mon_owned? # for close, which must not wait for a write that is stuck
        @__buffer.synchronize { super }
      end

      # Runs a block that sends, alone. With nonblock, it does not wait for another thread that sends now, which could take long, but gives :busy.
      def __sending(nonblock, &)
        return @__writes.synchronize(&) unless nonblock
        return :busy unless @__writes.try_lock
        begin
          yield
        ensure
          @__writes.unlock
        end
      end

      # Sends what is encrypted, within __sending. :wait_writable if it would have to wait and must not.
      def __flush(nonblock)
        while true
          full = Thread.handle_interrupt(Object => :never) { __send_some }
          return if full == false
          next unless full
          return :wait_writable if nonblock
          __wait(:wait_writable, "writable")
        end
      end

      # What answers to the other end need. A thread that sends now takes them as well.
      def __answer
        __sending(true) { __flush(true) }
      rescue SystemCallError
        nil # the other end is gone, which reading or writing will tell
      end

      # True if there is no room, false if nothing is left. An exception from another thread must not come between writing and taking note of it.
      def __send_some
        more = @__tls && Native.tls_output(@__tls)
        if more
          @__out << more
          @__said = true
        end
        return false if @__out.empty?
        sent = @io.write_nonblock(@__out, exception: false)
        return true if sent == :wait_writable
        @__out = @__out.byteslice(sent..)
        nil
      end

      # Gets more from the other end. :wait_readable if it would have to wait and must not.
      def __fill(nonblock)
        until Thread.handle_interrupt(Object => :never) { __receive_some }
          return :wait_readable if nonblock
          __wait(:wait_readable, "readable")
        end
      end

      def __receive_some
        @__reads.synchronize do
          got = @io.read_nonblock(65536, exception: false)
          return false if got == :wait_readable
          Native.tls_feed(@__tls, got)
        end
        true
      end

      def __wait(method, what)
        limit = @io.respond_to?(:timeout) ? @io.timeout : nil
        @io.to_io.__send__(method, limit) or raise IO::TimeoutError, "Timed out while waiting to become #{what}!"
      end

      def __would_block(what, exception)
        return what unless exception
        what == :wait_readable ? raise(SSLErrorWaitReadable, "read would block") : raise(SSLErrorWaitWritable, "write would block")
      end

      def __start(server, name, nonblock, exception)
        return self if @__started
        @__server = server
        begin
          @__tls ||= @context.__send__(:__connection, server, @hostname)
        rescue SSLError => e
          __tell(e.message) if server
          raise
        end
        __shake(server, name, nonblock) { |wait| return __would_block(wait, exception) }
        __verify(server, name)
        @__started = true
        self
      rescue SystemCallError => e
        raise e.class, name
      end

      # Yields what it would have to wait for, if it must not
      def __shake(server, name, nonblock)
        while true
          state = Native.tls_handshake(@__tls)
          if Array === state
            __refuse(name, __verify_problem || state[0], server ? state[0] : nil)
          end
          wait = __sending(false) { __flush(nonblock) } and yield wait
          break if state == true
          wait = __fill(nonblock) and yield wait
        end
      end

      def __verify_problem
        _, problems = Native.tls_result(@__tls)
        return if !problems || problems.empty? || @context.verify_mode.to_i & VERIFY_PEER == 0
        @__result = problems.max_by(&:first)[1]
        "certificate verify failed (#{Native.verify_problem(@__result)})"
      end

      # What a program can have a say in. Nothing has been sent or read at this point but the handshake.
      def __verify(server, name)
        found = Native.tls_result(@__tls) or return
        problems = found[1]
        callback = @context.verify_callback || @context.instance_variable_get(:@__store).verify_callback
        checked = @context.verify_mode.to_i & VERIFY_PEER != 0
        context = X509::StoreContext.new(@context.instance_variable_get(:@__store))
        good = context.__send__(:__take, found) do |fine|
          if fine && context.error_depth == 0 && @context.verify_hostname && !server
            if !@hostname
              warn "verify_hostname requires hostname to be set" if $VERBOSE
            elsif !SSL.verify_certificate_identity(context.current_cert, @hostname)
              fine = false
              context.error = X509::V_ERR_HOSTNAME_MISMATCH
            end
          end
          Native.ask(callback, fine, context)
        end
        @__result = context.error
        return if good || !checked
        Native.tls_shutdown(@__tls)
        __refuse(name, "certificate verify failed (#{Native.verify_problem(@__result)})")
      end

      # Lets the other end know that there will be no connection. .NET does not send the alerts of a server, so it could wait forever.
      def __tell(problem = nil)
        __sending(false) do
          __flush(true)
          if problem && !@__said # still not encrypted: protocol_version or handshake_failure
            @__out << [21, 3, 3, 2, 2, problem.match?(/version|protocol/) ? 70 : 40].pack("CCCnCC")
            __flush(true)
          end
        end
        @io.to_io.shutdown(:WR) if @io.to_io.respond_to?(:shutdown)
      rescue SystemCallError, IOError, SSLError
        nil
      end

      def __refuse(name, problem, alert = nil)
        address = @io.respond_to?(:remote_address) && (@io.remote_address.inspect_sockaddr rescue nil)
        __tell(alert)
        raise SSLError, "#{name} returned=1 errno=0 peeraddr=#{address || "(null)"} state=error: #{problem}"
      end

      def __read(length, buffer, nonblock, exception)
        raise SSLError, "SSL session is not started yet" unless @__started
        length = Primitive.int(length)
        buffer = Primitive.str(buffer) unless buffer.nil?
        return buffer ? buffer.clear : +"" if length == 0
        while true
          got = nil
          begin
            Thread.handle_interrupt(Object => :never) do
              got = Native.tls_read(@__tls, length)
              __answer
            end
          rescue Exception # from another thread, at the end of that block
            Native.tls_unread(@__tls, got) if String === got
            raise
          end
          case got
          when String then return buffer ? buffer.replace(got) : got
          when :input
            wait = __fill(nonblock) and return __would_block(wait, exception)
          when :end then return exception ? raise(EOFError, "end of file reached") : nil
          when :cut
            raise SSLError, "SSL_read: unexpected eof while reading" if @context.options & OP_IGNORE_UNEXPECTED_EOF == 0
            return exception ? raise(EOFError, "end of file reached") : nil
          else raise SSLError, "SSL_read: #{got[0]}"
          end
        end
      end

      # Sends one record, as OpenSSL does it, so of a long text only the start. If its encrypted bytes cannot all go now, or an exception from
      # another thread comes in between, the program has to call this again with the same text, which is encrypted once.
      def __write(text, nonblock, exception)
        raise SSLError, "SSL session is not started yet" unless @__started
        raise IOError, "closed stream" if @io.closed?
        raise SSLError, "SSL_write: protocol is shutdown" if @__stopped
        text = Primitive.str(text)
        return 0 if text.empty?
        sent = __sending(nonblock) { __flush(nonblock) || __take_owed(text) || __encrypt(text, nonblock) }
        Integer === sent ? sent : __would_block(:wait_writable, exception)
      end

      # The size of what an earlier call with this text has encrypted, all of which is sent now
      def __take_owed(text)
        owed, @__owed = @__owed, nil
        owed.bytesize if owed && text.byteslice(0, owed.bytesize).b == owed
      end

      def __encrypt(text, nonblock)
        part = text.byteslice(0, 16384).b
        Thread.handle_interrupt(Object => :never) do
          state = Native.tls_write(@__tls, part)
          raise SSLError, "SSL_write: #{state[0]}" if Array === state
          @__owed = part
        end
        wait = __flush(nonblock) and return wait
        @__owed = nil
        part.bytesize
      end
    end
  end
end
