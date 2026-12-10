using System.IO;
using System.Windows.Media;

namespace BlueDrop.Models;

public sealed class ReceivedFileItem
{
    public string FileName { get; }
    public string FullPath { get; }
    public string PeerName { get; }
    public bool IsOutgoing { get; }
    public long SizeBytes { get; }
    public DateTime Timestamp { get; }
    public string Subtitle { get; }
    public string BadgeText { get; }
    public Brush BadgeBackground { get; }
    public Brush BadgeForeground { get; }
    public string DirectionArrow => IsOutgoing ? "↑" : "↓";
    public Brush DirectionBrush => IsOutgoing ? CreateBrush("#2563EB") : CreateBrush("#059669");

    public ReceivedFileItem(string fileName, string fullPath, long sizeBytes, double bytesPerSecond, string peerName, bool isOutgoing = false)
    {
        FileName = fileName;
        FullPath = fullPath;
        SizeBytes = sizeBytes;
        PeerName = peerName;
        IsOutgoing = isOutgoing;
        Timestamp = DateTime.Now;

        string dirLabel = isOutgoing ? $"To {peerName}" : $"From {peerName}";
        string speedText = bytesPerSecond > 0 ? $" • {FormatSpeed(bytesPerSecond)}" : string.Empty;
        Subtitle = $"{FormatSize(sizeBytes)} • {dirLabel} • {Timestamp:HH:mm}{speedText}";

        (BadgeText, BadgeBackground, BadgeForeground) = GetFileBadge(Path.GetExtension(fileName));
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.##} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.##} GB";
    }

    public static string FormatSpeed(double bytesPerSecond)
    {
        if (bytesPerSecond < 1024) return $"{bytesPerSecond:0} B/s";
        if (bytesPerSecond < 1024 * 1024) return $"{bytesPerSecond / 1024.0:0.#} KB/s";
        return $"{bytesPerSecond / (1024.0 * 1024.0):0.##} MB/s";
    }

    private static (string Label, Brush Bg, Brush Fg) GetFileBadge(string ext)
    {
        string e = ext.ToLowerInvariant();
        if (e is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".heic" or ".bmp")
            return ("IMG", CreateBrush("#E0F2FE"), CreateBrush("#0284C7"));
        if (e is ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm")
            return ("VID", CreateBrush("#F3E8FF"), CreateBrush("#9333EA"));
        if (e is ".mp3" or ".wav" or ".ogg" or ".flac" or ".m4a" or ".aac")
            return ("AUD", CreateBrush("#D1FAE5"), CreateBrush("#059669"));
        if (e is ".pdf" or ".doc" or ".docx" or ".txt" or ".md" or ".xlsx" or ".pptx")
            return ("DOC", CreateBrush("#FFEDD5"), CreateBrush("#EA580C"));
        if (e is ".zip" or ".rar" or ".7z" or ".tar" or ".gz")
            return ("ZIP", CreateBrush("#FEF3C7"), CreateBrush("#D97706"));
        if (e is ".apk" or ".exe" or ".msi")
            return ("APP", CreateBrush("#FFE4E6"), CreateBrush("#E11D48"));
        return ("FILE", CreateBrush("#F1F5F9"), CreateBrush("#475569"));
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }
}
