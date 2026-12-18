using System;
using System.Collections.Generic;
using System.IO;

namespace InstallRedirector
{
    public static class PathRewriter
    {
        public static List<string> BuildSourcePrefixes(string localAppDataOverride = null)
        {
            string localAppData = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var list = new List<string>();

            // Order longest-first so "C:\Program Files (x86)" matches before "C:\Program Files"
            list.Add(@"C:\Program Files (x86)");
            list.Add(@"C:\Program Files");

            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                string userPrograms = Path.Combine(localAppData, "Programs");
                if (userPrograms.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(userPrograms);
                }
            }
            return list;
        }

        /// <summary>
        /// Attempts to rewrite a C-drive installer path (e.g. "C:\Program Files\7-Zip\" or "C:\Program Files (x86)\App")
        /// into the configured target directory (e.g. "D:\Software\7-Zip\").
        /// Preserves trailing separator and forward/backslash style.
        /// Returns null if the input does not match a known C-drive default install prefix or is already redirected.
        /// </summary>
        public static string TryRewritePath(
            string rawText,
            string targetX64,
            string targetX86,
            string localAppDataOverride = null)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return null;

            string trimmed = rawText.Trim();
            // Reject multi-line text or suspiciously long prose
            if (trimmed.IndexOf('\n') >= 0 || trimmed.IndexOf('\r') >= 0 || trimmed.Length > 320)
            {
                return null;
            }

            // Preserve leading/trailing quotes if an installer shows them
            bool hasQuotes = trimmed.Length >= 2 && trimmed.StartsWith("\"") && trimmed.EndsWith("\"");
            string unquoted = hasQuotes ? trimmed.Substring(1, trimmed.Length - 2).Trim() : trimmed;

            // Must look like a Windows drive path starting with C:\ or C:/
            if (unquoted.Length < 3 ||
                (unquoted[0] != 'C' && unquoted[0] != 'c') ||
                unquoted[1] != ':' ||
                (unquoted[2] != '\\' && unquoted[2] != '/'))
            {
                return null;
            }

            // Reject command lines with flags or URLs
            if (unquoted.Contains(" --") || unquoted.Contains(" /") || unquoted.Contains("://"))
            {
                return null;
            }

            bool usesForwardSlash = unquoted.Contains("/") && !unquoted.Contains("\\");
            string normalized = unquoted.Replace('/', '\\');

            string cleanX64 = AppConfig.NormalizeTargetDir(targetX64);
            string cleanX86 = AppConfig.NormalizeTargetDir(targetX86);

            // Already pointing to target? Do nothing
            if (IsUnderPrefix(normalized, cleanX64) || IsUnderPrefix(normalized, cleanX86))
            {
                return null;
            }

            // Never rewrite Windows system folders or Common Files
            if (IsUnderPrefix(normalized, @"C:\Program Files\Common Files") ||
                IsUnderPrefix(normalized, @"C:\Program Files (x86)\Common Files") ||
                IsUnderPrefix(normalized, @"C:\Program Files\WindowsApps") ||
                IsUnderPrefix(normalized, @"C:\Program Files\Windows Defender"))
            {
                return null;
            }

            var prefixes = BuildSourcePrefixes(localAppDataOverride);
            foreach (string prefix in prefixes)
            {
                if (IsUnderPrefix(normalized, prefix))
                {
                    string targetBase = prefix.Equals(@"C:\Program Files (x86)", StringComparison.OrdinalIgnoreCase)
                        ? cleanX86
                        : cleanX64;

                    string remainder = normalized.Substring(prefix.Length); // "" or "\AppName..."
                    string rewritten = targetBase + remainder;

                    if (usesForwardSlash)
                    {
                        rewritten = rewritten.Replace('\\', '/');
                    }
                    if (hasQuotes)
                    {
                        rewritten = "\"" + rewritten + "\"";
                    }

                    // Avoid no-op
                    if (string.Equals(rewritten, trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                    return rewritten;
                }
            }

            return null;
        }

        private static bool IsUnderPrefix(string path, string prefix)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(prefix)) return false;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (path.Length == prefix.Length) return true;
            return path[prefix.Length] == '\\';
        }
    }
}
