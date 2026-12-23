namespace DdcMux.Core.Setup;

/// <summary>
/// Conventional names for MCCS VCP 0x60 input-select values, so the wizard can show
/// "17  HDMI 1" instead of bare numbers. Panels are not obliged to follow this table, which is
/// why these are labels for humans and never identity: the value is what gets written.
/// </summary>
public static class InputCatalog
{
    public static string NameFor(uint value) => value switch
    {
        1 => "VGA 1",
        2 => "VGA 2",
        3 => "DVI 1",
        4 => "DVI 2",
        5 => "Composite 1",
        6 => "Composite 2",
        7 => "S-video 1",
        8 => "S-video 2",
        9 => "Tuner 1",
        10 => "Tuner 2",
        11 => "Tuner 3",
        12 => "Component 1",
        13 => "Component 2",
        14 => "Component 3",
        15 => "DP 1",
        16 => "DP 2",
        17 => "HDMI 1",
        18 => "HDMI 2",
        _ => $"Input {value}"
    };
}
