using System;
using System.Linq;

namespace NodeAudioRepeater.App.ViewModels;

public sealed partial class MainViewModel
{
    public double CanvasWidth
    {
        get => _canvasWidth;
        set
        {
            double safe = Math.Max(LogicalCanvasWidth, value);
            if (SetProperty(ref _canvasWidth, safe))
            {
                OnPropertyChanged(nameof(MinimapCanvasWidth));
                NotifyMinimapViewportChanged();
            }
        }
    }

    public double CanvasHeight
    {
        get => _canvasHeight;
        set
        {
            double safe = Math.Max(LogicalCanvasHeight, value);
            if (SetProperty(ref _canvasHeight, safe))
            {
                OnPropertyChanged(nameof(MinimapCanvasHeight));
                NotifyMinimapViewportChanged();
            }
        }
    }

    public double CanvasScale
    {
        get => _canvasScale;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return;

            double clamped = Math.Clamp(value, MinZoom, MaxZoom);
            if (SetProperty(ref _canvasScale, clamped))
            {
                OnPropertyChanged(nameof(ZoomScale));
                OnPropertyChanged(nameof(ZoomLevel));
                OnPropertyChanged(nameof(Scale));
                OnPropertyChanged(nameof(ZoomPercent));
                OnPropertyChanged(nameof(ZoomPercentage));
                OnPropertyChanged(nameof(ZoomPercentText));
                OnPropertyChanged(nameof(ZoomDisplayText));
                NotifyMinimapViewportChanged();
            }
        }
    }

    public double ZoomScale
    {
        get => _canvasScale;
        set => CanvasScale = value;
    }

    public double ZoomLevel
    {
        get => _canvasScale;
        set => CanvasScale = value;
    }

    public double Scale
    {
        get => _canvasScale;
        set => CanvasScale = value;
    }

    public int ZoomPercent => (int)Math.Round(_canvasScale * 100.0);
    public double ZoomPercentage => Math.Round(_canvasScale * 100.0, 0);
    public string ZoomPercentText => $"{ZoomPercent}%";
    public string ZoomDisplayText => ZoomPercentText;

    public double CanvasTranslateX
    {
        get => _canvasTranslateX;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return;

            if (SetProperty(ref _canvasTranslateX, value))
            {
                OnPropertyChanged(nameof(PanX));
                OnPropertyChanged(nameof(TranslateX));
                OnPropertyChanged(nameof(CanvasOffsetX));
                NotifyMinimapViewportChanged();
            }
        }
    }

    public double PanX
    {
        get => _canvasTranslateX;
        set => CanvasTranslateX = value;
    }

    public double TranslateX
    {
        get => _canvasTranslateX;
        set => CanvasTranslateX = value;
    }

    public double CanvasOffsetX
    {
        get => _canvasTranslateX;
        set => CanvasTranslateX = value;
    }

    public double CanvasTranslateY
    {
        get => _canvasTranslateY;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return;

            if (SetProperty(ref _canvasTranslateY, value))
            {
                OnPropertyChanged(nameof(PanY));
                OnPropertyChanged(nameof(TranslateY));
                OnPropertyChanged(nameof(CanvasOffsetY));
                NotifyMinimapViewportChanged();
            }
        }
    }

    public double PanY
    {
        get => _canvasTranslateY;
        set => CanvasTranslateY = value;
    }

    public double TranslateY
    {
        get => _canvasTranslateY;
        set => CanvasTranslateY = value;
    }

    public double CanvasOffsetY
    {
        get => _canvasTranslateY;
        set => CanvasTranslateY = value;
    }

    public double ViewportWidth
    {
        get => _viewportWidth;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return;
            if (SetProperty(ref _viewportWidth, value))
                NotifyMinimapViewportChanged();
        }
    }

    public double ViewportHeight
    {
        get => _viewportHeight;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return;
            if (SetProperty(ref _viewportHeight, value))
                NotifyMinimapViewportChanged();
        }
    }

    public double MinimapCanvasWidth => _canvasWidth * MinimapScale;
    public double MinimapCanvasHeight => _canvasHeight * MinimapScale;

    public double MinimapViewportLeft
    {
        get
        {
            double logicalLeft = -_canvasTranslateX / Math.Max(0.1, _canvasScale);
            return Math.Clamp(logicalLeft * MinimapScale, 0, MinimapCanvasWidth - 10);
        }
    }

    public double MinimapViewportTop
    {
        get
        {
            double logicalTop = -_canvasTranslateY / Math.Max(0.1, _canvasScale);
            return Math.Clamp(logicalTop * MinimapScale, 0, MinimapCanvasHeight - 10);
        }
    }

    public double MinimapViewportWidth
    {
        get
        {
            double logicalW = _viewportWidth / Math.Max(0.1, _canvasScale);
            return Math.Clamp(logicalW * MinimapScale, 16, MinimapCanvasWidth);
        }
    }

    public double MinimapViewportHeight
    {
        get
        {
            double logicalH = _viewportHeight / Math.Max(0.1, _canvasScale);
            return Math.Clamp(logicalH * MinimapScale, 12, MinimapCanvasHeight);
        }
    }

    private void NotifyMinimapViewportChanged()
    {
        OnPropertyChanged(nameof(MinimapViewportLeft));
        OnPropertyChanged(nameof(MinimapViewportTop));
        OnPropertyChanged(nameof(MinimapViewportWidth));
        OnPropertyChanged(nameof(MinimapViewportHeight));
    }

    public void CenterViewportOnMinimapPoint(double minimapX, double minimapY)
    {
        double logicalX = minimapX / MinimapScale;
        double logicalY = minimapY / MinimapScale;
        double targetTranslateX = (_viewportWidth * 0.5) - (logicalX * _canvasScale);
        double targetTranslateY = (_viewportHeight * 0.5) - (logicalY * _canvasScale);
        CanvasTranslateX = targetTranslateX;
        CanvasTranslateY = targetTranslateY;
    }

    public void ZoomAtPoint(double targetScale, double anchorX, double anchorY)
    {
        if (double.IsNaN(targetScale) || double.IsInfinity(targetScale))
            return;
        if (double.IsNaN(anchorX) || double.IsInfinity(anchorX)) anchorX = 0.0;
        if (double.IsNaN(anchorY) || double.IsInfinity(anchorY)) anchorY = 0.0;

        double oldScale = _canvasScale;
        double newScale = Math.Clamp(targetScale, MinZoom, MaxZoom);
        double ratio = newScale / oldScale;

        CanvasTranslateX = anchorX - (anchorX - _canvasTranslateX) * ratio;
        CanvasTranslateY = anchorY - (anchorY - _canvasTranslateY) * ratio;
        CanvasScale = newScale;
    }

    public void ZoomAt(double targetScale, double anchorX, double anchorY) =>
        ZoomAtPoint(targetScale, anchorX, anchorY);

    public void ZoomIn()
    {
        double next = Math.Round((_canvasScale + ZoomStep) * 100.0) / 100.0;
        CanvasScale = Math.Clamp(next, MinZoom, MaxZoom);
    }

    public void ZoomOut()
    {
        double next = Math.Round((_canvasScale - ZoomStep) * 100.0) / 100.0;
        CanvasScale = Math.Clamp(next, MinZoom, MaxZoom);
    }

    public void ResetZoom()
    {
        CanvasScale = DefaultZoom;
        CanvasTranslateX = 0.0;
        CanvasTranslateY = 0.0;
    }

    public void ResetView() => ResetZoom();

    public void Pan(double deltaX, double deltaY)
    {
        if (!double.IsNaN(deltaX) && !double.IsInfinity(deltaX))
            CanvasTranslateX += deltaX;
        if (!double.IsNaN(deltaY) && !double.IsInfinity(deltaY))
            CanvasTranslateY += deltaY;
    }

    public void BeginInteractiveDrag() => _isInteractiveDragging = true;

    public void EndInteractiveDrag()
    {
        if (_isInteractiveDragging)
        {
            _isInteractiveDragging = false;
            var positions = Nodes.ToDictionary(n => n.Id, n => (n.X, n.Y), StringComparer.OrdinalIgnoreCase);
            _isSyncing = true;
            try
            {
                DslText = _dslService.FormatGraphToDsl(_stateStore.Graph, positions);
                _hasUnappliedDslEdits = false;
            }
            finally
            {
                _isSyncing = false;
            }

            if (!_isRestoringHistory)
            {
                RecordUndoCheckpoint("Перемещение узлов");
            }
        }
    }
}