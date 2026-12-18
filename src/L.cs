using System;
using System.Globalization;

namespace InstallRedirector
{
    /// <summary>
    /// Zero-dependency bilingual (Chinese / English) localization helper.
    /// Automatically detects Windows UI language when configured as "auto".
    /// </summary>
    public static class L
    {
        public static string Mode { get; private set; }
        public static bool IsChinese { get; private set; }

        static L()
        {
            SetLanguage("auto");
        }

        public static void SetLanguage(string mode)
        {
            if (string.IsNullOrWhiteSpace(mode))
            {
                mode = "auto";
            }

            string norm = mode.Trim().ToLowerInvariant();
            if (norm == "zh" || norm == "zh-cn" || norm == "cn")
            {
                Mode = "zh";
                IsChinese = true;
            }
            else if (norm == "en" || norm == "en-us")
            {
                Mode = "en";
                IsChinese = false;
            }
            else
            {
                Mode = "auto";
                IsChinese = DetectSystemIsChinese();
            }
        }

        public static bool DetectSystemIsChinese()
        {
            try
            {
                string iso = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                return string.Equals(iso, "zh", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static string T(string zh, string en)
        {
            return IsChinese ? zh : en;
        }

        public static string F(string zhFmt, string enFmt, params object[] args)
        {
            return string.Format(IsChinese ? zhFmt : enFmt, args);
        }
    }
}
