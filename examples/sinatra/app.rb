# A guest book with Sinatra. With CRuby it starts as usual: ruby app.rb
require "sinatra"

set :server, :puma

ENTRIES = []

get "/" do
  erb :index
end

post "/" do
  name = params["name"].to_s.strip
  halt 422, "Who are you?\n" if name.empty?
  ENTRIES << name
  redirect "/"
end
