namespace DdcMux.Core;

public enum PowerAction { On, Off, Toggle }

/// <summary>Plans conservative D6 power changes without writing hardware.</summary>
public sealed class PowerPlanner(IMonitorHardware hardware)
{
    /// <summary>
    /// D6 has no approved settle policy until power-on has been characterized on a real monitor, so
    /// ddcmux cannot say whether a monitor came back on.
    /// </summary>
    private const string PowerOnUnavailable =
        "ddcmux cannot turn monitors on yet. Use the monitor's power button.";

    public VcpWritePlan Plan(
        PowerAction action,
        IReadOnlyList<SelectedMonitor> monitors)
    {
        if (!Enum.IsDefined(action))
            throw new ConfigException($"Unknown managed power action '{action}'.");

        var setting = VcpSettingCatalog.Require("power");
        var writes = new List<PlannedVcpWrite>(monitors.Count);
        var preflight = new List<VcpOperationResult>();

        if (!IsApprovedPowerSetting(setting))
        {
            preflight.AddRange(monitors.Select(monitor => Result(
                monitor,
                setting,
                VcpOperationOutcome.Unsupported,
                "The managed power setting is not approved by the catalog.")));
            return Plan(action, writes, preflight);
        }

        if (action == PowerAction.On && !IsApprovedManagedOn(setting))
        {
            preflight.AddRange(monitors.Select(monitor => Result(
                monitor,
                setting,
                VcpOperationOutcome.Unsupported,
                PowerOnUnavailable,
                target: 1)));
            return Plan(action, writes, preflight);
        }

        foreach (var monitor in monitors)
        {
            if (!TryResolve(monitor, setting, preflight, out var reference)) continue;

            if (action == PowerAction.Off)
            {
                writes.Add(Write(monitor, setting, reference, 4, current: null,
                    VerificationPolicy.AcknowledgementOnly));
                continue;
            }

            if (action == PowerAction.On)
            {
                writes.Add(Write(monitor, setting, reference, 1, current: null,
                    VerificationPolicy.Managed));
                continue;
            }

            var reading = hardware.Read(reference, setting.Code);
            if (!reading.Ok)
            {
                preflight.Add(Result(
                    monitor,
                    setting,
                    VcpOperationOutcome.Unreadable,
                    "The monitor did not answer the prerequisite power-state read."));
                continue;
            }

            var target = reading.Current == 1 ? 4u : 1u;
            if (target == 1 && !IsApprovedManagedOn(setting))
            {
                preflight.Add(Result(
                    monitor,
                    setting,
                    VcpOperationOutcome.Unsupported,
                    PowerOnUnavailable,
                    reading.Current,
                    target,
                    reading.Maximum));
                continue;
            }

            writes.Add(Write(
                monitor,
                setting,
                reference,
                target,
                reading.Current,
                target == 4 ? VerificationPolicy.AcknowledgementOnly : VerificationPolicy.Managed));
        }

        return Plan(action, writes, preflight);
    }

    private static VcpWritePlan Plan(
        PowerAction action,
        IReadOnlyList<PlannedVcpWrite> writes,
        IReadOnlyList<VcpOperationResult> preflight)
        => new($"power {action.ToString().ToLowerInvariant()}", writes, preflight);

    private static bool IsApprovedPowerSetting(VcpSettingDefinition setting) =>
        VcpSettingCatalog.TryGet("power", out var approved) &&
        ReferenceEquals(setting, approved) &&
        approved.Code == 0xD6 &&
        approved.SafetyClass == VcpSafetyClass.Power &&
        approved.AllowedOperations.Contains(ManagedVcpOperation.Power);

    private static bool IsApprovedManagedOn(VcpSettingDefinition setting) =>
        setting.WriteEnabled && setting.Settle is not null;

    private static bool TryResolve(
        SelectedMonitor monitor,
        VcpSettingDefinition setting,
        ICollection<VcpOperationResult> preflight,
        out MonitorRef reference)
    {
        reference = default;
        if (!monitor.Present)
        {
            preflight.Add(Result(
                monitor,
                setting,
                VcpOperationOutcome.Absent,
                "Monitor is not connected or is powered off."));
            return false;
        }

        if (string.IsNullOrWhiteSpace(monitor.GdiName))
        {
            preflight.Add(Result(
                monitor,
                setting,
                VcpOperationOutcome.Unsupported,
                "Monitor has no active display reference."));
            return false;
        }

        reference = new MonitorRef(monitor.GdiName);
        return true;
    }

    private static PlannedVcpWrite Write(
        SelectedMonitor monitor,
        VcpSettingDefinition setting,
        MonitorRef reference,
        uint target,
        uint? current,
        VerificationPolicy verification)
        => new(
            monitor.Alias,
            monitor.Identity,
            reference.GdiName,
            setting.Name,
            setting.Code,
            target,
            current,
            verification);

    private static VcpOperationResult Result(
        SelectedMonitor monitor,
        VcpSettingDefinition setting,
        VcpOperationOutcome outcome,
        string detail,
        uint? before = null,
        uint? target = null,
        uint? maximum = null)
        => new(
            monitor.Alias,
            monitor.Identity.EdidSerial,
            setting.Name,
            setting.Code,
            before,
            target,
            maximum,
            outcome,
            detail);
}
