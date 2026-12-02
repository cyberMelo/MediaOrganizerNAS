using System.IO;
using System.Timers;
using Timer = System.Timers.Timer;

namespace MediaOrganizerNAS.Services;

/// <summary>
/// Osserva le cartelle sorgenti e attiva l'elaborazione dopo un periodo di quiete (debounce),
/// evitando di leggere file ancora in copia dai telefoni.
/// </summary>
public sealed class FolderWatcherCoordinator : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer _debounceTimer;
    private readonly object _sync = new();
    private bool _disposed;

    public event Func<Task>? FilesSettled;
    public event Action<string>? WatcherError;

    public FolderWatcherCoordinator()
    {
        _debounceTimer = new Timer
        {
            AutoReset = false,
            Enabled = false
        };
        _debounceTimer.Elapsed += OnDebounceElapsed;
    }

    public void Configure(IEnumerable<string> directories, bool includeSubdirectories, int debounceSeconds, bool enabled)
    {
        lock (_sync)
        {
            StopWatchersUnsafe();

            if (!enabled)
            {
                return;
            }

            _debounceTimer.Interval = Math.Max(2, debounceSeconds) * 1000d;

            foreach (string dir in directories)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                {
                    WatcherError?.Invoke($"Monitoraggio saltato (cartella assente): {dir}");
                    continue;
                }

                var watcher = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = includeSubdirectories,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                    EnableRaisingEvents = true
                };

                watcher.Created += OnFileChanged;
                watcher.Changed += OnFileChanged;
                watcher.Renamed += OnFileChanged;
                watcher.Error += (_, e) => WatcherError?.Invoke(e.GetException().Message);

                _watchers.Add(watcher);
            }
        }
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        string ext = Path.GetExtension(e.FullPath);
        if (ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _debounceTimer.Stop();
            _debounceTimer.Start();
        }
    }

    private async void OnDebounceElapsed(object? sender, ElapsedEventArgs e)
    {
        if (_disposed || FilesSettled is null)
        {
            return;
        }

        try
        {
            await FilesSettled.Invoke();
        }
        catch (Exception ex)
        {
            WatcherError?.Invoke(ex.Message);
        }
    }

    private void StopWatchersUnsafe()
    {
        _debounceTimer.Stop();
        foreach (FileSystemWatcher watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }
        _watchers.Clear();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopWatchersUnsafe();
            _debounceTimer.Dispose();
        }
    }
}
