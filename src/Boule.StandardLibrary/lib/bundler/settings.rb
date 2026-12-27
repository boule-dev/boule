# What `bundle config` has set: in the environment, for the project and for the user. This only reads it.
class Bundler::Settings
  def initialize(root)
    @local = root ? read(File.join(ENV["BUNDLE_APP_CONFIG"] || File.expand_path(".bundle", root), "config")) : {}
    user = ENV["BUNDLE_USER_CONFIG"] || (ENV["BUNDLE_USER_HOME"] ? File.join(ENV["BUNDLE_USER_HOME"], "config") : File.join(Dir.home, ".bundle", "config"))
    @global = read(user)
  end

  def key_for(name) = "BUNDLE_#{name.to_s.gsub(".", "__").gsub("-", "___").upcase}"

  def [](name)
    key = key_for(name)
    value = [@local, ENV, @global].each { |x| break x[key] if x[key] } # Bundler prefers the project's, too
    value = nil if value.is_a?(Array) && value.first.equal?(@local)
    %w[true false].include?(value) ? value == "true" : value
  end

  # Names of groups, such as those of `without`
  def groups(name)
    value = self[name]
    (value.is_a?(Array) ? value : value.to_s.split(/[:\s]+/)).map(&:to_sym)
  end

  # The directory in which this project has gems of its own, or nil if it uses those of everybody
  def path
    [@local, ENV, @global].each do |level|
      path, system = level[key_for("path")], level[key_for("path.system")]
      return if system == "true"
      return path if path
    end
    "vendor/bundle" if self[:deployment]
  end

  private

  def read(file)
    values = {}
    key = nil
    File.foreach(file, chomp: true) do |line|
      case line
      when /\A([^\s:#][^:]*(?::(?! )[^:]*)*):(?: (.*))?\z/
        key = $1
        value = $2.to_s.strip
        values[key] = value.empty? ? [] : unquote(value)
      when /\A\s*- (.*)\z/
        values[key] = [*(values[key] if values[key].is_a?(Array)), unquote($1)] if key
      end
    end
    values
  rescue SystemCallError
    {}
  end

  def unquote(value) = value =~ /\A(["'])(.*)\1\z/ ? $2 : value
end
