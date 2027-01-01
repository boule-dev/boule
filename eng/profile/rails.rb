# For collect.py: a small Rails application that answers requests for some seconds, without a server and a database
require "logger"
require "action_controller/railtie"
require "active_model/railtie"

class Notes < Rails::Application
  config.eager_load = true
  config.consider_all_requests_local = false
  config.secret_key_base = "0" * 64
  config.logger = Logger.new(nil)
  config.hosts.clear
  routes.append do
    resources :notes, only: %i[index show create]
    root to: "notes#index"
  end
end
Notes.initialize! # controllers get the names of routes only after it

class Note
  include ActiveModel::API
  include ActiveModel::Attributes
  include ActiveModel::Serializers::JSON
  attribute :id, :integer
  attribute :title, :string
  attribute :written_on, :date
  attribute :words, default: -> { [] }
  validates :title, presence: true, length: { maximum: 20 }
  validates :id, numericality: { greater_than: 0 }

  ALL = Array.new(25) { |i| new(id: i + 1, title: "Note <#{i}>", written_on: "2026-12-#{i + 1}", words: %w[red green blue].first(i % 4)) }
end

class NotesController < ActionController::Base
  protect_from_forgery with: :null_session
  before_action { @started = Time.now }
  rescue_from(KeyError) { |e| render plain: e.message, status: 404 }

  def index
    @notes = params[:q] ? Note::ALL.select { it.title.include?(params[:q]) } : Note::ALL
    respond_to do |format|
      format.html { render inline: <<~ERB, layout: false }
        <h1><%= t("notes", default: "Notes") %></h1>
        <%= form_with url: notes_path, method: :get do |f| %><%= f.text_field :q, value: params[:q] %><%= f.submit "Search" %><% end %>
        <ul>
        <% @notes.each do |note| %>
          <%= content_tag :li, class: ["note", ("new" if note.id > 20)], data: { id: note.id } do %>
            <%= link_to note.title, note_path(note.id) %> <%= l note.written_on, format: :long %> <%= number_with_delimiter(note.id * 12345) %>
            <%= note.words.map(&:capitalize).to_sentence %>
          <% end %>
        <% end %>
        </ul>
        <%= pluralize(@notes.size, "note") %>, <%= truncate("long text " * 10, length: 40) %>
      ERB
      format.json { render json: @notes }
    end
  end

  def show
    note = Note::ALL.find { it.id == params[:id].to_i } or raise KeyError, "no note #{params[:id]}"
    render json: note.as_json(only: %w[id title]).merge(url: note_url(note.id))
  end

  def create
    note = Note.new(params.expect(note: %i[id title]))
    note.valid? ? redirect_to(note_path(note.id)) : render(json: note.errors.full_messages, status: 422)
  end
end

requests = [
  ["/"], ["/notes?q=1"], ["/notes.json"], ["/notes/3"], ["/notes/99"],
  ["/notes", { method: "POST", params: { note: { id: 1, title: "New" } } }],
  ["/notes", { method: "POST", params: { note: { id: 0, title: "" } } }],
]
client = Rack::MockRequest.new(Rails.application)
wanted = [200, 200, 200, 200, 404, 302, 422]
start = Process.clock_gettime(Process::CLOCK_MONOTONIC)
rounds = 0
while Process.clock_gettime(Process::CLOCK_MONOTONIC) - start < ENV["VM_SECONDS"].to_f
  got = requests.map { |path, options| client.request(options&.fetch(:method) || "GET", path, options&.slice(:params) || {}).status }
  got == wanted or abort "got #{got} instead of #{wanted}"
  rounds += 1
end
puts "#{rounds} rounds"
