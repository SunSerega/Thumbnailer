using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using SunSharpUtils.Ext.Linq;
using SunSharpUtils.Threading;

using static Dashboard.AllowedExtList;

namespace Dashboard;

public static class AllowedExtInstaller
{

    private static ThumbGenerator? thumb_gen = null;
    public static void SetThumbGen(ThumbGenerator tg) => thumb_gen = tg;

    private record struct ExtChangeInfo(String Ext, EExtRegenType GenType);

    private static readonly ConcurrentBag<ExtChangeInfo> waiting_add = [];
    private static readonly ConcurrentBag<ExtChangeInfo> waiting_rem = [];
    private static readonly DelayedUpdater updater = new(new()
    {
        Update = () =>
        {
            while (thumb_gen is null)
                System.Threading.Thread.Sleep(1);

            static ExtChangeInfo[] collect_from_bag(ConcurrentBag<ExtChangeInfo> bag)
            {
                var res = new Dictionary<String, EExtRegenType>();
                while (bag.TryTake(out var info))
                {
                    if (res.TryAdd(info.Ext, info.GenType))
                        continue;
                    if (res[info.Ext] < info.GenType)
                        res[info.Ext] = info.GenType;
                }
                return res.Select(kvp => new ExtChangeInfo(kvp.Key, kvp.Value)).ToArray();
            }

            var add = collect_from_bag(waiting_add);
            var rem = collect_from_bag(waiting_rem);

            var reg_ext_args = new List<String>();
            if (rem.Length!=0) reg_ext_args.Add("rem:"+rem.Select(info => info.Ext).JoinToString(';'));
            if (add.Length!=0) reg_ext_args.Add("add:"+add.Select(info => info.Ext).JoinToString(';'));
            if (reg_ext_args.Count == 0)
                return;
            var psi = new System.Diagnostics.ProcessStartInfo(@"RegExtController.exe", reg_ext_args.JoinToString(' '))
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.CurrentDirectory,
                CreateNoWindow = true,
            };
            using (var p = System.Diagnostics.Process.Start(psi)!)
            {
                p.WaitForExit();
                if (p.ExitCode != 0)
                    throw new Exception($"Failed to run {psi.FileName}: ExitCode={p.ExitCode}");
            }

            COMManip.NotifyRegExtChange();
            Console.Beep();

            var reset_exts = new List<String>();
            var regen_exts = new List<String>();

            foreach (var info in add)
                switch (info.GenType)
                {
                    case EExtRegenType.Skip:
                        break;
                    case EExtRegenType.Reset:
                        reset_exts.Add(info.Ext);
                        break;
                    case EExtRegenType.Generate:
                        regen_exts.Add(info.Ext);
                        break;
                    default:
                        throw new NotImplementedException();
                }

            foreach (var info in rem)
                switch (info.GenType)
                {
                    case EExtRegenType.Skip:
                        break;
                    case EExtRegenType.Reset:
                        reset_exts.Add(info.Ext);
                        break;
                    default:
                        throw new NotImplementedException();
                }

            static IEnumerable<String> QueryExts(List<String> exts) =>
                exts.Count == 0 ? [] : new ESQuery("ext:"+exts.JoinToString(';'));

            foreach (var fname in QueryExts(reset_exts))
            {
                thumb_gen.ClearOne(fname);
                COMManip.ResetThumbFor(fname, TimeSpan.Zero);
            }

            thumb_gen.MassGenerate(QueryExts(regen_exts).Select(fname => (fname, force_regen: true)));
        },
        Description = $"{nameof(AllowedExtInstaller)}: Install/uninstall of extension handlers in registry",
        IsBackground = false,
    });

    public static void Install(String ext, EExtRegenType gen_type, Boolean trigger = true)
    {
        waiting_add.Add(new(ext, gen_type));
        if (trigger) Trigger();
    }

    public static void Uninstall(String ext, EExtRegenType gen_type, Boolean trigger = true)
    {
        waiting_rem.Add(new(ext, gen_type));
        if (trigger) Trigger();
    }

    public static void Trigger() => updater.TriggerNow();

}
