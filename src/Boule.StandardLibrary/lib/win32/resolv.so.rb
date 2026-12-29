# What win32/resolv.rb needs of the system: the addresses of DNS servers, and the settings of the network in the registry.
module Win32
  module Resolv
    Primitive.load_library "WindowsNetwork"

    class << self
      private :tcpip_params, :get_dns_server_list
    end
  end
end
