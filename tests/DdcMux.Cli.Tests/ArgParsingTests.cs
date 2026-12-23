using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

public class ArgParsingTests
{
    [Fact]
    public void ParsesCommandAndOperands()
    {
        var parsed = ArgParser.Parse(["switch", "Work laptop"]);
        Assert.Equal("switch", parsed.Command);
        Assert.Equal(["Work laptop"], parsed.Operands);
    }

    [Fact]
    public void ParsesTwoOperandsForToggle()
    {
        var parsed = ArgParser.Parse(["toggle", "Home", "Work"]);
        Assert.Equal("toggle", parsed.Command);
        Assert.Equal(["Home", "Work"], parsed.Operands);
    }

    [Fact]
    public void RecognisesNoVerifyAnywhereInTheArguments()
    {
        Assert.True(ArgParser.Parse(["switch", "Work", "--no-verify"]).NoVerify);
        Assert.True(ArgParser.Parse(["--no-verify", "switch", "Work"]).NoVerify);
        Assert.False(ArgParser.Parse(["switch", "Work"]).NoVerify);
    }

    [Fact]
    public void FlagsAreNotTreatedAsOperands()
    {
        var parsed = ArgParser.Parse(["switch", "Work", "--no-verify", "--json"]);
        Assert.Equal(["Work"], parsed.Operands);
        Assert.True(parsed.Json);
    }

    [Theory]
    [MemberData(nameof(AllFlagPositions))]
    public void RecognisesAllAnywhereWithoutTreatingItAsAnOperand(string[] args)
    {
        var parsed = ArgParser.Parse(args);

        Assert.Equal("set", parsed.Command);
        Assert.Equal(["brightness", "50"], parsed.Operands);
        Assert.True(parsed.All);
    }

    public static TheoryData<string[]> AllFlagPositions => new()
    {
        new[] { "--all", "set", "brightness", "50" },
        new[] { "set", "--all", "brightness", "50" },
        new[] { "set", "brightness", "--all", "50" },
        new[] { "set", "brightness", "50", "--all" }
    };

    [Fact]
    public void KeepsConflictingVerificationFlagsForTheDispatcherToReject()
    {
        var parsed = ArgParser.Parse(["set", "brightness", "50", "--all", "--verify", "--no-verify"]);

        Assert.True(parsed.All);
        Assert.True(parsed.Verify);
        Assert.True(parsed.NoVerify);
        Assert.Equal(["brightness", "50"], parsed.Operands);
    }

    [Fact]
    public void NormalisesDuplicateAllFlagsToOneAllTargetRequest()
    {
        var parsed = ArgParser.Parse(["set", "brightness", "50", "--all", "--all"]);

        Assert.True(parsed.All);
        Assert.Equal(["brightness", "50"], parsed.Operands);
    }

    [Fact]
    public void LowercasesTheCommandButNotOperands()
    {
        var parsed = ArgParser.Parse(["SWITCH", "Work Laptop"]);
        Assert.Equal("switch", parsed.Command);
        Assert.Equal("Work Laptop", parsed.Operands[0]);   // source labels are case-preserved
    }

    [Fact]
    public void TreatsOnlyExplicitHelpAsHelp()
    {
        Assert.False(ArgParser.Parse([]).Help);
        Assert.True(ArgParser.Parse(["--help"]).Help);
        Assert.True(ArgParser.Parse(["-h"]).Help);
        Assert.True(ArgParser.Parse(["help"]).Help);
    }

    [Fact]
    public void UnknownCommandIsCarriedThroughForTheDispatcherToReject()
    {
        var parsed = ArgParser.Parse(["frobnicate"]);
        Assert.Equal("frobnicate", parsed.Command);
        Assert.False(parsed.Help);
    }

    [Theory]
    [InlineData(SwitchOutcome.Applied, ExitCode.Ok)]
    [InlineData(SwitchOutcome.AlreadyCorrect, ExitCode.Ok)]
    [InlineData(SwitchOutcome.Recovered, ExitCode.Ok)]
    [InlineData(SwitchOutcome.Absent, ExitCode.Ok)]            // not a failure
    [InlineData(SwitchOutcome.NoSourceOnTarget, ExitCode.Ok)]   // not a failure
    [InlineData(SwitchOutcome.Failed, ExitCode.Partial)]
    public void MapsOutcomesToExitCodes(SwitchOutcome outcome, ExitCode expected)
    {
        var report = new SwitchReport([new MonitorResult("TopLeft", VcpCode.InputSelect, 18, outcome, null, null)]);
        Assert.Equal(expected, Reporter.ExitCodeFor(report));
    }

