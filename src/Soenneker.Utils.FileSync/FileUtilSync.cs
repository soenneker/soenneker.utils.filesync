using System;
using System.Collections.Generic;
using System.Diagnostics.Contracts;
using System.IO;
using System.IO.Enumeration;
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
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("{name} start for {path} ...", nameof(File.ReadAllText), path);
        return File.ReadAllText(path);
    }

    public byte[] ReadToBytes(string path, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("{name} start for {path} ...", nameof(File.ReadAllBytes), path);
        return File.ReadAllBytes(path);
    }

    public List<string> ReadAsLines(string path, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("{name} start for {path} ...", nameof(File.ReadAllLines), path);
        return new List<string>(File.ReadLines(path));
    }

    public void WriteAllLines(string path, IEnumerable<string> lines, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("{name} start for {path} ...", nameof(File.WriteAllLines), path);
        File.WriteAllLines(path, lines);
    }

    public void Write(string path, string content, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("{name} start for {path} ...", nameof(File.WriteAllText), path);
        File.WriteAllText(path, content);
    }

    public void Write(string path, Stream stream, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Writing stream to {path} ...", path);
        stream.ToStart();
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.CopyTo(fs);
    }

    public void Write(string path, byte[] byteArray, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("{name} start for {path} ...", nameof(File.WriteAllBytes), path);
        File.WriteAllBytes(path, byteArray);
    }

    public bool Exists(string filename, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Checking if file exists: {filename} ...", filename);
        bool exists = File.Exists(filename);
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug(exists ? "File exists: {filename}" : "{filename} does not exist", filename);
        return exists;
    }

    public void Delete(string filename, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug))
            _logger.LogDebug("Deleting {filename} ...", filename);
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
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Deleting file if it exists: {filename} ...", filename);
        if (!Exists(filename, log)) return false;
        Delete(filename, log);
        return true;
    }

    public bool TryDeleteIfExists(string filename, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Trying to delete file if it exists: {filename} ...", filename);
        if (!Exists(filename, log)) return false;
        return TryDelete(filename, log);
    }

    public void TryRemoveReadonlyAndArchiveAttributesFromAll(string directory, bool log = true)
    {
        if (log) _logger.LogInformation("Trying to remove readonly/archive in {dir} ...", directory);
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

        if (log) _logger.LogTrace("Completed trying to remove readonly and archive from all files");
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
            _logger.LogDebug("Getting all files in {directory} recursively...", directory);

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
        if (log) _logger.LogInformation("Deleting all files in {dir} ...", directory);
        foreach (string path in GetDeletionPaths(directory, log))
            TryDelete(path, log);
        if (log) _logger.LogTrace("Completed deleting all files");
    }

    public void DeleteAll(string directory, bool log = true)
    {
        if (log) _logger.LogInformation("Deleting all files in {directory} ...", directory);
        foreach (string path in GetDeletionPaths(directory, log))
            Delete(path, log);
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Completed deleting all files from {directory}", directory);
    }

    public bool TryDelete(string filename, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Trying to delete {filename} ...", filename);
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
            if (log) _logger.LogWarning("Not moving file ({source}) because source = target", source);
            return;
        }

        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Moving {source} to {target} ...", source, target);
        File.Move(source, target);
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Finished moving {source} to {target}", source, target);
    }

    public void Copy(string source, string target, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Copying {source} to {target} ...", source, target);
        File.Copy(source, target);
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Finished copying {source} to {target}", source, target);
    }

    public bool TryCopy(string source, string target, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Trying to copy {source} to {target} ...", source, target);
        try
        {
            File.Copy(source, target);
            if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Finished copying {source} to {target}", source, target);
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
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Copying directory {sourceDir} to {destinationDir}...", sourceDir, destinationDir);
        System.IO.Directory.CreateDirectory(destinationDir);

        // An entry is reported before its children. Create each target directory once
        // and derive the relative path from the enumerator's normalized root.
        var entries = new FileSystemEnumerable<(string Source, string Target, bool IsDirectory)>(sourceDir, (ref FileSystemEntry entry) =>
        {
            string source = entry.ToFullPath();
            int offset = entry.RootDirectory.Length;
            if (!System.IO.Path.EndsInDirectorySeparator(entry.RootDirectory))
                offset++;
            string target = System.IO.Path.Join(destinationDir, source.AsSpan(offset));
            return (source, target, entry.IsDirectory);
        }, _recursive);

        foreach (var entry in entries)
        {
            if (entry.IsDirectory)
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
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Getting all files from directory ({directory}) recursively...", directory);
        return [.. System.IO.Directory.EnumerateFiles(directory, "*", _recursive)];
    }

    public List<FileInfo> GetAllFileInfoInDirectoryRecursivelySafe(string directory, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Getting all FileInfos in {directory} recursively...", directory);
        var list = new List<FileInfo>();
        try
        {
            var top = new DirectoryInfo(directory);
            foreach (FileInfo file in top.EnumerateFiles("*", _recursiveSafe))
                list.Add(file);
        }
        catch (Exception e) when (e is DirectoryNotFoundException || e is UnauthorizedAccessException || e is PathTooLongException)
        {
            _logger.LogWarning(e, e.Message);
        }

        if (log && _logger.IsEnabled(LogLevel.Debug)) _logger.LogDebug("Completed getting all files in {directory}, number: {number}", directory, list.Count);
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
