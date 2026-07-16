using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using SunSharpUtils;
using SunSharpUtils.Ext.Linq;
using SunSharpUtils.Threading;

namespace Dashboard;

public sealed class CustomThreadPool
{

    #region Observing

    public delegate void JobWork(Action<String?> change_sub_job);
    public abstract class ThreadPoolJobHeader { }
    private sealed class ThreadPoolJobDescription : ThreadPoolJobHeader
    {
        public Lock Lock { get; } = new();
        public DateTime EnqTime { get; } = DateTime.Now;

        public required String Name { get; init; }
        public required JobWork Work { get; init; }

        public Int32 WorkerIndex { get; set; } = -1;
        public Boolean IsPending => this.WorkerIndex == -1;

        public String? CurrentSubJob { get; set; } = null;

        public Boolean HasFinished { get; set; } = false;

    }

    public abstract class ThreadPoolObserver
    {

        public abstract void GetChanges(
            Action<ThreadPoolJobHeader, String, JobWork> on_add_pending,
            Action<ThreadPoolJobHeader, Int32> on_rem_pending,
            Action<Int32, String, Thread> on_worker_accepted,
            Action<Int32, String?> on_sub_job_changed,
            Action<Int32> on_finished
        );

    }

    private sealed class ThreadPoolObserverImpl : ThreadPoolObserver
    {
        private readonly Action update;
        private readonly Thread[] threads;
        private readonly OneToManyLock change_lock = new();

        public ThreadPoolObserverImpl(CustomThreadPool root, Action update)
        {
            this.update = update;
            this.threads = root.items.ToArray(item => item.Thread);

            this.new_pending_jobs = new(root.pending_jobs);
            if (!this.new_pending_jobs.IsEmpty)
                update();

            this.newly_started_jobs = root.items.ToArray(item => item.CurrentJob);

            this.changed_sub_jobs = this.newly_started_jobs.ToArray(job =>
            {
                if (job?.CurrentSubJob is null) return default(ValueTuple<String?>?);
                this.update();
                return ValueTuple.Create(job.CurrentSubJob);
            });

            this.newly_finished_jobs = new Boolean[root.items.Length];

        }

        private void ValidateAccess(Int32 worker_ind)
        {
            if (this.disposed)
                throw new InvalidOperationException();
            if (this.threads[worker_ind] != Thread.CurrentThread)
                throw new InvalidOperationException();
        }

        private void Update(Action change)
        {
            this.change_lock.ManyLocked(change);
            this.update();
        }

        private readonly ConcurrentStack<ThreadPoolJobDescription> new_pending_jobs;
        public void MarkJobAdded(ThreadPoolJobDescription job) => this.Update(() =>
        {
            if (this.disposed)
                throw new InvalidOperationException();
            this.new_pending_jobs.Push(job);
        });

        private readonly ConcurrentDictionary<ThreadPoolJobDescription, Int32> old_pending_job_counts = new();
        public void MarkJobDupRemoved(ThreadPoolJobDescription job) => this.Update(() =>
        {
            this.old_pending_job_counts.AddOrUpdate(job, 1, (_, c) => c+1);
        });

        private readonly ThreadPoolJobDescription?[] newly_started_jobs;
        public void MarkJobStarted(ThreadPoolJobDescription job) => this.Update(() =>
        {
            var worker_ind = job.WorkerIndex;
            this.ValidateAccess(worker_ind);

            if (this.newly_started_jobs[worker_ind] != null)
                throw new InvalidOperationException();
            this.newly_started_jobs[worker_ind] = job;
            this.newly_finished_jobs[worker_ind] = false;

            this.old_pending_job_counts.AddOrUpdate(job, 1, (_, c) => c+1);
        });

        private readonly ValueTuple<String?>?[] changed_sub_jobs;
        public void MarkSubJobChanged(ThreadPoolJobDescription job) => this.Update(() =>
        {
            var worker_ind = job.WorkerIndex;
            this.ValidateAccess(worker_ind);
            this.changed_sub_jobs[worker_ind] = new(job.CurrentSubJob);
        });

        private readonly Boolean[] newly_finished_jobs;
        public void MarkJobFinished(ThreadPoolJobDescription job) => this.Update(() =>
        {
            var worker_ind = job.WorkerIndex;
            this.ValidateAccess(worker_ind);

            if (this.newly_started_jobs[worker_ind] != null)
            {
                if (this.newly_started_jobs[worker_ind] != job)
                    throw new InvalidOperationException();
                this.newly_started_jobs[worker_ind] = null;
                return;
            }

            if (this.newly_finished_jobs[worker_ind])
                throw new InvalidOperationException();
            this.newly_finished_jobs[worker_ind] = true;

        });

