using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QuickSuggest.Core;
using QuickSuggest.Native;

namespace QuickSuggest.UI;

public partial class SuggestionWindow : Window
{
    private IntPtr _hwnd = IntPtr.Zero;
    private readonly List<Border> _pills = new();
    private int _selectedIndex = -1;

    private static readonly SolidColorBrush NormalBg = new(System.Windows.Media.Color.FromArgb(0, 0, 0, 0));
    private static readonly SolidColorBrush HoverBg = new(System.Windows.Media.Color.FromRgb(58, 60, 70));
    private static readonly SolidColorBrush SelectedBg = new(System.Windows.Media.Color.FromRgb(74, 108, 224));
    private static readonly SolidColorBrush PrimaryText = new(System.Windows.Media.Color.FromRgb(244, 244, 247));
    private static readonly SolidColorBrush HintText = new(System.Windows.Media.Color.FromRgb(142, 146, 160));
    private static readonly SolidColorBrush SelectedHintText = new(System.Windows.Media.Color.FromRgb(215, 225, 255));
    private static readonly SolidColorBrush DividerBrush = new(System.Windows.Media.Color.FromArgb(65, 255, 255, 255));

    public event Action<int>? SuggestionClicked;
    public event Action<int>? SuggestionRightClicked;

    public IntPtr Handle => _hwnd;

    public SuggestionWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var helper = new WindowInteropHelper(this);
        _hwnd = helper.Handle;

        // Guarantee window NEVER takes focus and never appears in Alt+Tab or taskbar
        int exStyle = Win32.GetWindowLong(_hwnd, Win32.GWL_EXSTYLE);
        exStyle |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST;
        Win32.SetWindowLong(_hwnd, Win32.GWL_EXSTYLE, exStyle);

        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProc);
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Win32.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    public void EnsureHandleCreated()
    {
        if (_hwnd == IntPtr.Zero)
        {
            // Briefly create HWND offscreen without activating
            Left = -20000;
            Top = -20000;
            Opacity = 0;
            Show();
            Hide();
            Opacity = 1;
        }
    }

    public void ShowSuggestions(IReadOnlyList<SuggestionItem> items, bool isRtl, int selectedIndex, CaretAnchor anchor)
    {
        _selectedIndex = selectedIndex;
        ItemsPanel.FlowDirection = isRtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        ItemsPanel.Children.Clear();
        _pills.Clear();

        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                ItemsPanel.Children.Add(new Border
                {
                    Width = 1,
                    Height = 16,
                    Margin = new Thickness(2, 0, 2, 0),
                    Background = DividerBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            int idx = i;
            var item = items[i];

            var innerStack = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var wordBlock = new TextBlock
            {
                Text = item.Text,
                Foreground = PrimaryText,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontSize = isRtl ? 15.5 : 14.5,
                FontWeight = i == 0 ? FontWeights.Medium : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var indexBadge = new TextBlock
            {
                Text = (i + 1).ToString(),
                Foreground = i == selectedIndex ? SelectedHintText : HintText,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontSize = 10,
                Margin = new Thickness(6, 2, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Tag = "badge"
            };

            innerStack.Children.Add(wordBlock);
            innerStack.Children.Add(indexBadge);

            var pill = new Border
            {
                Child = innerStack,
                Padding = new Thickness(11, 5, 10, 5),
                CornerRadius = new CornerRadius(7),
                Background = i == selectedIndex ? SelectedBg : NormalBg,
                Cursor = System.Windows.Input.Cursors.Hand,
                Focusable = false,
                ToolTip = "Click to insert • Right-click to forget",
                Tag = idx
            };

            pill.MouseEnter += (_, _) =>
            {
                if (_selectedIndex != idx)
                    pill.Background = HoverBg;
            };
            pill.MouseLeave += (_, _) =>
            {
                pill.Background = _selectedIndex == idx ? SelectedBg : NormalBg;
            };
            pill.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                SuggestionClicked?.Invoke(idx);
            };
            pill.MouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                SuggestionRightClicked?.Invoke(idx);
            };

            _pills.Add(pill);
            ItemsPanel.Children.Add(pill);
        }

        if (!IsVisible)
            Show();

        UpdateLayout();
        PositionAtCaret(anchor, isRtl);
    }

    public void UpdateSelection(int selectedIndex)
    {
        _selectedIndex = selectedIndex;
        for (int i = 0; i < _pills.Count; i++)
        {
            bool isSel = i == selectedIndex;
            _pills[i].Background = isSel ? SelectedBg : NormalBg;
            if (_pills[i].Child is StackPanel sp)
            {
                foreach (var child in sp.Children)
                {
                    if (child is TextBlock tb && tb.Tag as string == "badge")
                        tb.Foreground = isSel ? SelectedHintText : HintText;
                }
            }
        }
    }

    private void PositionAtCaret(CaretAnchor anchor, bool isRtl)
    {
        if (_hwnd == IntPtr.Zero) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        int physW = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        int physH = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        int shadowPad = (int)Math.Round(10 * dpi.DpiScaleX);

        // Place directly above the caret (just like Windows 11 text suggestions)
        int x = isRtl
            ? (int)Math.Round(anchor.ScreenX - physW + shadowPad + 16)
            : (int)Math.Round(anchor.ScreenX - shadowPad - 4);
        int y = (int)Math.Round(anchor.ScreenY - physH + shadowPad - 6);

        // Clamp inside the current monitor's working area; flip below caret if near top edge
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)anchor.ScreenX, (int)anchor.ScreenY));
        var work = screen.WorkingArea;

        if (y < work.Top - shadowPad)
            y = (int)Math.Round(anchor.ScreenY + anchor.LineHeight - shadowPad + 6);

        if (x + physW - shadowPad > work.Right)
            x = work.Right - physW + shadowPad;
        if (x < work.Left - shadowPad)
            x = work.Left - shadowPad;
        if (y + physH - shadowPad > work.Bottom)
            y = work.Bottom - physH + shadowPad;

        Win32.SetWindowPos(
            _hwnd,
            Win32.HWND_TOPMOST,
            x, y, 0, 0,
            Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
    }

    public void HidePopup()
    {
        if (IsVisible)
            Hide();
    }
}
