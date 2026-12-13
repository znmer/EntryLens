using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EntryLens.SetupWizard;

/// <summary>
/// 安装向导：两屏。第一屏只问装到哪，第二屏是「安装完成」加两个勾选项。
/// 底下仍是官方安装包（--installto 静默拉起），自动更新与卸载都由它负责。
/// </summary>
internal sealed class MainForm : Form
{
    private const string SetupResource = "EntryLens-win-Setup.exe";
    private const string StubName = "EntryLens.exe";
    private const string ShortcutName = "EntryLens.lnk";

    private readonly Label _pathLabel = new Label();
    private readonly TextBox _path = new TextBox();
    private readonly Button _browse = new Button();
    private readonly Label _status = new Label();
    private readonly ProgressBar _progress = new ProgressBar();
    private readonly Label _doneTitle = new Label();
    private readonly CheckBox _desktopShortcut = new CheckBox();
    private readonly CheckBox _launchNow = new CheckBox();
    private readonly Button _primary = new Button();
    private readonly Button _cancel = new Button();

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
        ClientSize = new Size(452, 148);
        Icon = LoadAppIcon();

        _pathLabel.Text = "安装位置";
        _pathLabel.AutoSize = true;
        _pathLabel.Location = new Point(12, 17);

        _path.Location = new Point(76, 14);
        _path.Size = new Size(292, 23);
        _path.Text = DefaultPath();
        _path.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _browse.Text = "浏览…";
        _browse.Location = new Point(376, 13);
        _browse.Size = new Size(64, 26);
        _browse.Click += Browse_Click;
        _browse.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        _progress.Location = new Point(12, 52);
        _progress.Size = new Size(428, 4);
        _progress.Visible = false;
        _progress.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _status.Text = "";
        _status.Location = new Point(12, 58);
        _status.Size = new Size(428, 18);
        _status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        _doneTitle.Text = "安装完成";
        _doneTitle.Font = new Font(Font.FontFamily, 11.5F, FontStyle.Bold);
        _doneTitle.AutoSize = true;
        _doneTitle.Location = new Point(12, 18);
        _doneTitle.Visible = false;

        _desktopShortcut.Text = "添加桌面快捷方式";
        _desktopShortcut.AutoSize = true;
        _desktopShortcut.Checked = true;
        _desktopShortcut.Location = new Point(12, 52);
        _desktopShortcut.Visible = false;

        _launchNow.Text = "立即启动";
        _launchNow.AutoSize = true;
        _launchNow.Checked = false;
        _launchNow.Location = new Point(12, 80);
        _launchNow.Visible = false;

        _primary.Text = "安装";
        _primary.Location = new Point(352, 108);
        _primary.Size = new Size(88, 32);
        _primary.Click += Primary_Click;
        _primary.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;

        _cancel.Text = "取消";
        _cancel.Location = new Point(256, 108);
        _cancel.Size = new Size(88, 32);
        _cancel.DialogResult = DialogResult.Cancel;
        _cancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;

