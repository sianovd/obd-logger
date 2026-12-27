using System.Globalization;
using System.Text;

namespace ObdLogger;

/// <summary>One row per value. A missing value stays empty and carries its status, never a zero.</summary>
public sealed class CsvLog : IDisposable
{
    public const string Header = "session_id,utc,elapsed_ms,request_id,pid,name,value,unit,status,raw";
    static readonly TimeSpan MaxUnsaved = TimeSpan.FromMilliseconds(500);

    readonly StreamWriter writer;
    readonly string session;
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    TimeSpan saved;

    public CsvLog(Stream stream, string session)
    {
        this.session = session;
        writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" };
        writer.WriteLine(Header);
        writer.Flush();
    }

    public TimeSpan Elapsed => clock.Elapsed;

    public void Write(TimeSpan at, int request, string id, string name, double? value, string unit, string status, string raw)
    {
        var number = value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
        var utc = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        var safeRaw = raw.Replace('"', '\'').Replace(',', ';');
        writer.WriteLine($"{session},{utc},{(long)at.TotalMilliseconds},{request},{id},{name},{number},{unit},{status},{safeRaw}");
        if (clock.Elapsed - saved >= MaxUnsaved) Flush();
    }

    public void Flush()
    {
        writer.Flush();
        saved = clock.Elapsed;
    }

    public void Dispose() => writer.Dispose();
}
