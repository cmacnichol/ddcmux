namespace DdcMux.Core.Setup;

/// <summary>Which rung of the fallback chain produced an input list. The wizard shows this so a
/// guessed list is visibly a guess.</summary>
public enum InputEvidence
{
    /// <summary>The panel declared these values in its capabilities string. Trustworthy.</summary>
    CapabilitiesString,

    /// <summary>Inferred from VCP 60's reported maximum. Plausible; may over-offer.</summary>
    MaximumValue,

    /// <summary>Nothing usable came back; these are the standard MCCS inputs. A guess.</summary>
    StandardSet,

    /// <summary>The panel did not answer at all. Values are the standard set, offered so the user
    /// can still enter what they know.</summary>
    None,

    /// <summary>The user supplied a valid MCCS value that discovery did not offer.</summary>
    ManualEntry,

    /// <summary>The panel reported this value as the input it is actively showing.</summary>
    CurrentReading
}

public sealed record InputDiscoveryResult(IReadOnlyList<uint> Values, InputEvidence Evidence);

/// <summary>
/// Spec section 8's fallback chain: parse vcp(60(...)) -> else VCP 60's maximum -> else the
/// standard MCCS set. It exists because capability strings are inconsistent between vendors, and
/// because MCCS offers no way to ask "which inputs does this panel actually have".
/// </summary>
public static class InputDiscovery
{
    /// <summary>DP 1, DP 2, HDMI 1, HDMI 2 - the inputs a modern desktop panel almost always has.</summary>
    public static IReadOnlyList<uint> StandardInputs { get; } = [15, 16, 17, 18];

    public static InputDiscoveryResult Resolve(string? capabilities, VcpReading inputReading)
    {
        if (CapabilitiesParser.TryGetVcpValues(capabilities, VcpCode.InputSelect, out var declared))
            return new InputDiscoveryResult(WithCurrent(declared, inputReading), InputEvidence.CapabilitiesString);

        if (!inputReading.Ok)
            return new InputDiscoveryResult(StandardInputs, InputEvidence.None);

        if (inputReading.Maximum > 0)
        {
            var bounded = StandardInputs.Where(value => value <= inputReading.Maximum).ToList();
            if (bounded.Count > 0)
                return new InputDiscoveryResult(WithCurrent(bounded, inputReading), InputEvidence.MaximumValue);
        }

        return new InputDiscoveryResult(WithCurrent(StandardInputs, inputReading), InputEvidence.StandardSet);
    }

    /// <summary>
    /// The value a panel reports right now is certainly valid - this PC is plugged into it - even
    /// when it falls outside the standard set or the declared list.
    /// </summary>
    private static IReadOnlyList<uint> WithCurrent(IReadOnlyList<uint> values, VcpReading reading)
    {
        if (!reading.Ok || values.Contains(reading.Current)) return values;

        var merged = new List<uint>(values) { reading.Current };
        merged.Sort();
        return merged;
    }
}