    [Fact]
    public void OneFailureAmongSuccessesStillReportsPartial()
    {
        var report = new SwitchReport([
            new MonitorResult("TopLeft", VcpCode.InputSelect, 18, SwitchOutcome.Applied, 18, null),
            new MonitorResult("Main", VcpCode.InputSelect, 17, SwitchOutcome.Failed, 15, null)
        ]);
        Assert.Equal(ExitCode.Partial, Reporter.ExitCodeFor(report));
    }

    [Fact]
    public void RecognisesExplicitVerifyAnywhereInTheArguments()
    {
        Assert.True(ArgParser.Parse(["profile", "Work", "--verify"]).Verify);
        Assert.True(ArgParser.Parse(["--verify", "profile", "Work"]).Verify);
        Assert.False(ArgParser.Parse(["profile", "Work"]).Verify);
    }

    [Fact]
    public void ExplicitVerifyIsNotTreatedAsAnOperand()
    {
        var parsed = ArgParser.Parse(["switch", "Work", "--verify"]);
        Assert.Equal(["Work"], parsed.Operands);
    }

    [Fact]
    public void VerificationIsOnUnlessNoVerifyIsGiven()
    {
        Assert.True(ArgParser.Parse(["switch", "Work"]).ShouldVerify);
        Assert.True(ArgParser.Parse(["switch", "Work", "--verify"]).ShouldVerify);
        Assert.False(ArgParser.Parse(["switch", "Work", "--no-verify"]).ShouldVerify);
    }

    [Fact]
    public void RecognisesIncludeInputAnywhereWithoutTreatingItAsAnOperand()
    {
        var parsed = ArgParser.Parse(["settings", "import", "TopLeft", "snapshot.json", "--include-input"]);

        Assert.True(parsed.IncludeInput);
        Assert.Equal(["import", "TopLeft", "snapshot.json"], parsed.Operands);
    }

    [Theory]
    [InlineData(new[] { "identify", "TopLeft" }, null, new[] { "TopLeft" })]
    [InlineData(new[] { "identify", "TopLeft", "--seconds", "7" }, 7, new[] { "TopLeft" })]
    [InlineData(new[] { "identify", "--seconds", "7", "TopLeft" }, 7, new[] { "TopLeft" })]
    [InlineData(new[] { "identify", "--all", "--seconds", "30" }, 30, new string[0])]
    public void ParsesSecondsWithoutChangingOperandOrder(string[] args, int? seconds, string[] operands)
    {
        var parsed = ArgParser.Parse(args);

        Assert.Equal(seconds, parsed.Seconds);
        Assert.Equal(operands, parsed.Operands);
    }

    [Theory]
    [InlineData("identify", "TopLeft", "--seconds")]
    [InlineData("identify", "TopLeft", "--seconds", "abc")]
    [InlineData("identify", "TopLeft", "--seconds", "0x1")]
    [InlineData("identify", "TopLeft", "--seconds", "1", "--seconds", "2")]
    public void RejectsMissingMalformedAndDuplicateSeconds(params string[] args)
    {
        Assert.Throws<FormatException>(() => ArgParser.Parse(args));
    }

    [Fact]
    public void RejectsSecondsOutsideIdentifyBeforeDispatch()
    {
        var exit = Program.Run(
            ["status", "--seconds", "3"],
            _ => throw new InvalidOperationException("Seconds must be command-specific."));

        Assert.Equal((int)ExitCode.ConfigError, exit);
    }

    [Fact]
    public void ReportsMalformedSecondsAsACommandErrorBeforeDispatch()
    {
        var exit = Program.Run(
            ["identify", "TopLeft", "--seconds", "not-a-number"],
            _ => throw new InvalidOperationException("Malformed options must not reach dispatch."));

        Assert.Equal((int)ExitCode.ConfigError, exit);
    }

