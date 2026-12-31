# For a program that requires a file of RubyGems or Bundler which only CRuby's have, such as bundler/gem_tasks or rubygems/package. From then on it has
# those instead of the small ones, with the same gems in use.
require "rbconfig"

# This takes half a second. Threads that need Gem or Bundler meanwhile, also for a `require` of a file that is in a gem, wait until it is over.
module Boule::Swap
  @lock = Mutex.new
  @held = []
  small = Gem::Specification
  @methods = {
    Specification: small.singleton_class.instance_methods(false) + [:new],
    Bundler: Object.const_defined?(:Bundler) ? Bundler.singleton_class.instance_methods(false) : [],
  }
  # What the program has of the small ones works as before, but uses the gems of the new ones.
  small.class_eval do
    def activate = Kernel.__send__(:gem, name, version.to_s)
    def activated? = Gem.loaded_specs[name]&.version == version
    alias_method :activated, :activated?
  end

  class << self
    def run
      @lock.synchronize do
        @thread = Thread.current
        # If a Timeout or Thread#kill ended this halfway, there would be no Gem that works
        Thread.handle_interrupt(Object => :never) { yield }
      ensure
        @held.each { |waiting| waiting.instance_methods(false).each { |name| waiting.__send__(:remove_method, name) } }
        @thread = nil
      end
    end

    def hold_gem(methods) = hold(Gem, methods)
    def hold_specifications = hold(Gem.const_set(:Specification, Class.new(Gem::BasicSpecification)), @methods[:Specification])
    def hold_bundler
      Object.__send__(:remove_const, :Bundler)
      hold(Object.const_set(:Bundler, Module.new), @methods[:Bundler])
    end

    # Waits, unless this is the thread that all wait for, or it is over
    def wait
      return if Thread.current.equal?(@thread)
      if Kernel.const_defined?(:RUBYGEMS_ACTIVATION_MONITOR) && Kernel::RUBYGEMS_ACTIVATION_MONITOR.mon_owned?
        # In the new Kernel#require, whose lock the other thread needs, too
        condition = Kernel::RUBYGEMS_ACTIVATION_MONITOR.new_cond
        condition.wait(0.01) while @thread
      else
        @lock.synchronize {}
      end
      true
    end

    private

    def hold(space, names)
      path = space.name
      waiting = Module.new do
        names.each do |name|
          define_method(name) do |*args, **options, &block|
            next super(*args, **options, &block) unless Boule::Swap.wait
            file, = args
            next true if name == :try_activate && file.start_with?("bundler/", "rubygems/") && Gem.__original?(file)
            Object.const_get(path).__send__(name, *args, **options, &block)
          end
        end
        define_method(:const_missing) { |name| Boule::Swap.wait ? Object.const_get(path).const_get(name) : super(name) }
      end
      space.singleton_class.prepend(waiting)
      @held << waiting
    end
  end
end

Boule::Swap.run do
  in_use = Gem.loaded_specs.values
  bundled = Gem.__bundle
  before = Bundler::ORIGINAL_ENV if Object.const_defined?(:Bundler)
  Boule::Swap.hold_bundler if before
  setup = ENV.delete("BUNDLER_SETUP") # RubyGems would load this at once, without what original_bundler.rb changes
  require "boule/original_rubygems"
  ENV["BUNDLER_SETUP"] = setup if setup

  # RubyGems has to know them before anything is required, or it would choose a version itself. Until Bundler has read them, the names and versions are
  # enough: the .gemspec files of 150 gems take seconds.
  known = in_use.to_h do |small|
    stub = Gem::Specification.stubs_for(small.name).find { |x| small.default_gem? ? x.default_gem? : x.loaded_from == small.loaded_from }
    file = (stub || small).loaded_from.to_s
    spec = (Gem::Specification.load(file) if small.name == "bundler") || Gem::Specification.new(small.name, small.version) { |x| x.loaded_from = file }
    spec.activated = true
    Gem.loaded_specs[small.name] = spec
    [spec, file]
  end

  if before
    # Bundler takes the environment that it finds for the one without it
    now = ENV.to_h
    begin
      ENV.replace(before)
      require "boule/original_bundler"
    ensure
      ENV.replace(now)
    end
    begin
      Bundler.ui.silence { Bundler.setup } if bundled
    rescue Bundler::BundlerError, Gem::LoadError
      # The small one is content with some gems that this one is not. What is in use stays so
    end
  end

  known.each do |spec, file|
    next unless Gem.loaded_specs[spec.name].equal?(spec) && (whole = Gem::Specification.load(file)) # or Bundler has set its own
    whole.activated = true
    Gem.loaded_specs[spec.name] = whole
  end
end
