using System;
using System.Collections.Generic;
using System.Diagnostics.Contracts;
using System.IO;
using System.IO.Enumeration;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Soenneker.Extensions.FileInfo;
using Soenneker.Extensions.Stream;
using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.FileSync.Abstract;

namespace Soenneker.Utils.FileSync;

///<inheritdoc cref="IFileUtilSync"/>
public sealed class FileUtilSync : IFileUtilSync
{
    private readonly ILogger<FileUtilSync> _logger;
    private static readonly EnumerationOptions _recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static readonly EnumerationOptions _recursiveSafe = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public FileUtilSync(ILogger<FileUtilSync> logger, IDirectoryUtil directoryUtil)
    {
        _logger = logger;
    }

    /// <summary>
    /// Generates a unique path under the system temporary directory without creating the file.
    /// </summary>
    /// <returns>The new temporary file's full path.</returns>
    [Pure]
    public static string GetTempFileName()
    {
        Span<char> name = stackalloc char[36];
        Guid.NewGuid().TryFormat(name, out _);
        return System.IO.Path.Join(System.IO.Path.GetTempPath(), name);
    }

    public string Read(string path, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Start(_logger, nameof(File.ReadAllText), path, null);
        return File.ReadAllText(path);
    }

    public byte[] ReadToBytes(string path, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Start(_logger, nameof(File.ReadAllBytes), path, null);
        return File.ReadAllBytes(path);
    }

    public List<string> ReadAsLines(string path, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Start(_logger, nameof(File.ReadAllLines), path, null);
        // StreamReader already buffers input. Avoid a second buffer on the file stream.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        long length = stream.CanSeek ? stream.Length : 0;
        int bufferSize = length <= 4096 ? (int)Math.Clamp(length, 128, 2048) : 4096;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize, leaveOpen: true);

        string? first = reader.ReadLine();
        if (first is null)
            return [];

        string? second = reader.ReadLine();
        if (second is null)
            return [first];

        // Skip a possible header and bound the estimate for files with uneven line lengths.
        int capacity = (int)Math.Clamp(length / Math.Max(second.Length + 1L, 4L), 2, 8192);
        var lines = new List<string>(capacity) { first, second };
        while (reader.ReadLine() is { } line)
            lines.Add(line);

