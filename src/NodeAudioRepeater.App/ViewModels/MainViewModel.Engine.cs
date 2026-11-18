using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using NodeAudioRepeater.Core.Graph;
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
        UpdateDeviceCollectionDifferential(AvailableCaptureDevices, _audioService.GetCaptureDevices());
        UpdateDeviceCollectionDifferential(AvailableRenderDevices, _audioService.GetRenderDevices());

        bool anyFormatChanged = false;
        foreach (var node in Nodes)
        {
            int prevRate = node.SampleRate;
            int prevBits = node.BitDepth;
            int prevCh = node.Channels;

            node.SyncAvailableDevices(AvailableCaptureDevices, AvailableRenderDevices);

            if (node.IsDeviceNode &&
                (node.SampleRate != prevRate || node.BitDepth != prevBits || node.Channels != prevCh))
            {
                PushNodeViewModelToStore(node, notify: false);
                anyFormatChanged = true;
            }
        }

        if (anyFormatChanged)
        {
            _stateStore.RecalculateGraphState();
            SyncProjectionsFromStore();
            ApplyGraphToEngine();
        }
    }

    private static void UpdateDeviceCollectionDifferential(
        ObservableCollection<AudioDeviceInfo> target,
        IReadOnlyList<AudioDeviceInfo> source)
    {
        var sourceIds = new HashSet<string>(source.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!sourceIds.Contains(target[i].Id))
            {
                target.RemoveAt(i);
            }
        }

        for (int i = 0; i < source.Count; i++)
        {
            var dev = source[i];
            int idx = -1;
            for (int j = 0; j < target.Count; j++)
            {
                if (string.Equals(target[j].Id, dev.Id, StringComparison.OrdinalIgnoreCase))
                {
                    idx = j;
                    break;
                }
            }

            if (idx < 0)
            {
                if (i <= target.Count)
                    target.Insert(i, dev);
                else
                    target.Add(dev);
            }
            else if (!Equals(target[idx], dev))
            {
                target[idx] = dev;
            }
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

    private void SyncGainAndMuteToEngine()
    {
        var activePlan = _audioService.Engine.ActivePlan;
        if (activePlan == null) return;

        foreach (var node in _stateStore.Graph.Nodes)
        {
            activePlan.TrySetVolume(node.Id, node.Volume);
            activePlan.TrySetMute(node.Id, node.IsMuted);
            if (node is AudioMixerNode mixer)
            {
                activePlan.TrySetKeepAlive(mixer.Id, mixer.EnableKeepAlive);
            }
        }

        foreach (var link in _stateStore.Graph.Links)
        {
            activePlan.TrySetVolume(link.Id, link.Volume);
            activePlan.TrySetMute(link.Id, link.IsMuted);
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
            if (!_isInBackgroundTrayMode)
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
            }
            return;
        }

        var stats = _audioService.GetStats();
        Underruns = stats.Underruns;
        Overruns = stats.Overruns;
        SampleRate = stats.SampleRate;

        foreach (var n in Nodes)
        {
            var (nodeUnderruns, nodeOverruns) = _audioService.GetNodeXrunCounts(n.Id);
            n.UpdateXrunState(nodeUnderruns, nodeOverruns, now);

            string? err = _audioService.GetNodeError(n.Id);
            if (!string.IsNullOrWhiteSpace(err))
            {
                n.SetError(err);
            }
            else if (n.HasError)
            {
                n.ClearError();
            }

            float enginePeak = _audioService.GetPeakLevel(n.Id);
            if (_isInBackgroundTrayMode)
            {
                if (enginePeak >= 1.0f)
                {
                    n.UpdatePeakLevel(enginePeak, now);
                }
            }
            else
            {
                float smoothedPeak;
                if (enginePeak >= n.PeakLevel)
                {
                    smoothedPeak = enginePeak;
                }
                else
                {
                    smoothedPeak = n.PeakLevel * 0.88f;
                    if (smoothedPeak < 0.0039f) smoothedPeak = 0f;
                    if (enginePeak > smoothedPeak) smoothedPeak = enginePeak;
                }

                n.UpdatePeakLevel(smoothedPeak, now);
            }
        }
    }

    private void OnMeterTick(object? sender, EventArgs e)
    {
        UpdateNodeTelemetry();
    }
}