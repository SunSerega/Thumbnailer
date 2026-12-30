using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;

using Dashboard.Settings;

using SunSharpUtils;
using SunSharpUtils.Ext.Linq;
using SunSharpUtils.Threading;
using SunSharpUtils.WPF;

namespace Dashboard;

//TODO Github workflow to fix tabs=>spaces and line breaks?
// - And ofc build all of this

public partial class MainWindow : Window
{
    public readonly TrayIcon tray_icon;
    public Boolean shutdown_triggered = false;

    public MainWindow()
    {
        try
        {
            this.InitializeComponent();

            this.tray_icon = new(this);

            var (main_thr_pool, pipe) = this.LogicInit();

            if (this.shutdown_triggered)
                Common.Shutdown();
            if (Common.IsShuttingDown)
                return;

            this.SetUpJobCount(main_thr_pool);

            this.SetUpCacheCapInfo();

            this.allowed_ext_list.AddFromSettings();

            this.LoadThumbGenerator(main_thr_pool, thumb_gen =>
            {
                pipe.AddThumbGen(thumb_gen);

                AllowedExtInstaller.SetThumbGen(thumb_gen);

                this.SetUpCacheFillInfo(thumb_gen, main_thr_pool);

                this.SetUpThumbCompare(thumb_gen, pipe);

                pipe.StartThrowingUndefinedCommand();
            });

        }
        catch (Exception e)
        {
            Err.Handle(e);
            Environment.Exit(-1);
        }

    }

    private (CustomThreadPool, CommandsPipe) LogicInit()
    {

        CLArgs.Load(this);

        var main_thr_pool = new CustomThreadPool(Environment.ProcessorCount+1);
        /**
        main_thr_pool.AddJob("inf inc", change_sub_job =>
        {
            Thread.CurrentThread.IsBackground = true;
            var i = 0;
            while (true)
                change_sub_job($"{++i}");
        });
        /**/
        /**
        for (int i = 0; i < 11; i++)
        {
            var id = i;
            void job(Action<string?> change_sub_job)
            {
                System.Threading.Thread.CurrentThread.IsBackground = true;
                change_sub_job("waiting...");
                System.Threading.Thread.Sleep(1000);
                change_sub_job(null);
                main_thr_pool.AddJob($"phoenix job [{id}]", job);
            }
            main_thr_pool.AddJob($"phoenix job [{id}]", job);
        }
        /**/

        var pipe = new CommandsPipe();

        // After initializing pipe, to make sure older process is already dead
        {
            const String file_lock_name = @".lock";
            var file_lock = File.Create(file_lock_name);
            Common.OnShutdown += _ => Err.HandleDuring(() =>
            {
                file_lock.Close();
                File.Delete(file_lock_name);
            });
        }

        return (main_thr_pool, pipe);
    }

    private void SetUpJobCount(CustomThreadPool main_thr_pool)
    {
        this.slider_want_job_count.ValueChanged += (o, e) => Err.HandleDuring(() =>
        {
            var c = (Int32)e.NewValue;
            main_thr_pool.SetJobCount(c);
            GlobalSettings.Instance.MaxJobCount = c;
        });
        this.slider_want_job_count.Value = GlobalSettings.Instance.MaxJobCount;

        this.slider_active_job_count.Maximum = main_thr_pool.MaxJobCount;
        main_thr_pool.ActiveJobsCountChanged += () =>
            this.Dispatcher.BeginInvoke(() => Err.HandleDuring(() =>
                this.slider_active_job_count.Value = main_thr_pool.ActiveJobsCount
            ));

        var pending_jobs_count_updater = new DelayedUpdater(new()
        {
            Update = () =>
            {
                var c2 = main_thr_pool.PendingUniqueJobCount;
                var c1 = main_thr_pool.PendingJobCount;
                this.Dispatcher.Invoke(() => this.tb_pending_jobs_count.Text = $"{c1} ({c2} unique)");
            },
            Description = "Pending jobs count update",
            IsBackground = true,
        });
        main_thr_pool.PendingJobCountChanged += () =>
            pending_jobs_count_updater.TriggerUrgent(TimeSpan.FromSeconds(1.0/60));

        this.b_view_jobs.Click += (o, e) =>
            Err.HandleDuring(() => new JobList(main_thr_pool).Show());

        void update_log_count() => this.Dispatcher.BeginInvoke(() => Err.HandleDuring(() =>
        {
            var s = "Log";
            var c = Log.Count;
            if (c != 0)
                s += $" ({c})";
            this.b_view_log.Content = s;
            this.b_view_log.IsEnabled = c != 0;
        }));
        Log.CountUpdated += update_log_count;
        update_log_count();
        this.b_view_log.Click += (o, e) =>
            Err.HandleDuring(Log.Show);

    }

