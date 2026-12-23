using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using xRepoNotes.Services;

namespace xRepoNotes;

/// <summary>
/// Full-featured dark image viewer with mouse-wheel zoom, click-and-drag pan,
/// double-click zoom toggle, multi-image gallery navigation, Copy, offline Windows OCR, Save, and Delete.
/// </summary>
public sealed class ImageLightboxWindow : Window
{
    private readonly List<string> _imageIds;
    private int _currentIndex;
    private string _imageId => _imageIds[_currentIndex];
    private BitmapSource _currentSource;
    private readonly Action<string>? _onTextExtracted;
    private readonly Action<string>? _onDelete;
    private readonly RotateTransform _rotateTransform = new(0);
    private readonly ScaleTransform _scaleTransform = new(1.0, 1.0);
    private readonly TranslateTransform _translateTransform = new(0, 0);
    private double _rotationDegrees;
    private readonly TextBlock _zoomLabel;
    private readonly TextBlock _metaLabel;
    private readonly Button _prevButton;
    private readonly Button _nextButton;
    private readonly TextBlock _indexLabel;
    private readonly Button _copyButton;
    private readonly Button _ocrButton;
    private readonly Image _image;
    private readonly Border _viewport;
    private Point _dragStart;
    private bool _isDragging;
    private double _zoom = 1.0;

