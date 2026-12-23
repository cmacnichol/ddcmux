using System.Collections.Frozen;

namespace DdcMux.Core;

public enum VcpValueKind { Continuous, Discrete, Special }

public enum ManagedVcpOperation { Inspect, Adjust, Cycle, Profile, Snapshot, Power }

public enum SnapshotImportPolicy { Default, ExplicitInputOptIn, Never }

public enum VcpSafetyClass { UserSetting, InputSelection, Power }

public sealed record VcpSettingDefinition(
    string Name,
    byte Code,
    VcpValueKind Kind,
    IReadOnlySet<ManagedVcpOperation> AllowedOperations,
    SnapshotImportPolicy ImportPolicy,
    VcpSafetyClass SafetyClass,
    bool WriteEnabled,
    SettleWindow? Settle);

/// <summary>
/// The fixed, friendly-name catalog for managed VCP settings. New managed writes remain disabled
/// until their hardware characterization enables both the operation and a settle policy.
/// </summary>
public static class VcpSettingCatalog
{
    private static readonly ManagedVcpOperation[] ReadOnlyOperations =
        [ManagedVcpOperation.Inspect, ManagedVcpOperation.Snapshot];

    private static readonly ManagedVcpOperation[] BrightnessOperations =
        [ManagedVcpOperation.Inspect, ManagedVcpOperation.Adjust, ManagedVcpOperation.Cycle,
         ManagedVcpOperation.Profile, ManagedVcpOperation.Snapshot];

    private static readonly VcpSettingDefinition[] Definitions =
    [
        new("brightness", 0x10, VcpValueKind.Continuous, Operations(BrightnessOperations),
            SnapshotImportPolicy.Default, VcpSafetyClass.UserSetting, true, SettleProfile.For(0x10)),
        new("contrast", 0x12, VcpValueKind.Continuous, Operations(ReadOnlyOperations),
            SnapshotImportPolicy.Default, VcpSafetyClass.UserSetting, false, null),
        new("color-preset", 0x14, VcpValueKind.Discrete, Operations(ReadOnlyOperations),
            SnapshotImportPolicy.Default, VcpSafetyClass.UserSetting, false, null),
        new("red-gain", 0x16, VcpValueKind.Continuous, Operations(ReadOnlyOperations),
            SnapshotImportPolicy.Default, VcpSafetyClass.UserSetting, false, null),
        new("green-gain", 0x18, VcpValueKind.Continuous, Operations(ReadOnlyOperations),
            SnapshotImportPolicy.Default, VcpSafetyClass.UserSetting, false, null),
        new("blue-gain", 0x1A, VcpValueKind.Continuous, Operations(ReadOnlyOperations),
            SnapshotImportPolicy.Default, VcpSafetyClass.UserSetting, false, null),
        new("input-select", 0x60, VcpValueKind.Discrete, Operations(ReadOnlyOperations),
            SnapshotImportPolicy.ExplicitInputOptIn, VcpSafetyClass.InputSelection, false, null),
        new("volume", 0x62, VcpValueKind.Continuous, Operations(ReadOnlyOperations),
            SnapshotImportPolicy.Default, VcpSafetyClass.UserSetting, false, null),
        new("mute", 0x8D, VcpValueKind.Discrete, Operations(ReadOnlyOperations),
            SnapshotImportPolicy.Default, VcpSafetyClass.UserSetting, false, null),
        new("power", 0xD6, VcpValueKind.Special, Operations(ManagedVcpOperation.Power),
            SnapshotImportPolicy.Never, VcpSafetyClass.Power, false, null)
    ];

    private static readonly FrozenDictionary<string, VcpSettingDefinition> ByName =
        Definitions.ToFrozenDictionary(definition => definition.Name, StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<byte, VcpSettingDefinition> ByCode =
        Definitions.ToFrozenDictionary(definition => definition.Code);

    public static IReadOnlyList<VcpSettingDefinition> All { get; } = Array.AsReadOnly(Definitions);

    public static bool TryGet(string name, out VcpSettingDefinition definition)
    {
        if (name is not null && ByName.TryGetValue(name, out definition!)) return true;

        definition = null!;
        return false;
    }

    public static bool TryGet(byte code, out VcpSettingDefinition definition)
        => ByCode.TryGetValue(code, out definition!);

    public static VcpSettingDefinition Require(string name)
        => TryGet(name, out var definition)
            ? definition
            : throw new ConfigException(
                "Unknown managed setting name. Supported settings: " +
                string.Join(", ", Definitions.Select(definition => definition.Name)) + ".");

    private static FrozenSet<ManagedVcpOperation> Operations(
        params ReadOnlySpan<ManagedVcpOperation> operations)
        => operations.ToArray().ToFrozenSet();
}
