# An ordinary Sinatra application. The browser asks for 16 tiles, several at a time, and each request is a Thread.
require "bundler/setup"
require "sinatra/base"
require "webrick"
require "zlib"

class Mandelbrot < Sinatra::Base
  set server: "webrick", bind: ENV.fetch("HOST", "localhost"), port: ENV.fetch("PORT", 4567).to_i, quiet: true,
      server_settings: { AccessLog: [], Logger: WEBrick::Log.new(File::NULL) }

  SIZE, TILES, LIMIT = 160, 4, 5_000

  get "/" do
    erb <<~HTML
      <title>Boule</title>
      <body style="margin:2em; background:#111; color:#eee; font:18px sans-serif">
      <h1>Sinatra <%= Sinatra::VERSION %> on <%= RUBY_ENGINE %></h1>
      <div style="display:grid; grid-template-columns:repeat(<%= TILES %>, <%= SIZE %>px)">
        <% TILES.times do |y| %><% TILES.times do |x| %><img src="/tile/<%= x %>/<%= y %>?<%= rand %>"><% end %><% end %>
      </div>
      <p id="time">drawing...</p>
      <script>onload = () => document.getElementById("time").textContent = (performance.now() / 1000).toFixed(1) + " s"</script>
    HTML
  end

  get "/tile/:x/:y" do |x, y|
    content_type "image/png"
    tile(x.to_i, y.to_i)
  end

  private

  def tile(tx, ty)
    step = 3.0 / (SIZE * TILES)
    rows = Array.new(SIZE) do |py|
      row = "\0".b
      SIZE.times { |px| row << color(escape((tx * SIZE + px) * step - 2.2, (ty * SIZE + py) * step - 1.5)) }
      row
    end
    png(rows.join)
  end

  def escape(cr, ci)
    zr = zi = 0.0
    n = 0
    while n < LIMIT && zr * zr + zi * zi < 4.0
      zr, zi = zr * zr - zi * zi + cr, 2.0 * zr * zi + ci
      n += 1
    end
    n
  end

  def color(n) = (n == LIMIT ? [20, 0, 10] : [n * 9 + 90, n * 5, n * 7].map { it % 256 }).pack("C3")

  def png(pixels)
    chunk = ->(type, body) { [body.bytesize].pack("N") + type + body + [Zlib.crc32(type + body)].pack("N") }
    "\x89PNG\r\n\x1A\n".b + chunk.("IHDR", [SIZE, SIZE, 8, 2, 0, 0, 0].pack("N2C5")) +
      chunk.("IDAT", Zlib::Deflate.deflate(pixels)) + chunk.("IEND", "".b)
  end

  run! { puts "#{RUBY_ENGINE}: http://localhost:#{port}  (Ctrl-C to stop)" }
end
