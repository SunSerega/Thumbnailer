using System;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Dashboard;

public partial class ThumbCompareViewer : UserControl
{

    public ThumbCompareViewer() => this.InitializeComponent();

    public void Set(BitmapSource? source)
    {
        if (source is null)
            this.b.Child = null;
        else
        {
            this.b.Child = new Image() { Source = source };
            this.b.MaxWidth = source.Width;
            this.b.MaxHeight = source.Height;
        }
        this.HorizontalAlignment = HorizontalAlignment.Center;
        this.VerticalAlignment = VerticalAlignment.Center;
    }

    public void Reset()
    {
        this.b.Child = null;
        this.b.MaxWidth = Double.PositiveInfinity;
        this.b.MaxHeight = Double.PositiveInfinity;
        this.HorizontalAlignment = HorizontalAlignment.Stretch;
        this.VerticalAlignment = VerticalAlignment.Stretch;
    }

}
