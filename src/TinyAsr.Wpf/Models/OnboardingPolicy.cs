namespace TinyAsr.Wpf.Models
{
    /// <summary>
    /// 首次使用引导的纯逻辑判断（不依赖 WPF，方便自测）：
    /// 运行环境是否就绪、是否自动弹出向导、老用户是否自动标记已看过。
    /// </summary>
    public static class OnboardingPolicy
    {
        /// <summary>缺少识别模型或 Silero VAD 任一项时需要准备运行环境。</summary>
        public static bool NeedsSetup(bool hasModel, bool hasVad)
        {
            return !hasModel || !hasVad;
        }

        /// <summary>首次启动时是否自动弹出向导：非静默启动、没看过引导、且没有可用的模型 + VAD。</summary>
        public static bool ShouldShowWizard(bool hasModel, bool hasVad, bool onboardingDone, bool startMinimized)
        {
            if (startMinimized) return false;
            if (onboardingDone) return false;
            return NeedsSetup(hasModel, hasVad);
        }

        /// <summary>已经有识别模型和 VAD 的老用户：直接记为已看过引导，不打扰。</summary>
        public static bool ShouldAutoMarkDone(bool hasModel, bool hasVad, bool onboardingDone)
        {
            return !onboardingDone && !NeedsSetup(hasModel, hasVad);
        }
    }
}
