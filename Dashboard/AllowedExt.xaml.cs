using System;

using System.Windows.Controls;

using SunSharpUtils;

namespace Dashboard;

public partial class AllowedExt : UserControl
{
    [Obsolete("Only for designer")]
    public AllowedExt() => this.InitializeComponent();

    public AllowedExt(String ext, Action on_reinstalled, Action on_removed)
    {
        this.InitializeComponent();
        this.tb_name.Text = ext;
        this.b_reinstall.Click += (o, e) => Err.HandleDuring(on_reinstalled);

        this.b_delete.Click += (o, e) => Err.HandleDuring(on_removed);

    }

    public String ExtName => this.tb_name.Text;

}
