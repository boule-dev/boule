// One pattern: a field for each variable, because compiled code reads them as fields
namespace Boule.Runtime;

/// <summary>
/// The variables of a body that runs step by step. They have fields like those of a compiled one, so that a block in it can go on compiled, and that a
/// Binding works as always.
/// </summary>
public abstract class StepEnv : EvalEnv
{
    internal const int Most = 40;

    internal abstract ref Slot this[int i] { get; }

    /// <summary>Says which variable each field has. A block that goes on compiled does not know it, and Proc#binding asks.</summary>
    internal Scope Scope;

    /// <summary>The class for so many.</summary>
    internal static Type For(int variables) => variables <= 4 ? typeof(StepEnv4) : variables <= 12 ? typeof(StepEnv12) : typeof(StepEnv40);

    internal static StepEnv New(int variables) => variables <= 4 ? new StepEnv4() : variables <= 12 ? new StepEnv12() : new StepEnv40();
}

public sealed class StepEnv4 : StepEnv
{
    public Slot V0, V1, V2, V3;

    internal override ref Slot this[int i]
    {
        get
        {
            switch (i)
            {
                case 0:
                    return ref V0;
                case 1:
                    return ref V1;
                case 2:
                    return ref V2;
                case 3:
                    return ref V3;
                default:
                    throw new ArgumentOutOfRangeException(nameof(i));
            }
        }
    }
}

public sealed class StepEnv12 : StepEnv
{
    public Slot V0, V1, V2, V3, V4, V5, V6, V7, V8, V9, V10, V11;

    internal override ref Slot this[int i]
    {
        get
        {
            switch (i)
            {
                case 0:
                    return ref V0;
                case 1:
                    return ref V1;
                case 2:
                    return ref V2;
                case 3:
                    return ref V3;
                case 4:
                    return ref V4;
                case 5:
                    return ref V5;
                case 6:
                    return ref V6;
                case 7:
                    return ref V7;
                case 8:
                    return ref V8;
                case 9:
                    return ref V9;
                case 10:
                    return ref V10;
                case 11:
                    return ref V11;
                default:
                    throw new ArgumentOutOfRangeException(nameof(i));
            }
        }
    }
}

public sealed class StepEnv40 : StepEnv
{
    public Slot V0, V1, V2, V3, V4, V5, V6, V7, V8, V9, V10, V11, V12, V13, V14, V15, V16, V17, V18, V19, V20, V21, V22, V23, V24, V25, V26, V27, V28, V29, V30, V31, V32, V33, V34, V35, V36, V37, V38, V39;

    internal override ref Slot this[int i]
    {
        get
        {
            switch (i)
            {
                case 0:
                    return ref V0;
                case 1:
                    return ref V1;
                case 2:
                    return ref V2;
                case 3:
                    return ref V3;
                case 4:
                    return ref V4;
                case 5:
                    return ref V5;
                case 6:
                    return ref V6;
                case 7:
                    return ref V7;
                case 8:
                    return ref V8;
                case 9:
                    return ref V9;
                case 10:
                    return ref V10;
                case 11:
                    return ref V11;
                case 12:
                    return ref V12;
                case 13:
                    return ref V13;
                case 14:
                    return ref V14;
                case 15:
                    return ref V15;
                case 16:
                    return ref V16;
                case 17:
                    return ref V17;
                case 18:
                    return ref V18;
                case 19:
                    return ref V19;
                case 20:
                    return ref V20;
                case 21:
                    return ref V21;
                case 22:
                    return ref V22;
                case 23:
                    return ref V23;
                case 24:
                    return ref V24;
                case 25:
                    return ref V25;
                case 26:
                    return ref V26;
                case 27:
                    return ref V27;
                case 28:
                    return ref V28;
                case 29:
                    return ref V29;
                case 30:
                    return ref V30;
                case 31:
                    return ref V31;
                case 32:
                    return ref V32;
                case 33:
                    return ref V33;
                case 34:
                    return ref V34;
                case 35:
                    return ref V35;
                case 36:
                    return ref V36;
                case 37:
                    return ref V37;
                case 38:
                    return ref V38;
                case 39:
                    return ref V39;
                default:
                    throw new ArgumentOutOfRangeException(nameof(i));
            }
        }
    }
}
