require "bundler"

if Bundler.__gemfile
  begin
    Bundler.setup
  rescue Bundler::BundlerError => e
    raise unless $stderr.tty? || ENV["BUNDLER_FORCE_TTY"]
    warn e.message
    exit e.status_code
  end
end