        public override void GetChanges(
            Action<ThreadPoolJobHeader, String, JobWork> on_add_pending,
            Action<ThreadPoolJobHeader, Int32> on_rem_pending,
            Action<Int32, String, Thread> on_worker_accepted,
            Action<Int32, String?> on_sub_job_changed,
            Action<Int32> on_finished
        ) => this.change_lock.OneLocked(() =>
        {

            var old_pending_job_counts = this.old_pending_job_counts.ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
            this.old_pending_job_counts.Clear();

            while (this.new_pending_jobs.TryPop(out var job))
            {
                old_pending_job_counts.TryGetValue(job, out var rem_c);
                if (rem_c == 0)
                    on_add_pending(job, job.Name, job.Work);
                else
                    old_pending_job_counts[job] = rem_c - 1;
            }

            foreach (var kvp in old_pending_job_counts)
                for (var i = 0; i < kvp.Value; ++i)
                    on_rem_pending(kvp.Key, kvp.Key.WorkerIndex);

            for (var i = 0; i < this.newly_started_jobs.Length; ++i)
            {
                if (this.newly_started_jobs[i] is null) continue;
                on_worker_accepted(i, this.newly_started_jobs[i]!.Name, this.threads[i]);
                this.newly_started_jobs[i] = null;
            }

            for (var i = 0; i < this.changed_sub_jobs.Length; ++i)
            {
                var sj = this.changed_sub_jobs[i];
                if (sj is null) continue;
                on_sub_job_changed(i, sj.Value.Item1);
                this.changed_sub_jobs[i] = null;
            }

            for (var i = 0; i < this.newly_finished_jobs.Length; ++i)
            {
                if (!this.newly_finished_jobs[i]) continue;
                on_finished(i);
                this.newly_finished_jobs[i] = false;
            }

        }, with_priority: true);

        private Boolean disposed = false;
        public void Dispose()
        {
            if (this.disposed)
                throw new InvalidOperationException();
            this.disposed = true;
        }
        ~ThreadPoolObserverImpl()
        {
            if (this.disposed) return;
            Err.Handle("ThreadPoolObserver wasn't properly disposed off");
        }

    }

    private readonly OneToManyLock observers_lock = new();
    private readonly Dictionary<Thread, WeakReference<ThreadPoolObserverImpl>> observers = [];

    public ThreadPoolObserver BeginObserving(Action update) => this.observers_lock.OneLocked(() =>
    {
        var thr = Thread.CurrentThread;
        ThreadPoolObserverImpl res = new(this, update);
        if (!this.observers.TryAdd(thr, new(res)))
        {
            res.Dispose();
            throw new InvalidOperationException();
        }
        return res;
    }, with_priority: true);

    public void EndObserving(ThreadPoolObserver o) => this.observers_lock.OneLocked(() =>
    {
        var thr = Thread.CurrentThread;
        if (!this.observers.Remove(thr, out var r))
            throw new InvalidOperationException();
        if (!r.TryGetTarget(out var stored_o))
            throw new InvalidOperationException();
        if (stored_o != o)
            throw new InvalidOperationException();
        stored_o.Dispose();
    }, with_priority: true);

    public void ObserveLoop(Action update, Action<ThreadPoolObserver> loop)
    {
        var observer = this.BeginObserving(update);
        try
        {
            loop(observer);
        }
        finally
        {
            this.EndObserving(observer);
        }
    }

    private void ObservableAct(Action<ThreadPoolObserverImpl> on_observer/*, Action act*/) => this.observers_lock.ManyLocked(() =>
    {
        foreach (var r in this.observers.Values)
        {
            if (!r.TryGetTarget(out var o))
                throw new InvalidOperationException();
            on_observer(o);
        }
        //act();
    });

    #endregion

    #region Pending

    private readonly BlockingCollection<ThreadPoolJobDescription> pending_jobs = new(new ConcurrentStack<ThreadPoolJobDescription>());
    public Int32 PendingJobCount => this.pending_jobs.Count;
    public Int32 PendingUniqueJobCount => this.pending_jobs.Where(job => job.IsPending).Distinct().Count();
    public event Action? PendingJobCountChanged;
    private void InvokePendingJobCountChanged() =>
        PendingJobCountChanged?.Invoke();

    public ThreadPoolJobHeader AddJob(String name, JobWork work)
    {
        var job = new ThreadPoolJobDescription { Name=name, Work=work };
        this.ObservableAct(o => o.MarkJobAdded(job));
        this.pending_jobs.Add(job);
        this.InvokePendingJobCountChanged();
        return job;
    }