    [Theory]
    [MemberData(nameof(CommandGrammar))]
    public void PreservesThePhaseOneAndPhaseTwoCommandGrammar(
        string[] args,
        string? command,
        string[] operands,
        bool verify,
        bool noVerify,
        bool json,
        bool all,
        bool includeInput,
        int? seconds)
    {
        var parsed = ArgParser.Parse(args);

        Assert.Equal(command, parsed.Command);
        Assert.Equal(operands, parsed.Operands);
        Assert.Equal(verify, parsed.Verify);
        Assert.Equal(noVerify, parsed.NoVerify);
        Assert.Equal(json, parsed.Json);
        Assert.Equal(all, parsed.All);
        Assert.Equal(includeInput, parsed.IncludeInput);
        Assert.Equal(seconds, parsed.Seconds);
    }

    public static TheoryData<string[], string?, string[], bool, bool, bool, bool, bool, int?> CommandGrammar => new()
    {
        { [], null, [], false, false, false, false, false, null },
        { ["switch", "Work", "--verify"], "switch", ["Work"], true, false, false, false, false, null },
        { ["profile", "Work", "--no-verify"], "profile", ["Work"], false, true, false, false, false, null },
        { ["profiles", "--json"], "profiles", [], false, false, true, false, false, null },
        { ["toggle", "Home", "Work", "--verify"], "toggle", ["Home", "Work"], true, false, false, false, false, null },
        { ["status", "--json"], "status", [], false, false, true, false, false, null },
        { ["reconcile", "Work", "--no-verify"], "reconcile", ["Work"], false, true, false, false, false, null },
        { ["list", "--json"], "list", [], false, false, true, false, false, null },
        { ["doctor", "--json"], "doctor", [], false, false, true, false, false, null },
        { ["setup"], "setup", [], false, false, false, false, false, null },
        { ["selftest"], "selftest", [], false, false, false, false, false, null },
        { ["get", "Main", "10", "--json"], "get", ["Main", "10"], false, false, true, false, false, null },
        { ["set", "Main", "10", "50", "--no-verify"], "set", ["Main", "10", "50"], false, true, false, false, false, null },
        { ["settings", "inspect", "--all", "--json"], "settings", ["inspect"], false, false, true, true, false, null },
        { ["settings", "adjust", "Main", "brightness", "1", "--verify"], "settings", ["adjust", "Main", "brightness", "1"], true, false, false, false, false, null },
        { ["settings", "cycle", "--all", "brightness", "25", "50", "--no-verify"], "settings", ["cycle", "brightness", "25", "50"], false, true, false, true, false, null },
        { ["settings", "profiles", "--json"], "settings", ["profiles"], false, false, true, false, false, null },
        { ["settings", "capture", "Desk", "--all", "brightness"], "settings", ["capture", "Desk", "brightness"], false, false, false, true, false, null },
        { ["settings", "apply", "Desk", "Main", "--verify"], "settings", ["apply", "Desk", "Main"], true, false, false, false, false, null },
        { ["settings", "delete", "Desk"], "settings", ["delete", "Desk"], false, false, false, false, false, null },
        { ["settings", "export", "--all", "snapshot.json"], "settings", ["export", "snapshot.json"], false, false, false, true, false, null },
        { ["settings", "diff", "Main", "snapshot.json"], "settings", ["diff", "Main", "snapshot.json"], false, false, false, false, false, null },
        { ["settings", "import", "Main", "snapshot.json", "--include-input"], "settings", ["import", "Main", "snapshot.json"], false, false, false, false, true, null },
        { ["power", "on", "--all", "--verify"], "power", ["on"], true, false, false, true, false, null },
        { ["power", "off", "Main"], "power", ["off", "Main"], false, false, false, false, false, null },
        { ["power", "toggle", "Main", "--no-verify"], "power", ["toggle", "Main"], false, true, false, false, false, null },
        { ["identify", "--all", "--seconds", "30", "--json"], "identify", [], false, false, true, true, false, 30 }
    };

    [Theory]
    [MemberData(nameof(CommandsThatCannotUseAll))]
    public void RejectsAllOutsideExplicitPhaseTwoTargetingBeforeDispatch(string[] args)
    {
        var dispatched = false;

        var exit = Program.Run(args, _ =>
        {
            dispatched = true;
            return ExitCode.Ok;
        });

        Assert.Equal((int)ExitCode.ConfigError, exit);
        Assert.False(dispatched);
    }

