using System;

using System.Linq;
using System.Collections.Generic;

using SunSharpUtils.Ext.Linq;
using SunSharpUtils.Settings;

namespace Dashboard.Settings;

public readonly struct FileExtList : ICollection<String>, IEquatable<FileExtList>, ISettingsSaveable<FileExtList>
{
    private readonly HashSet<String> l = new(StringComparer.OrdinalIgnoreCase);

    public Int32 Count => this.l.Count;

    Boolean ICollection<String>.IsReadOnly => false;

    public FileExtList() { }

    public FileExtList(IEnumerable<String> items) => this.l = new(items);
    public static FileExtList Parse(String s) => new(s.Split(';'));

    public static Boolean operator ==(FileExtList l1, FileExtList l2) => l1.l.SetEquals(l2.l);
    public static Boolean operator !=(FileExtList l1, FileExtList l2) => !(l1==l2);
    public Boolean Equals(FileExtList other) => this==other;
    public override Boolean Equals(Object? obj) => obj is FileExtList other && this==other;
    public override Int32 GetHashCode() => this.l.GetHashCode();

    public static Boolean Validate(String ext)
    {
        // implicit in the next check
        //if (ext.Contains(';'))
        //    return false;
        //if (ext.Contains('.'))
        //    return false;
        return ext.Length!=0 && ext.All(Char.IsLetterOrDigit);
    }
    private static String Validated(String ext) =>
        Validate(ext) ? ext : throw new FormatException(ext);

    public Boolean Add(String ext) => this.l.Add(Validated(ext));
    public Boolean Remove(String ext) => this.l.Remove(Validated(ext));

    void ICollection<String>.Add(String ext) => this.Add(ext);

    public void Clear() => this.l.Clear();

    public Boolean Contains(String ext) => this.l.Contains(ext);
    public Boolean MatchesFile(String? fname)
    {
        var ext = System.IO.Path.GetExtension(fname);
        if (ext is null) return false;
        if (!ext.StartsWith('.')) return false;
        return this.Contains(ext[1..]);
    }

    public void CopyTo(String[] array, Int32 arrayIndex) => this.l.CopyTo(array, arrayIndex);

    public IEnumerator<String> GetEnumerator() => this.l.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => this.l.GetEnumerator();

    public override String ToString() => this.l.Order().JoinToString(';');

    static String ISettingsSaveable<FileExtList>.SerializeSetting(FileExtList setting) => setting.ToString();
    static FileExtList ISettingsSaveable<FileExtList>.DeserializeSetting(String setting) => Parse(setting);

}