    private void LoadThumbGenerator(CustomThreadPool main_thr_pool, Action<ThumbGenerator> on_load)
    {
        main_thr_pool.AddJob("Init ThumbGenerator", change_sub_job =>
        {
            var thumb_gen = new ThumbGenerator(main_thr_pool, "cache", change_sub_job);
            if (Common.IsShuttingDown) return;

            change_sub_job($"Apply ThumbGenerator");
            this.Dispatcher.Invoke(() =>
            {
                Common.OnShutdown += _ => Err.HandleDuring(thumb_gen.Shutdown);
                on_load(thumb_gen);
            });
            change_sub_job(null);

            Console.Beep();
        });
    }

    private void SetUpCacheCapInfo()
    {
        ByteCount.ForEachScale(scale_name =>
        {
            this.cb_cache_cap_scale.Items.Add(scale_name);
        });

        static Boolean try_parse_cache_cap(String s, out Double v) =>
            Double.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out v);
        var tb_cache_cap_v = new FilteredTextBox<Double>(
            try_parse_cache_cap,
            v => GlobalSettings.Instance.MaxCacheSize = ByteCount.Compose(v, this.cb_cache_cap_scale.SelectedIndex),
            ("Invalid size", "Expected a non-negative float")
        );
        this.c_cache_cap_v.Content = tb_cache_cap_v;

        void recalculate_cache_cap()
        {
            var (size_v, size_scale_ind) = GlobalSettings.Instance.MaxCacheSize.Split();
            if (!tb_cache_cap_v.Edited)
            {
                var cap_v = Math.Round(size_v, 2, MidpointRounding.AwayFromZero).ToString("N2");
                tb_cache_cap_v.ResetContent(cap_v);
            }
            this.cb_cache_cap_scale.SelectedIndex = size_scale_ind;
        }
        tb_cache_cap_v.Committed += recalculate_cache_cap;
        recalculate_cache_cap();

