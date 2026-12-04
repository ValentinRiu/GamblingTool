using GamblingTool.Core.Logging;

namespace GamblingTool.Tests.Support;

/// <summary>A log kept in memory, to look at what was written.</summary>
internal sealed class MemoryLog : IAppLog
{
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get
        {
            lock (_entries)
            {
                return _entries.ToList();
            }
        }
    }

    public string Text => string.Join("\n", Entries.Select(e => $"{e.Level} {e.Message}"));

    public void Write(LogLevel level, string message)
    {
        lock (_entries)
        {
            _entries.Add((level, message));
        }
    }
}
