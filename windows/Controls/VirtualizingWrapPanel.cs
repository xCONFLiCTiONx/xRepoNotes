using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace xRepoNotes.Controls;

public class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    private Size _extent = new(0, 0);
    private Size _viewport = new(0, 0);
    private Point _offset = new(0, 0);
    private ScrollViewer? _scrollOwner;

    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get => _scrollOwner; set => _scrollOwner = value; }

    public static readonly DependencyProperty ItemWidthProperty =
        DependencyProperty.Register(nameof(ItemWidth), typeof(double), typeof(VirtualizingWrapPanel),
            new FrameworkPropertyMetadata(312.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemHeightProperty =
        DependencyProperty.Register(nameof(ItemHeight), typeof(double), typeof(VirtualizingWrapPanel),
            new FrameworkPropertyMetadata(287.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double ItemWidth
    {
        get => (double)GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => (double)GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = GetItemCount();
        if (count == 0)
        {
            SetExtent(new Size(0, 0));
            SetViewport(new Size(
                double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width) ? 0 : availableSize.Width,
                double.IsInfinity(availableSize.Height) || double.IsNaN(availableSize.Height) ? 0 : availableSize.Height));
            return new Size(0, 0);
        }

        double width = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width) || availableSize.Width <= 0
            ? 1000
            : availableSize.Width;

        int itemsPerRow = Math.Max(1, (int)Math.Floor(width / ItemWidth));
        int totalRows = (int)Math.Ceiling((double)count / itemsPerRow);

        double totalHeight = totalRows * ItemHeight;
        double totalWidth = itemsPerRow * ItemWidth;

        double viewportWidth = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width) ? totalWidth : availableSize.Width;
        double viewportHeight = double.IsInfinity(availableSize.Height) || double.IsNaN(availableSize.Height) ? totalHeight : availableSize.Height;

        SetExtent(new Size(totalWidth, totalHeight));
        SetViewport(new Size(viewportWidth, viewportHeight));

        double visibleY = Math.Max(0, Math.Min(_offset.Y, Math.Max(0, totalHeight - viewportHeight)));
        int firstVisibleRow = Math.Max(0, (int)Math.Floor(visibleY / ItemHeight) - 1);
        int lastVisibleRow = Math.Min(totalRows - 1, (int)Math.Ceiling((visibleY + viewportHeight) / ItemHeight) + 1);

        if (firstVisibleRow > lastVisibleRow)
        {
            firstVisibleRow = 0;
            lastVisibleRow = totalRows - 1;
        }

        int firstIndex = Math.Max(0, firstVisibleRow * itemsPerRow);
        int lastIndex = Math.Min(count - 1, (lastVisibleRow + 1) * itemsPerRow - 1);

        var generator = ItemContainerGenerator;
        if (generator != null && firstIndex <= lastIndex)
        {
            var startPos = generator.GeneratorPositionFromIndex(firstIndex);
            int childIndex = (startPos.Offset == 0) ? startPos.Index : startPos.Index + 1;

            using (generator.StartAt(startPos, GeneratorDirection.Forward, true))
            {
                for (int i = firstIndex; i <= lastIndex; i++)
                {
                    bool isNewlyRealized;
                    var child = (UIElement)generator.GenerateNext(out isNewlyRealized);
                    if (isNewlyRealized)
                    {
                        if (childIndex >= InternalChildren.Count)
                            AddInternalChild(child);
                        else
                            InsertInternalChild(childIndex, child);
                        generator.PrepareItemContainer(child);
                    }
                    child.Measure(new Size(ItemWidth, ItemHeight));
                    childIndex++;
                }
            }

            CleanUpItems(firstIndex, lastIndex);
        }

        double desiredWidth = double.IsInfinity(availableSize.Width) ? totalWidth : availableSize.Width;
        double desiredHeight = double.IsInfinity(availableSize.Height) ? totalHeight : Math.Min(availableSize.Height, totalHeight);

        return new Size(
            double.IsNaN(desiredWidth) || double.IsInfinity(desiredWidth) ? 0 : Math.Max(0, desiredWidth),
            double.IsNaN(desiredHeight) || double.IsInfinity(desiredHeight) ? 0 : Math.Max(0, desiredHeight));
    }

    private int GetItemCount()
    {
        var itemsControl = ItemsControl.GetItemsOwner(this);
        return itemsControl?.Items.Count ?? 0;
    }

    private void CleanUpItems(int firstIndex, int lastIndex)
    {
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        if (generator == null) return;

        for (int i = children.Count - 1; i >= 0; i--)
        {
            var child = children[i];
            var pos = new GeneratorPosition(i, 0);
            int itemIndex = generator.IndexFromGeneratorPosition(pos);
            if (itemIndex < firstIndex || itemIndex > lastIndex)
            {
                generator.Remove(pos, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = GetItemCount();
        if (count == 0) return finalSize;

        int itemsPerRow = Math.Max(1, (int)Math.Floor(finalSize.Width / ItemWidth));
        double totalRowWidth = Math.Min(finalSize.Width, itemsPerRow * ItemWidth);
        double startX = Math.Max(0, (finalSize.Width - totalRowWidth) / 2);

        var generator = ItemContainerGenerator;
        if (generator == null) return finalSize;

        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            int itemIndex = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            int row = itemIndex / itemsPerRow;
            int col = itemIndex % itemsPerRow;

            double x = startX + (col * ItemWidth);
            double y = row * ItemHeight - _offset.Y;

            child.Arrange(new Rect(x, y, ItemWidth, ItemHeight));
        }

        return finalSize;
    }

    public void LineUp() => SetVerticalOffset(_offset.Y - 32);
    public void LineDown() => SetVerticalOffset(_offset.Y + 32);
    public void PageUp() => SetVerticalOffset(_offset.Y - _viewport.Height);
    public void PageDown() => SetVerticalOffset(_offset.Y + _viewport.Height);
    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - 64);
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + 64);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }

    public void SetHorizontalOffset(double offset) { }

    public void SetVerticalOffset(double offset)
    {
        double maxOffset = Math.Max(0, _extent.Height - _viewport.Height);
        offset = Math.Max(0, Math.Min(offset, maxOffset));

        if (Math.Abs(_offset.Y - offset) > 0.01)
        {
            _offset.Y = offset;
            InvalidateMeasure();
            _scrollOwner?.InvalidateScrollInfo();
        }
    }

    public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;

    private void SetExtent(Size size)
    {
        if (_extent != size)
        {
            _extent = size;
            _scrollOwner?.InvalidateScrollInfo();
        }
    }

    private void SetViewport(Size size)
    {
        if (_viewport != size)
        {
            _viewport = size;
            _scrollOwner?.InvalidateScrollInfo();
        }
    }
}
