using static DdcMux.Core.Setup.SetupCommand;

namespace DdcMux.Core.Setup;

/// <summary>
/// The wizard's whole state machine. No console, no hardware, no I/O - DdcMux.Cli renders this and
/// turns keystrokes into SetupCommands, and nothing else.
///
/// Task 7 adds ToConfig() to this class.
/// </summary>
public sealed class SetupModel
{
    private readonly List<SetupMonitor> _monitors;
    private readonly List<string> _sources;
    private readonly string[] _aliases;
    private readonly Dictionary<uint, InputEvidence>[] _inputEvidence;
    private readonly HashSet<string> _reservedAliases;
    private readonly DdcMuxConfig? _existingOrigin;
    private readonly DdcMuxConfig? _existingSnapshot;

    /// <summary>Per monitor: input value -> source index, or null for "nothing attached".</summary>
    private readonly Dictionary<uint, int?>[] _labels;

    private SetupModel(
        IReadOnlyList<SetupMonitor> monitors,
        List<string> sources,
        string[] aliases,
        Dictionary<uint, int?>[] labels,
        HashSet<string> reservedAliases,
        DdcMuxConfig? existingOrigin,
        DdcMuxConfig? existingSnapshot)
    {
        _monitors = [.. monitors];
        _sources = sources;
        _aliases = aliases;
        _inputEvidence = monitors
            .Select(monitor => monitor.Inputs.ToDictionary(
                value => value,
                value => monitor.CurrentInput == value
                    ? InputEvidence.CurrentReading
                    : monitor.Evidence))
            .ToArray();
        _labels = labels;
        _reservedAliases = reservedAliases;
        _existingOrigin = existingOrigin;
        _existingSnapshot = existingSnapshot;
    }

    public IReadOnlyList<SetupMonitor> Monitors => _monitors;

    /// <summary>The canonical label list. Index 0 is always this PC.</summary>
    public IReadOnlyList<string> Sources => _sources;

    public IReadOnlyList<string> Aliases => _aliases;

    public int Index { get; private set; }

    public bool Complete => Index >= Monitors.Count;

    public SetupMonitor Current => Complete
        ? throw new SetupException("The walk is finished; there is no current monitor.")
        : Monitors[Index];

    public string CurrentAlias => Complete
        ? throw new SetupException("The walk is finished; there is no current monitor.")
        : _aliases[Index];

    public IReadOnlyList<uint> UnansweredInputs => Complete
        ? []
        : Current.Inputs.Where(value => !_labels[Index].ContainsKey(value)).ToArray();

    public static SetupModel Create(
        IReadOnlyList<SetupMonitor> monitors,
        string thisPcLabel,
        DdcMuxConfig? existing = null)
    {
        ValidateIdentities(monitors, existing);

        if (string.IsNullOrWhiteSpace(thisPcLabel))
            throw new SetupException("This PC needs a source name.");

        var existingSnapshot = existing is null ? null : CloneConfig(existing);
        var ordered = OrderByDesktop(monitors);

        // Index 0 is this PC, then whatever the existing config already knows about.
        var sources = new List<string> { thisPcLabel.Trim() };
        foreach (var label in existingSnapshot?.Sources ?? [])
            if (!string.IsNullOrWhiteSpace(label) && IndexOf(sources, label) < 0)
                sources.Add(label.Trim());

        var suggested = AliasSuggester.Suggest(ordered.Select(Project).ToList());

        var liveSerials = new HashSet<string>(
            ordered.Select(monitor => monitor.Identity.EdidSerial),
            StringComparer.OrdinalIgnoreCase);
        var reservedAliases = new HashSet<string>(
            (existingSnapshot?.Monitors ?? [])
                .Where(monitor =>
                    !liveSerials.Contains(monitor.EdidSerial) &&
                    !string.IsNullOrWhiteSpace(monitor.Alias))
                .Select(monitor => monitor.Alias),
            StringComparer.OrdinalIgnoreCase);
        var usedAliases = new HashSet<string>(reservedAliases, StringComparer.OrdinalIgnoreCase);

        var aliases = new string[ordered.Count];
        var labels = new Dictionary<uint, int?>[ordered.Count];

        for (var i = 0; i < ordered.Count; i++)
        {
            var monitor = ordered[i];
            var saved = existingSnapshot?.FindBySerial(monitor.Identity.EdidSerial);

            var preferred = !string.IsNullOrWhiteSpace(saved?.Alias) ? saved!.Alias : suggested[i];
            aliases[i] = UniqueAlias(preferred, usedAliases);
            labels[i] = [];

            foreach (var mapping in saved?.Inputs ?? [])
            {
                if (!monitor.Inputs.Contains(mapping.Value)) continue;

                if (mapping.Label is null)
                {
                    labels[i][mapping.Value] = null;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(mapping.Label)) continue;

                var sourceIndex = IndexOf(sources, mapping.Label);
                if (sourceIndex < 0)
                {
                    sources.Add(mapping.Label.Trim());
                    sourceIndex = sources.Count - 1;
                }

                labels[i][mapping.Value] = sourceIndex;
            }

            // A readable current input is physical evidence that this PC is attached there.
            // It takes precedence over saved mappings because those may be stale.
            if (monitor.CurrentInput is { } current && monitor.Inputs.Contains(current))
                AssignSource(labels[i], current, 0);

            // Older saves could put one source on two inputs. Nothing here says which is right.
            ClearSourcesOnSeveralInputs(labels[i]);
        }

        return new SetupModel(
            ordered,
            sources,
            aliases,
            labels,
            reservedAliases,
            existing,
            existingSnapshot);
    }

