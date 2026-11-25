using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace MarkWrite.Services;

/// <summary>一份未保存内容的快照</summary>
public sealed class RecoveryEntry
{
    public string TabId { get; set; } = "";
    public string? FilePath { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTime SavedAt { get; set; }
}

/// <summary>
/// 自动快照（崩溃恢复）。
/// 脏文档每隔几秒把内容写到 %LOCALAPPDATA%\MarkWrite\recovery\&lt;tabId&gt;.json，
/// 正常保存 / 关闭标签时删掉对应文件。下次启动如果发现“快照内容 ≠ 磁盘内容”，
/// 就说明上次是异常退出，提示用户恢复。
/// 和用户的 .md 文件完全分离 —— 恢复只是重新开一个脏标签，不会偷偷写盘。
/// </summary>
public sealed class RecoveryStore
{
    private readonly string _dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MarkWrite", "recovery");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private void EnsureDir()
    {
        if (!Directory.Exists(_dir)) Directory.CreateDirectory(_dir);
    }

    private string PathOf(string tabId) => Path.Combine(_dir, tabId + ".json");

    public void Save(RecoveryEntry entry)
    {
        try
        {
            EnsureDir();
            var json = JsonSerializer.Serialize(entry, JsonOpts);
            // 先写临时文件再替换：写到一半断电时不会留下半截 json 把恢复搞坏
            var path = PathOf(entry.TabId);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
        catch { /* 快照失败不能影响编辑 */ }
    }

    public void Remove(string tabId)
    {
        try
        {
            var path = PathOf(tabId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    public List<RecoveryEntry> List()
    {
        var list = new List<RecoveryEntry>();
        try
        {
            if (!Directory.Exists(_dir)) return list;
            foreach (var f in Directory.GetFiles(_dir, "*.json"))
            {
                try
                {
                    var e = JsonSerializer.Deserialize<RecoveryEntry>(File.ReadAllText(f, Encoding.UTF8), JsonOpts);
                    if (e != null && !string.IsNullOrEmpty(e.TabId) && !string.IsNullOrEmpty(e.Content))
                        list.Add(e);
                    else
                        try { File.Delete(f); } catch { }
                }
                catch
                {
                    // 坏文件直接清掉，别让它每次都弹恢复框
                    try { File.Delete(f); } catch { }
                }
            }
        }
        catch { }
        return list;
    }

    public void Clear()
    {
        try
        {
            if (!Directory.Exists(_dir)) return;
            foreach (var f in Directory.GetFiles(_dir, "*.json")) File.Delete(f);
            foreach (var f in Directory.GetFiles(_dir, "*.tmp")) File.Delete(f);
        }
        catch { }
    }

    public string Directory_ => _dir;
}
