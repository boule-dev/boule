# Only on Windows: what gems call of RubyInstaller, which most people have CRuby from there. Its presence also tells them that C extensions are compiled with
# MSYS2 and find their libraries there: mysql2 looks for a libmysql.dll of its own without this. NativeExtension.cs does the searching.
require "ffi"

module RubyInstaller
  module Runtime
    module Kernel32 # :nodoc:
      extend FFI::Library
      ffi_lib "kernel32"
      attach_function :add, :AddDllDirectory, [:buffer_in], :pointer
      attach_function :remove, :RemoveDllDirectory, [:pointer], :int
    end
    private_constant :Kernel32

    # A directory in which extensions look for their libraries
    class DllDirectory
      class Error < RuntimeError; end
      class WinApiError < Error; end

      attr_reader :path

      def initialize(path)
        @path = File.expand_path(path)
        @handle = Kernel32.add("#{@path.tr("/", "\\")}\0".encode(Encoding::UTF_16LE))
        raise WinApiError, "AddDllDirectory failed for #{@path}" if @handle.null?
        return unless block_given?
        begin
          yield self
        ensure
          remove
        end
      end

      def remove
        raise WinApiError, "RemoveDllDirectory failed for #{@path}" if @handle && Kernel32.remove(@handle).zero?
        @handle = nil
      end
    end

    module_function

    # With a block, only until that ends
    def add_dll_directory(path, &) = DllDirectory.new(path, &)

    def enable_dll_search_paths
      ENV["RUBY_DLL_PATH"].to_s.split(File::PATH_SEPARATOR).each { |x| DllDirectory.new(x) if File.directory?(x) }
    end

    # Puts the programs of MSYS2 into PATH
    def enable_msys_apps(**)
      require "boule/c_compiler"
      Boule::CCompiler.use_msys2("native")
    end
  end
end
