using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TinyAsr.Wpf.Services
{
    /// <summary>系统托盘图标（.NET Framework 自带 WinForms NotifyIcon，无第三方库）。</summary>
    public sealed class TrayService : IDisposable
    {
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private readonly NotifyIcon _icon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _toggleItem;
        private readonly Icon _appIcon;

        public event Action ShowRequested;
        public event Action ToggleRequested;
        public event Action CheckUpdateRequested;
        public event Action ExitRequested;

        public TrayService()
        {
            _appIcon = CreateTrayIcon();
            _menu = new ContextMenuStrip();
            var show = new ToolStripMenuItem("显示主窗口");
            show.Click += (s, e) => Raise(ShowRequested);
            _toggleItem = new ToolStripMenuItem("开始 / 停止听写");
            _toggleItem.Click += (s, e) => Raise(ToggleRequested);
            var checkUpdate = new ToolStripMenuItem("检查更新");
            checkUpdate.Click += (s, e) => Raise(CheckUpdateRequested);
            var exit = new ToolStripMenuItem("退出");
            exit.Click += (s, e) => Raise(ExitRequested);
            _menu.Items.Add(show);
            _menu.Items.Add(_toggleItem);
            _menu.Items.Add(checkUpdate);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exit);

            _icon = new NotifyIcon
            {
                Icon = _appIcon,
                Text = "随声听写",
                Visible = true,
                ContextMenuStrip = _menu,
            };
            _icon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) Raise(ShowRequested);
            };
            _icon.DoubleClick += (s, e) => Raise(ShowRequested);
        }

        private static void Raise(Action a)
        {
            if (a != null) a();
        }

        public void SetStatus(string tooltip, string toggleText)
        {
            try
            {
                if (!string.IsNullOrEmpty(tooltip))
                {
                    string t = tooltip;
                    if (t.Length > 60) t = t.Substring(0, 60);
                    _icon.Text = t;
                }
                if (!string.IsNullOrEmpty(toggleText)) _toggleItem.Text = toggleText;
            }
            catch { }
        }

        public void ShowBalloon(string title, string text)
        {
            try { _icon.ShowBalloonTip(1800, title, text, ToolTipIcon.Info); } catch { }
        }

        private static Icon CreateTrayIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.None;
                g.PixelOffsetMode = PixelOffsetMode.None;
                g.Clear(Color.Transparent);

                // 像素方块底：深色描边 + 石头倒角
                Fill(g, 0, 0, 32, 32, 0x0E, 0x12, 0x0F);
                Fill(g, 2, 2, 28, 28, 0x3D, 0x46, 0x42);
                Fill(g, 2, 2, 28, 2, 0x6C, 0x78, 0x6F);   // 顶部高光
                Fill(g, 2, 2, 2, 28, 0x6C, 0x78, 0x6F);   // 左侧高光
                Fill(g, 2, 28, 28, 2, 0x24, 0x2C, 0x28);  // 底部暗边
                Fill(g, 28, 2, 2, 28, 0x24, 0x2C, 0x28);  // 右侧暗边
                Fill(g, 4, 4, 24, 24, 0x3D, 0x46, 0x42);

                // 米白像素麦克风（胶囊 + 托架 + 立杆 + 底座）
                byte r = 0xF3, gr = 0xF5, b = 0xEF;
                Fill(g, 12, 4, 8, 12, r, gr, b);          // 胶囊
                Fill(g, 8, 11, 2, 8, r, gr, b);           // 左托架
                Fill(g, 22, 11, 2, 8, r, gr, b);          // 右托架
                Fill(g, 10, 19, 12, 2, r, gr, b);         // 托架底
                Fill(g, 15, 21, 2, 3, r, gr, b);          // 立杆
                Fill(g, 11, 24, 10, 2, r, gr, b);         // 底座
                // 草方块绿的小高光点
                Fill(g, 5, 5, 2, 2, 0x9B, 0xE0, 0x6A);

                IntPtr h = bmp.GetHicon();
                try
                {
                    using (var tmp = Icon.FromHandle(h))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(h);
                }
            }
        }

        private static void Fill(Graphics g, int x, int y, int w, int h, byte r, byte gr, byte b)
        {
            using (var brush = new SolidBrush(Color.FromArgb(255, r, gr, b)))
            {
                g.FillRectangle(brush, x, y, w, h);
            }
        }

        public void Dispose()
        {
            try
            {
                _icon.Visible = false;
                _icon.Dispose();
                _menu.Dispose();
                _appIcon.Dispose();
            }
            catch { }
        }
    }
}
