# `boule gem install` compiles the C files of a gem, if clang and make are installed. This makes a small gem with C, installs it and uses it.
# The first time, Boule downloads the rest of the compiler, about 70 MB.
require "rbconfig"
require "tmpdir"

def boule(*arguments)
  puts "$ boule #{arguments.join(" ")}"
  puts IO.popen([RbConfig.ruby, *arguments], err: %i[child out], &:read), ""
end

Dir.mktmpdir do |directory|
  Dir.chdir(directory)
  ENV["GEM_HOME"] = "#{directory}/gems" # without this, gems go to the user's directory

  Dir.mkdir("ext")
  File.write("ext/extconf.rb", "require \"mkmf\"\ncreate_makefile(\"primes\")\n")
  File.write("ext/primes.c", <<~C)
    #include <ruby.h>

    static VALUE each_prime(VALUE self, VALUE limit)
    {
      long n = NUM2LONG(limit);
      if (n < 2)
        return self;
      VALUE holder; /* the memory is also freed if the block breaks out */
      char *crossed = ALLOCV_N(char, holder, n + 1);
      MEMZERO(crossed, char, n + 1);
      for (long i = 2; i <= n; i++) {
        if (crossed[i])
          continue;
        rb_yield(LONG2NUM(i));
        for (long k = i * i; k <= n; k += i)
          crossed[k] = 1;
      }
      ALLOCV_END(holder);
      return self;
    }

    void Init_primes(void)
    {
      rb_define_module_function(rb_define_module("Primes"), "each", each_prime, 1);
    }
  C
  File.write("primes.gemspec", <<~RUBY)
    Gem::Specification.new do |s|
      s.name, s.version, s.authors = "primes", "1.0.0", ["me"]
      s.summary, s.license, s.homepage = "Prime numbers", "MIT", "https://example.com"
      s.required_ruby_version = ">= 3.0"
      s.files = ["ext/extconf.rb", "ext/primes.c"]
      s.extensions = ["ext/extconf.rb"]
    end
  RUBY
  boule "gem", "build", "primes.gemspec"
  boule "gem", "install", "--local", "primes-1.0.0.gem"

  File.write("app.rb", <<~RUBY)
    require "primes"
    Primes.each(50) { |n| print n, " " }
    puts
    begin
      Primes.each("many") { }
    rescue TypeError => e
      puts e.message
    end
  RUBY
  boule "app.rb"
end
