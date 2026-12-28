# `boule gem install` compiles C++ as well: to machine code, with the C++ compiler of the system. This makes a small gem with C++, installs it and uses it.
# C becomes IL if possible. BOULE_C_EXTENSIONS=il or native allows only one of the two.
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
  File.write("ext/extconf.rb", "require \"mkmf\"\ncreate_makefile(\"words\")\n")
  File.write("ext/words.cc", <<~CPP)
    #include <ruby.h>
    #include <map>
    #include <sstream>
    #include <stdexcept>
    #include <string>

    static std::map<std::string, int> count(const std::string &text)
    {
      std::map<std::string, int> found;
      std::istringstream in(text);
      for (std::string word; in >> word;)
        found[word]++;
      if (found.empty())
        throw std::invalid_argument("there are no words");
      return found;
    }

    static VALUE words_count(VALUE self, VALUE text)
    {
      StringValue(text);
      VALUE error;
      try {
        VALUE result = rb_hash_new();
        for (auto &[word, n] : count(std::string(RSTRING_PTR(text), RSTRING_LEN(text))))
          rb_hash_aset(result, rb_utf8_str_new(word.data(), word.size()), INT2NUM(n));
        return result;
      } catch (const std::exception &e) {
        error = rb_exc_new_cstr(rb_eArgError, e.what());
      }
      rb_exc_raise(error); /* out here, so that C++ has cleaned up */
    }

    extern "C" void Init_words()
    {
      rb_define_module_function(rb_define_module("Words"), "count", words_count, 1);
    }
  CPP
  File.write("words.gemspec", <<~RUBY)
    Gem::Specification.new do |s|
      s.name, s.version, s.authors = "words", "1.0.0", ["me"]
      s.summary, s.license, s.homepage = "Counts words", "MIT", "https://example.com"
      s.required_ruby_version = ">= 3.0"
      s.files = ["ext/extconf.rb", "ext/words.cc"]
      s.extensions = ["ext/extconf.rb"]
    end
  RUBY
  boule "gem", "build", "words.gemspec"
  boule "gem", "install", "--local", "words-1.0.0.gem"

  File.write("app.rb", <<~RUBY)
    require "words"
    p Words.count("to be or not to be")
    begin
      Words.count(" ")
    rescue ArgumentError => e
      puts e.message
    end
  RUBY
  boule "app.rb"
end
