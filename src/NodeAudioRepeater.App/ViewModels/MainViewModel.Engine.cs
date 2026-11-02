using System;
using System.Windows;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class MainViewModel
{
    private void SubscribeToDeviceEvents()
    {
        var enumerator = _audioService.DeviceEnumerator;
        if (enumerator == null) return;

        enumerator.DeviceAdded += OnDeviceHotplugEvent;
        enumerator.DeviceRemoved += OnDeviceHotplugEvent;
        enumerator.DeviceStateChanged += OnDeviceStateChangedEvent;
        enumerator.DefaultDeviceChanged += OnDefaultDeviceChangedEvent;
    }

    private void UnsubscribeFromDeviceEvents()
    {
        var enumerator = _audioService.DeviceEnumerator;
        if (enumerator == null) return;

        enumerator.DeviceAdded -= OnDeviceHotplugEvent;
        enumerator.DeviceRemoved -= OnDeviceHotplugEvent;
        enumerator.DeviceStateChanged -= OnDeviceStateChangedEvent;
        enumerator.DefaultDeviceChanged -= OnDefaultDeviceChangedEvent;
    }

    private void OnDeviceHotplugEvent(object? sender, DeviceHotplugEventArgs e) =>
        DispatchRefreshDevices();

    private void OnDeviceStateChangedEvent(object? sender, DeviceStateChangedEventArgs e) =>
        DispatchRefreshDevices();

    private void OnDefaultDeviceChangedEvent(object? sender, DefaultDeviceChangedEventArgs e) =>
        DispatchRefreshDevices();

    private void DispatchRefreshDevices()
    {
        if (_disposed) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            try
            {
                dispatcher.Invoke(RefreshDevices);
            }
            catch
            {
            }
        }
        else
        {
            RefreshDevices();
        }
    }

    public void RefreshDevices()
    {
        AvailableCaptureDevices.Clear();
        foreach (var dev in _audioService.GetCaptureDevices())
            AvailableCaptureDevices.Add(dev);

        AvailableRenderDevices.Clear();
        foreach (var dev in _audioService.GetRenderDevices())
            AvailableRenderDevices.Add(dev);

        foreach (var node in Nodes)
        {
            node.SyncAvailableDevices(AvailableCaptureDevices, AvailableRenderDevices);
        }
    }

    public void RestartNode(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.ResetDiagnostics();
        _audioService.RestartNode(node.Id);

        string? engineErr = _audioService.GetNodeError(node.Id);
        if (!string.IsNullOrWhiteSpace(engineErr))
        {
            node.SetError(engineErr);
            StatusMessage = $"Ошибка при перезапуске узла '{node.Name}': {engineErr}";
        }
        else
        {
            StatusMessage = $"Узел '{node.Name}' успешно перезапущен.";
        }
    }

    private void ApplyGraphToEngine()
    {
        try
        {
            var graph = BuildCoreGraphModel();
            _audioService.ApplyGraph(graph, _masterBufferFrameSize);
            UpdateLatencyDisplay();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка обновления графа: {ex.Message}";
        }
    }

    private void UpdateLatencyDisplay()
    {
        double latency = _sampleRate > 0 ? ((double)_masterBufferFrameSize / _sampleRate) * 1000.0 : 1.33;
        MeasuredLatencyMs = Math.Round(latency, 2);
        OnPropertyChanged(nameof(LatencyDisplay));
    }

    public void TogglePlayback()
    {
        if (IsRunning) StopEngine();
        else StartEngine();
    }

    public void StartEngine()
    {
        try
        {
            _audioService.ClearAllNodeErrors();
            _audioService.ResetXrunCounters();
            foreach (var n in Nodes)
            {
                n.ResetDiagnostics();
            }

            ApplyGraphToEngine();
            _audioService.Start();
            IsRunning = true;

            foreach (var n in Nodes)
            {
                string? err = _audioService.GetNodeError(n.Id);
                if (!string.IsNullOrWhiteSpace(err))
                {
                    n.SetError(err);
                }
            }

            StatusMessage = $"Повторитель активен. Буфер: {_masterBufferFrameSize} сэмплов (~{_measuredLatencyMs:0.0} мс).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка запуска аудиопотока: {ex.Message}";
            IsRunning = false;
        }
    }

    public void StopEngine()
    {
        try
        {
            _audioService.Stop();
            IsRunning = false;
            _audioService.ClearAllNodeErrors();
            _audioService.ResetXrunCounters();
            foreach (var n in Nodes)
            {
                n.ResetDiagnostics();
            }
            StatusMessage = "Повторитель остановлен.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка остановки: {ex.Message}";
        }
    }

    public void UpdateNodeTelemetry(DateTimeOffset? timestampOverride = null)
    {
        DateTimeOffset now = timestampOverride ?? Clock();

        if (!_isRunning)
        {
            foreach (var n in Nodes)
            {
                if (n.PeakLevel > 0f)
                {
                    n.UpdatePeakLevel(0f, now);
                }
                else if (n.PeakHoldLevel > 0f && n.PeakHoldTimestamp.HasValue &&
                         (now - n.PeakHoldTimestamp.Value).TotalSeconds >= NodeViewModel.PeakHoldDurationSeconds)
                {
                    n.UpdatePeakLevel(0f, now);
                }
            }
            return;
        }

        var stats = _audioService.GetStats();
        Underruns = stats.Underruns;
        Overruns = stats.Overruns;
        SampleRate = stats.SampleRate;

        foreach (var n in Nodes)
        {
            float peak = _audioService.GetPeakLevel(n.Id);
            float smoothedPeak = peak < n.PeakLevel
                ? Math.Max(0f, n.PeakLevel - 0.05f)
                : peak;

            n.UpdatePeakLevel(smoothedPeak, now);

            string? err = _audioService.GetNodeError(n.Id);
            if (!string.IsNullOrWhiteSpace(err))
            {
                n.SetError(err);
            }
            else if (n.HasError)
            {
                n.ClearError();
            }

            var (nodeUnderruns, nodeOverruns) = _audioService.GetNodeXrunCounts(n.Id);
            n.UpdateXrunState(nodeUnderruns, nodeOverruns, now);
        }
    }

    private void OnMeterTick(object? sender, EventArgs e)
    {
        UpdateNodeTelemetry();
    }
}