# CRuby's own mkmf, which extconf.rb uses to write a makefile, with Boule's C compiler
require "rbconfig"
require "boule/c_compiler"

problem = Boule::CCompiler.problem and abort("mkmf: Boule cannot compile C extensions here: #{problem}")
[RbConfig::CONFIG, RbConfig::MAKEFILE_CONFIG].each { |c| c.update(Boule::CCompiler.config.transform_values(&:dup)) }
RbConfig::CONFIG.each_value { |v| RbConfig.expand(v) }
# mkmf then finds out about sizes and constants without running a program
Object.__send__(:remove_const, :CROSS_COMPILING) if defined?(CROSS_COMPILING)
CROSS_COMPILING = true
# These name programs that compile for this machine, and options for them. Some gems and each configure prefer them to what RbConfig says
%w[CC CPP CXX LD AR NM RANLIB CFLAGS CPPFLAGS CXXFLAGS LDFLAGS LIBS].each { |name| ENV.delete(name) }
# The C libraries of the system are machine code, which cannot be linked. pkg-config should not find them, only those that a gem compiles itself
ENV.delete("PKG_CONFIG_PATH")
ENV["PKG_CONFIG_LIBDIR"] = "#{Boule::CCompiler.directory}/musl/lib/pkgconfig"
require "boule_mkmf"