        this.cb_cache_cap_scale.SelectionChanged += (o, e) => Err.HandleDuring(() =>
        {
            GlobalSettings.Instance.MaxCacheSize = ByteCount.Compose(GlobalSettings.Instance.MaxCacheSize.Split().v, this.cb_cache_cap_scale.SelectedIndex);
            recalculate_cache_cap();
        });
    }

    private void SetUpCacheFillInfo(ThumbGenerator thumb_gen, CustomThreadPool main_thr_pool)
    {
        this.b_cache_clear.Click += (o, e) => Err.HandleDuring(() => main_thr_pool.AddJob("Clearing cache", thumb_gen.ClearAll));

        this.b_cache_regen.Click += (o, e) => Err.HandleDuring(() => thumb_gen.RegenAll(true));

        ByteCount cache_fill = 0;
        void update_cache_info() =>
            this.tb_cache_filled.Text = cache_fill.ToString();

        var cache_info_updater = new DelayedUpdater(new()
        {
            Update = () =>
            {
                static Int64 get_cache_fill() =>
                    new DirectoryInfo("cache")
                    .EnumerateFiles("*", SearchOption.AllDirectories)
                    .Sum(f => f.Length);
                cache_fill = get_cache_fill();
                this.Dispatcher.Invoke(update_cache_info);

                if (cache_fill > GlobalSettings.Instance.MaxCacheSize)
                {
                    if (thumb_gen.ClearInvalid()!=0) return;
                    if (thumb_gen.ClearExtraFiles()!=0) return;
                    // Recalculate needed size change here, in case it changed
                    cache_fill = get_cache_fill();
                    using (ThreadingCommon.TempSetIsBackground(false))
                        thumb_gen.ClearOldest(size_to_clear: cache_fill-GlobalSettings.Instance.MaxCacheSize);
                }

            },
            Description = "cache size recalculation",
            IsBackground = true,
        });
        IsVisibleChanged += (o, e) => Err.HandleDuring(() =>
        {
            if (!this.IsVisible) return;
            cache_info_updater.TriggerNow();
        });
        thumb_gen.CacheSizeChanged += byte_change => this.Dispatcher.BeginInvoke(() => Err.HandleDuring(() =>
        {
            cache_fill += byte_change;
            update_cache_info();
            cache_info_updater.TriggerPostpone(TimeSpan.FromSeconds(0.5));
        }));
        cache_info_updater.TriggerNow();

    }

    private void SetUpThumbCompare(ThumbGenerator thumb_gen, CommandsPipe pipe)
    {
        var thumb_compare_all = new[] { this.thumb_compare_org, this.thumb_compare_gen };

        Action<Double>? vid_timestamp_handler = null;
        this.slider_vid_timestamp.ValueChanged += (_, _) =>
            vid_timestamp_handler?.Invoke(this.slider_vid_timestamp.Value);

        void set_pregen_progress(Double progress)
        {
            if (progress>1) progress = 1;
            if (progress<0) progress = 0;
            this.Dispatcher.BeginInvoke(() => Err.HandleDuring(() =>
                this.pb_vid_pregen.Value = progress
            ));
        }

        Action? next_thumb_compare_update = null;
        var thumb_compare_updater = new DelayedUpdater(new()
        {
            Update = () => next_thumb_compare_update?.Invoke(),
            Description = "thumb compare update",
            IsBackground = false
        });

        Int32 current_compare_id = 0;
        String? curr_compare_file_path = null;
        ThumbGenerator.ICachedFileInfo.CacheUse? last_cache_use = null;
        void clear_thumb_compare_file()
        {
            foreach (var tcv in thumb_compare_all)
                tcv.Reset();
            this.grid_thumb_compare.HorizontalAlignment = HorizontalAlignment.Stretch;
            this.c_thumb_compare_1.VerticalAlignment = VerticalAlignment.Stretch;
            this.c_thumb_compare_2.VerticalAlignment = VerticalAlignment.Stretch;
            this.b_reload_compare.IsEnabled = false;
            this.sp_gen_controls.Visibility = Visibility.Hidden;

            ++current_compare_id;
            curr_compare_file_path = null;
            Interlocked.Exchange(ref last_cache_use, null)?.Dispose();
        }
        void begin_thumb_compare(String file_path) => Err.HandleDuring(() =>
        {
            clear_thumb_compare_file();
            // Increment in the clear_thumb_compare_file
            var compare_id = current_compare_id;

            this.thumb_compare_org.Set(COMManip.GetExistingThumbFor(file_path));
            using var cfi_use = thumb_gen.Generate(file_path, nameof(begin_thumb_compare), () => false, cfi =>
            {
                Boolean is_outdated() => compare_id != current_compare_id;
                if (is_outdated()) return;
                var new_cache_use = cfi.BeginUse("continuous thumb compare", is_outdated);
                this.Dispatcher.BeginInvoke(() => Err.HandleDuring(() =>
                {
                    Interlocked.Exchange(ref last_cache_use, new_cache_use)?.Dispose();
                    if (is_outdated()) return;

                    this.thumb_compare_gen.Set(cfi.CurrentThumbBmp);

                    var sources = cfi.ThumbSources;
                    if (sources.Count==1 && sources[0].Length==TimeSpan.Zero) return;
                    this.sp_gen_controls.Visibility = Visibility.Visible;

                    var bts = new System.Windows.Controls.Button[sources.Count];
                    this.sp_vid_stream_buttons.Children.Clear();
                    for (var i = 0; i<sources.Count; i++)
                    {
                        bts[i] = new()
                        {
                            Margin = new Thickness(0, 0, 5, 0),
                            Content = sources[i].Name,
                        };
                        {
                            var ind = i;
                            bts[i].Click += (_, _) =>
                            {
                                next_thumb_compare_update = () => select_source(ind);
                                thumb_compare_updater.TriggerNow();
                            };
                        }
                        this.sp_vid_stream_buttons.Children.Add(bts[i]);
                    }

                    void select_source(Int32 new_ind)
                    {
                        vid_timestamp_handler = pos =>
                        {
                            this.tb_vid_timestamp.Text = (this.slider_vid_timestamp.Value * sources[new_ind].Length).ToString();
                            next_thumb_compare_update = () =>
                            {
                                cfi.ApplySourceAt(false, _ => { }, new_ind, pos, out _, set_pregen_progress);
                                // invoke blocking in thumb_compare_updater thread
                                this.Dispatcher.Invoke(() =>
                                    this.thumb_compare_gen.Set(cfi.CurrentThumbBmp)
                                );
                            };
                            thumb_compare_updater.TriggerNow();
                        };
                        var old_ind = cfi.ChosenThumbOptionInd;
                        cfi.ApplySourceAt(true, _ => { }, new_ind, null, out var initial_pos, set_pregen_progress);
                        // invoke blocking in thumb_compare_updater thread
                        this.Dispatcher.Invoke(() => Err.HandleDuring(() =>
                        {
                            this.slider_vid_timestamp.Value = initial_pos;
                            this.thumb_compare_gen.Set(cfi.CurrentThumbBmp);
                            this.tb_vid_timestamp.Visibility = this.pb_vid_pregen.Visibility = this.slider_vid_timestamp.Visibility =
                                sources[new_ind].Length != TimeSpan.Zero ? Visibility.Visible : Visibility.Hidden;
                            bts[old_ind].IsEnabled = true;
                            bts[new_ind].IsEnabled = false;
                        }));
                    }
                    select_source(cfi.ChosenThumbOptionInd);

                }));
            }, true);
            if (cfi_use is null) return;
            var cfi = cfi_use.CFI;

            this.thumb_compare_gen.Set(cfi.CurrentThumbBmp);
            this.grid_thumb_compare.HorizontalAlignment = HorizontalAlignment.Center;
            this.c_thumb_compare_1.VerticalAlignment = VerticalAlignment.Bottom;
            this.c_thumb_compare_2.VerticalAlignment = VerticalAlignment.Top;
            GlobalSettings.Instance.LastComparedFile = file_path;
            curr_compare_file_path = file_path;
            this.b_reload_compare.IsEnabled = true;
        });

        var l_awaiting_mass_gen_lst = new Lock();
        var awaiting_mass_gen_lst = new List<(String fname, Boolean force_regen)>();
        var delayed_mass_gen = new DelayedUpdater(new()
        {
            Update = () =>
            {
                (String, Boolean)[] gen_lst;
                lock (l_awaiting_mass_gen_lst)
                {
                    gen_lst = [.. awaiting_mass_gen_lst];
                    awaiting_mass_gen_lst.Clear();
                }
                thumb_gen.MassGenerate(gen_lst);
            },
            Description = "Thumb compare => mass gen",
            IsBackground = false,
        });
        void apply_file_lst(Boolean force_regen, String[] lst)
        {
            if (lst.Length==1 && force_regen)
            {
                this.tray_icon.ShowWin();
                begin_thumb_compare(lst.Single());
                return;
            }

            lock (l_awaiting_mass_gen_lst)
                awaiting_mass_gen_lst.AddRange(lst.Select(file_path => (file_path, force_regen)));
            delayed_mass_gen.TriggerNow();
        }

        String[] extract_file_lst(IEnumerable<String> inp)
        {
            static T execute_any<T>(String descr, params Func<Action, T>[] funcs)
            {
                var wh = new System.Threading.ManualResetEventSlim(false);
                var l_exceptions = new Lock();
                var exceptions = new List<Exception>();
                var left = funcs.Length;

                T? res = default;
                Boolean res_set = false;

                for (Int32 i = 0; i<funcs.Length; ++i)
                {
                    var f = funcs[i];
                    new System.Threading.Thread(() =>
                    {
                        try
                        {
                            res = f(() =>
                            {
                                if (wh.IsSet)
                                    throw new System.Threading.Tasks.TaskCanceledException();
                            });
                            res_set = true;
                            wh.Set();
                        }
                        catch (Exception e)
                        {
                            using var exceptions_lock_scope = l_exceptions.EnterScope();
                            exceptions.Add(e);
                            left -= 1;
                            if (left == 0) wh.Set();
                        }
                    })
                    {
                        IsBackground = true,
                        Name = $"{descr} #{i}",
                    }.Start();
                }

                wh.Wait();
                if (!res_set)
                    throw new AggregateException(exceptions);

                return res!;
            }

            var extensions = GlobalSettings.Instance.AllowedExtensions;
            var es_arg = "ext:" + extensions.JoinToString(';');

            return inp.AsParallel().SelectMany(path =>
            {
                if (File.Exists(path))
                    return Enumerable.Repeat(path, extensions.MatchesFile(path) ? 1 : 0);
                if (Directory.Exists(path))
                    return execute_any($"get files in [{path}]",
                        try_cancel =>
                        {
                            var res = new List<String>();
                            void on_dir(String dir)
                            {
                                foreach (var subdir in Directory.EnumerateDirectories(dir))
                                    on_dir(subdir);
                                foreach (var file_path in Directory.EnumerateFiles(dir))
                                {
                                    try_cancel();
                                    if (!extensions.MatchesFile(file_path)) continue;
                                    res.Add(file_path);
                                }
                            }
                            on_dir(path);
                            return res.AsEnumerable();
                        },
                        try_cancel =>
                        {
                            var res = new List<String>();
                            foreach (var file_path in new ESQuery(path, es_arg))
                            {
                                try_cancel();
                                res.Add(file_path);
                            }
                            return res.AsEnumerable();
                        }
                    );
                return [];
            }).ToArray();
        }

        pipe.AddRefreshAndCompareHandler((force_regen, inp) =>
        {
            var lst = extract_file_lst(inp);
            this.Dispatcher.BeginInvoke(() => Err.HandleDuring(() => apply_file_lst(force_regen, lst)));
        });

        foreach (var tcv in thumb_compare_all)
            tcv.MouseDown += (o, e) => Err.HandleDuring(() =>
            {
                if (e.ChangedButton == MouseButton.Left)
                {
                    new FileChooser(inp => apply_file_lst(force_regen: true, extract_file_lst(inp))).ShowDialog();
                    e.Handled = true;
                }
                else if (e.ChangedButton == MouseButton.Right)
                {
                    clear_thumb_compare_file();
                    e.Handled = true;
                }
                else if (e.ChangedButton == MouseButton.Middle)
                {
                    if (curr_compare_file_path != null)
                        System.Diagnostics.Process.Start("explorer", $"/select,\"{curr_compare_file_path}\"");
                    e.Handled = true;
                }
            });

        this.b_swap_compare.Click += (o, e) => Err.HandleDuring(() =>
        {

            var t = (this.c_thumb_compare_2.Child, this.c_thumb_compare_1.Child);
            (this.c_thumb_compare_1.Child, this.c_thumb_compare_2.Child) = (null, null);
            (this.c_thumb_compare_1.Child, this.c_thumb_compare_2.Child) = t;

            (this.tb_thumb_compare_1.Text, this.tb_thumb_compare_2.Text) = (this.tb_thumb_compare_2.Text, this.tb_thumb_compare_1.Text);

        });

        this.b_reload_compare.Click += (o, e) => Err.HandleDuring(() =>
        {
            if (curr_compare_file_path is null) return;
            begin_thumb_compare(curr_compare_file_path);
        });

        (String[] inp, String[] lst)? drag_cache = null;
        void drag_handler(Object o, DragEventArgs e)
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None;

            var inp = (String[])e.Data.GetData(DataFormats.FileDrop);
            if (inp is null) return;

            var lst = (drag_cache.HasValue && inp.SequenceEqual(drag_cache.Value.inp) ? drag_cache :
                (drag_cache = (inp, extract_file_lst(inp)))
            ).Value.lst;
            if (lst.Length==0) return;

            e.Effects = lst.Length==1 ?
                DragDropEffects.Link :
                DragDropEffects.Move;

        }
        this.grid_thumb_compare.DragEnter += drag_handler;
        this.grid_thumb_compare.DragOver += drag_handler;

        this.grid_thumb_compare.Drop += (o, e) => Err.HandleDuring(() =>
        {
            var lst = drag_cache!.Value.lst;
            apply_file_lst(force_regen: true, lst);
            e.Handled = true;
        });

        this.Closing += (o, e) => Err.HandleDuring(clear_thumb_compare_file);
        this.grid_thumb_compare.AllowDrop = true;
    }

}