        return lines;
    }

    public void WriteAllLines(string path, IEnumerable<string> lines, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Start(_logger, nameof(File.WriteAllLines), path, null);
        File.WriteAllLines(path, lines);
    }

    public void Write(string path, string content, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Start(_logger, nameof(File.WriteAllText), path, null);
        File.WriteAllText(path, content);
    }

    public void Write(string path, Stream stream, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.WriteStream(_logger, path, null);
        stream.ToStart();
        // The built-in memory streams copy their data in one write.
        int bufferSize = stream.GetType() == typeof(MemoryStream) || stream is ReadOnlyMemoryStream ? 1 : 4096;
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize);
        stream.CopyTo(fs);
    }

    public void Write(string path, byte[] byteArray, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Start(_logger, nameof(File.WriteAllBytes), path, null);
        File.WriteAllBytes(path, byteArray);
    }

    public bool Exists(string filename, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Checking(_logger, filename, null);
        bool exists = File.Exists(filename);
        if (log && _logger.IsEnabled(LogLevel.Debug)) (exists ? FileSyncLog.Exists : FileSyncLog.Missing)(_logger, filename, null);
        return exists;
    }

    public void Delete(string filename, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug))
            FileSyncLog.Delete(_logger, filename, null);
        File.Delete(filename);
    }

    public void Delete(List<FileInfo> files, bool parallel = false, bool log = true)
    {
        if (parallel)
            DeleteParallel(files, log);
        else
            foreach (FileInfo file in files)
                Delete(file.FullName, log);
    }

    private void DeleteParallel(List<FileInfo> files, bool log) =>
        Parallel.For(0, files.Count, i => Delete(files[i].FullName, log));

    public bool DeleteIfExists(string filename, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.DeleteIfExists(_logger, filename, null);
        if (!Exists(filename, log)) return false;
        Delete(filename, log);
        return true;
    }

    public bool TryDeleteIfExists(string filename, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.TryDeleteIfExists(_logger, filename, null);
        if (!Exists(filename, log)) return false;
        return TryDelete(filename, log);
    }

    public void TryRemoveReadonlyAndArchiveAttributesFromAll(string directory, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Information)) _logger.LogInformation("Trying to remove readonly/archive in {dir} ...", directory);
        const FileAttributes flags = FileAttributes.ReadOnly | FileAttributes.Archive;
        try
        {
            var entries = new FileSystemEnumerable<(string Path, FileAttributes Attributes)>(directory,
                static (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.Attributes), _recursiveSafe)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory && (entry.Attributes & flags) != 0
            };

            foreach (var entry in entries)
            {
                try
                {
                    File.SetAttributes(entry.Path, entry.Attributes & ~flags);
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Could not remove attributes from file ({file}), skipping", entry.Path);
                }
            }
        }
        catch (Exception e) when (e is DirectoryNotFoundException or UnauthorizedAccessException or PathTooLongException)
        {
            _logger.LogWarning(e, e.Message);
        }

        if (log && _logger.IsEnabled(LogLevel.Trace)) _logger.LogTrace("Completed trying to remove readonly and archive from all files");
    }

    public bool TryRemoveReadonlyAndArchiveAttribute(string fileName, bool log = true)
    {
        try
        {
            new FileInfo(fileName).RemoveReadOnlyOrArchivedAttribute();
            return true;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not remove attributes from file ({file}), skipping", fileName);
            return false;
        }
    }

    // Snapshot before deleting, keeping only full paths rather than FileInfo objects.
    private List<string> GetDeletionPaths(string directory, bool log)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug))
            FileSyncLog.Listing(_logger, directory, null);

        var paths = new List<string>();
        try
        {
            foreach (string path in System.IO.Directory.EnumerateFiles(System.IO.Path.GetFullPath(directory), "*", _recursiveSafe))
                paths.Add(path);
        }
        catch (Exception e) when (e is DirectoryNotFoundException or UnauthorizedAccessException or PathTooLongException)
        {
            _logger.LogWarning(e, e.Message);
        }

        return paths;
    }

    public void TryDeleteAll(string directory, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Information)) _logger.LogInformation("Deleting all files in {dir} ...", directory);
        foreach (string path in GetDeletionPaths(directory, log))
            TryDelete(path, log);
        if (log && _logger.IsEnabled(LogLevel.Trace)) _logger.LogTrace("Completed deleting all files");
    }

    public void DeleteAll(string directory, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Information)) _logger.LogInformation("Deleting all files in {directory} ...", directory);
        foreach (string path in GetDeletionPaths(directory, log))
            Delete(path, log);
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Deleted(_logger, directory, null);
    }

    public bool TryDelete(string filename, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.TryDelete(_logger, filename, null);
        try
        {
            File.Delete(filename);
            return true;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Exception deleting {filename}", filename);
            return false;
        }
    }

    public void Move(string source, string target, bool log = true)
    {
        if (source == target)
        {
            if (log && _logger.IsEnabled(LogLevel.Warning)) _logger.LogWarning("Not moving file ({source}) because source = target", source);
            return;
        }

        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Move(_logger, source, target, null);
        File.Move(source, target);
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Moved(_logger, source, target, null);
    }

    public void Copy(string source, string target, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Copy(_logger, source, target, null);
        File.Copy(source, target);
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Copied(_logger, source, target, null);
    }

    public bool TryCopy(string source, string target, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.TryCopy(_logger, source, target, null);
        try
        {
            File.Copy(source, target);
            if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Copied(_logger, source, target, null);
            return true;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Exception copying {source} to {target}", source, target);
            return false;
        }
    }

    public void CopyRecursively(string sourceDir, string destinationDir, bool overwrite = true, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.CopyDirectory(_logger, sourceDir, destinationDir, null);
        System.IO.Directory.CreateDirectory(destinationDir);

        // An entry is reported before its children. Create each target directory once
        // and derive the relative path from the enumerator's normalized root.
        var entries = new FileSystemEnumerable<(string? Source, string Target)>(sourceDir, (ref FileSystemEntry entry) =>
        {
            ReadOnlySpan<char> parent = entry.Directory[entry.RootDirectory.Length..].TrimStart(System.IO.Path.DirectorySeparatorChar);
            string target = System.IO.Path.Join(destinationDir, parent, entry.FileName);
            return (entry.IsDirectory ? null : entry.ToFullPath(), target);
        }, _recursive);

        foreach (var entry in entries)
        {
            if (entry.Source is null)
                System.IO.Directory.CreateDirectory(entry.Target);
            else
                File.Copy(entry.Source, entry.Target, overwrite);
        }
    }

    public void CopyDirectory(string sourceDirectory, string destinationDirectory, bool overwrite = true, bool log = true)
    {
        if (!System.IO.Directory.Exists(sourceDirectory)) throw new Exception($"Source directory ({sourceDirectory}) does not exist");
        System.IO.Directory.CreateDirectory(destinationDirectory);
        foreach (string filePath in System.IO.Directory.EnumerateFiles(sourceDirectory))
        {
            string destinationPath = System.IO.Path.Join(destinationDirectory, System.IO.Path.GetFileName(filePath.AsSpan()));
            File.Copy(filePath, destinationPath, overwrite);
        }
    }

    /// <summary>
    /// Returns a file's size.
    /// </summary>
    /// <param name="path">The file or directory to measure.</param>
    /// <returns>The size in bytes.</returns>
    [Pure]
    public static long GetSize(string path) => new FileInfo(path).Length;

    public string[] GetAllFileNamesInDirectoryRecursively(string directory, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.ListNames(_logger, directory, null);
        return [.. System.IO.Directory.EnumerateFiles(directory, "*", _recursive)];
    }

    public List<FileInfo> GetAllFileInfoInDirectoryRecursivelySafe(string directory, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.ListInfo(_logger, directory, null);
        var list = new List<FileInfo>();
        try
        {
            var files = new FileSystemEnumerable<FileInfo>(directory, static (ref entry) => (FileInfo)entry.ToFileSystemInfo(), _recursiveSafe)
            {
                ShouldIncludePredicate = static (ref entry) => !entry.IsDirectory
            };
            foreach (FileInfo file in files)
                list.Add(file);
        }
        catch (Exception e) when (e is DirectoryNotFoundException || e is UnauthorizedAccessException || e is PathTooLongException)
        {
            _logger.LogWarning(e, e.Message);
        }

        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.ListedInfo(_logger, directory, list.Count, null);
        return list;
    }

    public void RenameAllInDirectoryRecursively(string sourceDirectory, string oldValue, string newValue, bool log = true)
    {
        string[] allFiles = GetAllFileNamesInDirectoryRecursively(sourceDirectory, log);
        foreach (string file in allFiles)
        {
            string newFileName = file.Replace(oldValue, newValue);
            Move(file, newFileName, log);
        }
    }
}
