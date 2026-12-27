# CRuby's own mkmf, which extconf.rb uses to write a makefile, with Boule's C compiler
require "rbconfig"
require "boule/c_compiler"

problem = Boule::CCompiler.problem and abort("mkmf: Boule cannot compile C extensions here: #{problem}")
[RbConfig::CONFIG, RbConfig::MAKEFILE_CONFIG].each { |c| c.update(Boule::CCompiler.config.transform_values(&:dup)) }
RbConfig::CONFIG.each_value { |v| RbConfig.expand(v) }
# mkmf then finds out about sizes and constants without running a program
Object.__send__(:remove_const, :CROSS_COMPILING) if defined?(CROSS_COMPILING)
CROSS_COMPILING = true
require "boule_mkmf"
