using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

using SunSharpUtils;
using SunSharpUtils.Ext.Linq;
using SunSharpUtils.Threading;

namespace Dashboard;

public partial class JobList : Window
{
    //[ThreadStatic]
    //public static TextBlock? t1, t2;

    public JobList(CustomThreadPool thr_pool)
    {
        this.InitializeComponent();
        //t1 = temp1;
        //t2 = temp2;

        var wjl = new WorkingJobList(thr_pool.MaxJobCount);
        this.b_wjl_cont.Child = wjl;

        KeyDown += (o, e) => Err.HandleDuring(() =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                this.Close();
                e.Handled = true;
            }
        });

        var is_open = true;
        var change_wh = new System.Threading.ManualResetEventSlim(false);
        Closed += (o, e) => Err.HandleDuring(() =>
        {
            is_open = false;
            change_wh.Set();
        });

        new System.Threading.Thread(() => Err.HandleDuring(() => thr_pool.ObserveLoop(change_wh.Set, observer =>
        {
            var pending_tb_map = new Dictionary<CustomThreadPool.ThreadPoolJobHeader, Stack<TextBlock>>();

            while (is_open)
            {
                change_wh.Wait();
                change_wh.Reset();
                var next_update_time = DateTime.Now + TimeSpan.FromSeconds(1)/60;

                try
                {
                    this.Dispatcher.Invoke(() => observer.GetChanges(
                        on_rem_pending: (old_pending, ind) =>
                        {
                            if (!pending_tb_map.TryGetValue(old_pending, out var tb_st))
                                throw new InvalidOperationException();
                            if (!tb_st.TryPop(out var tb))
                                throw new InvalidOperationException();
                            if (tb_st.Count==0)
                                if (!pending_tb_map.Remove(old_pending))
                                    throw new InvalidOperationException();
                            var b = wjl.HeaderBrush[ind];
                            tb.Background = b;
                            var c = b.Color;

                            // https://stackoverflow.com/a/69869976/9618919
                            var Ys = (
                                Math.Pow(c.R/255.0, 2.2) * 0.2126 +
                                Math.Pow(c.G/255.0, 2.2) * 0.7152 +
                                Math.Pow(c.B/255.0, 2.2) * 0.0722
                            );
                            tb.Foreground = Ys > 0.36 ? Brushes.Black : Brushes.White;

                            _ = Task.Run(async () =>
                            {
                                await Task.Delay(TimeSpan.FromSeconds(10));
                                var anim = new DoubleAnimation
                                {
                                    EasingFunction = new ExponentialEase()
                                    {
                                        EasingMode = EasingMode.EaseOut,
                                    },
                                    From = tb.ActualHeight,
                                    To = 0,
                                    Duration = TimeSpan.FromSeconds(0.5),
                                };
                                anim.Completed += (o, e) => Err.HandleDuring(() =>
                                {
                                    var tb_ind = this.sp_pending.Children.IndexOf(tb);
                                    if (tb_ind == -1) throw new InvalidOperationException();
                                    this.sp_pending.Children.RemoveAt(tb_ind);
                                });
                                tb.BeginAnimation(HeightProperty, anim);
                            }).HandleException();

                        },
                        on_add_pending: (new_pending, name, _) =>
                        {
                            var tb = new TextBlock
                            {
                                Text = name,
                                Margin = new Thickness(2),
                                Background = Brushes.LightGray,
                            };
                            if (pending_tb_map.TryGetValue(new_pending, out var tb_st))
                                tb_st.Push(tb);
                            else
                                pending_tb_map.Add(new_pending, new Stack<TextBlock>([tb]));
                            this.sp_pending.Children.Insert(0, tb);

                            tb.Measure(new(Double.PositiveInfinity, Double.PositiveInfinity));
                            var anim = new DoubleAnimation
                            {
                                EasingFunction = new ExponentialEase()
                                {
                                    EasingMode = EasingMode.EaseOut,
                                },
                                From = 0,
                                To = tb.DesiredSize.Height,
                                Duration = TimeSpan.FromSeconds(0.5),
                            };
                            tb.BeginAnimation(HeightProperty, anim);

                        },
                        on_worker_accepted: (ind, name, thr) =>
                        {
                            wjl.ChangeJob(ind, name);
                        },
                        on_sub_job_changed: (ind, new_sub_job) =>
                        {
                            wjl.ChangeSubJob(ind, new_sub_job);
                        },
                        on_finished: ind =>
                        {
                            wjl.ChangeJob(ind, null);
                        }
                    ));
                }
                catch when (Common.IsShuttingDown)
                {
                    return;
                }

                var wait_span = next_update_time - DateTime.Now;
                if (wait_span > TimeSpan.Zero)
                    System.Threading.Thread.Sleep(wait_span);
            }

        })))
        {
            IsBackground = true,
            Name = $"Job list observation",
        }.Start();

    }

}

