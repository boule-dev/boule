class NotesController < ApplicationController
  def index
    @note = Note.new
    @notes = Note.order(:id)
  end

  def create
    @note = Note.new(params.expect(note: [ :text ]))
    if @note.save
      redirect_to notes_path
    else
      @notes = Note.order(:id)
      render :index, status: :unprocessable_content
    end
  end

  def destroy
    Note.find(params.expect(:id)).destroy!
    redirect_to notes_path, status: :see_other
  end
end
