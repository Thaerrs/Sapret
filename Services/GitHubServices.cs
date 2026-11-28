using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace Zapret.Services;

public class GitHubService
{
    public string InstallDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Sapret",
        "zapret");

    public bool IsInstalled()
    {
        return Directory.Exists(InstallDirectory) &&
               Directory.GetFiles(InstallDirectory, "*.bat").Length > 0;
    }

    public async Task InstallFromArchiveAsync(string archivePath)
    {
        if (!File.Exists(archivePath))
            throw new FileNotFoundException("Выбранный архив не найден.");

        await Task.Run(() =>
        {
            if (Directory.Exists(InstallDirectory))
                Directory.Delete(InstallDirectory, true);

            Directory.CreateDirectory(InstallDirectory);

            using (var archive = ArchiveFactory.Open(archivePath))
            {
                foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
                {
                    entry.WriteToDirectory(InstallDirectory, new ExtractionOptions
                    {
                        ExtractFullPath = true,
                        Overwrite = true
                    });
                }
            }

            var subDirs = Directory.GetDirectories(InstallDirectory);
            if (subDirs.Length == 1 && Directory.GetFiles(InstallDirectory).Length == 0)
            {
                var innerDir = subDirs.First();
                foreach (var file in Directory.GetFiles(innerDir))
                    File.Move(file, Path.Combine(InstallDirectory, Path.GetFileName(file)));
                foreach (var dir in Directory.GetDirectories(innerDir))
                    Directory.Move(dir, Path.Combine(InstallDirectory, Path.GetFileName(dir)));
                Directory.Delete(innerDir);
            }
        });
    }
}
