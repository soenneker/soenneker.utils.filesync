using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.Contracts;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Soenneker.Extensions.FileInfo;
using Soenneker.Extensions.Stream;
using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.FileSync.Abstract;

namespace Soenneker.Utils.FileSync;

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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public List<string> ReadAsLines(string path, bool log = true)
    {
        if (log && _logger.IsEnabled(LogLevel.Debug)) FileSyncLog.Start(_logger, nameof(File.ReadAllLines), path, null);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        if (!stream.CanSeek)
            return ReadWithEncodingDetection(stream, 0);

        long length = stream.Length;
        char[]? characters = null;
        byte[] buffer = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(length, 128, 4096));
        try
        {
            int read = stream.Read(buffer);
            if (read == 0)
                return [];

            int start = buffer.AsSpan(0, read).StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
            if (start == 0 && buffer[0] is (0x00 or 0xEF or 0xFE or 0xFF))
            {
                stream.Position = 0;
                return ReadWithEncodingDetection(stream, length);
            }

            int capacity = read == length ? CountLines(buffer.AsSpan(start, read - start)) : 0;
            string?[]? singleCharacters = null;
            var lines = new List<string>(capacity);
            int pending = 0;
            bool skipLineFeed = false;
            do
            {
                int end = pending + read;
                if (skipLineFeed && buffer[0] == '\n')
                    start++;
                skipLineFeed = false;

                // CR and LF cannot be part of a multibyte UTF-8 character. Keep incomplete
                // lines as bytes, including any partial character, until the next block.
                int search = Math.Max(start, pending);
                // ASCII byte offsets correspond exactly to UTF-16 offsets. Widen a block
                // once instead of invoking the UTF-8 decoder for every short line.
                bool ascii = end is >= 256 and <= 4096 && end <= length && Ascii.IsValid(buffer.AsSpan(start, end - start));
                if (ascii)
                {
                    characters ??= ArrayPool<char>.Shared.Rent((int)Math.Clamp(length, 256, 4096));
                    Ascii.ToUtf16(buffer.AsSpan(start, end - start), characters.AsSpan(start), out _);
                }

                bool checkRun = true;
                while (search < end)
                {
                    int offset = buffer.AsSpan(search, end - search).IndexOfAny((byte)'\r', (byte)'\n');
                    if (offset < 0)
                        break;

                    int separator = search + offset;
                    if (capacity == 0 && lines.Count == 1)
                        lines.EnsureCapacity((int)Math.Clamp(length / Math.Max(separator - start + 1L, 4L), 2, 8192));

                    int lineStart = start;
                    string line;
                    if (separator == start + 1 && buffer[start] < 128 && length >= 512 && (capacity == 0 || length < 8L * capacity))
                    {
                        singleCharacters ??= new string?[128];
                        line = singleCharacters[buffer[start]] ??= ((char)buffer[start]).ToString();
                    }
                    else if (ascii)
                    {
                        line = new string(characters.AsSpan(start, separator - start));
                    }
                    else
                    {
                        line = Encoding.UTF8.GetString(buffer, start, separator - start);
                    }

                    lines.Add(line);
                    start = separator + 1;
                    if (buffer[separator] == '\r')
                    {
                        if (start == end)
                            skipLineFeed = true;
                        else if (buffer[start] == '\n')
                            start++;
                    }

                    // Skip the header and check once per block for consecutive copies.
                    if (checkRun && lines.Count > 1 && end - start >= 32)
                    {
                        checkRun = false;
                        start += AppendCopies(lines, line, buffer.AsSpan(lineStart, end - lineStart), start - lineStart);
                    }

                    search = start;
                }

                pending = end - start;
                if (pending == buffer.Length && stream.Position == length)
                    break;

                // A very large multibyte line can exceed the maximum byte array length.
                // Hand it back to the character-based reader before the rental grows too large.
                if (pending == buffer.Length && pending >= 1024 * 1024)
                {
                    // Resume at this line without treating an embedded U+FEFF as a file preamble.
                    stream.Position -= pending;
                    using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
                    while (reader.ReadLine() is { } remaining)
                        lines.Add(remaining);

                    return lines;
                }

                if (pending == buffer.Length)
                {
                    byte[] larger = ArrayPool<byte>.Shared.Rent(checked(pending + 1));
                    buffer.CopyTo(larger, 0);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }
                else if (pending > 0 && start > 0)
                    buffer.AsSpan(start, pending).CopyTo(buffer);

                start = 0;
                read = stream.Read(buffer.AsSpan(pending));
            } while (read != 0);

            if (pending > 0)
                lines.Add(Encoding.UTF8.GetString(buffer, 0, pending));

            return lines;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (characters is not null)
                ArrayPool<char>.Shared.Return(characters);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int CountLines(ReadOnlySpan<byte> contents)
    {
        int count = contents.Count((byte)'\n');
        if (!contents.IsEmpty && contents[^1] != '\n')
            count++;

        // Count standalone CRs. A trailing CR is included by the final-line check above.
        while (contents.Length > 1)
        {
            int cr = contents[..^1].IndexOf((byte)'\r');
            if (cr < 0)
                break;

            if (contents[cr + 1] != '\n')
                count++;

            contents = contents[(cr + 1)..];
        }

        return count;
    }

    private static int AppendCopies(List<string> lines, string line, ReadOnlySpan<byte> block, int stride)
    {
        ReadOnlySpan<byte> tail = block[stride..];
        int copies = tail.CommonPrefixLength(block) / stride;
        int after = copies * stride;
        // Leave a potential CRLF pair to the normal loop, even when split across blocks.
        if (copies > 0 && block[stride - 1] == '\r' && (after == tail.Length || tail[after] == '\n'))
            copies--;

        if (copies == 0)
            return 0;

        int count = lines.Count;
        CollectionsMarshal.SetCount(lines, checked(count + copies));
        CollectionsMarshal.AsSpan(lines)[count..].Fill(line);
        return copies * stride;
    }

    private static List<string> ReadWithEncodingDetection(FileStream stream, long length)
    {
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
