# Extensions in Rust: the gem rb_sys writes a makefile that starts cargo. RT.RequireFile runs this file after the gem's rb_sys/mkmf.rb.
if defined?(RbSys::Mkmf) && defined?(Boule::CCompiler) && !defined?(Boule::RustMakefile)
  require "etc"

  module Boule
    module RustMakefile
      LINKER = <<~'SH'
        #!/bin/sh
        # Links what cargo compiles. The extension also gets Boule's part, whose functions Rust would hide: it exports only those that it knows
        last= own=
        for a do
          file=${a##*,} file=${file#-Wl} file=${file#*=}
          case $a in
            *,_Init_* | _Init_*) own=1 ;;
            *) case $last$a in
              *--version-script* | *-exported_symbols_list*)
                if [ -f "$file" ] && grep -Eq '^[[:space:]]*_?Init_' "$file"; then
                  own=1
                  sed 's/global:/global: %{names}/' "$file" > "$file.boule" && cat "$file.boule" > "$file"
                fi ;;
            esac ;;
          esac
          last=$a
        done
        if [ "$own" ]; then set -- "$@" %{api}; fi
        exec %{cc} "$@"
      SH

      def create_rust_makefile(target)
        abort("Rust cannot be compiled to IL") unless Boule::CCompiler.native?
        super(target) do |r|
          yield r if block_given?
          own = "-I#{Boule::CCompiler::OWN}/include"
          # cargo starts it for each crate, and the linker of the makefile would be the `cc` of RbConfig
          linker = File.join(Dir.pwd, "boule_rust_linker")
          File.write(linker, Boule::RustMakefile.linker)
          File.chmod(0755, linker)
          RbConfig::MAKEFILE_CONFIG["CC"] = "#{Shellwords.escape(linker)} #{own}"
          r.env = {
            **r.env,
            **Boule::RustMakefile.targets(r.target).to_h { |x| ["CARGO_TARGET_#{x.upcase.tr("-.", "_")}_LINKER", linker] }, # if the gem uses `cargo build`
            "RUBY" => RbConfig.ruby, # the crate rb-sys asks it about RbConfig
            # The crate reads the structs of CRuby itself, unless it is told to compile a C file that does it with the macros of the headers. Those are Boule's.
            "RB_SYS_STABLE_API_COMPILED_FORCE" => "true"
          }
        end
      end

      # What cargo may compile for on this machine. RUSTFLAGS would do without that, but it cannot have paths with spaces
      def self.targets(chosen)
        cpu = Etc.uname[:machine].sub("arm64", "aarch64")
        [*(Boule::CCompiler.macos? ? "#{cpu}-apple-darwin" : %W[#{cpu}-unknown-linux-gnu #{cpu}-unknown-linux-musl]), *chosen].uniq
      end

      def self.linker
        names = Boule::CCompiler::NATIVE_EXPORTS
        api = [Boule::CCompiler.api, Boule::CCompiler.missing]
        api += names.map { |x| "-Wl,-exported_symbol,_#{x}" } if Boule::CCompiler.macos?
        format(LINKER, names: names.map { |x| "#{x};" }.join(" "), api: Shellwords.join(api), cc: Boule::CCompiler.cc)
      end
    end
  end
  include Boule::RustMakefile
end