    public static TheoryData<string[]> CommandsThatCannotUseAll => new()
    {
        { ["--all"] },
        { ["switch", "Work", "--all"] },
        { ["profile", "Work", "--all"] },
        { ["profiles", "--all"] },
        { ["toggle", "Home", "Work", "--all"] },
        { ["status", "--all"] },
        { ["reconcile", "Work", "--all"] },
        { ["list", "--all"] },
        { ["doctor", "--all"] },
        { ["setup", "--all"] },
        { ["selftest", "--all"] },
        { ["get", "Main", "10", "--all"] },
        { ["set", "Main", "10", "50", "--all"] }
    };

    [Theory]
    [MemberData(nameof(CommandsThatCannotIncludeInput))]
    public void RejectsInputRestorationOutsideSnapshotImportBeforeDispatch(string[] args)
    {
        var dispatched = false;

        var exit = Program.Run(args, _ =>
        {
            dispatched = true;
            return ExitCode.Ok;
        });

        Assert.Equal((int)ExitCode.ConfigError, exit);
        Assert.False(dispatched);
    }

    public static TheoryData<string[]> CommandsThatCannotIncludeInput => new()
    {
        { ["--include-input"] },
        { ["switch", "Work", "--include-input"] },
        { ["profile", "Work", "--include-input"] },
        { ["profiles", "--include-input"] },
        { ["toggle", "Home", "Work", "--include-input"] },
        { ["status", "--include-input"] },
        { ["reconcile", "Work", "--include-input"] },
        { ["list", "--include-input"] },
        { ["doctor", "--include-input"] },
        { ["setup", "--include-input"] },
        { ["selftest", "--include-input"] },
        { ["get", "Main", "10", "--include-input"] },
        { ["set", "Main", "10", "50", "--include-input"] },
        { ["power", "on", "Main", "--include-input"] },
        { ["identify", "Main", "--include-input"] }
    };

    [Theory]
    [MemberData(nameof(AllTargetCommands))]
    public void AllowsAnExplicitAllTargetForEverySupportedPhaseTwoOperation(
        GrammarCommand command,
        string[] operands)
    {
        AssertRequestsContext(command, Args(command, operands, all: true));
    }

    public static TheoryData<GrammarCommand, string[]> AllTargetCommands => new()
    {
        { GrammarCommand.Settings, ["inspect"] },
        { GrammarCommand.Settings, ["adjust", "brightness", "1"] },
        { GrammarCommand.Settings, ["cycle", "brightness", "25", "50"] },
        { GrammarCommand.Settings, ["capture", "Desk", "brightness"] },
        { GrammarCommand.Settings, ["apply", "Desk"] },
        { GrammarCommand.Settings, ["export", "snapshot.json"] },
        { GrammarCommand.Settings, ["diff", "snapshot.json"] },
        { GrammarCommand.Settings, ["import", "snapshot.json"] },
        { GrammarCommand.Power, ["on"] },
        { GrammarCommand.Power, ["off"] },
        { GrammarCommand.Power, ["toggle"] },
        { GrammarCommand.Identify, [] }
    };

    [Theory]
    [InlineData("profiles")]
    [InlineData("delete", "Desk")]
    public void RejectsAllForNonTargetedSettingsOperations(params string[] operands)
    {
        AssertRejectedBeforeContext(
            GrammarCommand.Settings,
            Args(GrammarCommand.Settings, operands, all: true));
    }

    [Theory]
    [MemberData(nameof(SettingsOperationsWithoutInputRestore))]
    public void RejectsInputRestoreForEverySettingsOperationOtherThanImport(string[] operands)
    {
        AssertRejectedBeforeContext(
            GrammarCommand.Settings,
            Args(GrammarCommand.Settings, operands, includeInput: true));
    }

    public static TheoryData<string[]> SettingsOperationsWithoutInputRestore => new()
    {
        { ["inspect", "Main"] },
        { ["adjust", "Main", "brightness", "1"] },
        { ["cycle", "Main", "brightness", "25", "50"] },
        { ["profiles"] },
        { ["capture", "Desk", "Main", "brightness"] },
        { ["apply", "Desk", "Main"] },
        { ["delete", "Desk"] },
        { ["export", "Main", "snapshot.json"] },
        { ["diff", "Main", "snapshot.json"] }
    };

    [Fact]
    public void AllowsInputRestoreOnlyForSettingsImport()
    {
        AssertRequestsContext(
            GrammarCommand.Settings,
            Args(GrammarCommand.Settings, ["import", "Main", "snapshot.json"], includeInput: true));
    }

