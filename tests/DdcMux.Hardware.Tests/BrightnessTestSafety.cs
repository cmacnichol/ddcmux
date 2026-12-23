using System.Runtime.ExceptionServices;

namespace DdcMux.Hardware.Tests;

internal static class BrightnessTestSafety
{
    private const int RestoreAttempts = 3;

    public static uint SelectTarget(uint current, uint maximum)
        => current >= 20 ? current - 10 : Math.Min(current + 10, maximum);

    public static void Run(
        uint original,
        Action exercise,
        Func<bool> tryRestore,
        Func<(bool Ok, uint Current)> tryRead)
    {
        ExceptionDispatchInfo? exerciseFailure = null;
        try
        {
            exercise();
        }
        catch (Exception exception)
        {
            exerciseFailure = ExceptionDispatchInfo.Capture(exception);
        }
        finally
        {
            var restored = false;
            Exception? restorationFailure = null;
            for (var attempt = 0; attempt < RestoreAttempts && !restored; attempt++)
            {
                if (attempt > 0) Thread.Sleep(20);
                try
                {
                    if (!tryRestore()) continue;

                    var readBack = tryRead();
                    restored = readBack.Ok && readBack.Current == original;
                }
                catch (Exception exception)
                {
                    restorationFailure = exception;
                }
            }

            if (exerciseFailure is null && !restored)
                throw new InvalidOperationException(
                    $"Failed to restore brightness to {original}.",
                    restorationFailure);

            if (exerciseFailure is not null && !restored)
                exerciseFailure.SourceException.Data["BrightnessRestorationFailure"] =
                    restorationFailure ?? new InvalidOperationException(
                        $"Failed to restore brightness to {original}.");
        }

        exerciseFailure?.Throw();
    }
}
