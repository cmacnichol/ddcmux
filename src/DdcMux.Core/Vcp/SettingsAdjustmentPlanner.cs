namespace DdcMux.Core;

/// <summary>Plans safe, direct changes to one managed setting without writing hardware.</summary>
public sealed class SettingsAdjustmentPlanner(IMonitorHardware hardware)
{
    public VcpWritePlan PlanAdjustment(
        IReadOnlyList<SelectedMonitor> monitors,
        VcpSettingDefinition setting,
        long delta)
    {
        var writes = new List<PlannedVcpWrite>(monitors.Count);
        var preflight = new List<VcpOperationResult>();

        if (!TryApprove(setting, ManagedVcpOperation.Adjust, out var approved))
        {
            preflight.AddRange(monitors.Select(monitor => CreatePreflightResult(
                monitor,
                setting,
                VcpOperationOutcome.Unsupported,
                "Managed adjustment is not enabled for this catalog setting.")));
            return new VcpWritePlan($"settings adjust {setting.Name}", writes, preflight);
        }

        foreach (var monitor in monitors)
        {
            if (!TryReadBounded(monitor, approved, preflight, out var reading)) continue;

            long requested;
            try
            {
                requested = checked((long)reading.Current + delta);
            }
            catch (OverflowException)
            {
                requested = delta < 0 ? long.MinValue : long.MaxValue;
            }

            var target = requested <= 0
                ? 0u
                : requested >= reading.Maximum
                    ? reading.Maximum
                    : (uint)requested;

            if (target == reading.Current)
            {
                preflight.Add(CreatePreflightResult(
                    monitor,
                    approved,
                    VcpOperationOutcome.AlreadyCorrect,
                    "The clamped adjustment leaves the setting unchanged.",
                    reading.Current,
                    target,
                    reading.Maximum));
                continue;
            }

            writes.Add(CreateWrite(monitor, approved, target, reading.Current));
        }

        return new VcpWritePlan($"settings adjust {approved.Name}", writes, preflight);
    }

    public VcpWritePlan PlanCycle(
        IReadOnlyList<SelectedMonitor> monitors,
        VcpSettingDefinition setting,
        IReadOnlyList<uint> values)
    {
        if (values.Count < 2)
            throw new ConfigException("A settings cycle requires at least two values.");

        if (values.Distinct().Count() != values.Count)
            throw new ConfigException("Settings cycle values must be unique.");

        var writes = new List<PlannedVcpWrite>(monitors.Count);
        var preflight = new List<VcpOperationResult>();

        if (!TryApprove(setting, ManagedVcpOperation.Cycle, out var approved))
        {
            preflight.AddRange(monitors.Select(monitor => CreatePreflightResult(
                monitor,
                setting,
                VcpOperationOutcome.Unsupported,
                "Managed cycling is not enabled for this catalog setting.")));
            return new VcpWritePlan($"settings cycle {setting.Name}", writes, preflight);
        }

        foreach (var monitor in monitors)
        {
            if (!TryReadBounded(monitor, approved, preflight, out var reading)) continue;

            var currentIndex = IndexOf(values, reading.Current);
            var target = currentIndex < 0
                ? values[0]
                : values[(currentIndex + 1) % values.Count];

            var outOfRange = values.FirstOrDefault(value => value > reading.Maximum);
            if (outOfRange > reading.Maximum)
            {
                preflight.Add(CreatePreflightResult(
                    monitor,
                    approved,
                    VcpOperationOutcome.OutOfRange,
                    $"Cycle value {outOfRange} exceeds the monitor maximum {reading.Maximum}.",
                    reading.Current,
                    target,
                    reading.Maximum));
                continue;
            }

            writes.Add(CreateWrite(monitor, approved, target, reading.Current));
        }

        return new VcpWritePlan($"settings cycle {approved.Name}", writes, preflight);
    }

    private static int IndexOf(IReadOnlyList<uint> values, uint current)
    {
        for (var index = 0; index < values.Count; index++)
        {
            if (values[index] == current) return index;
        }

        return -1;
    }

    private bool TryReadBounded(
        SelectedMonitor monitor,
        VcpSettingDefinition setting,
        ICollection<VcpOperationResult> preflight,
        out VcpReading reading)
    {
        reading = default;
        if (!monitor.Present)
        {
            preflight.Add(CreatePreflightResult(
                monitor,
                setting,
                VcpOperationOutcome.Absent,
                "Monitor is not connected or is powered off."));
            return false;
        }

        if (string.IsNullOrWhiteSpace(monitor.GdiName))
        {
            preflight.Add(CreatePreflightResult(
                monitor,
                setting,
                VcpOperationOutcome.Unsupported,
                "Monitor has no active display reference."));
            return false;
        }

        reading = hardware.Read(new MonitorRef(monitor.GdiName), setting.Code);
        if (!reading.Ok)
        {
            preflight.Add(CreatePreflightResult(
                monitor,
                setting,
                VcpOperationOutcome.Unreadable,
                "The monitor did not answer the prerequisite setting read."));
            return false;
        }

        if (reading.Current <= reading.Maximum) return true;

        preflight.Add(CreatePreflightResult(
            monitor,
            setting,
            VcpOperationOutcome.Unreadable,
            "The monitor reported a current value above its maximum.",
            reading.Current,
            target: null,
            reading.Maximum));
        return false;
    }

    private static PlannedVcpWrite CreateWrite(
        SelectedMonitor monitor,
        VcpSettingDefinition setting,
        uint target,
        uint current)
        => new(
            monitor.Alias,
            monitor.Identity,
            monitor.GdiName!,
            setting.Name,
            setting.Code,
            target,
            current,
            VerificationPolicy.Managed);

    private static bool TryApprove(
        VcpSettingDefinition requested,
        ManagedVcpOperation operation,
        out VcpSettingDefinition approved)
    {
        if (VcpSettingCatalog.TryGet(requested.Name, out approved) &&
            ReferenceEquals(requested, approved) &&
            approved.WriteEnabled &&
            approved.AllowedOperations.Contains(operation) &&
            approved.Settle is not null)
        {
            return true;
        }

        approved = requested;
        return false;
    }

    private static VcpOperationResult CreatePreflightResult(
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
