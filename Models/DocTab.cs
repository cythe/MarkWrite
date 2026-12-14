using System.ComponentModel;
using System.IO;

namespace MarkWrite.Models;

public class DocTab : INotifyPropertyChanged
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string? FilePath { get; set; }

    /// <summary>这篇笔记归属的侧栏根目录：切到这个标签时，侧栏跟着它走</summary>
    public string? Root { get; set; }
    public string Content { get; set; } = "";
    public string Mode { get; set; } = "wysiwyg";
    public double ScrollRatio { get; set; }
    /// <summary>我们读到/写到磁盘那一刻的 mtime 和大小，用来发现「别处改过这个文件」</summary>
    public DateTime? DiskMtime { get; set; }
    public long DiskSize { get; set; }

    private bool _dirty;
    public bool Dirty
    {
        get => _dirty;
        set
        {
            if (_dirty == value) return;
            _dirty = value;
            Raise(nameof(Dirty));
            Raise(nameof(Title));
        }
    }

    public string SafeName => string.IsNullOrEmpty(FilePath) ? "未命名" : Path.GetFileName(FilePath);
    public string Title => (Dirty ? "\u25CF " : "") + SafeName;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class FileNode : INotifyPropertyChanged
{
    public string Name { get; set; } = "";
    public string? Path { get; set; }
    public bool IsDir { get; set; }
    public bool IsExpanded { get; set; }
    /// <summary>
    /// 文件树图标：用矢量路径画，不走图标字体。
    /// 之前用 Segoe MDL2 Assets 的私有区字形，在这台机器上渲染成方框（字体在，
    /// 但字形映射不上），换成 Geometry 就与字体无关了，任何主题/语言都不会坏。
    /// </summary>
    public System.Windows.Media.Geometry IconGeometry => IsDir ? FolderIcon : FileIconFor(ExtOfNode);

    string ExtOfNode
    {
        get
        {
            var p = Path ?? Name;
            return System.IO.Path.GetExtension(p).ToLowerInvariant();
        }
    }

    // 目录：开口朝上的文件夹
    static readonly System.Windows.Media.Geometry FolderIcon = System.Windows.Media.Geometry.Parse(
        "M3 19V7.5h6.3l1.9 2.1H21V19H3z");

    // 文档：一页纸 + 右上角折角
    const string PagePath = "M6.6 3h7.1l5 5v13H6.6z M13.7 3v5.1h4.9";

    static readonly Dictionary<string, System.Windows.Media.Geometry> FileIcons = new()
    {
        [".md"] = Parse(PagePath + " M9.6 13.2h5.8 M9.6 16.6h4.2"),
        [".markdown"] = Parse(PagePath + " M9.6 13.2h5.8 M9.6 16.6h4.2"),
        [".mdown"] = Parse(PagePath + " M9.6 13.2h5.8 M9.6 16.6h4.2"),
        [".txt"] = Parse(PagePath + " M9.6 13h5.8 M9.6 16.5h5.8"),
        [".json"] = Parse(PagePath + " M11.4 13l-2 2.3 2 2.3 M13.6 13l2 2.3-2 2.3"),
        [".yml"] = Parse(PagePath + " M11.4 13l-2 2.3 2 2.3 M13.6 13l2 2.3-2 2.3"),
        [".yaml"] = Parse(PagePath + " M11.4 13l-2 2.3 2 2.3 M13.6 13l2 2.3-2 2.3"),
    };

    static readonly System.Windows.Media.Geometry DefaultFileIcon = Parse(PagePath);

    static System.Windows.Media.Geometry Parse(string d) => System.Windows.Media.Geometry.Parse(d);

    static System.Windows.Media.Geometry FileIconFor(string ext) =>
        ext != null && FileIcons.TryGetValue(ext, out var g) ? g : DefaultFileIcon;

    public List<FileNode> Children { get; } = new();

    bool _isActive;
    /// <summary>当前编辑的就是这个文件（树里加粗、换强调色显示）</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