    [Theory]
    [MemberData(nameof(InvalidOperandCounts))]
    public void RejectsTooFewAndTooManyCommandOperandsBeforeContext(
        GrammarCommand command,
        string[] operands,
        bool all)
    {
        AssertRejectedBeforeContext(command, Args(command, operands, all: all));
    }

    public static TheoryData<GrammarCommand, string[], bool> InvalidOperandCounts => new()
    {
        { GrammarCommand.Settings, ["inspect"], false },
        { GrammarCommand.Settings, ["inspect", "Main", "extra"], false },
        { GrammarCommand.Settings, ["adjust", "Main", "brightness"], false },
        { GrammarCommand.Settings, ["adjust", "Main", "brightness", "1", "extra"], false },
        { GrammarCommand.Settings, ["cycle", "Main", "brightness", "25"], false },
        { GrammarCommand.Settings, ["profiles", "extra"], false },
        { GrammarCommand.Settings, ["capture", "Desk", "Main"], false },
        { GrammarCommand.Settings, ["apply", "Desk"], false },
        { GrammarCommand.Settings, ["apply", "Desk", "Main", "extra"], false },
        { GrammarCommand.Settings, ["delete"], false },
        { GrammarCommand.Settings, ["delete", "Desk", "extra"], false },
        { GrammarCommand.Settings, ["export", "Main"], false },
        { GrammarCommand.Settings, ["export", "Main", "snapshot.json", "extra"], false },
        { GrammarCommand.Settings, ["diff", "Main"], false },
        { GrammarCommand.Settings, ["diff", "Main", "snapshot.json", "extra"], false },
        { GrammarCommand.Settings, ["import", "Main"], false },
        { GrammarCommand.Settings, ["import", "Main", "snapshot.json", "extra"], false },
        { GrammarCommand.Power, [], false },
        { GrammarCommand.Power, ["on"], false },
        { GrammarCommand.Power, ["off", "Main", "extra"], false },
        { GrammarCommand.Identify, [], false },
        { GrammarCommand.Identify, ["Main", "extra"], false },
        { GrammarCommand.Identify, ["Main"], true }
    };

    [Theory]
    [MemberData(nameof(ForbiddenVerificationFlags))]
    public void RejectsVerificationFlagsWhereTheCommandCannotVerify(
        GrammarCommand command,
        string[] operands,
        bool verify,
        bool noVerify)
    {
        AssertRejectedBeforeContext(command, Args(command, operands, verify: verify, noVerify: noVerify));
    }

    public static TheoryData<GrammarCommand, string[], bool, bool> ForbiddenVerificationFlags => new()
    {
        { GrammarCommand.Settings, ["inspect", "Main"], true, false },
        { GrammarCommand.Settings, ["profiles"], false, true },
        { GrammarCommand.Settings, ["capture", "Desk", "Main", "brightness"], true, false },
        { GrammarCommand.Settings, ["delete", "Desk"], false, true },
        { GrammarCommand.Settings, ["export", "Main", "snapshot.json"], true, false },
        { GrammarCommand.Settings, ["diff", "Main", "snapshot.json"], false, true },
        { GrammarCommand.Power, ["off", "Main"], true, false },
        { GrammarCommand.Identify, ["Main"], false, true }
    };

    [Theory]
    [MemberData(nameof(VerificationCommands))]
    public void AllowsVerificationFlagsForCommandsThatCanVerify(GrammarCommand command, string[] operands)
    {
        AssertRequestsContext(command, Args(command, operands, verify: true));
        AssertRequestsContext(command, Args(command, operands, noVerify: true));
    }

    public static TheoryData<GrammarCommand, string[]> VerificationCommands => new()
    {
        { GrammarCommand.Settings, ["adjust", "Main", "brightness", "1"] },
        { GrammarCommand.Settings, ["cycle", "Main", "brightness", "25", "50"] },
        { GrammarCommand.Settings, ["apply", "Desk", "Main"] },
        { GrammarCommand.Settings, ["import", "Main", "snapshot.json"] },
        { GrammarCommand.Power, ["on", "Main"] },
        { GrammarCommand.Power, ["toggle", "Main"] }
    };

    [Theory]
    [MemberData(nameof(CommandsWithMutuallyExclusiveVerification))]
    public void RejectsMutuallyExclusiveVerificationFlagsBeforeDispatch(string[] args)
    {
        var dispatched = false;

        var exit = Program.Run(args, _ =>
        {
            dispatched = true;
            return ExitCode.Ok;
        });

        Assert.Equal((int)ExitCode.ConfigError, exit);
        Assert.False(dispatched);
    }

