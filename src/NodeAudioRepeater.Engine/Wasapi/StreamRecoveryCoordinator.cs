using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using NodeAudioRepeater.Core.Interfaces;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Engine.Wasapi;

public sealed class StreamRestoredEventArgs : EventArgs
{
    public string DeviceId { get; }
    public bool IsCapture { get; }
    public IAudioStreamClient RestoredClient { get; }

    public StreamRestoredEventArgs(string deviceId, bool isCapture, IAudioStreamClient restoredClient)
    {
        DeviceId = deviceId;
        IsCapture = isCapture;
        RestoredClient = restoredClient;
    }
}

public sealed class StreamFaultedEventArgs : EventArgs
{
    public string DeviceId { get; }
    public bool IsCapture { get; }
    public string Reason { get; }

    public StreamFaultedEventArgs(string deviceId, bool isCapture, string reason)
    {
        DeviceId = deviceId;
        IsCapture = isCapture;
        Reason = reason;
    }
}

/// <summary>
/// Coordinates automatic stream reconnection and failover upon device invalidation (hotplug or sleep/wake)
/// utilizing a dual-trigger state machine (reactive hotplug wakeup + exponential backoff retry).
/// </summary>
public sealed class StreamRecoveryCoordinator : IDisposable
{
    private readonly IAudioDeviceEnumerator _deviceEnumerator;
    private readonly Func<AudioDeviceInfo, AudioStreamConfig, IAudioStreamClient> _clientFactory;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, RecoverySession> _activeSessions = new();
    private readonly TimeSpan _initialBackoff = TimeSpan.FromMilliseconds(250);
    private readonly TimeSpan _maxBackoff = TimeSpan.FromMilliseconds(3000);
    private readonly double _backoffMultiplier = 2.0;
    private bool _disposed;

    public event EventHandler<StreamRestoredEventArgs>? StreamRestored;
    public event EventHandler<StreamFaultedEventArgs>? StreamFaulted;

    public StreamRecoveryCoordinator(
        IAudioDeviceEnumerator deviceEnumerator,
        Func<AudioDeviceInfo, AudioStreamConfig, IAudioStreamClient>? clientFactory = null)
    {
        _deviceEnumerator = deviceEnumerator ?? throw new ArgumentNullException(nameof(deviceEnumerator));
        _clientFactory = clientFactory ?? CreateDefaultStreamClient;
        _deviceEnumerator.DeviceStateChanged += OnDeviceStateChanged;
    }

    private IAudioStreamClient CreateDefaultStreamClient(AudioDeviceInfo device, AudioStreamConfig config)
    {
        if (_deviceEnumerator is DeviceEnumerator wasapiEnumerator)
        {
            var mmDevice = wasapiEnumerator.GetMMDevice(device.Id);
            return new WasapiStreamClient(mmDevice, device, config);
        }

        throw new NotSupportedException("Default stream client creation requires a concrete DeviceEnumerator.");
    }

    public void BeginRecovery(IAudioStreamClient failedStream, AudioCallback callback, int maxAttempts = 10)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(failedStream);
        ArgumentNullException.ThrowIfNull(callback);

        string deviceId = failedStream.Device.Id;
        bool isCapture = failedStream.Device.IsCapture;
        AudioStreamConfig config = failedStream.Config;

        var session = new RecoverySession(deviceId, isCapture, config, callback, maxAttempts, _cts.Token);

        // Guard against duplicate concurrent recovery tasks for the same device
        if (!_activeSessions.TryAdd(deviceId, session))
        {
            session.Dispose();
            return;
        }

