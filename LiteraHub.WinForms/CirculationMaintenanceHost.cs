using System.Diagnostics;
using LiteraHub.Core.Interfaces;

namespace LiteraHub.WinForms;

// A desktop-only worker tied to the authenticated staff shell lifetime.
internal sealed class CirculationMaintenanceHost : IDisposable
{
    private readonly Form _shell;
    private readonly ICirculationMaintenanceRepository _repository;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 60_000 };
    private readonly CancellationTokenSource _stop = new();
    private bool _running;
    private bool _disposed;

    public CirculationMaintenanceHost(Form shell, ICirculationMaintenanceRepository repository)
    {
        _shell = shell;
        _repository = repository;
        _shell.Shown += Run;
        _timer.Tick += Run;
    }

    private async void Run(object? sender, EventArgs e)
    {
        if (_disposed || _running) return;
        _running = true;
        _timer.Stop();
        try
        {
            var result = await _repository.RunMaintenanceAsync(cancellationToken: _stop.Token);
            if (result.Expired + result.Allocated + result.RemindersCreated + result.Deferred > 0)
                Trace.WriteLine($"Circulation maintenance: expired={result.Expired}, allocated={result.Allocated}, reminders={result.RemindersCreated}, deferred={result.Deferred}.");
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Do not leak connection strings, SQL text or student data into diagnostics.
            Trace.WriteLine($"Circulation maintenance failed: {ex.GetType().Name}.");
        }
        finally
        {
            _running = false;
            if (_disposed) _stop.Dispose();
            else _timer.Start();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shell.Shown -= Run;
        _timer.Tick -= Run;
        _timer.Stop();
        _timer.Dispose();
        _stop.Cancel();
        if (!_running) _stop.Dispose();
    }
}
