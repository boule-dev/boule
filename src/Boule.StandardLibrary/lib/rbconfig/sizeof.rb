# The sizes of C's types on the machines that .NET runs on. Only `long` differs between Windows and the others.
require "rbconfig"
module RbConfig
  windows = CONFIG["EXEEXT"] == ".exe"
  SIZEOF = {
    "int" => 4, "short" => 2, "long" => windows ? 4 : 8, "long long" => 8, "void*" => 8, "float" => 4, "double" => 8,
    "size_t" => 8, "ssize_t" => 8, "ptrdiff_t" => 8, "intptr_t" => 8, "uintptr_t" => 8, "time_t" => 8,
    "int8_t" => 1, "uint8_t" => 1, "int16_t" => 2, "uint16_t" => 2, "int32_t" => 4, "uint32_t" => 4, "int64_t" => 8, "uint64_t" => 8
  }.freeze
  limits = { "FIXNUM_MIN" => -2**62, "FIXNUM_MAX" => 2**62 - 1 }
  { "CHAR" => 1, "SHRT" => 2, "INT" => 4, "LONG" => SIZEOF["long"], "LLONG" => 8, "INT8" => 1, "INT16" => 2, "INT32" => 4,
    "INT64" => 8, "INTPTR" => 8, "SSIZE" => 8, "PTRDIFF" => 8 }.each do |name, bytes|
    limits["#{name}_MIN"] = -2**(8 * bytes - 1) unless name == "SSIZE"
    limits["#{name}_MAX"] = 2**(8 * bytes - 1) - 1
  end
  { "UCHAR" => 1, "USHRT" => 2, "UINT" => 4, "ULONG" => SIZEOF["long"], "ULLONG" => 8, "UINT8" => 1, "UINT16" => 2,
    "UINT32" => 4, "UINT64" => 8, "UINTPTR" => 8, "SIZE" => 8 }.each { |name, bytes| limits["#{name}_MAX"] = 2**(8 * bytes) - 1 }
  LIMITS = limits.freeze
end
