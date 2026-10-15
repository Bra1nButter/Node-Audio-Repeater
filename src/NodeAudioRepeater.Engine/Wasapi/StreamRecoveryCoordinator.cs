using System;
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
/// Coordinates automatic stream reconnection and failover upon device invalidation (hotplug or sleep/wake).
/// </summary>
public sealed class StreamRecoveryCoordinator : IDisposable
{
    private readonly IAudioDeviceEnumerator _deviceEnumerator;
    private readonly Func<AudioDeviceInfo, AudioStreamConfig, IAudioStreamClient> _clientFactory;
    private readonly CancellationTokenSource _cts = new();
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

        Task.Run(async () =>
        {
            TimeSpan delay = _initialBackoff;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (_cts.Token.IsCancellationRequested) return;

                try
                {
                    await Task.Delay(delay, _cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                var device = _deviceEnumerator.GetDeviceById(deviceId);
                if (device != null)
                {
                    try
                    {
                        var restoredClient = _clientFactory(device, config);
                        restoredClient.Start(callback);

                        StreamRestored?.Invoke(this, new StreamRestoredEventArgs(deviceId, isCapture, restoredClient));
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

            StreamFaulted?.Invoke(this, new StreamFaultedEventArgs(deviceId, isCapture, "Maximum recovery attempts exceeded."));
        }, _cts.Token);
    }

    private void OnDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e)
    {
        // Reactive hotplug wakeup can be used to accelerate reconnection
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _cts.Cancel();
            _cts.Dispose();
            _deviceEnumerator.DeviceStateChanged -= OnDeviceStateChanged;
            _disposed = true;
        }
    }
}
