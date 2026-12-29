require "boule/syntax"

# The gem power_assert needs RubyVM::InstructionSequence, which Boule does not have. Gems would take Boule for CRuby if there were a RubyVM, so only
# this gem sees one. Its files are unchanged. RT.LoadPowerAssert calls __load_power_assert in place of running them. See "power_assert" in
# docs/architecture.md.
module Boule
  module PowerAssertGem # :nodoc:
    module RubyVM
      class InstructionSequence
        # The gem asks whether a line is a program by itself, and compiles a `using` that clears CRuby's caches of methods. Boule's need not be cleared.
        def self.compile(code) = Boule::Syntax.valid?(code) ? new : raise(SyntaxError)

        # In CRuby, this makes operators ordinary calls
        def self.compile_option=(options); end
        def eval; end
      end
    end

    # The names at the top level of the gem's files
    SCOPE = Module.new
    SCOPE.const_set(:RubyVM, RubyVM)

    # The gem gets its values from a TracePoint, which it switches on for each assertion. Here, that takes milliseconds, and there are no events for operators.
    # Instead, the compiled block of an assertion says itself what each call gave (RT.Record).
    module Context
      def initialize(code, assertion_method, binding)
        super
        @__code = code unless code.respond_to?(:to_proc)
        @__method = assertion_method.to_s
        @__path, @__line = @assertion_proc.source_location # the line until the block says where its first call is, if it does
        @__calls = []
      end

      def message
        __find_values if fired? && !@message
        super
      end

      private

      def __start_recording
        calls = @__calls = []
        gem = ::PowerAssert
        now = !gem.configuration.lazy_inspection
        recorder = proc do |name, value, line|
          next @__line = line.nonzero? unless name

          # the object may change until there is a message
          value = gem.const_get(:InspectedValue).new(gem.const_get(:SafeInspectable).new(value).inspect) if now
          calls << [name, value, line]
        end
        Primitive.record_calls(recorder, @assertion_proc)
      end

      def __stop_recording(before)
        Primitive.record_calls(before, nil)
      end

      # What the gem's TracePoints do while the block runs
      def __find_values
        line = @__calls.dig(0, 2) || @__line # without values, there is at least the code
        path = @__path
        return unless path && line # that of a Symbol has none

        code = @__code || (File.exist?(path) && File.foreach(path).first(line)[line - 1]) or return
        parsers = ::PowerAssert.const_get(:Parser)
        parsers = ::PowerAssert.configuration.parser == :prism ? parsers::PrismParser : parsers::RipperParser if parsers.const_defined?(:RipperParser, false)
        @parser = parsers.new(code, path, line, @assertion_proc.binding, @__method, @assertion_proc)
        names = @parser.method_id_set
        @return_values = @__calls.filter_map do |name, value, at|
          self.class::Value[name.to_s, value, at, nil] if at == line && names[name]
        end
      end
    end

    # In place of the gem's method, and in its file, so that test frameworks leave it out of a backtrace
    YIELD = <<~RUBY
      def invoke_yield
        before = __start_recording
        yield
      ensure
        __stop_recording(before)
      end
      private :invoke_yield
    RUBY

    def self.fits?(context)
      context.private_method_defined?(:invoke_yield, false) && context.instance_method(:initialize).arity == 3
    end
  end
  private_constant :PowerAssertGem

  def self.__load_power_assert(file)
    scope = PowerAssertGem::SCOPE
    main = file.end_with?("/power_assert.rb")
    if main
      Primitive.has_power_assert
      ::Object.const_set(:PowerAssert, Module.new) unless ::Object.const_defined?(:PowerAssert, false)
      gem = ::PowerAssert
      unless gem.const_defined?(:RubyVM, false)
        gem.const_set(:RubyVM, PowerAssertGem::RubyVM)
        gem.private_constant(:RubyVM)
      end
      scope.send(:remove_const, :PowerAssert) if scope.const_defined?(:PowerAssert, false)
      scope.const_set(:PowerAssert, gem)
    end
    load(file, scope)
    return unless main

    context = gem.const_get(:Context)
    raise LoadError, "Boule does not know this version of power_assert" unless PowerAssertGem.fits?(context)

    place = context.instance_method(:invoke_yield).source_location
    context.remove_method(:invoke_yield)
    context.class_eval(PowerAssertGem::YIELD, *place)
    context.prepend(PowerAssertGem::Context)
  end
end
