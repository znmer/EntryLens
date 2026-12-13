using System;
using System.Drawing;
using System.Windows.Forms;

namespace EntryLens.SetupWizard;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // --shot <路径>：拍一张第一屏截图后退出，供自查用
        if (args.Length >= 2 && args[0] == "--shot")
        {
            Shot(new MainForm(), args[1]);
            return;
        }

        // --shotdone <路径> [安装目录]：拍一张「安装完成」那屏，不真装
        if (args.Length >= 2 && args[0] == "--shotdone")
        {
            var form = new MainForm();
            form.ShowDoneForShot(args.Length >= 3 ? args[2] : @"D:\Apps\EntryLens");
            Shot(form, args[1]);
            return;
        }

        // --shortcut <目录> <1|0>：只跑「按勾选处理桌面快捷方式」这一步，供自查
        if (args.Length >= 3 && args[0] == "--shortcut")
        {
            new MainForm().TestShortcut(args[1], args[2] == "1");
            return;
        }

        // --auto <目录> [结果文件]：不点界面，直接按这个目录装一遍
        if (args.Length >= 2 && args[0] == "--auto")
        {
            Application.Run(new MainForm
            {
                AutoInstall = args[1],
                ResultFile = args.Length >= 3 ? args[2] : null,
            });
            return;
        }

        // --check <目录> [结果文件]：只跑安装位置校验，不装。用于回归默认地址能不能用
        if (args.Length >= 2 && args[0] == "--check")
        {
            var (ok, message) = MainForm.CheckPath(args[1]);
            var text = (ok ? "OK" : "BLOCKED") + " | " + message;
            if (args.Length >= 3)
            {
                try { System.IO.File.WriteAllText(args[2], text); } catch { }
            }

            Console.WriteLine(text);
            return;
        }

        Application.Run(new MainForm());
    }

    /// <summary>显示一次窗口，画到图上后关闭。</summary>
    private static void Shot(Form form, string path)
    {
        form.Shown += delegate
        {
            form.BeginInvoke((Action)(() =>
            {
                using (var bitmap = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                    bitmap.Save(path);
                }

                form.Close();
            }));
        };

        Application.Run(form);
    }
}
