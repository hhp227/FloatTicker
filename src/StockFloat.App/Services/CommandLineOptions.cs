namespace StockFloat.App.Services;

/// <summary>Command-line flags (contracts/ui-contract.md).</summary>
public sealed record CommandLineOptions(string? Provider, string? MockScenario, bool ResetSettings)
{
    public static CommandLineOptions Parse(IEnumerable<string> args)
    {
        string? provider = null;
        string? scenario = null;
        var reset = false;
        foreach (var raw in args)
        {
            var arg = raw.Trim();
            if (arg.StartsWith("--provider=", StringComparison.OrdinalIgnoreCase))
            {
                provider = arg["--provider=".Length..].Trim().ToLowerInvariant();
            }
            else if (arg.StartsWith("--mock-scenario=", StringComparison.OrdinalIgnoreCase))
            {
                scenario = arg["--mock-scenario=".Length..].Trim();
            }
            else if (string.Equals(arg, "--reset-settings", StringComparison.OrdinalIgnoreCase))
            {
                reset = true;
            }
        }

        return new CommandLineOptions(
            string.IsNullOrEmpty(provider) ? null : provider,
            string.IsNullOrEmpty(scenario) ? null : scenario,
            reset);
    }
}
