# The flag O_NONBLOCK. Boule's own reading and writing waits also if it is set; it matters to programs that share the file.
class IO
  def nonblock? = __nonblock?

  def nonblock=(on)
    self.__nonblock = on
  end

  def nonblock(on = true)
    before = __nonblock?
    self.__nonblock = on
    begin
      yield self
    ensure
      self.__nonblock = before
    end
  end
end