        Controls.AddRange(new Control[]
        {
            _pathLabel, _path, _browse, _progress, _status,
            _doneTitle, _desktopShortcut, _launchNow, _primary, _cancel,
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
        if (_busy) return;

        if (_installedTo is string done)
        {
            ApplyShortcutChoice(done);
            var launch = _launchNow.Checked;
            Close();
            if (launch) LaunchApp(done);
            return;
        }

        var target = Normalize(_path.Text);
        if (!TryPrepare(target, out var problem))
        {
            MessageBox.Show(this, problem, "安装位置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _path.Focus();
            _path.SelectAll();
            return;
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
            _status.Text = "正在安装…";

            var code = await RunSetupAsync(setupPath, target);
            if (code != 0)
            {
                ShowFailure(code);
                return;
            }

            _progress.Visible = false;
            _status.Text = "";

            if (AutoInstall is { Length: > 0 })
            {
                _installedTo = target;
                return;
            }

            EnterDoneState(target);
        }
        catch (Exception ex)
        {
            _progress.Visible = false;
            _status.Text = "";
            MessageBox.Show(this, ex.Message, "安装失败",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
            DeleteQuietly(setupPath);
        }
    }

    /// <summary>切到「安装完成」这一屏。</summary>
    private void EnterDoneState(string target)
    {
        _installedTo = target;

        _pathLabel.Visible = false;
        _path.Visible = false;
        _browse.Visible = false;
        _status.Visible = false;

        _doneTitle.Visible = true;
        _desktopShortcut.Visible = true;
        _launchNow.Visible = true;

        _primary.Text = "完成";
        _cancel.Visible = false;
        _primary.Focus();
    }

    private string Extract()
    {
        var dir = Path.Combine(Path.GetTempPath(), "EntryLensSetup");
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, SetupResource);

        using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(SetupResource))
        {
            if (source is null)
                throw new InvalidOperationException("安装包数据缺失，文件可能未完整下载。");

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
                throw new InvalidOperationException("安装程序启动失败。");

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

    // ── 桌面快捷方式 ────────────────────────────────────────

    /// <summary>
    /// 安装包只建开始菜单快捷方式（<c>vpk pack --shortcuts StartMenuRoot</c>），
    /// 桌面这个由用户勾选决定：勾了就建，没勾就把以前版本留下的删掉。
    /// </summary>
    private void ApplyShortcutChoice(string folder)
    {
        var lnk = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            ShortcutName);

        if (!_desktopShortcut.Checked)
        {
            // 以前装过、勾过，这次不想要了：删掉旧的那个
            DeleteQuietly(lnk);
            return;
        }

        if (File.Exists(lnk)) return;

        try
        {
            CreateShortcut(lnk, Path.Combine(folder, StubName));
        }
        catch
        {
            // 建不出来也不该让安装失败
        }
    }

    private static void CreateShortcut(string lnkPath, string target)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return;

        var shell = shellType.InvokeMember("CreateShortcut",
            BindingFlags.InvokeMethod, null,
            Activator.CreateInstance(shellType), new object[] { lnkPath });

        if (shell is null) return;

        var type = shell.GetType();
        type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shell, new object[] { target });
        type.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shell,
            new object[] { Path.GetDirectoryName(target) ?? "" });
        type.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shell,
            new object[] { target + ",0" });
        type.InvokeMember("Save", BindingFlags.InvokeMethod, null, shell, null);
    }

    // ── 路径处理 ────────────────────────────────────────────

    private static string DefaultPath()
    {
        // 已经装过就沿用那个位置，避免重装又跑到默认目录变成两份
        var installed = ReadInstalledLocation();
        if (installed is { Length: > 0 }) return installed;

        // 放 AppData\Local\Programs 而不是 AppData\Local 根下：权限完全一样（都在用户
        // 目录内，安装与更新都不需要提权），但 Programs 是用户级程序的约定位置，
        // 用户去那里能看到装了什么，不至于把程序当成缓存。
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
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

        // 盘根别被削成 "C:"：后面判断「别装在磁盘根目录」时认不出来，
        // 会掉进「要填完整路径」那个分支，给出的提示和实际原因对不上。
        var trimmed = text.TrimEnd('\\', '/');
        if (trimmed.Length == 2 && trimmed[1] == ':')
            return trimmed + "\\";

        return trimmed;
    }

    private static bool TryPrepare(string target, out string problem)
    {
        if (target.Length == 0)
        {
            problem = "请填写安装位置。";
            return false;
        }

        if (target.Length < 3 || target[1] != ':')
        {
            problem = @"请输入完整路径，例如 D:\Apps\EntryLens。";
            return false;
        }

        if (IsSystemFolder(target, out var reason))
        {
            problem = reason;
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
            problem = "该位置不可写，请更换安装位置。";
            return false;
        }

        problem = "";
        return true;
    }

    /// <summary>自查用：只跑安装位置校验，不安装。返回「能不能装」和原因。</summary>
    internal static (bool Ok, string Message) CheckPath(string raw)
    {
        var target = Normalize(raw);
        return TryPrepare(target, out var problem)
            ? (true, "安装位置可用：" + target)
            : (false, problem);
    }

    /// <summary>
    /// 挡住三类位置：Windows 系统目录、需要提权才能写的 Program Files（已提权则放行）、磁盘根目录。
    ///
    /// 这里<b>不能</b>按「在系统盘上」来判断——用户目录也在 C 盘。早先那条规则把
    /// %LocalAppData%\EntryLens 这个默认地址也拦了，等于默认值永远不可用。
    /// </summary>
    private static bool IsSystemFolder(string target, out string problem)
    {
        problem = "";

        var systemRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
        };

        foreach (var root in systemRoots)
        {
            if (!string.IsNullOrEmpty(root) && IsUnder(target, root, true))
            {
                problem = "不能安装到 Windows 系统目录，请更换安装位置。";
                return true;
            }
        }

        var programRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };

        foreach (var root in programRoots)
        {
            if (string.IsNullOrEmpty(root) || !IsUnder(target, root, true))
                continue;

            if (!IsElevated())
            {
                problem = @"Program Files 需要管理员权限。请右键安装包选择「以管理员身份运行」，或更换安装位置，例如 D:\Apps\EntryLens。";
                return true;
            }

            // 已经是管理员就放行。提权状态下不追加提示——用户既然自己选了这里，
            // 再弹一句「更新会要权限」只是多一次点击，不值得。
            return false;
        }

        // 盘符根目录不适合直接铺文件
        var driveRoot = Path.GetPathRoot(target)?.TrimEnd('\\', '/');
        if (!string.IsNullOrEmpty(driveRoot) &&
            string.Equals(target.TrimEnd('\\', '/'), driveRoot, StringComparison.OrdinalIgnoreCase))
        {
            problem = @"请勿安装到磁盘根目录，请选择子文件夹，例如 D:\Apps\EntryLens。";
            return true;
        }

        return false;
    }

    /// <summary>当前进程是否已提权。</summary>
    private static bool IsElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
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
            dialog.Description = "选择 EntryLens 安装位置";
            dialog.ShowNewFolderButton = true;
            dialog.SelectedPath = seed;

            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            _path.Text = Path.Combine(dialog.SelectedPath, "EntryLens");
        }

        _path.Focus();
        _path.SelectAll();
    }

    // ── 收尾 ────────────────────────────────────────────────

    private static void LaunchApp(string folder)
    {
        var exe = Path.Combine(folder, StubName);
        if (!File.Exists(exe)) return;

        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch
        {
            // 启动失败不该再弹框，用户自己双击就行
        }
    }

    private void ShowFailure(int code)
    {
        _progress.Visible = false;
        _status.Text = "安装失败（错误码 " + code + "）。";
        _primary.Text = "重试";

        var log = Path.Combine(Path.GetTempPath(), "EntryLensSetup", "install.log");

        if (AutoInstall is { Length: > 0 })
        {
            Report("失败：" + _status.Text + " 日志：" + log);
            return;
        }

        var tail = File.Exists(log) ? "\r\n\r\n详细日志：" + log : "";

        MessageBox.Show(this,
            "安装失败（错误码 " + code + "）。" + tail,
            "安装失败",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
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
        MessageBox.Show(this, "正在安装，请等待完成。", "安装", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void DeleteQuietly(string? file)
    {
        if (string.IsNullOrEmpty(file)) return;
        try { if (File.Exists(file)) File.Delete(file); } catch { }
    }

    /// <summary>自查用：直接摆出「安装完成」这一屏，不真装。</summary>
    public void ShowDoneForShot(string folder)
    {
        _path.Text = folder;
        EnterDoneState(folder);
        _launchNow.Checked = false;
    }

    /// <summary>自查用：只跑「按勾选处理桌面快捷方式」这一步。</summary>
    public void TestShortcut(string folder, bool wantDesktopShortcut)
    {
        _desktopShortcut.Checked = wantDesktopShortcut;
        ApplyShortcutChoice(folder);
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
