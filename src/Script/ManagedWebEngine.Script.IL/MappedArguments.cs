using System.Globalization;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The arguments object of a sloppy function with a simple parameter list (CreateMappedArgumentsObject): each index below
/// the number of passed arguments aliases its parameter's slot until it is deleted, redefined as an accessor or made
/// read-only.
/// </summary>
internal sealed class MappedArguments(JsObject prototype, Env env, int[] slots) : JsObject(prototype)
{
    protected override bool IsExoticStorage => true;

    private bool Mapped(string key, out int slot)
    {
        slot = -1;
        if (key.Length is 0 or > 9 || (key.Length > 1 && key[0] == '0') || !key.All(char.IsAsciiDigit))
        {
            return false;
        }

        var index = int.Parse(key, CultureInfo.InvariantCulture);
        if (index >= slots.Length || slots[index] < 0)
        {
            return false;
        }

        slot = index;
        return true;
    }

    public override PropertySlot? GetOwn(string key)
    {
        var own = base.GetOwn(key);
        if (own is not null && Mapped(key, out var index))
        {
            own.Value = Runtime.Flat(env.Slots[slots[index]]);
        }

        return own;
    }

    public override void DefineOwn(string key, PropertySlot slot)
    {
        if (Mapped(key, out var index))
        {
            if (slot.IsAccessor)
            {
                slots[index] = -1;
            }
            else
            {
                env.Slots[slots[index]] = slot.Value;
                if ((slot.Flags & PropertyFlags.Writable) == 0)
                {
                    slots[index] = -1;
                }
            }
        }

        base.DefineOwn(key, slot);
    }

    public override bool DeleteOwn(string key)
    {
        var deleted = base.DeleteOwn(key);
        if (deleted && Mapped(key, out var index))
        {
            slots[index] = -1;
        }

        return deleted;
    }
}
