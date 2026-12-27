# The files in ffi/ are those of the ffi gem 1.17.4 (see THIRD-PARTY-NOTICES.md); docs/architecture.md lists what was changed.
# A program that has the gem installed gets here as well: the gem's own ffi.rb asks for the version of the Ruby implementation.
require "ffi_c"
require "ffi/ffi"
