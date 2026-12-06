using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace LGULauncher;

/// <summary>Dark title bar + dark replacements for MessageBox and list pickers.</summary>
internal static class Dark
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void ApplyTitleBar(Window w)
    {
        void Apply()
        {
            var h = new WindowInteropHelper(w).Handle;
            int on = 1;
            if (DwmSetWindowAttribute(h, 20, ref on, sizeof(int)) != 0)   // Win10 20H1+ / Win11
                DwmSetWindowAttribute(h, 19, ref on, sizeof(int));        // older Win10 builds
            int caption = 0x00221914; // #141922 (COLORREF 0x00BBGGRR) - Win11 only, ignored elsewhere
            DwmSetWindowAttribute(h, 35, ref caption, sizeof(int));
            int text = 0x00F2ECE8;    // #E8ECF2
            DwmSetWindowAttribute(h, 36, ref text, sizeof(int));
        }

        if (new WindowInteropHelper(w).Handle != IntPtr.Zero) Apply();
        else w.SourceInitialized += (_, _) => Apply();
    }

    private static Window NewWindow(Window? owner, string title)
    {
        var win = new Window
        {
            Title = title,
            Owner = owner,
            Icon = owner?.Icon,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 380,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Background = (Brush)Application.Current.FindResource("SolidPanelBrush"),
            Foreground = (Brush)Application.Current.FindResource("TextBrush")
        };
        ApplyTitleBar(win);
        return win;
    }

    private static StackPanel ButtonRow(IReadOnlyList<string> labels, Action<int> onClick)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(24, 0, 24, 20)
        };
        // Index 0 is the primary action and sits on the right.
        for (int i = labels.Count - 1; i >= 0; i--)
        {
            int idx = i;
            var b = new Button
            {
                Content = labels[i],
                MinWidth = 90,
                Margin = new Thickness(i == labels.Count - 1 ? 0 : 8, 0, 0, 0),
                IsDefault = i == 0,
                IsCancel = i == labels.Count - 1 && labels.Count > 1
            };
            if (i == 0) b.Style = (Style)Application.Current.FindResource("PrimaryButton");
            b.Click += (_, _) => onClick(idx);
            row.Children.Add(b);
        }
        return row;
    }

    /// <summary>Shows a message with buttons. Returns the clicked button's index (0 = first), or -1 if closed.</summary>
    public static int Ask(Window? owner, string title, string message, params string[] buttons)
    {
        var win = NewWindow(owner, title);
        int result = -1;
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 460,
            Margin = new Thickness(24, 22, 24, 18)
        });
        panel.Children.Add(ButtonRow(buttons, i => { result = i; win.Close(); }));
        win.Content = panel;
        win.ShowDialog();
        return result;
    }

    public static bool Confirm(Window? owner, string title, string message, string yes = "Yes", string no = "No") =>
        Ask(owner, title, message, yes, no) == 0;

    public static void Info(Window? owner, string title, string message) =>
        Ask(owner, title, message, "OK");

    /// <summary>Lets the user choose one item from a list. Returns its index or -1 if cancelled.</summary>
    public static int Choose(Window? owner, string title, string header, IList<string> items, string okText = "OK")
    {
        var win = NewWindow(owner, title);
        win.Width = 560;
        win.SizeToContent = SizeToContent.Height;
        int result = -1;

        var list = new ListBox
        {
            ItemsSource = items,
            SelectedIndex = 0,
            MaxHeight = 260,
            Margin = new Thickness(24, 0, 24, 14)
        };
        void Accept() { if (list.SelectedIndex >= 0) { result = list.SelectedIndex; win.Close(); } }
        list.MouseDoubleClick += (_, _) => Accept();

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = header,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24, 22, 24, 12)
        });
        panel.Children.Add(list);
        panel.Children.Add(ButtonRow(new[] { okText, "Cancel" }, i => { if (i == 0) Accept(); else win.Close(); }));
        win.Content = panel;
        win.ShowDialog();
        return result;
    }
}
