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

        // --shot <路径>：拍一张界面截图后退出，供自查用
        if (args.Length >= 2 && args[0] == "--shot")
        {
            var form = new MainForm();
            form.Shown += delegate
            {
                form.BeginInvoke((Action)(() =>
                {
                    using (var bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
                        bitmap.Save(args[1]);
                    }

                    form.Close();
                }));
            };

            Application.Run(form);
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

        Application.Run(new MainForm());
    }
}
