namespace ZOpenStorm.Core.Protocols;

// RTX40 offsets +1A4, +1BC, +1EA, +1CC. RTX50 offsets +1A8, +1C0, +1EE, +1D0.
// null means the field wasn't captured. In particular it must never select the zero branch.
public readonly record struct ModernFlags(bool? Read96 = null, bool? Write96 = null,
    bool? Special = null, bool? Single = null);

public enum ModernReadPath { Unknown, Config94, Direct96, SelectedA0, Type4At92 }
public enum ModernWritePath { Unknown, NoSend, Config94, Block96, Items96, Legacy30, Type4At92 }
public enum ModernConfirmation { Unknown, NoSend, CommitOnly, Unconfirmed }

/// <summary>Offline branch evidence. Counts are loop bounds, independent of active slots and physical topology.</summary>
public sealed class ModernDispatch
{
    public FireStormSample Sample { get; }
    public int? MainType { get; }
    public int? SubType { get; }
    public ModernFlags Flags { get; }
    internal ModernIdentity? Origin { get; init; }
    internal bool? Probe96 => Origin?.Transport96;
    public bool CanWrite => false;
    public ModernReadPath Read { get; }
    public ModernWritePath Write { get; }
    public int ReadItems { get; }
    public int WriteItems { get; }
    public bool RequiresSelection => Read is ModernReadPath.Direct96 or ModernReadPath.SelectedA0 or ModernReadPath.Type4At92;
    public int ReadPasses => Read is ModernReadPath.Direct96 or ModernReadPath.SelectedA0 ? 2 : ReadItems == 0 ? 0 : 1;
    public bool ReadsStatus18 => Sample == FireStormSample.Rtx50 && MainType is 10 or 11;
    // Timer callbacks 40:33551-33564, 50:36569-36584. RTX50 subtype 11 returns before polling.
    public bool TracksPState => MainType is 0 or 1 or 2 or 3 or 5 or 6 or 8 ||
        Sample == FireStormSample.Rtx50 && MainType is 10 or 11 && SubType != 11;

    // A trailing {17,01} is an outbound payload. Neither it nor a 20/30-style 10B reply proves success.
    public ModernConfirmation Confirmation => Write switch
    {
        ModernWritePath.Block96 or ModernWritePath.Items96 or ModernWritePath.Type4At92 => ModernConfirmation.CommitOnly,
        ModernWritePath.NoSend => ModernConfirmation.NoSend,
        ModernWritePath.Legacy30 or ModernWritePath.Config94 => ModernConfirmation.Unconfirmed,
        _ => ModernConfirmation.Unknown
    };

    internal ModernDispatch(FireStormSample sample, int? main = null, int? sub = null,
        ModernFlags flags = default, ModernReadPath read = default, int readItems = 0,
        ModernWritePath write = default, int writeItems = 0)
    {
        Sample = sample;
        MainType = main;
        SubType = sub;
        Flags = flags;
        Read = read;
        ReadItems = readItems;
        Write = write;
        WriteItems = writeItems;
    }

    // A loop can skip inactive slots. In the five-entry loop slot 1 has two frames.
    internal bool MatchesItem(byte item, int slot, int copy)
    {
        if (slot < 0 || slot >= WriteItems || copy < 0) return false;
        if (WriteItems == 5)
            return slot == 1 ? copy <= 1 && item == copy + 1 : copy == 0 && item == (slot == 2 ? 5 : slot);
        if (copy != 0) return false;
        if (WriteItems > 1) return item == slot;
        if (Flags.Special == true) return true; // Path-specific field from +1D8 / +1DC.
        return MainType switch
        {
            0 or 1 => item == 1,
            2 or 3 => item == 6,
            8 or 11 => item == 4,
            _ => false
        };
    }
}

public static partial class ModernProtocol
{
    /// <summary>Resolve a classified capture. Mismatched probe and transport fields invalidate the capture.</summary>
    public static ModernDispatch Dispatch(ModernIdentity identity, ModernFlags flags)
    {
        if (!identity.IsRecognized || identity.MainType is not int main ||
            flags.Read96 is bool r && r != identity.Transport96 ||
            flags.Write96 is bool w && w != identity.Transport96)
            return new(identity.Sample);

        if (identity.Sample == FireStormSample.Rtx50)
            flags = flags with { Read96 = identity.Transport96, Write96 = identity.Transport96 };
        return Resolve(identity.Sample, main, identity.SubType, flags, identity);
    }