    public static TheoryData<string[]> CommandsWithMutuallyExclusiveVerification => new()
    {
        { ["switch", "Work", "--verify", "--no-verify"] },
        { ["settings", "adjust", "Main", "brightness", "1", "--verify", "--no-verify"] },
        { ["power", "on", "Main", "--verify", "--no-verify"] },
        { ["identify", "Main", "--verify", "--no-verify"] }
    };

    private static ParsedArgs Args(
        GrammarCommand command,
        string[] operands,
        bool all = false,
        bool verify = false,
        bool noVerify = false,
        bool includeInput = false) =>
        new(command.ToString().ToLowerInvariant(), operands, noVerify, Json: false, Help: false, verify, all,
            includeInput);

    private static void AssertRequestsContext(GrammarCommand command, ParsedArgs args)
    {
        var requested = false;
        try
        {
            RunCommandValidation(command, args, () =>
            {
                requested = true;
                throw new ContextRequestedException();
            });
        }
        catch (ContextRequestedException)
        {
        }

        Assert.True(requested);
    }

    private static void AssertRejectedBeforeContext(GrammarCommand command, ParsedArgs args)
    {
        var exit = RunCommandValidation(
            command,
            args,
            () => throw new InvalidOperationException("Validation must precede context creation."));

        Assert.Equal((int)ExitCode.ConfigError, exit);
    }

    private static int RunCommandValidation(
        GrammarCommand command,
        ParsedArgs args,
        Func<CommandContext> createContext) => command switch
    {
        GrammarCommand.Settings => SettingsCommand.Run(args, TextWriter.Null, TextWriter.Null, createContext),
        GrammarCommand.Power => PowerCommand.Run(args, TextWriter.Null, TextWriter.Null, createContext),
        GrammarCommand.Identify => IdentifyCommand.Run(
            args,
            TextWriter.Null,
            TextWriter.Null,
            createContext,
            _ => throw new InvalidOperationException("A valid request should first create context."),
            new NoOpDelay(),
            CancellationToken.None),
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };

    public enum GrammarCommand { Settings, Power, Identify }

    private sealed class ContextRequestedException : Exception;

    private sealed class NoOpDelay : IIdentificationDelay
    {
        public void Wait(TimeSpan duration, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A valid request should first create context.");
    }

    [Theory]
    [MemberData(nameof(InvalidPhaseOneOperandCounts))]
    public void PhaseOneCommandsRejectInvalidOperandCountsBeforeTheirOperationalPath(
        PhaseOneCommand command,
        string[] operands)
    {
        var exit = RunPhaseOne(command, PhaseOneArgs(command, operands));

        Assert.Equal((int)ExitCode.ConfigError, exit);
    }

    public static TheoryData<PhaseOneCommand, string[]> InvalidPhaseOneOperandCounts => new()
    {
        { PhaseOneCommand.Cycle, ["Work"] },
        { PhaseOneCommand.Switch, [] },
        { PhaseOneCommand.Switch, ["Home", "Work"] },
        { PhaseOneCommand.Profile, [] },
        { PhaseOneCommand.Profile, ["Home", "Work"] },
        { PhaseOneCommand.Profiles, ["extra"] },
        { PhaseOneCommand.Toggle, ["Home"] },
        { PhaseOneCommand.Toggle, ["Home", "Work", "extra"] },
        { PhaseOneCommand.Status, ["extra"] },
        { PhaseOneCommand.Reconcile, ["Home", "Work"] },
        { PhaseOneCommand.List, ["extra"] },
        { PhaseOneCommand.Doctor, ["extra"] },
        { PhaseOneCommand.Setup, ["extra"] },
        { PhaseOneCommand.SelfTest, ["extra"] },
        { PhaseOneCommand.Get, ["TopLeft"] },
        { PhaseOneCommand.Get, ["TopLeft", "10", "extra"] },
        { PhaseOneCommand.Set, ["TopLeft", "10"] },
        { PhaseOneCommand.Set, ["TopLeft", "10", "50", "extra"] }
    };

    [Theory]
    [MemberData(nameof(ReadOnlyPhaseOneCommands))]
    public void RejectsVerificationFlagsForPhaseOneCommandsThatDoNotPerformAConfigurableWrite(string[] args)
    {
        var dispatched = false;

        var exit = Program.Run(args, _ =>
        {
            dispatched = true;
            return ExitCode.Ok;
        });

        Assert.Equal((int)ExitCode.ConfigError, exit);
        Assert.False(dispatched);
    }

