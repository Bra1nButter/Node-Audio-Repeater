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
            int prevBuf = node.BufferFrameSize;

            node.SyncAvailableDevices(AvailableCaptureDevices, AvailableRenderDevices);

            if (node.IsDeviceNode)
            {
                if (node.IsEffectiveAutoBuffer && !node.IsAutoBufferAdjusted)
                {
                    int autoBuf = node.ResolveAutoInitialBufferFrames();
                    node.ApplyResolvedBufferFromContext(autoBuf, _isGlobalAutoBuffer);
                }

                if (node.SampleRate != prevRate || node.BitDepth != prevBits || node.Channels != prevCh || node.BufferFrameSize != prevBuf)
                {
                    PushNodeViewModelToStore(node, notify: false);
                    anyFormatChanged = true;
                }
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

        if (node.IsEffectiveAutoBuffer)
        {
            ResetNodeAutoBuffer(node);
            return;
        }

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

    public void ResetNodeAutoBuffer(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.IsDeviceNode) return;

        node.ClearAutoBufferAdjustment();
        _audioService.ResetNodeAutoBufferTuning(node.Id);

        int baseline = ResolveEffectiveNodeBufferFrames(node);
        node.ApplyResolvedBufferFromContext(baseline, _isGlobalAutoBuffer);
        PushNodeViewModelToStore(node, notify: false);

        if (_isRunning)
        {
            _audioService.ReconfigureNodeBuffer(node.Id, baseline);
            _audioService.RestartNode(node.Id);
        }
        else
        {
            ApplyGraphToEngine();
        }

        OnPropertyChanged(nameof(HasAnyAutoAdjustedNode));
        UpdateLatencyDisplay();
        StatusMessage = $"Авто-буфер узла '{node.Name}' сброшен к базовому ({baseline} сэмплов).";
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
            int engineBaseBuffer = GetMasterDisplayBufferFrames();
            _audioService.ApplyGraph(graph, engineBaseBuffer);
            UpdateLatencyDisplay();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Ошибка обновления графа: {ex.Message}";
        }
    }

    private void UpdateLatencyDisplay()
    {
        int activeFrames = GetMasterDisplayBufferFrames();
        double latency = _sampleRate > 0 ? ((double)activeFrames / _sampleRate) * 1000.0 : 1.33;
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
            _audioService.ResetAllAutoBufferTuning();

            _isSyncing = true;
            try
            {
                foreach (var n in Nodes)
                {
                    n.ResetDiagnostics();
                    n.ClearAutoBufferAdjustment();
                    n.ActiveHardwareBufferFrames = 0;

                    if (n.IsDeviceNode && n.IsEffectiveAutoBuffer)
                    {
                        int baseline = n.ResolveAutoInitialBufferFrames();
                        n.ApplyResolvedBufferFromContext(baseline, _isGlobalAutoBuffer);
                        PushNodeViewModelToStore(n, notify: false);
                    }
                }
            }
            finally
            {
                _isSyncing = false;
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

                if (n.IsDeviceNode)
                {
                    int actual = _audioService.GetNodeActualPeriodFrames(n.Id);
                    if (actual > 0) n.ActiveHardwareBufferFrames = actual;
                }
            }

            OnPropertyChanged(nameof(HasAnyAutoAdjustedNode));
            UpdateLatencyDisplay();
            StatusMessage = $"Повторитель активен. Буфер: {LatencyDisplay}.";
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
            _audioService.ResetAllAutoBufferTuning();

            _isSyncing = true;
            try
            {
                foreach (var n in Nodes)
                {
                    n.ResetDiagnostics();
                    n.ClearAutoBufferAdjustment();
                    n.ActiveHardwareBufferFrames = 0;

                    if (n.IsDeviceNode && n.IsEffectiveAutoBuffer)
                    {
                        int baseline = n.ResolveAutoInitialBufferFrames();
                        n.ApplyResolvedBufferFromContext(baseline, _isGlobalAutoBuffer);
                        PushNodeViewModelToStore(n, notify: false);
                    }
                }
            }
            finally
            {
                _isSyncing = false;
            }

            OnPropertyChanged(nameof(HasAnyAutoAdjustedNode));
            UpdateLatencyDisplay();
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

        string? masterId = _audioService.MasterClockNodeId;
        bool anyAutoChanged = false;

        foreach (var n in Nodes)
        {
            var (nodeUnderruns, nodeOverruns) = _audioService.GetNodeXrunCounts(n.Id);
            n.UpdateXrunState(nodeUnderruns, nodeOverruns, now);

            if (n.IsDeviceNode)
            {
                int actualPeriod = _audioService.GetNodeActualPeriodFrames(n.Id);
                if (actualPeriod > 0 && n.ActiveHardwareBufferFrames != actualPeriod)
                {
                    n.ActiveHardwareBufferFrames = actualPeriod;
                    if (string.Equals(n.Id, masterId, StringComparison.OrdinalIgnoreCase))
                    {
                        UpdateLatencyDisplay();
                    }
                }

                if (n.IsEffectiveAutoBuffer && _enableRuntimeAutoBufferAdjustment)
                {
                    long hwGlitches = _audioService.GetNodeHardwareGlitchCount(n.Id);
                    long totalGlitches = nodeUnderruns + nodeOverruns + hwGlitches;
                    bool isMaster = string.Equals(n.Id, masterId, StringComparison.OrdinalIgnoreCase);

                    var action = _audioService.AutoBufferSupervisor.EvaluateNode(
                        nodeId: n.Id,
                        isAutoMode: true,
                        isMasterOutput: isMaster,
                        currentBufferFrames: n.DisplayBufferFrames,
                        sampleRate: n.SampleRate,
                        capabilities: n.SelectedDevice?.PeriodCapabilities,
                        exclusiveMode: n.ExclusiveMode,
                        totalGlitches: totalGlitches,
                        now: now);

                    if (action != null)
                    {
                        if (action.EscalatedCushion)
                        {
                            _audioService.TryEscalateNodeJitterMarginMs(n.Id, action.ExtraCushionMs);
                            n.MarkAutoBufferAdjusted(n.DisplayBufferFrames, action.ExtraCushionMs, action.Reason);
                            StatusMessage = $"Авто-буфер [{n.Name}]: {action.Reason}.";
                            anyAutoChanged = true;
                        }
                        else if (action.EscalatedHardwareBuffer)
                        {
                            if (_audioService.ReconfigureNodeBuffer(n.Id, action.NewBufferFrames))
                            {
                                n.MarkAutoBufferAdjusted(action.NewBufferFrames, action.ExtraCushionMs, action.Reason);
                                int newActual = _audioService.GetNodeActualPeriodFrames(n.Id);
                                if (newActual > 0) n.ActiveHardwareBufferFrames = newActual;
                                StatusMessage = $"Авто-буфер [{n.Name}]: {action.Reason}.";
                                anyAutoChanged = true;
                            }
                        }
                    }
                }
            }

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

        if (anyAutoChanged)
        {
            OnPropertyChanged(nameof(HasAnyAutoAdjustedNode));
            UpdateLatencyDisplay();
        }
    }

    private void OnMeterTick(object? sender, EventArgs e)
    {
        UpdateNodeTelemetry();
    }
}