    /// <summary>
    /// Rejects identity collisions before an interactive setup walk starts. A live monitor and
    /// its one saved record are the same panel and are therefore deliberately allowed.
    /// </summary>
    public static void ValidateIdentities(
        IReadOnlyList<SetupMonitor> monitors,
        DdcMuxConfig? existing = null)
    {
        if (monitors.Any(monitor => string.IsNullOrWhiteSpace(monitor.Identity.EdidSerial)))
            throw new SetupException(
                "A live monitor has a blank EDID serial and cannot be configured safely.");

        if ((existing?.Monitors ?? []).Any(
                monitor => string.IsNullOrWhiteSpace(monitor.EdidSerial)))
        {
            throw new SetupException(
                "A saved monitor has a blank EDID serial and cannot be retained safely.");
        }

        var duplicateLive = monitors
            .GroupBy(monitor => monitor.Identity.EdidSerial, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateLive is not null)
        {
            throw new SetupException(
                $"EDID serial '{duplicateLive.Key}' was detected more than once. " +
                "Resolve the duplicate live monitor identities before setup.");
        }

        var duplicateSaved = (existing?.Monitors ?? [])
            .GroupBy(monitor => monitor.EdidSerial, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateSaved is not null)
        {
            throw new SetupException(
                $"EDID serial '{duplicateSaved.Key}' is configured more than once. " +
                "Resolve the duplicate saved monitor identities before setup.");
        }
    }

    /// <summary>Index of a label in the canonical list, or -1. Case-insensitive by design.</summary>
    public int SourceIndex(string label) => IndexOf(_sources, label);

    /// <summary>The source index assigned to an input on the current monitor, or null.</summary>
    public int? LabelOf(uint inputValue)
    {
        RequireInProgress();
        return _labels[Index].TryGetValue(inputValue, out var index) ? index : null;
    }

    /// <summary>True when the input has been answered at all, whatever the answer was.</summary>
    public bool IsAnswered(uint inputValue)
    {
        RequireInProgress();
        return _labels[Index].ContainsKey(inputValue);
    }

    /// <summary>Adds a user-supplied, non-zero 16-bit MCCS input-select value.</summary>
    public void AddInput(uint value)
    {
        RequireInProgress();

        if (value is 0 or > ushort.MaxValue)
            throw new SetupException(
                "An input value must be between 1 and 65535 (0x0001 and 0xFFFF).");

        if (Current.Inputs.Contains(value))
            return;

        _monitors[Index] = Current with
        {
            Inputs = Current.Inputs.Append(value).Order().ToArray()
        };
        _inputEvidence[Index][value] = InputEvidence.ManualEntry;
    }

    public InputEvidence EvidenceFor(uint inputValue)
    {
        RequireInProgress();
        if (_inputEvidence[Index].TryGetValue(inputValue, out var evidence))
            return evidence;

        throw new SetupException($"Input {inputValue} is not listed for this monitor.");
    }

    public void Apply(SetupCommand command)
    {
        switch (command)
        {
            case Back:
                if (Index > 0) Index--;
                return;

            case Next:
                RequireInProgress();
                if (UnansweredInputs.Count > 0)
                    throw new SetupException(
                        "Answer every input before continuing. Still unanswered: " +
                        $"{string.Join(", ", UnansweredInputs)}.");
                Index++;
                return;

            case AddSource add:
                RequireInProgress();
                AddSourceLabel(add.Label);
                return;

            case SetAlias set:
                RequireInProgress();
                ApplyAlias(set.Alias);
                return;

            case LabelInput label:
                RequireInProgress();
                ApplyLabel(label);
                return;

            default:
                throw new SetupException($"Unsupported setup command '{command.GetType().Name}'.");
        }
    }

