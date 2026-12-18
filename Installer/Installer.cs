using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Установка Подручного")]
[assembly: AssemblyProduct("Подручный")]

// Установщик Подручного. Внутри (как ресурс) лежит Podruchny.exe.
//   Podruchny_Setup.exe            — установка или обновление (поверх старой версии, настройки сохраняются)
//   Podruchny_Setup.exe /silent    — без окон (/launch — ещё и запустить программу после установки)
//   Setup.exe /uninstall           — удаление (его же вызывает «Программы и компоненты»)
static class Installer
{
    const string AppName = "Подручный";
    const string AppExe = "Podruchny.exe";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Podruchny";
    static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Podruchny");
    static readonly string StartMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName);
    static readonly string DesktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        bool silent = Array.IndexOf(args, "/silent") >= 0;
        try
        {
            if (Array.IndexOf(args, "/uninstall") >= 0) return Uninstall(silent);
            return Install(silent);
        }
        catch (Exception ex)
        {
            if (!silent) MessageBox.Show(ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static string NewVersion()
    {
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("version.txt"))
        using (var r = new StreamReader(s)) return r.ReadToEnd().Trim();
    }

    static string InstalledVersion()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                return k == null ? null : Convert.ToString(k.GetValue("DisplayVersion"));
        }
        catch { return null; }
    }

    static int Install(bool silent)
    {
        bool launch = Array.IndexOf(Environment.GetCommandLineArgs(), "/launch") >= 0;
        string newVer = NewVersion(), oldVer = InstalledVersion();
        bool update = oldVer != null;
        bool desktop = true;
        if (!silent)
        {
            if (!ShowWizard(newVer, oldVer, out desktop)) return 0;
        }
        CloseRunningApp();
        Directory.CreateDirectory(InstallDir);

        // 1) основной exe (ресурс -> файл; сначала во временный, потом замена, чтобы не оставить битый файл)
        string target = Path.Combine(InstallDir, AppExe), tmp = target + ".new";
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(AppExe))
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write)) s.CopyTo(f);
        if (File.Exists(target)) File.Delete(target);
        File.Move(tmp, target);

        // 2) копия установщика для удаления
        string setup = Path.Combine(InstallDir, "Setup.exe");
        string self = Assembly.GetExecutingAssembly().Location;
        if (!String.Equals(Path.GetFullPath(self), Path.GetFullPath(setup), StringComparison.OrdinalIgnoreCase))
            File.Copy(self, setup, true);

        // 3) ярлыки
        Directory.CreateDirectory(StartMenuDir);
        MakeShortcut(Path.Combine(StartMenuDir, AppName + ".lnk"), target);
        if (desktop) MakeShortcut(DesktopLink, target);
        else if (File.Exists(DesktopLink)) File.Delete(DesktopLink);

        // 4) запись в «Программы и компоненты»
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", newVer);
            k.SetValue("Publisher", AppName);
            k.SetValue("DisplayIcon", target);
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", "\"" + setup + "\" /uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        if (!silent)
        {
            var r = MessageBox.Show((update ? "Подручный обновлён до версии " : "Подручный установлен, версия ") + newVer + ".\n\nЗапустить сейчас?",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r == DialogResult.Yes) Process.Start(new ProcessStartInfo(target) { WorkingDirectory = InstallDir, UseShellExecute = true });
        }
        else if (launch)
            Process.Start(new ProcessStartInfo(target) { WorkingDirectory = InstallDir, UseShellExecute = true });
        return 0;
    }

    static int Uninstall(bool silent)
    {
        bool removeData = false;
        if (!silent)
        {
            if (MessageBox.Show("Удалить Подручного с этого компьютера?", AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
            removeData = MessageBox.Show("Удалить также ваши настройки, обои и иконку?\n(Если нажать «Нет», они останутся для будущей установки.)",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }
        CloseRunningApp();
        try { if (File.Exists(DesktopLink)) File.Delete(DesktopLink); } catch { }
        try { if (Directory.Exists(StartMenuDir)) Directory.Delete(StartMenuDir, true); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        if (removeData)
            try { Directory.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCHelper"), true); } catch { }
        try { File.Delete(Path.Combine(InstallDir, AppExe)); } catch { }
        // Setup.exe запущен из этой папки, поэтому её удаляет отдельная команда после выхода
        var psi = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & rd /s /q \"" + InstallDir + "\"")
        { CreateNoWindow = true, UseShellExecute = false };
        Process.Start(psi);
        if (!silent) MessageBox.Show("Подручный удалён.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    static void CloseRunningApp()
    {
        foreach (var p in Process.GetProcessesByName("Podruchny"))
        {
            try
            {
                string path = null;
                try { path = p.MainModule.FileName; } catch { }
                if (path != null && !path.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase)) continue;
                p.CloseMainWindow();
                if (!p.WaitForExit(3000)) { p.Kill(); p.WaitForExit(3000); }
            }
            catch { }
        }
    }

    static void MakeShortcut(string lnk, string target)
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        object sh = Activator.CreateInstance(t);
        object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
        Type st = sc.GetType();
        st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
        st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
        st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
        st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { AppName });
        st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
    }

    static bool ShowWizard(string newVer, string oldVer, out bool desktop)
    {
        bool update = oldVer != null;
        var f = new Form
        {
            Text = AppName + " — " + (update ? "обновление" : "установка"),
            StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ClientSize = new Size(440, 230), Font = new Font("Segoe UI", 9.5f)
        };
        try { f.Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }
        f.Controls.Add(new Label { Text = AppName, Left = 20, Top = 16, AutoSize = true, Font = new Font("Segoe UI", 18f, FontStyle.Bold) });
        f.Controls.Add(new Label
        {
            Left = 22, Top = 60, Width = 400, Height = 40,
            Text = update ? "Найдена версия " + oldVer + ". Будет установлена версия " + newVer + ".\nВаши настройки сохранятся."
                          : "Версия " + newVer + ".\nБудет установлено для текущего пользователя, права администратора не нужны."
        });
        f.Controls.Add(new Label { Left = 22, Top = 108, Width = 400, Height = 20, ForeColor = Color.Gray, Text = "Папка: " + InstallDir, AutoEllipsis = true });
        var cb = new CheckBox { Text = "Ярлык на рабочем столе", Left = 22, Top = 140, AutoSize = true, Checked = true };
        f.Controls.Add(cb);
        var ok = new Button { Text = update ? "Обновить" : "Установить", Left = 230, Top = 184, Width = 90, Height = 30, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", Left = 330, Top = 184, Width = 90, Height = 30, DialogResult = DialogResult.Cancel };
        f.Controls.Add(ok); f.Controls.Add(cancel);
        f.AcceptButton = ok; f.CancelButton = cancel;
        bool res = f.ShowDialog() == DialogResult.OK;
        desktop = cb.Checked;
        return res;
    }
}
