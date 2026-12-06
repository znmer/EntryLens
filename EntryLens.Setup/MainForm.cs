using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EntryLens.SetupWizard;

/// <summary>
/// 安装向导：让用户选装到哪，然后把内嵌的官方安装包以 --installto 静默拉起。
/// 界面和提示都在这一层，官方安装包保持原样（自动更新、卸载都由它负责）。
/// </summary>
internal sealed class MainForm : Form
{
    private const string SetupResource = "EntryLens-win-Setup.exe";
    private const string StubName = "EntryLens.exe";

    private readonly TextBox _path = new TextBox();
    private readonly Button _browse = new Button();
    private readonly Button _primary = new Button();
    private readonly Button _cancel = new Button();
    private readonly Label _hint = new Label();
    private readonly Label _status = new Label();
    private readonly ProgressBar _progress = new ProgressBar();

    private bool _busy;
    private string? _installedTo;

    /// <summary>自查用：非空时启动即按这个路径安装，不弹任何提示。</summary>
    public string? AutoInstall { get; set; }

    /// <summary>自查用：自动安装的结果写到这个文件。</summary>
    public string? ResultFile { get; set; }

    public MainForm()
    {
        Text = "安装 EntryLens";
        Font = new Font("Microsoft YaHei UI", 9F);
        BackColor = SystemColors.Window;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(452, 162);
        Icon = LoadAppIcon();

        var label = new Label
        {
            Text = "安装位置",
            AutoSize = true,
            Location = new Point(12, 17),
        };

        _path.Location = new Point(76, 14);
        _path.Size = new Size(292, 23);
        _path.Text = DefaultPath();
        _path.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _browse.Text = "浏览…";
        _browse.Location = new Point(376, 13);
        _browse.Size = new Size(64, 26);
        _browse.Click += Browse_Click;
        _browse.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        _hint.Text = @"不需要管理员权限。别选 Program Files 这类系统文件夹。";
        _hint.ForeColor = SystemColors.GrayText;
        _hint.Location = new Point(12, 44);
        _hint.Size = new Size(428, 18);
        _hint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        var sizeHint = new Label
        {
            Text = @"装完占 400MB 左右，大概要一分钟。",
            ForeColor = SystemColors.GrayText,
            Location = new Point(12, 62),
            Size = new Size(428, 18),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };

        _progress.Location = new Point(12, 88);
        _progress.Size = new Size(428, 6);
        _progress.Visible = false;
        _progress.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _status.Text = "";
        _status.Location = new Point(12, 98);
        _status.Size = new Size(428, 20);
        _status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _primary.Text = "安装";
        _primary.Location = new Point(352, 124);
        _primary.Size = new Size(88, 32);
        _primary.Click += Primary_Click;
        _primary.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;

        _cancel.Text = "取消";
        _cancel.Location = new Point(256, 124);
        _cancel.Size = new Size(88, 32);
        _cancel.DialogResult = DialogResult.Cancel;
        _cancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;

        Controls.AddRange(new Control[]
        {
            label, _path, _browse, _hint, sizeHint, _progress, _status, _primary, _cancel,
        });
        AcceptButton = _primary;
        CancelButton = _cancel;

        Load += delegate
        {
            if (AutoInstall is { Length: > 0 })
            {
                _path.Text = AutoInstall;
                BeginInvoke((Action)StartAutoInstall);
                return;
            }

            _path.Focus();
            _path.SelectAll();
        };
        FormClosing += OnFormClosing;
    }

    // ── 主流程 ──────────────────────────────────────────────

    private async void StartAutoInstall()
    {
        var target = Normalize(_path.Text);
        if (!TryPrepare(target, out var problem))
        {
            Report("校验失败：" + problem);
            return;
        }

        await InstallAsync(target);

        if (_installedTo is not null)
            Report("成功：" + _installedTo);
    }

    private void Report(string text)
    {
        if (ResultFile is { Length: > 0 })
        {
            try { File.WriteAllText(ResultFile, text); } catch { }
        }

        Close();
    }