    private void AddSourceLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label))
            throw new SetupException("A source name cannot be blank.");

        var trimmed = label.Trim();
        if (IndexOf(_sources, trimmed) >= 0) return;

        _sources.Add(trimmed);
    }

    private void ApplyAlias(string alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            throw new SetupException("A monitor name cannot be blank.");

        var trimmed = alias.Trim();
        if (_reservedAliases.Contains(trimmed))
            throw new SetupException(
                $"'{trimmed}' belongs to a configured monitor that is currently offline. " +
                "Choose a different name so the saved config remains unambiguous.");

        for (var i = 0; i < _aliases.Length; i++)
        {
            if (i == Index) continue;
            if (string.Equals(_aliases[i], trimmed, StringComparison.OrdinalIgnoreCase))
                throw new SetupException(
                    $"'{trimmed}' is already used by another monitor. Two monitors sharing a name " +
                    "would fight over every switch.");
        }

        _aliases[Index] = trimmed;
    }

    private static string UniqueAlias(string preferred, HashSet<string> used)
    {
        var candidate = preferred;
        for (var suffix = 2; !used.Add(candidate); suffix++)
            candidate = preferred + suffix;
        return candidate;
    }

    private void ApplyLabel(LabelInput command)
    {
        if (!Current.Inputs.Contains(command.Value))
            throw new SetupException(
                $"Input {command.Value} is not one this monitor reported " +
                $"({string.Join(", ", Current.Inputs)}).");

        if (command.SourceIndex is { } index && (index < 0 || index >= _sources.Count))
            throw new SetupException($"Source {index} is not in the list of {_sources.Count} sources.");

        AssignSource(_labels[Index], command.Value, command.SourceIndex);
    }

    /// <summary>
    /// Records an answer, keeping each source on at most one input per monitor. Switching writes a
    /// single input, so a second one left behind when a cable moves could be chosen instead. The
    /// input that loses the source becomes unanswered, and the walk asks about it again.
    /// </summary>
    private static void AssignSource(Dictionary<uint, int?> labels, uint value, int? sourceIndex)
    {
        if (sourceIndex is not null)
        {
            foreach (var other in labels.Where(label => label.Value == sourceIndex).ToArray())
                labels.Remove(other.Key);
        }

        labels[value] = sourceIndex;
    }

    private static void ClearSourcesOnSeveralInputs(Dictionary<uint, int?> labels)
    {
        var repeated = labels
            .Where(label => label.Value is not null)
            .GroupBy(label => label.Value)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group)
            .ToArray();
        foreach (var label in repeated)
            labels.Remove(label.Key);
    }

    private void RequireInProgress()
    {
        if (Complete)
            throw new SetupException("The walk is finished. Go back to change an answer.");
    }

    private static int IndexOf(List<string> labels, string label)
    {
        for (var i = 0; i < labels.Count; i++)
            if (string.Equals(labels[i], label.Trim(), StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    private static DiscoveredMonitor Project(SetupMonitor monitor) =>
        new(
            monitor.Identity,
            monitor.GdiName,
            monitor.Identity.Model,
            "",
            monitor.Bounds,
            monitor.Primary);

    private static IReadOnlyList<SetupMonitor> OrderByDesktop(
        IReadOnlyList<SetupMonitor> monitors)
    {
        // Reuse the one ordering rule rather than writing a second one.
        var byGdi = new Dictionary<string, SetupMonitor>(StringComparer.OrdinalIgnoreCase);
        foreach (var monitor in monitors)
            byGdi[monitor.GdiName] = monitor;

        return AliasSuggester.DesktopOrder(monitors.Select(Project).ToList())
            .Select(monitor => byGdi[monitor.GdiName])
            .ToList();
    }

    /// <summary>
    /// Emits the baseline schema's config for a finished walk.
    ///
    /// Merges rather than replaces: a monitor in the existing config that is not present now was
    /// powered off, not removed, and deleting it would be a data-destroying surprise. Absence is
    /// never a fault in this codebase.
    /// </summary>
    public DdcMuxConfig ToConfig(DdcMuxConfig? existing = null)
    {
        if (existing is not null && !ReferenceEquals(existing, _existingOrigin))
        {
            throw new SetupException(
                "The config supplied for saving is not the one this setup walk started from.");
        }

        if (!Complete)
            throw new SetupException("Finish the walk before saving. Some monitors are unanswered.");

        // Keep the persistence boundary defensive even though Create performs the same preflight.
        ValidateIdentities(Monitors, _existingSnapshot);

        for (var i = 0; i < Monitors.Count; i++)
        {
            var unanswered = Monitors[i].Inputs
                .Where(value => !_labels[i].ContainsKey(value))
                .ToArray();
            if (unanswered.Length > 0)
                throw new SetupException(
                    $"Monitor '{_aliases[i]}' still has unanswered inputs: " +
                    $"{string.Join(", ", unanswered)}.");
        }

        var config = new DdcMuxConfig
        {
            SchemaVersion = _existingSnapshot?.SchemaVersion ?? 3,
            Sources = [.. _sources],
            SettingsProfiles = _existingSnapshot?.SchemaVersion >= 4
                ? [.. _existingSnapshot.SettingsProfiles.Select(CloneSettingsProfile)]
                : []
        };

        // Configured-but-absent monitors first, in the order the old config had them.
        var live = new HashSet<string>(
            Monitors.Select(monitor => monitor.Identity.EdidSerial),
            StringComparer.OrdinalIgnoreCase);

        foreach (var saved in _existingSnapshot?.Monitors ?? [])
        {
            if (live.Contains(saved.EdidSerial))
                continue;

            config.Monitors.Add(CloneMonitor(saved));

            // Keep the merged config self-consistent: an absent monitor's labels must still be
            // declared, or doctor reports an error the user cannot act on.
            foreach (var input in saved.Inputs)
            {
                if (input.Label is null)
                    continue;
                if (config.Sources.Any(source =>
                        string.Equals(source, input.Label, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                config.Sources.Add(input.Label);
            }
        }

        for (var i = 0; i < Monitors.Count; i++)
        {
            var monitor = Monitors[i];
            var entry = new MonitorConfig
            {
                Alias = _aliases[i],
                EdidSerial = monitor.Identity.EdidSerial,
                Model = monitor.Identity.Model,
                Uid = monitor.Identity.Uid
            };

            foreach (var value in monitor.Inputs)
            {
                var index = _labels[i].TryGetValue(value, out var assigned) ? assigned : null;
                entry.Inputs.Add(new InputMapping
                {
                    Value = value,
                    Label = index is { } source ? _sources[source] : null
                });
            }

            config.Monitors.Add(entry);
        }

        var duplicateAlias = config.Monitors
            .GroupBy(monitor => monitor.Alias, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateAlias is not null)
        {
            throw new SetupException(
                $"Monitor name '{duplicateAlias.Key}' is used more than once. " +
                "Choose unique names before saving.");
        }

        var duplicateSerial = config.Monitors
            .GroupBy(monitor => monitor.EdidSerial, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateSerial is not null)
        {
            throw new SetupException(
                $"EDID serial '{duplicateSerial.Key}' is used by more than one monitor. " +
                "Resolve the duplicate configured monitors before saving.");
        }

        // A desiredSource naming a label that no longer exists makes the next bare 'ddcmux' fail with
        // an error the user cannot understand. Carry it only while it still resolves.
        if (_existingSnapshot?.DesiredSource is { } desired &&
            config.Sources.Any(source =>
                string.Equals(source, desired, StringComparison.OrdinalIgnoreCase)))
        {
            config.DesiredSource = desired;
        }

        return config;
    }

    private static DdcMuxConfig CloneConfig(DdcMuxConfig config) =>
        new()
        {
            SchemaVersion = config.SchemaVersion,
            Sources = [.. config.Sources],
            DesiredSource = config.DesiredSource,
            Monitors = [.. config.Monitors.Select(CloneMonitor)],
            SettingsProfiles = config.SchemaVersion >= 4
                ? [.. config.SettingsProfiles.Select(CloneSettingsProfile)]
                : []
        };

    private static SettingsProfileConfig CloneSettingsProfile(SettingsProfileConfig profile) =>
        new()
        {
            Name = profile.Name,
            Monitors =
            [
                .. profile.Monitors.Select(monitor => new MonitorSettingsConfig
                {
                    EdidSerial = monitor.EdidSerial,
                    Settings =
                    [
                        .. monitor.Settings.Select(setting => new SettingValueConfig
                        {
                            Name = setting.Name,
                            Value = setting.Value
                        })
                    ]
                })
            ]
        };

    private static MonitorConfig CloneMonitor(MonitorConfig monitor) =>
        new()
        {
            Alias = monitor.Alias,
            EdidSerial = monitor.EdidSerial,
            Model = monitor.Model,
            Uid = monitor.Uid,
            Inputs =
            [
                .. monitor.Inputs.Select(input => new InputMapping
                {
                    Value = input.Value,
                    Label = input.Label
                })
            ]
        };
}
