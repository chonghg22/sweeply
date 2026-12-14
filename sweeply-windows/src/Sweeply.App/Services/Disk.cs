using System.IO;

namespace Sweeply.App.Services;

/// <summary>시스템 드라이브 공간(읽기만)</summary>
public sealed record DiskSnapshot(string Name, long TotalBytes, long FreeBytes)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes <= 0 ? 0 : 100.0 * UsedBytes / TotalBytes;
}

public interface IDiskInfo
{
    /// <summary>읽지 못하면 null</summary>
    DiskSnapshot? Read();
}

/// <summary>Windows가 설치된 드라이브(보통 C:)</summary>
public sealed class SystemDisk : IDiskInfo
{
    public DiskSnapshot? Read()
    {
        try
        {
            string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";
            var d = new DriveInfo(root);
            string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "로컬 디스크" : d.VolumeLabel;
            return new DiskSnapshot($"{label} ({root.TrimEnd('\\')})", d.TotalSize, d.AvailableFreeSpace);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