        Task.Run(() => RunRecoveryLoopAsync(session), _cts.Token);
    }

    private async Task RunRecoveryLoopAsync(RecoverySession session)
    {
        try
        {
            TimeSpan delay = _initialBackoff;

            for (int attempt = 1; attempt <= session.MaxAttempts; attempt++)
            {
                if (session.Cts.Token.IsCancellationRequested) return;

                try
                {
                    bool wokeByHotplug = await session.WaitForDelayOrHotplugAsync(delay).ConfigureAwait(false);
                    if (wokeByHotplug)
                    {
                        // Reset backoff delay when an explicit hotplug event was received
                        delay = _initialBackoff;
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                if (session.Cts.Token.IsCancellationRequested) return;

                var device = _deviceEnumerator.GetDeviceById(session.DeviceId);
                if (device != null)
                {
                    try
                    {
                        var restoredClient = _clientFactory(device, session.Config);
                        restoredClient.Start(session.Callback);

                        StreamRestored?.Invoke(this, new StreamRestoredEventArgs(session.DeviceId, session.IsCapture, restoredClient));
                        return;
                    }
                    catch
                    {
                        // Device still settling in driver stack, continue retry
                    }
                }

                double nextMs = Math.Min(delay.TotalMilliseconds * _backoffMultiplier, _maxBackoff.TotalMilliseconds);
                delay = TimeSpan.FromMilliseconds(nextMs);
            }

            StreamFaulted?.Invoke(this, new StreamFaultedEventArgs(session.DeviceId, session.IsCapture, "Maximum recovery attempts exceeded."));
        }
        finally
        {
            _activeSessions.TryRemove(session.DeviceId, out _);
            session.Dispose();
        }
    }

    private void OnDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e)
    {
        if (e == null || string.IsNullOrEmpty(e.DeviceId))
            return;

        // Reactive hotplug trigger: wake recovery loop immediately when device arrives or transitions to active
        if (e.ChangeType == DeviceStateChangeType.Added || e.ChangeType == DeviceStateChangeType.StateChanged)
        {
            if (_activeSessions.TryGetValue(e.DeviceId, out var session))
            {
                session.TriggerWakeup();
            }
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _deviceEnumerator.DeviceStateChanged -= OnDeviceStateChanged;

            try { _cts.Cancel(); } catch { }

            foreach (var session in _activeSessions.Values)
            {
                session.Dispose();
            }
            _activeSessions.Clear();

            // Note: _cts.Dispose() is omitted here to prevent ObjectDisposedException
            // on in-flight tasks that are concurrently unwinding.
        }
    }

    /// <summary>
    /// Thread-safe per-device recovery session with reactive hotplug event signaling.
    /// </summary>
    private sealed class RecoverySession : IDisposable
    {
        private readonly object _gate = new();
        private TaskCompletionSource<bool> _wakeupTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _hotplugSignaled;
        private bool _disposed;

        public string DeviceId { get; }
        public bool IsCapture { get; }
        public AudioStreamConfig Config { get; }
        public AudioCallback Callback { get; }
        public int MaxAttempts { get; }
        public CancellationTokenSource Cts { get; }

        public RecoverySession(string deviceId, bool isCapture, AudioStreamConfig config, AudioCallback callback, int maxAttempts, CancellationToken parentToken)
        {
            DeviceId = deviceId;
            IsCapture = isCapture;
            Config = config;
            Callback = callback;
            MaxAttempts = maxAttempts;
            Cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
        }

        public void TriggerWakeup()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _hotplugSignaled = true;
                _wakeupTcs.TrySetResult(true);
            }
        }

        public async Task<bool> WaitForDelayOrHotplugAsync(TimeSpan delay)
        {
            TaskCompletionSource<bool> tcs;
            lock (_gate)
            {
                if (_disposed) throw new OperationCanceledException(Cts.Token);
                if (_hotplugSignaled)
                {
                    _hotplugSignaled = false;
                    _wakeupTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return true;
                }
                tcs = _wakeupTcs;
            }

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(Cts.Token);
            var delayTask = Task.Delay(delay, delayCts.Token);

            using var cancelReg = Cts.Token.Register(() => tcs.TrySetCanceled(Cts.Token));

            var completed = await Task.WhenAny(delayTask, tcs.Task).ConfigureAwait(false);
            Cts.Token.ThrowIfCancellationRequested();

            lock (_gate)
            {
                _hotplugSignaled = false;
                if (_wakeupTcs.Task.IsCompleted)
                {
                    _wakeupTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            if (completed == tcs.Task)
            {
                try { delayCts.Cancel(); } catch { }
                return true; // Woken by reactive hotplug notification
            }
            else
            {
                await delayTask.ConfigureAwait(false);
                return false; // Backoff delay elapsed normally
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    try { Cts.Cancel(); } catch { }
                    _wakeupTcs.TrySetCanceled();
                }
            }
        }
    }
}
