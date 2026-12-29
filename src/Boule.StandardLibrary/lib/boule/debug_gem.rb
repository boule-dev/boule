# The gem debug needs RubyVM::InstructionSequence and a C extension that reads CRuby's frames. Boule has neither, and gems would take it for CRuby
# if there were a RubyVM, so only this gem sees one. Its files are unchanged. See "The gem debug" in docs/architecture.md.
module Boule
  module DebugGem # :nodoc:
    module RubyVM
      class InstructionSequence
        def self.of(block) = Primitive.sequence_of_block(block)
        def self.compile(source, path = "<compiled>", *) = Primitive.sequence_of_source(source, path)

        def each_child(&) = children.each(&)
        def disasm = "#{type} #{path}:#{first_line}-#{last_line} #{events}"
        def inspect = "<RubyVM::InstructionSequence:#{type}@#{path}:#{first_line}>"

        def script_lines
          text = eval_source || (File.exist?(path) ? File.read(path) : "")
          text = text.lines
          last = last_line - eval_line
          ends = eval_source&.end_with?("\n") && (type == :top || last == text.size - 1) # CRuby has one more line then
          text = text[(first_line - eval_line)..last] unless type == :top
          text << "" if ends
          text
        end
      end

      # The gem then asks each InstructionSequence for its source
      def self.keep_script_lines = true
      def self.keep_script_lines=(on); end
    end

    # The names at the top level of the gem's files. Those that they add methods to are the program's
    SCOPE = Module.new
    SCOPE.const_set(:RubyVM, RubyVM)

    # In CRuby, the gem looks through all InstructionSequences for those of one file. That would mean to parse all files
    module ObjectSpace
      WeakMap = ::ObjectSpace::WeakMap

      def self.each_iseq(&)
        path = Thread.current.thread_variable_get(:boule_debug_file) or return
        file = Primitive.sequence_of_file(path) and each_within(file, &)
      end

      # Those further in come first, as in CRuby. Of a method and its block in one line, version 1.11 takes the first
      def self.each_within(sequence, &)
        sequence.children.each { each_within(it, &) }
        yield sequence
      end

      def self.in_file(path)
        before = Thread.current.thread_variable_get(:boule_debug_file)
        Thread.current.thread_variable_set(:boule_debug_file, path)
        yield
      ensure
        Thread.current.thread_variable_set(:boule_debug_file, before)
      end
    end
    SCOPE.const_set(:ObjectSpace, ObjectSpace)

    %i[Kernel Binding UnboundMethod].each { |x| SCOPE.const_set(x, ::Object.const_get(x)) }

    module Events
      # The gem reads these from CRuby's instructions
      def traceable_lines_norec(lines)
        events.each { |line, names| lines[line] = [*names, *lines[line]] }
      end
    end

    module LineBreakpoint
      def iterate_iseq(root, &) = root ? super : ObjectSpace.in_file(path) { super }
    end

    # From version 1.13 on
    module LineBreakpoints
      def stop_lines(path, ...) = ObjectSpace.in_file(path) { super }
    end

    module Hook
      # It compares the depth with that of a method which is called from one block further out
      def suspend_on?(...)
        Primitive.more_frames(1)
        super
      ensure
        Primitive.more_frames(-1)
      end
    end

    # A method whose variables are not known is not one in C, if there is a source for it
    module FrameInfo
      def c_identifier = iseq ? location.label : super

      # In CRuby 4.0 a method in C has no place, and an editor leaves out such frames. On a terminal that of the caller says more
      def path = iseq || !Thread.current.thread_variable_get(:boule_debug_editor) ? super : nil
      def realpath = iseq || !Thread.current.thread_variable_get(:boule_debug_editor) ? super : nil
    end

    module ThreadClient
      %i[process_dap process_cdp].each do |name|
        define_method(name) do |*arguments|
          Thread.current.thread_variable_set(:boule_debug_editor, true)
          super(*arguments)
        ensure
          Thread.current.thread_variable_set(:boule_debug_editor, nil)
        end
      end
    end

    def self.adapt(gem)
      RubyVM::InstructionSequence.prepend(Events)
      lines = gem.const_get(:LineBreakpoint)
      lines.prepend(LineBreakpoint)
      lines.singleton_class.prepend(LineBreakpoints) if lines.respond_to?(:stop_lines)
      lines.const_get(:Hook).prepend(Hook) if lines.const_defined?(:Hook, false)
      gem.const_get(:FrameInfo).prepend(FrameInfo)
      gem.const_get(:ThreadClient).prepend(ThreadClient)
    end
  end
  private_constant :DebugGem

  def self.__load_debug(file)
    ::Object.const_set(:DEBUGGER__, Module.new) unless ::Object.const_defined?(:DEBUGGER__, false)
    gem = ::DEBUGGER__
    scope = DebugGem::SCOPE
    scope.send(:remove_const, :DEBUGGER__) if scope.const_defined?(:DEBUGGER__, false)
    scope.const_set(:DEBUGGER__, gem)
    Primitive.start_debugger(File.dirname(file), DebugGem::RubyVM::InstructionSequence)
    load(file, scope)
    DebugGem.adapt(gem) if file.end_with?("/session.rb")
  end

  # What the gem's debug.so has
  def self.__define_debug_extension(file)
    gem = ::DEBUGGER__
    directory = File.dirname(file)
    require "#{directory}/version"
    Primitive.start_debugger(directory, DebugGem::RubyVM::InstructionSequence)
    Primitive.define_frame_methods(gem)
    gem.const_set(:SO_VERSION, gem::VERSION)
  end
end
