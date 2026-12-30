using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Dashboard.Settings;

using SunSharpUtils;
using SunSharpUtils.Ext.Linq;
using SunSharpUtils.WPF;

namespace Dashboard;

public partial class FileChooser : Window
{
    public FileChooser(Action<IEnumerable<String>> on_confirm)
    {
        this.InitializeComponent();
        this.Owner = WPFCommon.CurrentApp!.MainWindow;

        void reset_dialog_location()
        {
            var currentScreen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            var workingArea = currentScreen.WorkingArea;
            this.Left = workingArea.Left + (workingArea.Width - this.ActualWidth) / 2;
            this.Top = workingArea.Top + (workingArea.Height - this.ActualHeight) / 2;
        }

        SizeChanged += (o, e) => Err.HandleDuring(reset_dialog_location);
        LocationChanged += (o, e) => Err.HandleDuring(reset_dialog_location);

        if (!File.Exists(GlobalSettings.Instance.LastComparedFile))
            GlobalSettings.Instance.LastComparedFile = null;
        if (GlobalSettings.Instance.LastComparedFile != null)
        {
            this.tb_choise.Text = GlobalSettings.Instance.LastComparedFile;
            this.tb_choise.SelectAll();
        }
        this.tb_choise.Focus();

        void confirm(IEnumerable<String> res)
        {
            on_confirm(res);
            this.Close();
        }

        this.b_open_system_chooser.Click += (o, e) => Err.HandleDuring(() =>
        {
            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Open File",
                Filter = $"Supported files|{GlobalSettings.Instance.AllowedExtensions.Select(ext => "*."+ext).JoinToString(';')}|All files|*.*",
                Multiselect = true,
            };

            {
                var path = this.tb_choise.Text;
                while (true)
                {
                    path = Path.GetDirectoryName(path);
                    if (path is null)
                    {
                        openFileDialog.InitialDirectory = Path.GetDirectoryName(GlobalSettings.Instance.LastComparedFile);
                        break;
                    }
                    if (Directory.Exists(path))
                    {
                        openFileDialog.InitialDirectory = path;
                        break;
                    }
                }
            }

            if (openFileDialog.ShowDialog() != true)
                return;

            confirm(openFileDialog.FileNames);
            e.Handled = true;
        });

        KeyDown += (o, e) => Err.HandleDuring(() =>
        {
            if (e.Key == Key.Enter)
            {
                var path = this.tb_choise.Text;

                if (!File.Exists(path) && !Directory.Exists(path))
                {
                    CustomMessageBox.ShowOK("File/Dir does not exist", path, owner: this);
                    return;
                }

                confirm(Enumerable.Repeat(path, 1));
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                this.Close();
                e.Handled = true;
            }
        });

    }
}

public sealed class SquareDecorator : Decorator
{

    protected override Size MeasureOverride(Size constraint)
    {
        if (this.Child is null)
            return default;
        var len = Math.Min(constraint.Width, constraint.Height);

        this.Child.Measure(new(len, len));
        len = Math.Max(this.Child.DesiredSize.Width, this.Child.DesiredSize.Height);

        return new(len, len);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var len = Math.Min(arrangeSize.Width, arrangeSize.Height);

        this.Child?.Arrange(new(
            (arrangeSize.Width-len)/2, (arrangeSize.Height-len)/2,
            len, len
        ));

        return new(len, len);
    }

}
