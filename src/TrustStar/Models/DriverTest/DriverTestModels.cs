namespace TrustStar.Models.DriverTest
{
    /// <summary>键鼠驱动测试：模板命中后执行的动作。</summary>
    public enum DriverTestAction
    {
        Click,
        Key
    }

    /// <summary>键鼠驱动测试：模板命中后点击的鼠标按键。</summary>
    public enum DriverTestMouseButton
    {
        Left,
        Right
    }

    /// <summary>单次键鼠测试结果：Success 表示动作已实际执行或识别成功，Message 直接显示在测试卡片上。</summary>
    public sealed record DriverTestResult(bool Success, string Message)
    {
        public static DriverTestResult Ok(string message) => new(true, message);

        public static DriverTestResult Fail(string message) => new(false, message);
    }
}