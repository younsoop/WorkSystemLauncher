using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("WorkSystemLauncher Setup")]
[assembly: AssemblyVersion("1.4.10.0")]
[assembly: AssemblyFileVersion("1.4.10.0")]

internal static class Setup
{
    private const string Title = "업무 시스템 바로가기";
    private const string AppName = "WorkSystemLauncher";
    private const string AppFile = AppName + ".exe";
    private const string Uninstaller = "Uninstall.exe";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RemoveKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WorkSystemLauncher";
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
    private static readonly string Shortcut = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), Title + ".lnk");

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
#if UNINSTALL
            if (MessageBox.Show("프로그램을 제거할까요? 저장된 계정 설정은 보관됩니다.", Title,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
            Remove();
            MessageBox.Show("프로그램을 제거했습니다.", Title);
#else
            if (args.Length == 2 && args[0] == "--extract")
            {
                Directory.CreateDirectory(args[1]);
                CopyResource(AppFile, Path.Combine(args[1], AppFile));
                CopyResource(Uninstaller, Path.Combine(args[1], Uninstaller));
                return 0;
            }
            if (!Environment.Is64BitOperatingSystem)
                throw new PlatformNotSupportedException("64비트 Windows가 필요합니다.");
            int parentId;
            if (args.Length == 2 && args[0] == "--upgrade" && int.TryParse(args[1], out parentId) && parentId > 0)
            {
                Upgrade(parentId);
                return 0;
            }
            if (MessageBox.Show("현재 Windows 사용자 계정에 설치할까요?", Title,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
            var app = Path.Combine(Folder, AppFile);
            if (File.Exists(app))
            {
                if (ReadVersion(app) > Assembly.GetExecutingAssembly().GetName().Version)
                    throw new InvalidOperationException("이미 더 높은 버전이 설치되어 있습니다.");
                StopInstalledLauncher(app);
            }
            InstallAndStart(app);
#endif
            return 0;
        }
        catch (Exception error)
        {
            if (args.Length == 0 || args[0] == "--upgrade") MessageBox.Show(error.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

#if UNINSTALL
    private static void Remove()
    {
        File.Delete(Path.Combine(Folder, AppFile));
        File.Delete(Shortcut);
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
        {
            var command = key == null ? null : key.GetValue(AppName) as string;
            if (string.Equals(command, Quote(Path.Combine(Folder, AppFile)) + " --startup", StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(AppName, false);
        }
        Registry.CurrentUser.DeleteSubKeyTree(RemoveKey, false);
        var current = Path.Combine(Folder, Uninstaller);
        if (File.Exists(current))
        {
            var temporary = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".exe");
            File.Move(current, temporary);
        }
        if (Directory.Exists(Folder) && Directory.GetFileSystemEntries(Folder).Length == 0)
            Directory.Delete(Folder);
    }
#else
    private static void Upgrade(int parentId)
    {
        var app = Path.Combine(Folder, AppFile);
        if (!File.Exists(app)) throw new InvalidOperationException("기존 설치를 찾을 수 없습니다.");
        var installedVersion = ReadVersion(app);
        var updateVersion = Assembly.GetExecutingAssembly().GetName().Version;
        if (updateVersion <= installedVersion)
            throw new InvalidOperationException("설치된 버전보다 높은 버전만 자동 업데이트할 수 있습니다.");

        Process parent = null;
        try { parent = Process.GetProcessById(parentId); }
        catch (ArgumentException) { }
        if (parent != null)
        {
            using (parent)
            {
                if (!parent.WaitForExit(30000))
                    throw new IOException("기존 프로그램이 종료되지 않았습니다. 트레이에서 종료한 후 다시 시도하세요.");
            }
        }

        StopInstalledLauncher(app);
        InstallAndStart(app);
    }

    private static Version ReadVersion(string path)
    {
        var version = FileVersionInfo.GetVersionInfo(path);
        return new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart, version.FilePrivatePart);
    }

    private static void StopInstalledLauncher(string app)
    {
        foreach (var process in Process.GetProcessesByName(AppName))
        {
            using (process)
            {
                string path;
                try { path = process.MainModule.FileName; }
                catch (InvalidOperationException) { continue; }
                catch (System.ComponentModel.Win32Exception) { continue; }
                if (!string.Equals(path, app, StringComparison.OrdinalIgnoreCase)) continue;
                if (process.CloseMainWindow() && process.WaitForExit(1500)) continue;
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                if (!process.WaitForExit(5000))
                    throw new IOException("기존 프로그램을 종료할 수 없습니다.");
            }
        }
    }

    private static void InstallAndStart(string app)
    {
        Install();
        if (ReadVersion(app) != Assembly.GetExecutingAssembly().GetName().Version)
            throw new InvalidDataException("설치된 실행 파일의 버전이 일치하지 않습니다.");
        using (var process = Process.Start(app))
            if (process == null) throw new InvalidOperationException("새 프로그램을 실행할 수 없습니다.");
    }
    private static void Install()
    {
        Directory.CreateDirectory(Folder);
        var app = Path.Combine(Folder, AppFile);
        var uninstall = Path.Combine(Folder, Uninstaller);
        try
        {
            CopyResource(AppFile, app);
            CopyResource(Uninstaller, uninstall);
        }
        catch (IOException error)
        {
            throw new IOException("설치 파일을 복사할 수 없습니다. 실행 중인 경우 트레이 메뉴에서 ‘종료’를 선택하고 다시 시도하세요.\n" + error.Message, error);
        }
        CreateShortcut(app);
        using (var key = Registry.CurrentUser.CreateSubKey(RemoveKey))
        {
            key.SetValue("DisplayName", Title);
            key.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
            key.SetValue("InstallLocation", Folder);
            key.SetValue("DisplayIcon", app);
            key.SetValue("UninstallString", Quote(uninstall));
            key.SetValue("EstimatedSize", checked((int)((new FileInfo(app).Length + 1023) / 1024)), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    private static void CopyResource(string name, string destination)
    {
        var temporary = destination + "." + Guid.NewGuid() + ".tmp";
        try
        {
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (source == null) throw new InvalidDataException("설치 구성 요소가 없습니다. " + name);
                using (var target = File.Create(temporary)) source.CopyTo(target);
            }
            if (File.Exists(destination)) File.Replace(temporary, destination, null);
            else File.Move(temporary, destination);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void CreateShortcut(string app)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Shortcut));
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        try
        {
            dynamic link = shell.CreateShortcut(Shortcut);
            try
            {
                link.TargetPath = app;
                link.WorkingDirectory = Folder;
                link.Save();
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }
#endif

    private static string Quote(string path) { return "\"" + path + "\""; }
}
