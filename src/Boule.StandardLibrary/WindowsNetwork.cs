using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Boule.Runtime;
using Microsoft.Win32;
using static Boule.Runtime.RT;

#pragma warning disable CA1416 // only Windows gets here

namespace Boule.StandardLibrary;

/// <summary>What CRuby's extension win32/resolv does.</summary>
static unsafe class WindowsNetwork
{
    /// <summary>A key of the registry. Outside of the block that got it, it is closed.</summary>
    sealed class KeyObj(RClass c, RegistryKey key) : RObject(c)
    {
        public RegistryKey Key = key;
    }

    /// <summary>A FIXED_INFO, whose size the second argument tells.</summary>
    [DllImport("iphlpapi")]
    static extern int GetNetworkParams(byte* info, uint* size);

    public static void Define()
    {
        var resolv = (RClass)((RClass)CObject.K["Win32"].O).K["Resolv"].O;
        var c = new RClass("Win32::Resolv::registry key", CObject);
        D0(Sing(resolv), "get_dns_server_list", s => Servers());
        DA(Sing(resolv), "tcpip_params", 0, 0, (s, b, a) => Open(c, Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", b));
        DA(c, "open", 1, 1, (s, b, a) => Open(c, KeyOf(s), Str(a[0]), b));
        DA(c, "each_key", 0, 0, (s, b, a) =>
        {
            var key = KeyOf(s);
            foreach (var name in key.GetSubKeyNames())
                Open(c, key, name, b);
            return s;
        });
        D1(c, "value", (s, name) => ValueOf(KeyOf(s), Str(name)));
    }

    static RegistryKey KeyOf(Value s) => ((KeyObj)s.O).Key ?? throw Failure(6, "The handle is invalid."); // ERROR_INVALID_HANDLE

    static Value Open(RClass c, RegistryKey parent, string name, Proc block)
    {
        using var key = Asked(() => parent.OpenSubKey(name));
        if (key == null)
            return Nil;
        var made = new KeyObj(c, key);
        try
        {
            return block.Call1(block.Self, null, made);
        }
        finally
        {
            made.Key = null;
        }
    }

    static Value ValueOf(RegistryKey key, string name) =>
        Asked(() => key.GetValue(name)) switch
        {
            null => Nil,
            int number => (long)(uint)number,
            long number => Big((ulong)number),
            string text => new RString(text),
            string[] texts => new RArray([.. texts.Select(text => (Value)new RString(text))]),
            byte[] bytes when key.GetValueKind(name) == RegistryValueKind.Unknown && bytes.Length == 4 => (long)BinaryPrimitives.ReadUInt32BigEndian(bytes),
            byte[] bytes => new RString(bytes, bytes.Length) { Enc = REnc.Binary },
            _ => Nil,
        };

    static T Asked<T>(Func<T> ask)
    {
        try
        {
            return ask();
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException)
        {
            throw Failure(5, "Access is denied.");
        }
        catch (IOException e)
        {
            throw Failure(e.HResult & 0xffff, e.Message);
        }
    }

    static RubyError Failure(int number, string message)
    {
        var error = ((RClass)((RClass)CObject.K["Win32"].O).K["Resolv"].O).K["Error"];
        return new RubyError((RObject)Send(error, "new", (long)number, new RString(message)).O);
    }

    static RArray Servers()
    {
        const int tooSmall = 111, // ERROR_BUFFER_OVERFLOW
            first = 272; // where DnsServerList is: after two names and a pointer. It has a pointer to the next one and then the address
        uint size = 0;
        int error = GetNetworkParams(null, &size);
        var info = new byte[Math.Max(size, first + 48)];
        fixed (byte* at = info)
        {
            if (error == tooSmall)
                error = GetNetworkParams(at, &size);
            if (error != 0)
                throw Failure(error, Marshal.GetPInvokeErrorMessage(error));
            var found = new RArray([]);
            for (var server = at + first; server != null; server = *(byte**)server)
                if (Marshal.PtrToStringAnsi((nint)(server + sizeof(nint))) is not ("" or "0.0.0.0") and var address)
                    found.Push(new RString(address));
            return found;
        }
    }
}
