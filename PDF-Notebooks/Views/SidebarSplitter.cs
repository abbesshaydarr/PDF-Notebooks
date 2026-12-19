using System;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace PDF_Notebooks.Views;

/// <summary>
/// Lightweight horizontal resize handle placed on the right edge of a sidebar.
/// </summary>
public sealed class SidebarSplitter : Grid
{
    private readonly Rectangle _line;
    private readonly Brush _idleBrush = new SolidColorBrush(Colors.Black);
    private Brush? _activeBrush;
    private bool _isDragging;
    private bool _isHovered;
    private double _lastPointerX;

    public event EventHandler<double>? DragDelta;

    public SidebarSplitter()
    {
        Width = 6;
        HorizontalAlignment = HorizontalAlignment.Right;
        Background = new SolidColorBrush(Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);

        _line = new Rectangle
        {
            Width = 1,
            HorizontalAlignment = HorizontalAlignment.Right,
            Fill = _idleBrush,
            Opacity = 0.3,
            IsHitTestVisible = false
        };
        Children.Add(_line);

        PointerEntered += (_, _) =>
        {
            _isHovered = true;
            UpdateVisualState();
        };
        PointerExited += (_, _) =>
        {
            _isHovered = false;
            UpdateVisualState();
        };
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += (_, _) => EndDrag();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _isDragging = CapturePointer(e.Pointer);
        _lastPointerX = e.GetCurrentPoint(null).Position.X;
        UpdateVisualState();
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        double currentX = e.GetCurrentPoint(null).Position.X;
        double delta = currentX - _lastPointerX;
        _lastPointerX = currentX;
        if (Math.Abs(delta) > 0.01)
            DragDelta?.Invoke(this, delta);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        ReleasePointerCapture(e.Pointer);
        EndDrag();
        e.Handled = true;
    }

    private void EndDrag()
    {
        _isDragging = false;
        UpdateVisualState();
    }

    private void UpdateVisualState()
    {
        bool active = _isDragging || _isHovered;
        if (active)
        {
            _activeBrush ??= Application.Current.Resources.TryGetValue("AppAccentBrush", out object? res) && res is Brush b
                ? b
                : new SolidColorBrush(Colors.CornflowerBlue);
            _line.Fill = _activeBrush;
            _line.Width = 2;
            _line.Opacity = _isDragging ? 1.0 : 0.75;
        }
        else
        {
            _line.Fill = _idleBrush;
            _line.Width = 1;
            _line.Opacity = 0.3;
        }
    }
}
