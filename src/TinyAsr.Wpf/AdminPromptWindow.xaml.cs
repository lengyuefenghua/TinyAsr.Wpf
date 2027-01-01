using System;
using System.Windows;
using System.Windows.Input;

namespace TinyAsr.Wpf
{
    /// <summary>
    /// 向管理员窗口发送按键 / 粘贴被 UIPI 拦截时的一次性提示窗：
    /// 提醒用户开启管理员模式并重新启动；开机自启无需重设，首次以管理员启动后会自动切换为免 UAC 登录任务。
    /// </summary>
    public partial class AdminPromptWindow : Window
    {
        public event Action RelaunchRequested;

        public AdminPromptWindow(bool autoStartEnabled)
        {
            InitializeComponent();
            AutoStartNoteText.Text = autoStartEnabled
                ? "开机自动启动无需重新设置：已经开启的自启会在首次以管理员身份启动后自动切换为免 UAC 登录任务，模式与触发键设置也会保留。"
                : "重启后触发键、输入方式、模型等设置都会保留；以后随时可以在「设置 → 启动与权限」开关管理员模式。";
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void BtnLater_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void BtnRelaunch_Click(object sender, RoutedEventArgs e)
        {
            Close();
            var h = RelaunchRequested;
            if (h != null) h();
        }
    }
}
