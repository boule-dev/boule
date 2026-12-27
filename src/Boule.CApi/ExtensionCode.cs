namespace Boule.CApi;

/// <summary>
/// The code of one extension. A function pointer that C passes means something only together with it: extensions that are compiled to IL number
/// their functions, each from 1.
/// </summary>
abstract class ExtensionCode
{
    /// <summary>Calls a dmark or dfree.</summary>
    internal abstract void Call(nint function, nint data);
}
