namespace PcCompanion.Core.Adb;

public sealed record AdbCommandResult(int ExitCode, string StandardOutput, string StandardError);

public interface IAdbCommandRunner
{
    Task<AdbCommandResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken);
}
