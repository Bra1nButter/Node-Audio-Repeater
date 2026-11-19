using System;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class NodeViewModel
{
    private float _peakLevel;
    private float _peakHoldLevel;
    private DateTimeOffset? _peakHoldTimestamp;
    private DateTimeOffset _lastTextUpdateTime;
    private double _displayedPeakDb = -96.0;
    private double _displayedHoldDb = -96.0;
    private bool _isClipping;

    private bool _hasError;
    private string? _errorMessage;
    private bool _hasXrunWarning;
    private long _nodeUnderruns;
    private long _nodeOverruns;
    private long _nodeHardwareGlitches;
    private long _lastObservedTotalXruns;

    public float PeakLevel
    {
        get => _peakLevel;
        set => UpdatePeakLevel(value, DateTimeOffset.UtcNow);
    }

    public float PeakHoldLevel => _peakHoldLevel;
    public DateTimeOffset? PeakHoldTimestamp => _peakHoldTimestamp;

    public bool IsClipping
    {
        get => _isClipping;
        private set => SetProperty(ref _isClipping, value);
    }

    public double PeakDecibels => LinearToDecibels(_peakLevel);
    public double PeakHoldDecibels => LinearToDecibels(_peakHoldLevel);

    public string PeakDbText => _displayedPeakDb <= -48.0 ? " -∞ dB" : $"{_displayedPeakDb,5:0.0} dB";
    public string PeakHoldDbText => _displayedHoldDb <= -48.0 ? "Пик:  -∞ dB" : $"Пик:{_displayedHoldDb,5:0.0} dB";

    public double PeakLevelWidth => DecibelsToNormalizedMeterRatio(PeakDecibels) * PeakMeterTrackWidth;
    public double PeakLevelWidthPercent => DecibelsToNormalizedMeterRatio(PeakDecibels) * 100.0;

    public double PeakHoldOffset => Math.Clamp((DecibelsToNormalizedMeterRatio(PeakHoldDecibels) * PeakMeterTrackWidth) - 1.5, 0.0, PeakMeterTrackWidth - 2.0);
    public bool ShowPeakHoldMarker => _peakHoldLevel > 0.003981f;

    public void UpdatePeakLevel(float rawLevel, DateTimeOffset now)
    {
        float safeValue = (float.IsNaN(rawLevel) || float.IsNegativeInfinity(rawLevel) || rawLevel < 0f)
            ? 0f
            : (float.IsPositiveInfinity(rawLevel) ? 1.5f : rawLevel);

        if (safeValue >= 1.0f)
        {
            IsClipping = true;
        }

        bool holdChanged = false;
        if (safeValue >= _peakHoldLevel && safeValue > 0f)
        {
            _peakHoldLevel = safeValue;
            _peakHoldTimestamp = now;
            holdChanged = true;
        }
        else if (_peakHoldTimestamp.HasValue && (now - _peakHoldTimestamp.Value).TotalSeconds >= PeakHoldDurationSeconds)
        {
            if (_peakHoldLevel != safeValue)
            {
                _peakHoldLevel = safeValue;
                _peakHoldTimestamp = safeValue > 0f ? now : null;
                holdChanged = true;
            }
        }

        bool levelChanged = SetProperty(ref _peakLevel, safeValue, nameof(PeakLevel));
        if (levelChanged)
        {
            OnPropertyChanged(nameof(PeakDecibels));
            OnPropertyChanged(nameof(PeakLevelWidth));
            OnPropertyChanged(nameof(PeakLevelWidthPercent));
        }

        double currentDb = PeakDecibels;
        double holdDb = PeakHoldDecibels;
        bool shouldRefreshText = (now - _lastTextUpdateTime).TotalMilliseconds >= 85.0 ||
                                 (safeValue == 0f && _displayedPeakDb > -48.0) ||
                                 Math.Abs(currentDb - _displayedPeakDb) >= 1.5;

        if (shouldRefreshText && Math.Abs(currentDb - _displayedPeakDb) >= 0.2)
        {
            _displayedPeakDb = currentDb;
            _lastTextUpdateTime = now;
            OnPropertyChanged(nameof(PeakDbText));
        }

        if (holdChanged || Math.Abs(holdDb - _displayedHoldDb) >= 0.2)
        {
            _displayedHoldDb = holdDb;
            OnPropertyChanged(nameof(PeakHoldLevel));
            OnPropertyChanged(nameof(PeakHoldDecibels));
            OnPropertyChanged(nameof(PeakHoldDbText));
            OnPropertyChanged(nameof(PeakHoldOffset));
            OnPropertyChanged(nameof(ShowPeakHoldMarker));
        }
    }

    public void ResetPeakAndClip()
    {
        _peakHoldLevel = 0f;
        _peakHoldTimestamp = null;
        _displayedPeakDb = -96.0;
        _displayedHoldDb = -96.0;
        IsClipping = false;
        SetProperty(ref _peakLevel, 0f, nameof(PeakLevel));
        OnPropertyChanged(nameof(PeakDecibels));
        OnPropertyChanged(nameof(PeakDbText));
        OnPropertyChanged(nameof(PeakLevelWidth));
        OnPropertyChanged(nameof(PeakLevelWidthPercent));
        OnPropertyChanged(nameof(PeakHoldLevel));
        OnPropertyChanged(nameof(PeakHoldDecibels));
        OnPropertyChanged(nameof(PeakHoldDbText));
        OnPropertyChanged(nameof(PeakHoldOffset));
        OnPropertyChanged(nameof(ShowPeakHoldMarker));
    }

    private static double LinearToDecibels(float linear)
    {
        if (linear <= 0.00001f || float.IsNaN(linear))
            return -96.0;
        return 20.0 * Math.Log10(linear);
    }

    private static double DecibelsToNormalizedMeterRatio(double db)
    {
        if (double.IsNaN(db) || db <= MinMeterDb)
            return 0.0;
        if (db >= 0.0)
            return 1.0;
        return (db - MinMeterDb) / (-MinMeterDb);
    }

    public bool HasError => _hasError;
    public string? ErrorMessage => _errorMessage;
    public bool HasXrunWarning => _hasXrunWarning;
    public long NodeUnderruns => _nodeUnderruns;
    public long NodeOverruns => _nodeOverruns;
    public long NodeHardwareGlitches => _nodeHardwareGlitches;
    public DateTimeOffset? LastXrunTimestamp { get; private set; }

    public NodeAlertState AlertState => _hasError
        ? NodeAlertState.Error
        : (_hasXrunWarning ? NodeAlertState.XrunWarning : NodeAlertState.None);

    public bool HasAnyAlert => AlertState != NodeAlertState.None;

    public string? AlertBannerText
    {
        get
        {
            if (_hasError)
                return _errorMessage ?? "Ошибка аудиоузла";
            if (_hasXrunWarning)
                return _nodeHardwareGlitches > 0
                    ? $"XRun: опуст. {_nodeUnderruns} / переполн. {_nodeOverruns} / HW {_nodeHardwareGlitches}"
                    : $"XRun: опуст. {_nodeUnderruns} / переполн. {_nodeOverruns}";
            return null;
        }
    }

    public string StatusBannerText
    {
        get
        {
            if (_hasError)
                return $"✖ {_errorMessage ?? "Ошибка аудиоузла"}";
            if (_hasXrunWarning)
                return _nodeHardwareGlitches > 0
                    ? $"⚠ Опуст.: {_nodeUnderruns} | Переп.: {_nodeOverruns} | HW: {_nodeHardwareGlitches}"
                    : $"⚠ XRun: опуст. {_nodeUnderruns} | переполн. {_nodeOverruns}";
            return _nodeHardwareGlitches > 0
                ? $"Опуст.: {_nodeUnderruns} | Переп.: {_nodeOverruns} | HW: {_nodeHardwareGlitches}"
                : $"Опуст.: {_nodeUnderruns}  |  Переполн.: {_nodeOverruns}";
        }
    }

    public void SetError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            ClearError();
            return;
        }

        bool errChanged = SetProperty(ref _errorMessage, message, nameof(ErrorMessage));
        bool flagChanged = SetProperty(ref _hasError, true, nameof(HasError));
        if (errChanged || flagChanged)
        {
            NotifyAlertStateChanged();
        }
    }

    public void ClearError()
    {
        bool errChanged = SetProperty(ref _errorMessage, null, nameof(ErrorMessage));
        bool flagChanged = SetProperty(ref _hasError, false, nameof(HasError));
        if (errChanged || flagChanged)
        {
            NotifyAlertStateChanged();
        }
    }

    public void UpdateXrunState(long underruns, long overruns, DateTimeOffset now, long hardwareGlitches = 0)
    {
        long safeUnderruns = Math.Max(0, underruns);
        long safeOverruns = Math.Max(0, overruns);
        long safeHw = Math.Max(0, hardwareGlitches);
        long total = safeUnderruns + safeOverruns + safeHw;

        bool uChanged = SetProperty(ref _nodeUnderruns, safeUnderruns, nameof(NodeUnderruns));
        bool oChanged = SetProperty(ref _nodeOverruns, safeOverruns, nameof(NodeOverruns));
        bool hChanged = SetProperty(ref _nodeHardwareGlitches, safeHw, nameof(NodeHardwareGlitches));

        if (total > _lastObservedTotalXruns)
        {
            _lastObservedTotalXruns = total;
            LastXrunTimestamp = now;
            if (SetProperty(ref _hasXrunWarning, true, nameof(HasXrunWarning)))
            {
                NotifyAlertStateChanged();
            }
            else
            {
                OnPropertyChanged(nameof(AlertBannerText));
                OnPropertyChanged(nameof(StatusBannerText));
            }
        }
        else if (total < _lastObservedTotalXruns)
        {
            _lastObservedTotalXruns = total;
            if (total == 0)
            {
                ClearXrunWarning();
            }
        }
        else if (_hasXrunWarning && LastXrunTimestamp.HasValue)
        {
            if ((now - LastXrunTimestamp.Value).TotalSeconds >= XrunWarningDurationSeconds)
            {
                ClearXrunWarning();
            }
        }

        if (uChanged || oChanged || hChanged)
        {
            OnPropertyChanged(nameof(StatusBannerText));
        }
    }

    public void ClearXrunWarning()
    {
        LastXrunTimestamp = null;
        if (SetProperty(ref _hasXrunWarning, false, nameof(HasXrunWarning)))
        {
            NotifyAlertStateChanged();
        }
        else
        {
            OnPropertyChanged(nameof(StatusBannerText));
        }
    }

    public void ResetDiagnostics()
    {
        _lastObservedTotalXruns = 0;
        SetProperty(ref _nodeUnderruns, 0, nameof(NodeUnderruns));
        SetProperty(ref _nodeOverruns, 0, nameof(NodeOverruns));
        SetProperty(ref _nodeHardwareGlitches, 0, nameof(NodeHardwareGlitches));
        ResetPeakAndClip();
        ClearXrunWarning();
        ClearError();
        OnPropertyChanged(nameof(StatusBannerText));
    }

    private void NotifyAlertStateChanged()
    {
        OnPropertyChanged(nameof(AlertState));
        OnPropertyChanged(nameof(HasAnyAlert));
        OnPropertyChanged(nameof(AlertBannerText));
        OnPropertyChanged(nameof(StatusBannerText));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasXrunWarning));
    }
}