using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VkDriver.App.Services;

/// <summary>
/// Shows an in-button reading progress fill and completes it briefly before hiding.
/// </summary>
public sealed class ReadProgressAnimator : IDisposable
{
    private readonly ProgressBar _bar;
    private readonly DispatcherQueueTimer _timer;
    private double _value;
    private bool _disposed;

    public ReadProgressAnimator(ProgressBar bar)
    {
        _bar = bar;
        _timer = bar.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(45);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) =>
        {
            _value = Math.Min(86, _value + 4);
            _bar.Value = _value;
        };
    }

    public void Start()
    {
        if (_disposed) return;
        _value = 0;
        _bar.Value = 0;
        _bar.Visibility = Visibility.Visible;
        _timer.Start();
    }

    public async Task CompleteAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        _timer.Stop();
        _bar.Value = 100;
        try
        {
            await Task.Delay(160, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _bar.Value = 0;
        _bar.Visibility = Visibility.Collapsed;
    }
}