public sealed class WorkingJobList : FrameworkElement
{
    private readonly SolidColorBrush[] header_brushes;

    private readonly Line[] hor_lines;
    private readonly Line[] ver_lines;
    private readonly Rectangle[] header_rects;
    private readonly (TextBlock name, TextBlock sub_job)[] content_tbs;
    private readonly Visual[] all_visuals;

    private static Line MakeLine() => new()
    {
        Stroke = Brushes.Black,
        StrokeThickness = 1,
    };
    private static TextBlock MakeTB() => new()
    {
        Padding = new Thickness(2),
        Background = Brushes.LightGray,
    };

    public WorkingJobList(Int32 max_jobs)
    {

        this.header_brushes = Enumerable.Range(0, max_jobs).Select(i => new SolidColorBrush(
            ColorExtensions.FromAHSB(255, i/(Double)max_jobs, 1, 1)
        )).ToArray();

        this.hor_lines = Enumerable.Range(0, max_jobs-1).Select(_ => MakeLine()).ToArray();
        this.ver_lines = Enumerable.Range(0, 2).Select(_ => MakeLine()).ToArray();
        this.header_rects = this.header_brushes.ToArray(b => new Rectangle { Fill = b });
        this.content_tbs = Enumerable.Range(0, max_jobs).Select(_ => (MakeTB(), MakeTB())).ToArray();

        this.all_visuals = Enumerable.Empty<UIElement>()
            .Concat(this.header_rects)
            .Concat(this.content_tbs.Select(t => t.name))
            .Concat(this.content_tbs.Select(t => t.sub_job))
            .Concat(this.hor_lines)
            .Concat(this.ver_lines)
            .ToArray();
        foreach (var v in this.all_visuals)
        {
            this.AddLogicalChild(v);
            this.AddVisualChild(v);
        }

        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }
    [Obsolete("Use constructor with max_jobs")]
    public WorkingJobList() : this(Environment.ProcessorCount+1) { }

    public readonly struct HeaderBrushList(WorkingJobList root) : IReadOnlyList<SolidColorBrush>
    {
        private readonly SolidColorBrush[] a = root.header_brushes;

        public readonly SolidColorBrush this[Int32 i] => this.a[i];

        public readonly Int32 Count => this.a.Length;

        public readonly IEnumerator<SolidColorBrush> GetEnumerator() => this.a.AsEnumerable().GetEnumerator();

        readonly IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

    }
    public HeaderBrushList HeaderBrush => new(this);

    public void ChangeJob(Int32 ind, String? name)
    {
        if (this.content_tbs[ind].name.DesiredSize.Width >= this.max_name_w)
            this.InvalidateMeasure();
        this.content_tbs[ind].name.Text = name??"";
        this.content_tbs[ind].name.Background =
            name is null ? Brushes.LightGray : Brushes.Transparent;
        if (name is null) this.ChangeSubJob(ind, null);
    }

    public void ChangeSubJob(Int32 ind, String? sub_job)
    {
        if (this.content_tbs[ind].sub_job.DesiredSize.Width >= this.max_sub_job_w)
            this.InvalidateMeasure();
        this.content_tbs[ind].sub_job.Text = sub_job??"";
        this.content_tbs[ind].sub_job.Background =
            sub_job is null ? Brushes.LightGray : Brushes.Transparent;
    }

    protected override Int32 VisualChildrenCount => this.all_visuals.Length;
    protected override Visual GetVisualChild(Int32 i) => this.all_visuals[i];

