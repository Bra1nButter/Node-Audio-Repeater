using System;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class NodeViewModel
{
    private bool _hasError;
    private string? _errorMessage;
    private bool _hasXrunWarning;
    private long _nodeUnderruns;
    private long _nodeOverruns;
    private long _lastObservedTotalXruns;

    public bool HasError => _hasError;
    public string? ErrorMessage => _errorMessage;
    public bool HasXrunWarning => _hasXrunWarning;
    public long NodeUnderruns => _nodeUnderruns;
    public long NodeOverruns => _nodeOverruns;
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
                return $"XRun: опуст. {_nodeUnderruns} / переполн. {_nodeOverruns}";
            return null;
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

    public void UpdateXrunState(long underruns, long overruns, DateTimeOffset now)
    {
        long safeUnderruns = Math.Max(0, underruns);
        long safeOverruns = Math.Max(0, overruns);
        long total = safeUnderruns + safeOverruns;

        SetProperty(ref _nodeUnderruns, safeUnderruns, nameof(NodeUnderruns));
        SetProperty(ref _nodeOverruns, safeOverruns, nameof(NodeOverruns));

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
    }

    public void ClearXrunWarning()
    {
        LastXrunTimestamp = null;
        if (SetProperty(ref _hasXrunWarning, false, nameof(HasXrunWarning)))
        {
            NotifyAlertStateChanged();
        }
    }

    public void ResetDiagnostics()
    {
        _lastObservedTotalXruns = 0;
        SetProperty(ref _nodeUnderruns, 0, nameof(NodeUnderruns));
        SetProperty(ref _nodeOverruns, 0, nameof(NodeOverruns));
        ClearXrunWarning();
        ClearError();
    }

    private void NotifyAlertStateChanged()
    {
        OnPropertyChanged(nameof(AlertState));
        OnPropertyChanged(nameof(HasAnyAlert));
        OnPropertyChanged(nameof(AlertBannerText));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasXrunWarning));
    }
}