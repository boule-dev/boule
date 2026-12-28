# See template.rb. This class stands for a line of the backtrace that is in a template
if defined?(ActionDispatch::ExceptionWrapper::SourceMapLocation) && ActionDispatch::ExceptionWrapper::SourceMapLocation.method_defined?(:spot, false)
  ActionDispatch::ExceptionWrapper::SourceMapLocation.prepend(Module.new do
    def spot(error)
      location = __getobj__
      place = Thread::Backtrace::Location === location ? @template.spot(location) : location.spot(error)
      @template.translate_location(location, place) if place
    rescue StandardError, ScriptError # from the template's handler, or another version of Rails
      nil
    end
  end)
end
