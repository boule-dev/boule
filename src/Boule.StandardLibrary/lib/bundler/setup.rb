require "bundler"

# in a DLL built from a Ruby project the gems are there already, but a program can be a gem itself
if (Primitive.packed_gems.empty? || Bundler.__program_gemfile) && Bundler.__gemfile
  begin
    Bundler.setup
  rescue Bundler::BundlerError => e
    raise unless $stderr.tty? || ENV["BUNDLER_FORCE_TTY"]
    warn e.message
    exit e.status_code
  end
end
