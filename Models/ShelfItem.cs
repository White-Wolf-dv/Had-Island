using System.IO;
using System.Windows.Media;

namespace HadIsland.Models;

public sealed class ShelfItem
{
    public string FullPath { get; init; } = string.Empty;
    public string DisplayName => Path.GetFileName(FullPath);
    public string Extension => Path.GetExtension(FullPath).ToUpperInvariant();
    public string SizeLabel { get; init; } = string.Empty;
    public ImageSource? Icon { get; init; }
}
