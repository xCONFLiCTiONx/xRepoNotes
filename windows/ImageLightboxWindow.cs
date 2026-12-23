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
/// double-click zoom toggle, offline Windows OCR, Save, and Delete.
/// </summary>
public sealed class ImageLightboxWindow : Window
{
    private readonly string _imageId;
    private readonly Action<string>? _onTextExtracted;
    private readonly Action<string>? _onDelete;
    private readonly ScaleTransform _scaleTransform = new(1.0, 1.0);
    private readonly TranslateTransform _translateTransform = new(0, 0);
    private readonly TextBlock _zoomLabel;
    private readonly Button _ocrButton;
    private readonly Border _viewport;
    private Point _dragStart;
    private bool _isDragging;
    private double _zoom = 1.0;

    public ImageLightboxWindow(
        string imageId,
        BitmapSource imageSource,
        Action<string>? onTextExtracted = null,
        Action<string>? onDelete = null)
    {
        _imageId = imageId;
        _onTextExtracted = onTextExtracted;
        _onDelete = onDelete;

        Title = $"Image Viewer ({(imageId.Length > 8 ? imageId[..8] : imageId)})";
        Width = 980;
        Height = 620;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14));
        Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5));

        Native.Attach(this, cloakUntilRendered: false);
        SourceInitialized += (_, _) => ClampToWorkArea();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.OemPlus || e.Key == Key.Add) { SetZoom(_zoom * 1.25); e.Handled = true; }
            else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) { SetZoom(_zoom / 1.25); e.Handled = true; }
            else if (e.Key == Key.D0 || e.Key == Key.NumPad0) { ResetZoom(); e.Handled = true; }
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
        var zoomOutBtn = MakeButton("−", "Zoom out", () => SetZoom(_zoom / 1.25));
        _zoomLabel = new TextBlock
        {
            Text = "100%",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0),
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5))
        };
        var zoomInBtn = MakeButton("+", "Zoom in", () => SetZoom(_zoom * 1.25));
        var resetBtn = MakeButton("Reset", "Reset zoom (0)", ResetZoom);
        resetBtn.Margin = new Thickness(8, 0, 0, 0);
        leftControls.Children.Add(zoomOutBtn);
        leftControls.Children.Add(_zoomLabel);
        leftControls.Children.Add(zoomInBtn);
        leftControls.Children.Add(resetBtn);
        DockPanel.SetDock(leftControls, Dock.Left);
        barDock.Children.Add(leftControls);

        var rightControls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _ocrButton = MakeButton("Image to Text", "Extract text from image (OCR)", async () => await RunOcrAsync(), isAccent: true);
        if (_onTextExtracted != null)
        {
            _ocrButton.Margin = new Thickness(0, 0, 8, 0);
            rightControls.Children.Add(_ocrButton);
        }

        var saveBtn = MakeButton("Save", "Save original image", async () => await SaveOriginalAsync());
        saveBtn.Margin = new Thickness(0, 0, 8, 0);
        rightControls.Children.Add(saveBtn);

        if (_onDelete != null)
        {
            var deleteBtn = MakeButton("Delete", "Delete attachment and image", () =>
            {
                _onDelete(_imageId);
                Close();
            }, isDanger: true);
            rightControls.Children.Add(deleteBtn);
        }

        DockPanel.SetDock(rightControls, Dock.Right);
        barDock.Children.Add(rightControls);

        toolbar.Child = barDock;
        Grid.SetRow(toolbar, 0);
        root.Children.Add(toolbar);

        // Zoomable / pannable viewport
        var transformGroup = new TransformGroup();
        transformGroup.Children.Add(_scaleTransform);
        transformGroup.Children.Add(_translateTransform);

        var img = new Image
        {
            Source = imageSource,
            Stretch = Stretch.Uniform,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = transformGroup
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

        _viewport = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x11)),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            Child = img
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

    private void ResetZoom()
    {
        _zoom = 1.0;
        _scaleTransform.ScaleX = 1.0;
        _scaleTransform.ScaleY = 1.0;
        _translateTransform.X = 0;
        _translateTransform.Y = 0;
        _zoomLabel.Text = "100%";
    }

    private async Task RunOcrAsync()
    {
        if (_onTextExtracted == null) return;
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
            _onTextExtracted(text);
            Close();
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