    private async void Primary_Click(object? sender, EventArgs e)
    {
        if (_installedTo is string done)
        {
            LaunchApp(done);
            return;
        }

        if (_busy) return;

        var target = Normalize(_path.Text);
        if (!TryPrepare(target, out var problem))
        {
            Warn(problem);
            return;
        }

        if (File.Exists(Path.Combine(target, StubName)))
        {
            var answer = MessageBox.Show(this,
                target + " 里已经有 EntryLens。\r\n\r\n继续会覆盖程序文件，设置和历史不动。",
                "已经装过",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);
            if (answer != DialogResult.OK) return;
        }

        await InstallAsync(target);
    }

    private async Task InstallAsync(string target)
    {
        SetBusy(true);
        _status.Text = "正在解压安装包…";
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Maximum = 100;
        _progress.Value = 0;
        _progress.Visible = true;

        string? setupPath = null;
        try
        {
            setupPath = await Task.Run(() => Extract());

            _progress.Style = ProgressBarStyle.Marquee;
            _status.Text = "正在安装，大概要一分钟…";

            var code = await RunSetupAsync(setupPath, target);
            if (code != 0)
            {
                ShowFailure(code);
                return;
            }

            _installedTo = target;
            _progress.Visible = false;
            _status.Text = "装好了。";
            _path.ReadOnly = true;
            _browse.Enabled = false;
            _primary.Text = "打开 EntryLens";
            _cancel.Text = "关闭";
            _hint.Text = target + @" 里的程序可以随时从「设置 → 应用」卸载。";
        }
        catch (Exception ex)
        {
            _progress.Visible = false;
            _status.Text = "没装成。";
            MessageBox.Show(this,
                ex.Message + "\r\n\r\n如果一直失败，可以直接用 EntryLens-win-Setup.exe 安装。",
                "安装失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
            DeleteQuietly(setupPath);
        }
    }

    private string Extract()
    {
        var dir = Path.Combine(Path.GetTempPath(), "EntryLensSetup");
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, SetupResource);

        using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(SetupResource))
        {
            if (source is null)
                throw new InvalidOperationException("安装包数据缺失，这个文件可能没下载完整。");

            var buffer = new byte[1 << 20];
            var total = source.Length;
            var lastPercent = -1;
            long written = 0;

            using (var file = File.Create(dest))
            {
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    file.Write(buffer, 0, read);
                    written += read;

                    var percent = (int)(written * 100 / total);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        var value = percent;
                        BeginInvoke((Action)(() => SetProgress(value)));
                    }
                }
            }
        }

        return dest;
    }

    private void SetProgress(int percent)
    {
        if (percent < 0) percent = 0;
        if (percent > 100) percent = 100;
        _progress.Value = percent;
    }

    private static async Task<int> RunSetupAsync(string setupPath, string target)
    {
        var start = new ProcessStartInfo(setupPath)
        {
            Arguments = "--installto \"" + target + "\" --silent",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(setupPath),
        };

        using (var process = Process.Start(start))
        {
            if (process is null)
                throw new InvalidOperationException("安装程序没能启动。");

            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();

            await Task.Run(() => process.WaitForExit());

            try
            {
                var log = Path.Combine(Path.GetDirectoryName(setupPath), "install.log");
                File.WriteAllText(log, await output + await error);
            }
            catch
            {
                // 日志写不了不影响安装结果
            }

            return process.ExitCode;
        }
    }

    // ── 路径处理 ────────────────────────────────────────────

    private static string DefaultPath()
    {
        // 已经装过就沿用那个位置，避免重装又跑到默认目录变成两份
        var installed = ReadInstalledLocation();
        if (installed is { Length: > 0 }) return installed;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EntryLens");
    }

    private static string? ReadInstalledLocation()
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Uninstall\EntryLens"))
            {
                if (key?.GetValue("InstallLocation") is string value
                    && !string.IsNullOrWhiteSpace(value)
                    && Directory.Exists(value))
                {
                    return value.TrimEnd('\\', '/');
                }
            }
        }
        catch
        {
            // 读不到就当没装过
        }

        return null;
    }

    private static string Normalize(string raw)
    {
        var text = (raw ?? "").Trim().Trim('"').Trim();
        if (text.Length == 0) return "";

        try
        {
            text = Path.GetFullPath(text);
        }
        catch
        {
            // 留给下面的校验去报错
        }

        return text.TrimEnd('\\', '/');
    }

    private bool TryPrepare(string target, out string problem)
    {
        if (target.Length == 0)
        {
            problem = "还没填安装位置。";
            return false;
        }

        if (target.Length < 3 || target[1] != ':')
        {
            problem = @"要填完整路径，比如 D:\Apps\EntryLens。";
            return false;
        }

        if (IsProtected(target))
        {
            problem = @"Program Files、Windows 这些文件夹需要管理员权限，换一个，比如 D:\Apps\EntryLens。";
            return false;
        }

        try
        {
            Directory.CreateDirectory(target);
            var probe = Path.Combine(target, ".entrylens-probe");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
        }
        catch
        {
            problem = "这个位置写不进去，换一个文件夹。";
            return false;
        }

        problem = "";
        return true;
    }

    private static bool IsProtected(string target)
    {
        var folders = new[]
        {
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
        };

        foreach (var folder in folders)
        {
            var root = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(root)) continue;
            if (IsUnder(target, root, true)) return true;
        }

        var systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        return IsUnder(target, systemDrive, false);
    }

    private static bool IsUnder(string target, string root, bool allowRootItself)
    {
        root = root.TrimEnd('\\', '/');
        if (string.Equals(target, root, StringComparison.OrdinalIgnoreCase))
            return !allowRootItself;

        return target.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)
               || target.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
    }

    private void Browse_Click(object? sender, EventArgs e)
    {
        var current = Normalize(_path.Text);
        string seed;

        if (Directory.Exists(current))
        {
            seed = current;
        }
        else
        {
            var parent = Path.GetDirectoryName(current);
            seed = !string.IsNullOrEmpty(parent) && Directory.Exists(parent)
                ? parent
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        using (var dialog = new FolderBrowserDialog())
        {
            dialog.Description = "选一个放 EntryLens 的文件夹";
            dialog.ShowNewFolderButton = true;
            dialog.SelectedPath = seed;

            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            _path.Text = Path.Combine(dialog.SelectedPath, "EntryLens");
        }

        _path.Focus();
        _path.SelectAll();
    }

    // ── 收尾 ────────────────────────────────────────────────

    private void LaunchApp(string folder)
    {
        var exe = Path.Combine(folder, StubName);
        if (!File.Exists(exe))
        {
            MessageBox.Show(this, "没找到程序文件，可能被删掉了。重新装一次。",
                "打开", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "打开", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowFailure(int code)
    {
        _progress.Visible = false;
        _status.Text = "没装成（错误码 " + code + "）。";
        _primary.Text = "重试";

        var log = Path.Combine(Path.GetTempPath(), "EntryLensSetup", "install.log");

        if (AutoInstall is { Length: > 0 })
        {
            Report("失败：" + _status.Text + " 日志：" + log);
            return;
        }

        var tail = File.Exists(log) ? "\r\n\r\n详细日志：" + log : "";

        MessageBox.Show(this,
            "没装成（错误码 " + code + "）。\r\n\r\n常见原因：目标文件夹被占用、磁盘空间不够。" +
            "\r\n也可以直接用 EntryLens-win-Setup.exe 安装试试。" + tail,
            "安装失败",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }

    private void Warn(string message)
    {
        MessageBox.Show(this, message, "安装位置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        _path.Focus();
        _path.SelectAll();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _path.Enabled = !busy;
        _browse.Enabled = !busy;
        _primary.Enabled = !busy;
        _cancel.Enabled = !busy;
        Cursor = busy ? Cursors.AppStarting : Cursors.Default;
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_busy) return;
        e.Cancel = true;
        MessageBox.Show(this, "还在装，等它跑完。", "安装", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void DeleteQuietly(string? file)
    {
        if (string.IsNullOrEmpty(file)) return;
        try { File.Delete(file); } catch { }
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            using (var stream = Assembly.GetExecutingAssembly()
                       .GetManifestResourceStream("EntryLens.Setup.app.ico"))
            {
                if (stream is not null) return new Icon(stream);
            }
        }
        catch
        {
            // 退回 exe 自身图标
        }

        try
        {
            return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            return null;
        }
    }
}
