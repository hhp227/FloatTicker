using System.IO;
using Serilog;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;
using StockFloat.Data.Logging;

namespace StockFloat.App.Services;

/// <summary>Serilog file logging with secret redaction (research R8, constitution V).</summary>
public static class LoggingSetup
{
    private const string Template =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    public static string LogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StockFloat", "logs");

    public static Serilog.Core.Logger Create() =>
        new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.File(
                new RedactingFormatter(new MessageTemplateTextFormatter(Template, System.Globalization.CultureInfo.InvariantCulture)),
                Path.Combine(LogDirectory, "stockfloat-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7)
            .CreateLogger();

    /// <summary>Renders with the inner formatter, then masks secrets in the rendered text.</summary>
    private sealed class RedactingFormatter(ITextFormatter inner) : ITextFormatter
    {
        public void Format(LogEvent logEvent, TextWriter output)
        {
            using var buffer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            inner.Format(logEvent, buffer);
            output.Write(SecretRedactor.Redact(buffer.ToString()));
        }
    }
}