    private Int32 max_header_w = 0;
    private Double max_name_w = 0;
    private Double max_sub_job_w = 0;
    protected override Size MeasureOverride(Size sz)
    {
        //var sw = Stopwatch.StartNew();
        var inf_sz = new Size(Double.PositiveInfinity, Double.PositiveInfinity);

        this.max_header_w = 0;
        this.max_name_w = 0;
        this.max_sub_job_w = 0;

        foreach (var (name_tb, sub_job_tb) in this.content_tbs)
        {

            name_tb.Measure(inf_sz);
            sub_job_tb.Measure(inf_sz);

            if (name_tb.DesiredSize.Width>this.max_name_w)
                this.max_name_w = name_tb.DesiredSize.Width;
            if (sub_job_tb.DesiredSize.Width>this.max_sub_job_w)
                this.max_sub_job_w = sub_job_tb.DesiredSize.Width;

            var h = (Int32)Math.Ceiling(Math.Max(name_tb.DesiredSize.Height, sub_job_tb.DesiredSize.Height));
            if (h > this.max_header_w)
                this.max_header_w = h;

        }
        //foreach (var (name_tb, sub_job_tb) in content_tbs)
        //{
        //    name_tb.Measure(new(max_name_w, max_header_w));
        //    sub_job_tb.Measure(new(max_name_w, max_header_w));
        //}

        foreach (var header_r in this.header_rects)
        {
            header_r.Width = this.max_header_w;
            header_r.Height = this.max_header_w;
            //header_r.Measure(new(max_header_w,max_header_w));
        }

        sz = new(
            Math.Min(this.max_header_w+1+this.max_name_w+1+this.max_sub_job_w, sz.Width),
            (this.max_header_w+1)*this.content_tbs.Length - 1
        );
        //JobList.t1!.Text = sw.Elapsed.ToString();
        return sz;
    }

    protected override Size ArrangeOverride(Size sz)
    {
        //var sw = Stopwatch.StartNew();
        var header_w = this.max_header_w;
        var name_w = this.max_name_w;
        var sub_job_w = this.max_sub_job_w;

        {
            var extra_w = sz.Width - (this.max_header_w+1+this.max_name_w+1+this.max_sub_job_w);
            var w_diff = sub_job_w - name_w;

            if (extra_w!=0 && w_diff!=0)
            {
                var s_extra = Math.Sign(extra_w);
                var d = s_extra * Math.Min(Math.Abs(extra_w), Math.Abs(w_diff));
                if (s_extra == Math.Sign(w_diff))
                    name_w += d;
                else
                    sub_job_w += d;
                extra_w -= d;
            }

            {
                var d = extra_w/2;
                name_w += d;
                sub_job_w += d;
            }
        }

        name_w = Math.Ceiling(name_w);
        sub_job_w = Math.Ceiling(sub_job_w);

        {
            var name_x = header_w;
            name_x += 1;
            var sub_job_x = name_x + name_w;
            sub_job_x += 1;

            this.ver_lines[0].X1 = name_x; this.ver_lines[0].Y1 = 0;
            this.ver_lines[0].X2 = name_x; this.ver_lines[0].Y2 = sz.Height;
            //sw.Stop();
            this.ver_lines[0].Arrange(new(sz));
            //sw.Start();

            this.ver_lines[1].X1 = sub_job_x; this.ver_lines[1].Y1 = 0;
            this.ver_lines[1].X2 = sub_job_x; this.ver_lines[1].Y2 = sz.Height;
            //sw.Stop();
            this.ver_lines[1].Arrange(new(sz));
            //sw.Start();

            var y = 0;
            foreach (var (header_r, (name_tb, sub_job_tb)) in this.header_rects.Zip(this.content_tbs))
            {
                //sw.Stop();
                header_r.Arrange(new(0, y, header_w, header_w));
                name_tb.Arrange(new(name_x, y, name_w, header_w));
                sub_job_tb.Arrange(new(sub_job_x, y, sub_job_w, header_w));
                //sw.Start();
                y += header_w+1;
            }
        }

        {
            var y = 0;
            foreach (var l in this.hor_lines)
            {
                y += header_w+1;
                l.Y1 = y; l.X1 = 0;
                l.Y2 = y; l.X2 = sz.Width;
                //sw.Stop();
                l.Arrange(new(sz));
                //sw.Start();
            }
        }

        sz = new(
            header_w +1+ name_w +1+ sub_job_w,
            (this.max_header_w+1)*this.content_tbs.Length - 1
        );
        //JobList.t2!.Text = sw.Elapsed.ToString();
        return sz;
    }

}
