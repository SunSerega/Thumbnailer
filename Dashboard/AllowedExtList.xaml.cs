using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;

using Dashboard.Settings;

using SunSharpUtils;
using SunSharpUtils.Ext.Linq;
using SunSharpUtils.WPF;

namespace Dashboard;

public partial class AllowedExtList : UserControl
{
    private readonly FileExtList selected_exts = [];
    private readonly Dictionary<String, AllowedExt> ext_vis_map = [];

    private static readonly Brush b_ext_committed = Brushes.Transparent;
    private static readonly Brush b_ext_added = Brushes.YellowGreen;
    private static readonly Brush b_ext_removed = Brushes.Coral;
    private static readonly Brush b_ext_broken = Brushes.Violet;

    private static Boolean CheckInstalled(String ext)
    {
        var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey('.'+ext+@"\ShellEx\{e357fccd-a995-4576-b01f-234630154e96}");
        if (key is null) return false;
        return key.GetValue(null) is String guid && guid == "{E7CBDB01-06C9-4C8F-A061-2EDCE8598F99}";
    }

    public AllowedExtList()
    {
        this.InitializeComponent();

        static Boolean parse_exts(String text, [NotNullWhen(true)] out String[]? exts)
        {
            exts = null;
            if (text.Contains('.')) return false;
            exts = text.Split(';');
            return exts.All(FileExtList.Validate);
        }

        var tb_new_ext = new FilteredTextBox<String[]>(
            parse_exts,
            exts =>
            {
                foreach (var ext in exts)
                {
                    if (this.selected_exts.Contains(ext)) continue;
                    this.AddExt(ext);
                }
            },
            ("Invalid extension", "Extension must be non-empty and contain only letters and digits, excluding the dot")
        );
        this.c_new_ext.Content = tb_new_ext;
        tb_new_ext.Committed += () => tb_new_ext.ResetContent("");

        this.b_add_ext.Click += (o, e) => Err.HandleDuring(() => tb_new_ext.TryCommit());

        this.b_check_n_commit.Click += (o, e) => Err.HandleDuring(this.CommitAll);

    }

    private Action MakeExtReinstall(String ext) => () =>
    {
        var gen_type = AskRegenType(
            "What to do with files of reinstalled extension?", [ext],
            EExtRegenType.Skip, EExtRegenType.Reset, EExtRegenType.Generate
        );
        if (gen_type is null) return;
        AllowedExtInstaller.Install(ext, gen_type.Value);
        this.ext_vis_map[ext].b_body.Background = b_ext_committed;
    };
    private Action MakeExtRemove(String ext) => () =>
    {
        if (this.selected_exts.Contains(ext))
            this.RemoveExt(ext);
        else
            this.AddExt(ext);
    };
    private AllowedExt MakeExtVis(String ext) =>
        new(ext, this.MakeExtReinstall(ext), this.MakeExtRemove(ext));

    public void AddFromSettings()
    {
        foreach (var ext in GlobalSettings.Instance.AllowedExtensions)
        {
            if (!this.selected_exts.Add(ext))
                throw new InvalidOperationException();
            var vis = this.MakeExtVis(ext);
            this.allowed_ext_container.Children.Add(vis);
            this.ext_vis_map.Add(ext, vis);
            vis.b_body.Background = CheckInstalled(ext) ? b_ext_committed : b_ext_broken;
        }
    }

