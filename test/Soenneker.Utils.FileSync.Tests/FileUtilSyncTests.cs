using System;
using System.Linq;
using System.IO;
using Soenneker.Utils.FileSync.Abstract;
using Soenneker.Tests.HostedUnit;


namespace Soenneker.Utils.FileSync.Tests;

[ClassDataSource<Host>(Shared = SharedType.PerTestSession)]
public class FileUtilSyncTests : HostedUnitTest
{
    private readonly IFileUtilSync _util;

    public FileUtilSyncTests(Host host) : base(host)
    {
        _util = Resolve<IFileUtilSync>(true);
    }

    [Test]
    public void Large_line_fallback_keeps_the_prefix_and_embedded_bom()
    {
        string path = System.IO.Path.GetTempFileName();
        try
        {
            string text = "first\nsecond\n\uFEFF" + new string('x', 1100000) + "\nend";
            System.IO.File.WriteAllText(path, text);
            if (!_util.ReadAsLines(path).SequenceEqual(System.IO.File.ReadAllLines(path)))
                throw new IOException("Large line fallback changed the contents.");
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Test]
    public void Batched_lines_keep_split_crlf_and_malformed_trailing_bytes()
    {
        string path = System.IO.Path.GetTempFileName();
        try
        {
            string text = string.Concat(Enumerable.Repeat("foo\r", 16384)) + "\na\nb\nc\n";
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
            System.IO.File.WriteAllBytes(path, [..bytes, 0xE2, 0x82]);
            if (!_util.ReadAsLines(path).SequenceEqual(System.IO.File.ReadAllLines(path)))
                throw new IOException("Repeated lines or final malformed character changed.");
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Test]
    [Arguments("\r\n")]
    [Arguments("\r")]
    [Arguments("\U0001F600\n")]
    public void Handles_line_and_character_boundaries_in_utf8_blocks(string boundary)
    {
        string path = System.IO.Path.GetTempFileName();
        try
        {
            string text = new string('x', 65535) + boundary + "\r\n" + new string('y', 150000) + "\nlast";
            System.IO.File.WriteAllText(path, text);
            if (!_util.ReadAsLines(path).SequenceEqual(System.IO.File.ReadAllLines(path)))
                throw new IOException("Unexpected line contents at a buffer boundary.");
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public void Recursive_copy_preserves_nested_files_and_empty_directories(bool trailingSeparator)
    {
        DirectoryInfo root = System.IO.Directory.CreateTempSubdirectory();
        try
        {
            var source = root.CreateSubdirectory("source");
            source.CreateSubdirectory("empty");
            var nested = source.CreateSubdirectory("nested");
            string target = System.IO.Path.Combine(root.FullName, "target");
            System.IO.File.WriteAllText(System.IO.Path.Combine(source.FullName, "top.txt"), "top");
            System.IO.File.WriteAllText(System.IO.Path.Combine(nested.FullName, "file.txt"), "nested");

            string suffix = trailingSeparator ? System.IO.Path.DirectorySeparatorChar.ToString() : string.Empty;
            _util.CopyRecursively(source.FullName + suffix, target + suffix);
            if (!System.IO.Directory.Exists(System.IO.Path.Combine(target, "empty")) ||
                System.IO.File.ReadAllText(System.IO.Path.Combine(target, "top.txt")) != "top" ||
                System.IO.File.ReadAllText(System.IO.Path.Combine(target, "nested", "file.txt")) != "nested")
                throw new IOException("Incomplete recursive copy.");
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Test]
    public void Line_reads_preserve_bom_line_endings_and_long_lines()
    {
        string path = System.IO.Path.GetTempFileName();
        try
        {
            foreach (var encoding in new[] { System.Text.Encoding.UTF8, System.Text.Encoding.Unicode, System.Text.Encoding.UTF32 })
            {
                string text = "header\r\n\n" + new string('x', 9000) + "\rfin\u00E9";
                System.IO.File.WriteAllText(path, text, encoding);
                if (!_util.ReadAsLines(path).SequenceEqual(System.IO.File.ReadAllLines(path)))
                    throw new IOException("Line content changed.");
            }
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Test]
    public void Memory_writes_rewind_and_leave_the_source_open()
    {
        string path = System.IO.Path.GetTempFileName();
        try
        {
            byte[] data = [1, 2, 3, 4];
            using var source = new MemoryStream(data, 1, 2, false);
            source.Position = 1;
            _util.Write(path, source);
            if (source.Position != source.Length || !System.IO.File.ReadAllBytes(path).AsSpan().SequenceEqual(data.AsSpan(1, 2)))
                throw new IOException("Unexpected memory stream contents.");
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}
