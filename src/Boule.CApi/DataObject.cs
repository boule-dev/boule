using Boule.Runtime;

namespace Boule.CApi;

/// <summary>An object with a struct of C (T_DATA).</summary>
sealed unsafe class DataObject(RClass c) : RObject(c)
{
    /// <summary>What it looks like to C. The struct's address is in there, because C sets it without telling.</summary>
    internal byte* Slot;

    /// <summary>The objects that its struct mentioned when its mark function ran last. They live as long as this one.</summary>
    internal RBasic[] Marked = [];

    /// <summary>It is dead, and freed next unless C turns out to use it again.</summary>
    internal bool Dying;

    /// <summary>How many times it was dead and was not freed, since C has seen it.</summary>
    internal int Returns;

    /// <summary>The number of the thread whose C code used it last.</summary>
    internal int User;

    /// <summary>When C can have used it last, by the clock of Handles.</summary>
    internal long LastSeen;

    /// <summary>When C first saw it, by the clock of Handles.</summary>
    internal long Born;

    /// <summary>dmark and dfree of its type.</summary>
    internal nint Mark,
        Free;

    /// <summary>Mark is no function, but the address of a list: where the struct has its VALUEs, and -1 at the end (RUBY_REFERENCES).</summary>
    internal bool HasPlaces;

    /// <summary>It has no type, as with Data_Wrap_Struct. dmark and dfree are only in its slot, where C can set others.</summary>
    internal bool Untyped;

    /// <summary>The extension that they belong to: the one that made this object.</summary>
    internal readonly ExtensionCode Code = Handles.Code;

    /// <summary>What its type says about it (dsize).</summary>
    public override long SizeOutside
    {
        get
        {
            if (Slot == null || Untyped || (Api.DataType*)Layout.TypeOf(Slot) is var type && (type == null || type->Size == 0) || Layout.DataOf(Slot) is 0)
                return 0;
            long size = Code.SizeOf(type->Size, Layout.DataOf(Slot));
            GC.KeepAlive(this);
            return size;
        }
    }

    long TypeFlags => Slot == null || Untyped || (Api.DataType*)Layout.TypeOf(Slot) is var type && type == null ? 0 : type->Flags;

    internal override bool IsOfC => true;

    internal override bool SharesWhenFrozen => (TypeFlags & Api.DataType.FrozenShareable) != 0;

    internal override bool SharesAlone => (TypeFlags & (Api.DataType.FrozenShareable | Api.DataType.FrozenShareableAlone)) == Api.DataType.FrozenShareableAlone;

    /// <summary>What its mark function mentions now.</summary>
    internal override IEnumerable<Value> Refers => Handles.ReferencesOf(this).Select(Api.Unboxed);

    // dfree is code of the extension, which runs on the threads of the program and not on this one
    ~DataObject()
    {
        if (Slot != null) // else C has never seen it
            Handles.Died(this);
    }
}