    public ImageLightboxWindow(
        string imageId,
        BitmapSource imageSource,
        Action<string>? onTextExtracted = null,
        Action<string>? onDelete = null,
        IReadOnlyList<string>? allImageIds = null)
    {
        _imageIds = (allImageIds != null && allImageIds.Count > 0)
            ? allImageIds.ToList()
            : [imageId];
        _currentIndex = Math.Max(0, _imageIds.IndexOf(imageId));
        _currentSource = imageSource;
        _onTextExtracted = onTextExtracted;
        _onDelete = onDelete;

        Width = 1020;
        Height = 640;
        MinWidth = 680;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14));
        Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5));

        Native.Attach(this, cloakUntilRendered: false);
        SourceInitialized += (_, _) => ClampToWorkArea();
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.OemPlus || e.Key == Key.Add) { SetZoom(_zoom * 1.25); e.Handled = true; }
            else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) { SetZoom(_zoom / 1.25); e.Handled = true; }
            else if (e.Key == Key.D0 || e.Key == Key.NumPad0) { ResetZoom(); e.Handled = true; }
            else if (e.Key == Key.R) { Rotate90(); e.Handled = true; }
            else if (e.Key == Key.Left && _imageIds.Count > 1) { await NavigateAsync(-1); e.Handled = true; }
            else if (e.Key == Key.Right && _imageIds.Count > 1) { await NavigateAsync(1); e.Handled = true; }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopyCurrentImage(); e.Handled = true; }
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top toolbar
        var toolbar = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x15, 0x15, 0x18)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x33)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8, 12, 8)
        };
        var barDock = new DockPanel();

        var leftControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var zoomOutBtn = MakeButton("−", "Zoom out (-)", () => SetZoom(_zoom / 1.25));
        _zoomLabel = new TextBlock
        {
            Text = "100%",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0),
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5))
        };
        var zoomInBtn = MakeButton("+", "Zoom in (+)", () => SetZoom(_zoom * 1.25));
        var resetBtn = MakeButton("Reset", "Reset zoom & rotation (0)", ResetZoom);
        resetBtn.Margin = new Thickness(8, 0, 0, 0);
        var rotateBtn = MakeButton("↻ Rotate", "Rotate 90° clockwise (R)", Rotate90);
        rotateBtn.Margin = new Thickness(8, 0, 0, 0);

        leftControls.Children.Add(zoomOutBtn);
        leftControls.Children.Add(_zoomLabel);
        leftControls.Children.Add(zoomInBtn);
        leftControls.Children.Add(resetBtn);
        leftControls.Children.Add(rotateBtn);

        _prevButton = MakeButton("‹", "Previous image (Left Arrow)", async () => await NavigateAsync(-1));
        _prevButton.Margin = new Thickness(14, 0, 0, 0);
        _indexLabel = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0xA1, 0xA1, 0xAA))
        };
        _nextButton = MakeButton("›", "Next image (Right Arrow)", async () => await NavigateAsync(1));

        if (_imageIds.Count > 1)
        {
            leftControls.Children.Add(_prevButton);
            leftControls.Children.Add(_indexLabel);
            leftControls.Children.Add(_nextButton);
        }

        _metaLabel = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A))
        };
        leftControls.Children.Add(_metaLabel);

        DockPanel.SetDock(leftControls, Dock.Left);
        barDock.Children.Add(leftControls);

        var rightControls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _ocrButton = MakeButton(
            "Image to Text",
            _onTextExtracted != null ? "Extract text from image (OCR) and add to note" : "Extract text from image (OCR) and copy to clipboard",
            async () => await RunOcrAsync(),
            isAccent: true);
        _ocrButton.Margin = new Thickness(0, 0, 8, 0);
        rightControls.Children.Add(_ocrButton);

        _copyButton = MakeButton("Copy", "Copy image to clipboard (Ctrl+C)", CopyCurrentImage);
        _copyButton.Margin = new Thickness(0, 0, 8, 0);
        rightControls.Children.Add(_copyButton);

        var saveBtn = MakeButton("Save", "Save original image", async () => await SaveOriginalAsync());
        saveBtn.Margin = new Thickness(0, 0, 8, 0);
        rightControls.Children.Add(saveBtn);

        if (_onDelete != null)
        {
            var deleteBtn = MakeButton("Delete", "Delete attachment and image", async () => await DeleteCurrentAsync(), isDanger: true);
            rightControls.Children.Add(deleteBtn);
        }

        DockPanel.SetDock(rightControls, Dock.Right);
        barDock.Children.Add(rightControls);

        toolbar.Child = barDock;
        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        // Zoomable / pannable viewport
        var transformGroup = new TransformGroup();
        transformGroup.Children.Add(_rotateTransform);
        transformGroup.Children.Add(_scaleTransform);
        transformGroup.Children.Add(_translateTransform);

        _image = new Image
        {
            Source = _currentSource,
            Stretch = Stretch.Uniform,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = transformGroup
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

        _viewport = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x11)),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            Child = _image
        };

        _viewport.MouseWheel += (_, e) =>
        {
            double factor = e.Delta > 0 ? 1.18 : (1.0 / 1.18);
            SetZoom(_zoom * factor);
            e.Handled = true;
        };
        _viewport.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                if (_zoom > 1.1) ResetZoom();
                else SetZoom(2.5);
                e.Handled = true;
                return;
            }
            if (_zoom > 1.01)
            {
                _isDragging = true;
                _dragStart = e.GetPosition(_viewport);
                _viewport.CaptureMouse();
                _viewport.Cursor = Cursors.SizeAll;
            }
        };
        _viewport.MouseMove += (_, e) =>
        {
            if (!_isDragging) return;
            var pos = e.GetPosition(_viewport);
            var delta = pos - _dragStart;
            _dragStart = pos;
            _translateTransform.X += delta.X;
            _translateTransform.Y += delta.Y;
        };
        _viewport.MouseLeftButtonUp += (_, _) =>
        {
            if (!_isDragging) return;
            _isDragging = false;
            _viewport.ReleaseMouseCapture();
            _viewport.Cursor = Cursors.Hand;
        };

        Grid.SetRow(_viewport, 1);
        root.Children.Add(_viewport);
        Content = root;

        UpdateHeaderInfo();
    }

    private void UpdateHeaderInfo()
    {
        var shortId = _imageId.Length > 8 ? _imageId[..8] : _imageId;
        Title = _imageIds.Count > 1
            ? $"Image Viewer ({_currentIndex + 1}/{_imageIds.Count}) — {shortId}"
            : $"Image Viewer ({shortId})";
        _indexLabel.Text = $"{_currentIndex + 1} / {_imageIds.Count}";
        _metaLabel.Text = $"{_currentSource.PixelWidth} × {_currentSource.PixelHeight}";
    }

    private async Task NavigateAsync(int delta)
    {
        if (_imageIds.Count <= 1) return;
        _currentIndex = (_currentIndex + delta + _imageIds.Count) % _imageIds.Count;
        var bmp = await NoteImageStore.LoadImageAsync(_imageId) ?? NoteImageStore.TryGetCachedThumbnail(_imageId);
        if (bmp == null) return;
        _currentSource = bmp;
        _image.Source = bmp;
        ResetZoom();
        UpdateHeaderInfo();
    }

    private void CopyCurrentImage()
    {
        try
        {
            BitmapSource toCopy = _rotationDegrees == 0
                ? _currentSource
                : new TransformedBitmap(_currentSource, new RotateTransform(_rotationDegrees));
            Clipboard.SetImage(toCopy);
            _copyButton.Content = "Copied";
            _ = Task.Delay(1200).ContinueWith(_ => Dispatcher.BeginInvoke(() => _copyButton.Content = "Copy"));
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "Copy failed", ex.Message);
        }
    }

    private async Task DeleteCurrentAsync()
    {
        if (_onDelete == null) return;
        var deletedId = _imageId;
        _onDelete(deletedId);
        _imageIds.RemoveAt(_currentIndex);
        if (_imageIds.Count == 0)
        {
            Close();
            return;
        }
        if (_currentIndex >= _imageIds.Count)
            _currentIndex = _imageIds.Count - 1;
        var bmp = await NoteImageStore.LoadImageAsync(_imageId) ?? NoteImageStore.TryGetCachedThumbnail(_imageId);
        if (bmp != null)
        {
            _currentSource = bmp;
            _image.Source = bmp;
            ResetZoom();
            UpdateHeaderInfo();
        }
        else
        {
            Close();
        }
    }

    private void SetZoom(double newZoom)
    {
        _zoom = Math.Clamp(newZoom, 0.5, 8.0);
        _scaleTransform.ScaleX = _zoom;
        _scaleTransform.ScaleY = _zoom;
        if (_zoom <= 1.01)
        {
            _translateTransform.X = 0;
            _translateTransform.Y = 0;
        }
        _zoomLabel.Text = $"{(int)Math.Round(_zoom * 100)}%";
    }

    private void Rotate90()
    {
        _rotationDegrees = (_rotationDegrees + 90) % 360;
        _rotateTransform.Angle = _rotationDegrees;
    }

    private void ResetZoom()
    {
        _zoom = 1.0;
        _rotationDegrees = 0;
        _rotateTransform.Angle = 0;
        _scaleTransform.ScaleX = 1.0;
        _scaleTransform.ScaleY = 1.0;
        _translateTransform.X = 0;
        _translateTransform.Y = 0;
        _zoomLabel.Text = "100%";
    }

    private async Task RunOcrAsync()
    {
        _ocrButton.IsEnabled = false;
        _ocrButton.Content = "Extracting…";
        try
        {
            var original = await NoteImageStore.GetOriginalImageAsync(_imageId);
            if (original == null)
            {
                DarkDialog.Show(this, "OCR unavailable", "Could not load image data for OCR.");
                return;
            }
            var text = await ImageOcrService.ExtractTextAsync(original.Value.Bytes);
            if (string.IsNullOrWhiteSpace(text))
            {
                DarkDialog.Show(this, "No text found", "No readable text was detected in this image.");
                return;
            }
            if (_onTextExtracted != null)
            {
                _onTextExtracted(text);
                Close();
            }
            else
            {
                Clipboard.SetText(text);
                DarkDialog.Show(this, "Text copied to clipboard", text);
            }
        }
        catch (Exception ex)
        {
            DarkDialog.Show(this, "OCR failed", ex.Message);
        }
        finally
        {
            _ocrButton.IsEnabled = true;
            _ocrButton.Content = "Image to Text";
        }
    }

    private async Task SaveOriginalAsync()
    {
        var original = await NoteImageStore.GetOriginalImageAsync(_imageId);
        if (original == null)
        {
            DarkDialog.Show(this, "Image unavailable", "Could not load the original image.");
            return;
        }

        var (bytes, _, ext) = original.Value;
        var shortId = _imageId.Length > 10 ? _imageId[..10] : _imageId;
        var extLabel = ext.TrimStart('.').ToUpperInvariant();
        var dlg = new SaveFileDialog
        {
            Title = "Save original image",
            FileName = $"xRepoNotes_{shortId}{ext}",
            DefaultExt = ext,
            Filter = $"{extLabel} Image (*{ext})|*{ext}|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            await File.WriteAllBytesAsync(dlg.FileName, bytes);
        }
    }

    private void ClampToWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        if (Width > wa.Width - 16) Width = wa.Width - 16;
        if (Height > wa.Height - 16) Height = wa.Height - 16;
        if (Left < wa.Left) Left = wa.Left + 8;
        if (Top < wa.Top) Top = wa.Top + 8;
    }

    private static Button MakeButton(string content, string tooltip, Action onClick, bool isAccent = false, bool isDanger = false)
    {
        var bg = isAccent
            ? new SolidColorBrush(Color.FromRgb(0xF3, 0x80, 0x20))
            : isDanger
                ? new SolidColorBrush(Color.FromRgb(0x33, 0x14, 0x17))
                : new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x27));
        var fg = isDanger
            ? new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44))
            : new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5));
        var btn = new Button
        {
            Content = content,
            ToolTip = tooltip,
            Padding = new Thickness(12, 5, 12, 5),
            Background = bg,
            Foreground = fg,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x33)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
