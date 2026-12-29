Rails.application.routes.draw do
  resources :notes, only: %i[index create destroy]
  root "notes#index"
end