    private AllowedExt AddVisExt(String ext)
    {
        var vis = this.MakeExtVis(ext);
        this.ext_vis_map.Add(ext, vis);

        {
            var i1 = 0;
            var i2 = this.allowed_ext_container.Children.Count;
            while (i1 != i2)
            {
                var m = (i1+i2) / 2;
                var m_el = (AllowedExt)this.allowed_ext_container.Children[m];
                if (String.CompareOrdinal(m_el.ExtName, ext) > 0)
                    i2 = m;
                else
                    i1 = m+1;
            }
            this.allowed_ext_container.Children.Insert(i1, vis);
        }

        return vis;
    }
    public void AddExt(String ext)
    {
        if (!this.selected_exts.Add(ext))
            throw new InvalidOperationException();
        this.b_check_n_commit.IsEnabled = this.selected_exts != GlobalSettings.Instance.AllowedExtensions;

        if (GlobalSettings.Instance.AllowedExtensions.Contains(ext))
        {
            var vis = this.ext_vis_map[ext];
            vis.b_body.Background = b_ext_committed;
        }
        else
        {
            var vis = this.AddVisExt(ext);
            vis.b_body.Background = b_ext_added;
        }

    }

    private void RemoveVisExt(String ext)
    {
        if (!this.ext_vis_map.Remove(ext, out var vis))
            throw new InvalidOperationException();
        this.allowed_ext_container.Children.Remove(vis);
    }
    public void RemoveExt(String ext)
    {
        if (!this.selected_exts.Remove(ext))
            throw new InvalidOperationException();
        this.b_check_n_commit.IsEnabled = this.selected_exts != GlobalSettings.Instance.AllowedExtensions;

        if (GlobalSettings.Instance.AllowedExtensions.Contains(ext))
        {
            var vis = this.ext_vis_map[ext];
            vis.b_body.Background = b_ext_removed;
        }
        else
        {
            this.RemoveVisExt(ext);
        }

    }

    public enum EExtRegenType
    {
        Skip = 0,
        Reset = 1,
        Generate = 2,
    }

    public static EExtRegenType? AskRegenType(String title, String[] exts, params EExtRegenType[] options)
    {
        if (exts.Length == 0)
            return EExtRegenType.Skip;
        return Prompt.AskAny(title, exts.JoinToString() + "\n\nPress Escape to cancel", options);
    }

    public void CommitAll()
    {
        var add = this.selected_exts.Where(ext => !GlobalSettings.Instance.AllowedExtensions.Contains(ext)).ToArray();
        var rem = GlobalSettings.Instance.AllowedExtensions.Where(ext => !this.selected_exts.Contains(ext)).ToArray();

        if (add.Length==0 && rem.Length == 0)
            throw new InvalidOperationException();

        var sb = new System.Text.StringBuilder();

        if (add.Length!=0)
        {
            sb.AppendLine($"Added: ");
            foreach (var ext in add)
                sb.AppendLine(ext);
            sb.Append('~', 30);
            sb.AppendLine();
            sb.AppendLine();
        }

        if (rem.Length!=0)
        {
            sb.AppendLine($"Removed: ");
            foreach (var ext in rem)
                sb.AppendLine(ext);
            sb.Append('~', 30);
            sb.AppendLine();
            sb.AppendLine();
        }

        sb.AppendLine($"Commit?");

        if (!CustomMessageBox.ShowYesNo("Confirm changes", sb.ToString(), WPFCommon.CurrentApp?.MainWindow))
            return;

        var add_gen_type = AskRegenType(
            "What to do with files of added extensions?", add,
            EExtRegenType.Skip, EExtRegenType.Reset, EExtRegenType.Generate
        );
        if (add_gen_type is null) return;

        var rem_gen_type = AskRegenType(
            "What to do with files of removed extensions?", rem,
            EExtRegenType.Skip, EExtRegenType.Reset
        );
        if (rem_gen_type is null) return;

        foreach (var ext in rem)
        {
            AllowedExtInstaller.Uninstall(ext, add_gen_type.Value, trigger: false);
            this.RemoveVisExt(ext);
        }
        foreach (var ext in add)
        {
            AllowedExtInstaller.Install(ext, rem_gen_type.Value, trigger: false);
            this.ext_vis_map[ext].b_body.Background = b_ext_committed;
        }
        AllowedExtInstaller.Trigger();

        GlobalSettings.Instance.AllowedExtensions = new(this.selected_exts);
        this.b_check_n_commit.IsEnabled = false;
    }

}