    /// <summary>Use only fields copied for the newly selected card. Special and Single must be fresh observations.</summary>
    public static ModernDispatch SwitchCard(ModernIdentity selected, bool cacheValid,
        bool? special = null, bool? single = null)
    {
        // 40: +8838 -> +1A0 -> +1B8 only. 50: valid +8964 also copies +896C and +897C.
        if (!cacheValid || !selected.IsRecognized || selected.MainType is not int main) return new(selected.Sample);
        if (selected.Sample == FireStormSample.Rtx40)
            return InspectBranch(selected.Sample, main, null, new(Special: special, Single: single));
        return Dispatch(selected, new(Special: special, Single: single));
    }

    /// <summary>
    /// Inspect raw sample fields even when no controller is known to reach the branch (e.g. RTX50 type 4).
    /// This cannot create a controller identity.
    /// </summary>
    public static ModernDispatch InspectBranch(FireStormSample sample, int mainType, int? subType, ModernFlags flags) =>
        Resolve(sample, mainType, subType, flags, null);

    private static ModernDispatch Resolve(FireStormSample sample, int mainType, int? subType, ModernFlags flags,
        ModernIdentity? origin)
    {
        bool valid = sample switch
        {
            FireStormSample.Rtx40 => mainType is >= 0 and <= 9 && subType is null,
            FireStormSample.Rtx50 => mainType switch
            {
                11 => subType is 9 or 10 or 11,
                7 => subType is >= 0 and <= 8 or 12,
                5 or 6 => subType is 0,
                >= 0 and <= 10 => subType is null,
                _ => false
            },
            _ => false
        };
        if (!valid) return new(sample);

        // 0042B499 / 00430841 take precedence over the special branch in both versions.
        if (mainType is 7 or 9)
            return new(sample, mainType, subType, flags, ModernReadPath.Config94, 1, ModernWritePath.Config94, 1)
                { Origin = origin };

        var read = mainType == 4 ? ModernReadPath.Type4At92 : flags.Read96 switch
        {
            true => ModernReadPath.Direct96,
            false => ModernReadPath.SelectedA0,
            null => ModernReadPath.Unknown
        };
        int readItems = read == ModernReadPath.Unknown ? 0 : mainType switch
        {
            0 or 1 => 4, 2 or 3 => 9, 4 => 1, 5 => 2, 6 or 10 => 3, 8 => 7,
            11 => Type11Items(subType) + 1,
            _ => 0
        };
        var (write, count) = WriteBranch(mainType, subType, flags);
        return new(sample, mainType, subType, flags, read, readItems, write, count) { Origin = origin };
    }

    private static int Type11Items(int? sub) => sub switch { 9 => 3, 10 => 4, 11 => 2, _ => 0 };

    // 40: 0042A560 through 0042B499. 50: 0042F6E0 through 00430841.
    private static (ModernWritePath Path, int Items) WriteBranch(int main, int? sub, ModernFlags flags)
    {
        if (flags.Special is null) return default;
        if (flags.Special.Value)
        {
            if (main == 4) return (ModernWritePath.Type4At92, 1);
            return flags.Write96 switch
            {
                true => (ModernWritePath.Items96, 1),
                false => (ModernWritePath.Legacy30, 1),
                null => default
            };
        }
        if (main is 4 or 5) return (ModernWritePath.NoSend, 0);
        if (main is not (6 or 10) && flags.Single is null) return default;
        if (main is 0 or 1) return (ModernWritePath.Legacy30, flags.Single == true ? 1 : 3);
        if (flags.Write96 is null) return default;

        // Both 0042B084 and 00430405 compare the index with 5, including the RTX40 loop.
        int items = main switch
        {
            6 or 10 => 2,
            _ when flags.Single == true => 1,
            2 or 3 => 5,
            8 => 4,
            11 => Type11Items(sub),
            _ => 0
        };
        return (flags.Write96.Value ? ModernWritePath.Block96 : ModernWritePath.Legacy30, items);
    }
}
