using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

using Hardcodet.Wpf.TaskbarNotification;

using SunSharpUtils;

namespace Dashboard;

public sealed class TrayIcon : TaskbarIcon
{
    private readonly Window w;

    public TrayIcon(Window w)
    {
        this.Visibility = Visibility.Hidden;
        this.w = w;

        this.ToolTipText = w.Title;

        var icon = new BitmapImage(new("pack://application:,,,/Assets/Icon.ico"));
        this.IconSource = icon;

        this.ContextMenu = new();
        {
            var mi = new MenuItem()
            {
                Header = "Shutdown",
            };
            mi.Click += (o, e) => Err.HandleDuring(Common.Shutdown);
            this.ContextMenu.Items.Add(mi);
        }

        w.KeyDown += (o, e) => Err.HandleDuring(() =>
        {
            if (e.Key==Key.Escape) w.Close();
        });
        w.Closing += (o, e) => Err.HandleDuring(() =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                Common.Shutdown();
                return;
            }
            this.ShowIco();
            e.Cancel = true;
        });
        // On Win10, the icon remains in the tray after the process shuts down
        // On Win11 this is no longer an issue, but might as well dispose properly
        //TODO https://github.com/hardcodet/wpf-notifyicon/issues/122
        // - Remove Dispatcher call
        Common.OnShutdown += _ => this.Dispatcher.BeginInvoke(() => Err.HandleDuring(this.Dispose));

        this.NoLeftClickDelay = true;
        this.LeftClickCommand = new DummyCommand(this.ShowWin);
    }

    public void ShowWin()
    {
        this.w.Show();
        this.Visibility = Visibility.Hidden;
        if (this.w.WindowState == WindowState.Minimized)
            this.w.WindowState = WindowState.Maximized;
        this.w.Focus();
    }

    public void ShowIco()
    {
        this.w.Hide();
        this.Visibility = Visibility.Visible;
    }

    private sealed class DummyCommand(Action body) : ICommand
    {
        event EventHandler? ICommand.CanExecuteChanged { add { } remove { } }

        Boolean ICommand.CanExecute(Object? parameter) => true;

        void ICommand.Execute(Object? parameter) => body();
    }

}
