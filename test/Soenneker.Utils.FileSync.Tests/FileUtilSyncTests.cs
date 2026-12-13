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
}