    public static TheoryData<string[]> ReadOnlyPhaseOneCommands => new()
    {
        { ["profiles", "--verify"] },
        { ["status", "--no-verify"] },
        { ["list", "--verify"] },
        { ["doctor", "--no-verify"] },
        { ["setup", "--verify"] },
        { ["selftest", "--no-verify"] },
        { ["get", "TopLeft", "10", "--verify"] }
    };

    [Theory]
    [MemberData(nameof(VerifiablePhaseOneCommands))]
    public void AllowsVerificationFlagsForPhaseOneWriteCommands(string[] args)
    {
        var dispatched = false;

        var exit = Program.Run(args, _ =>
        {
            dispatched = true;
            return ExitCode.Ok;
        });

        Assert.Equal((int)ExitCode.Ok, exit);
        Assert.True(dispatched);
    }

    public static TheoryData<string[]> VerifiablePhaseOneCommands => new()
    {
        { ["--verify"] },
        { ["switch", "Work", "--no-verify"] },
        { ["profile", "Work", "--verify"] },
        { ["toggle", "Home", "Work", "--no-verify"] },
        { ["reconcile", "Work", "--verify"] },
        { ["set", "TopLeft", "10", "50", "--no-verify"] }
    };

    private static int RunPhaseOne(PhaseOneCommand command, ParsedArgs args) => command switch
    {
        PhaseOneCommand.Cycle => (int)CycleCommand.Run(args, ThrowContext),
        PhaseOneCommand.Switch => (int)SwitchCommand.Run(args, ThrowContext),
        PhaseOneCommand.Profile => (int)ProfileCommand.Run(args, ThrowContext),
        PhaseOneCommand.Profiles => (int)ProfilesCommand.Run(args, ThrowContext),
        PhaseOneCommand.Toggle => (int)ToggleCommand.Run(args, ThrowContext),
        PhaseOneCommand.Status => (int)StatusCommand.Run(args, ThrowContext),
        PhaseOneCommand.Reconcile => (int)ReconcileCommand.Run(args, ThrowContext),
        PhaseOneCommand.List => (int)ListCommand.Run(args, HealthyContext()),
        PhaseOneCommand.Doctor => (int)DoctorCommand.Run(args, HealthyContext()),
        PhaseOneCommand.Setup => (int)SetupCommand.Run(args),
        PhaseOneCommand.SelfTest => (int)SelfTestCommand.Run(args, ThrowContext),
        PhaseOneCommand.Get => (int)RawCommand.RunGet(args, HealthyContext()),
        PhaseOneCommand.Set => (int)RawCommand.RunSet(args, HealthyContext()),
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };

    private static ParsedArgs PhaseOneArgs(PhaseOneCommand command, string[] operands) =>
        new(command is PhaseOneCommand.Cycle ? null : command.ToString().ToLowerInvariant(), operands,
            NoVerify: false, Json: false, Help: false);

    private static CommandContext ThrowContext() =>
        throw new InvalidOperationException("Operand validation must precede context creation.");

    private static CommandContext HealthyContext() => new(
        new DdcMuxConfig
        {
            Sources = ["Home", "Work"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                    Inputs = [new InputMapping { Value = 17, Label = "Home" }, new InputMapping { Value = 18, Label = "Work" }]
                },
                new MonitorConfig
                {
                    Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264,
                    Inputs = [new InputMapping { Value = 15, Label = "Home" }, new InputMapping { Value = 18, Label = "Work" }]
                },
                new MonitorConfig
                {
                    Alias = "Main", EdidSerial = "DEMO000001", Model = "Odyssey G95NC", Uid = 256,
                    Inputs = [new InputMapping { Value = 15, Label = "Home" }, new InputMapping { Value = 17, Label = "Work" }]
                }
            ]
        },
        Path.Combine(Path.GetTempPath(), "ddcmux-grammar-" + Guid.NewGuid().ToString("N") + ".json"),
        FakeHardware.ThreeMonitorRig());

    public enum PhaseOneCommand
    {
        Cycle, Switch, Profile, Profiles, Toggle, Status, Reconcile, List, Doctor, Setup, SelfTest, Get, Set
    }
}
