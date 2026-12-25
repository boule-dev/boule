$tax_loads = ($tax_loads || 0) + 1

module Catalog
  class Tax
    #: (Integer) -> Float
    def self.on(cents) = cents * 0.05
  end
end
