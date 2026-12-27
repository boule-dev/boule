# pstore and yaml/store keep a Hash in a file, and digest makes checksums.
require "digest"
require "pstore"
require "tmpdir"
require "yaml/store"

Dir.mktmpdir do |dir|
  # any objects that Marshal can write; the file is locked during a transaction
  store = PStore.new("#{dir}/scores.pstore")
  store.transaction do
    store[:ann] = [3, 5]
    store[:bob] = [4]
  end
  store.transaction do
    store[:bob] << 9
    store.abort if store[:bob].sum > 10 # nothing is written
  end
  store.transaction(true) { puts "#{store.keys.inspect}, bob has #{store[:bob].inspect}" }

  # the same as text that people can edit
  settings = YAML::Store.new("#{dir}/settings.yml")
  settings.transaction { settings["window"] = { "width" => 80, "title" => "Boule" } }
  puts File.read(settings.path)

  puts "SHA-256 #{Digest::SHA256.file(settings.path).hexdigest[0, 16]}..."
end

parts = Digest::MD5.new
%w[one two].each { |part| parts << part }
puts parts, parts == Digest::MD5.hexdigest("onetwo")
