# The comments behind these say to tools like Steep what Boule sees by itself.
DateTime = DotNet::System::DateTime #: class-alias
Event = DotNet::Model::Event #: class-alias

module Calendar
  Generic = DotNet::System::Collections::Generic #: module-alias

  # The next day of the week given, by default a week later.
  #: (DateTime, ?DotNet::System::DayOfWeek) -> DateTime
  def self.next_day(date, day = date.day_of_week)
    date = date.add_days(1)
    date = date.add_days(1) until date.day_of_week == day
    date
  end

  # A new Event of the C# project next door.
  #: (Event, DotNet::System::TimeSpan) -> Event
  def self.postpone(event, by) = Event.new(event.title, event.start.add(by), event.length)

  # Changes the list it gets.
  #: (Generic::List[Event]) -> void
  def self.drop_short(events)
    events.reject! { |event| event.length.total_minutes < 30 }
  end

  # Nil becomes null.
  #: (Array[Event]) -> Event?
  def self.longest(events) = events.max_by { |event| event.length.total_minutes }
end