    private readonly ConcurrentDictionary<ThreadPoolJobDescription, Int32> pending_job_dups = new();
    private void PendingJobUnduped(ThreadPoolJobDescription job)
    {
        var dup_c = this.pending_job_dups.AddOrUpdate(job,
            _ => throw new InvalidOperationException(),
            (_, c) => c - 1
        );
        if (dup_c==0)
            this.pending_job_dups.TryRemove(job, out _);
        this.ObservableAct(o => o.MarkJobDupRemoved(job));
    }
    public void BumpJob(ThreadPoolJobHeader job_obj)
    {
        var job = (ThreadPoolJobDescription)job_obj;
        if (!job.IsPending) return;
        this.pending_job_dups.AddOrUpdate(job, 1, (_, c) => c + 1);
        this.pending_jobs.Add(job);
        this.ObservableAct(o => o.MarkJobAdded(job));
        this.InvokePendingJobCountChanged();
    }

    #endregion

    #region Items

    private sealed class ThreadPoolItem
    {
        private readonly CustomThreadPool root;
        private readonly Int32 ind;

        private readonly Thread thr;
        public Thread Thread => this.thr;

        private ThreadPoolJobDescription? current_job = null;
        public ThreadPoolJobDescription? CurrentJob => this.current_job;

        public readonly ManualResetEventSlim suspended_wh = new(false);
        public ThreadPoolItem(CustomThreadPool root, Int32 ind)
        {
            this.root = root;
            this.ind = ind;
            this.thr = new(this.JobConsumingLoop)
            {
                IsBackground = true,
                Name = $"ThreadPoolItem[{ind}]",
            };
            this.thr.SetApartmentState(ApartmentState.STA);
            this.thr.Start();
        }

        private Boolean ChangeState(ThreadPoolJobDescription? new_job)
        {
            if ((this.current_job is null) == (new_job is null))
                throw new InvalidOperationException();

            if (this.current_job is null)
            {
                if (new_job is null) throw null!;

                Boolean should_execute;
                lock (new_job.Lock)
                {
                    should_execute = new_job.IsPending;
                    if (should_execute)
                        new_job.WorkerIndex = this.ind;
                }

                if (!should_execute)
                {
                    this.root.PendingJobUnduped(new_job);
                    return false;
                }

                this.root.ObservableAct(o => o.MarkJobStarted(new_job));
            }
            else
            {
                this.root.ObservableAct(o => o.MarkJobFinished(this.current_job));
                this.current_job.HasFinished = true;
            }
            this.current_job = new_job;

            this.thr.IsBackground = new_job is null;

            Interlocked.Add(ref this.root.active_job_count, new_job is null ? -1 : +1);
            this.root.InvokeActiveJobsCountChanged();
            return true;
        }

        private void JobConsumingLoop()
        {
            while (true)
                try
                {
                    this.suspended_wh.Wait();

                    var job = this.root.pending_jobs.Take();
                    if (!this.suspended_wh.IsSet)
                    {
                        this.root.pending_jobs.Add(job);
                        this.root.InvokePendingJobCountChanged();
                        continue;
                    }
                    this.root.InvokePendingJobCountChanged();

                    if (Common.IsShuttingDown)
                        break;

                    if (!this.ChangeState(job))
                        continue;
                    try
                    {
                        job.Work(sj =>
                        {
                            job.CurrentSubJob = sj;
                            this.root.ObservableAct(o => o.MarkSubJobChanged(job));
                        });
                    }
                    finally
                    {
                        this.ChangeState(null);
                    }
                }
                catch (Exception e)
                {
                    Err.Handle(e);
                }
        }

    }

    private readonly ThreadPoolItem[] items;

    public Int32 MaxJobCount { get => this.items.Length; }

    #endregion

    #region Current usage degree

    private volatile Int32 want_job_count = 0;
    private readonly Lock job_count_lock = new();
    public void SetJobCount(Int32 c)
    {
        if (this.want_job_count == c) return;
        using var job_count_lock_scope = this.job_count_lock.EnterScope();
        if (this.want_job_count == c) return;

        for (Int32 i = this.want_job_count; i < c; i++)
            this.items[i].suspended_wh.Set();
        for (Int32 i = c; i < this.want_job_count; i++)
            this.items[i].suspended_wh.Reset();

        this.want_job_count = c;
    }

    private volatile Int32 active_job_count = 0;
    public Int32 ActiveJobsCount => this.active_job_count;
    public event Action? ActiveJobsCountChanged;
    private void InvokeActiveJobsCountChanged() =>
        ActiveJobsCountChanged?.Invoke();

    #endregion

    public CustomThreadPool(Int32 max_size)
    {
        this.items = new ThreadPoolItem[max_size];
        for (Int32 i = 0; i < this.items.Length; i++)
            this.items[i] = new ThreadPoolItem(this, i);
    }

}
